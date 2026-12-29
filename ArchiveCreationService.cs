using System.ComponentModel;
using System.Diagnostics;
using System.Formats.Tar;
using System.Globalization;
using System.Text;

namespace MultiExplorer;

internal sealed record ArchiveCreationProgress(string Message, int? Percentage = null, string? CurrentItem = null);

internal interface IArchiveCreationService
{
    Task<OperationErrorAggregator?> CreateAsync(IReadOnlyList<string> sources, string destination, ArchiveCreationOptions options,
        bool overwrite, IProgress<ArchiveCreationProgress>? progress, CancellationToken cancellationToken);
}

/// <summary>Creates archives using the bundled writer and managed TAR/Zstandard streams.</summary>
internal sealed class ArchiveCreationService(Func<string, string?>? resolveWriterDirectory = null) : IArchiveCreationService
{
    private readonly Func<string, string?> _resolveWriterDirectory = resolveWriterDirectory ?? ArchiveWriterWorkingDirectory.Resolve;
    private const int MaximumFileNameLength = 255;
    private static readonly int MaximumExtensionLength = Enum.GetValues<ArchiveCreationFormat>()
        .SelectMany(format => ArchiveCreationOptions.Methods(format)
            .Select(method => new ArchiveCreationOptions(format, method).Extension.Length)).Max();
    private static readonly string WriterExecutable = Path.Combine(AppContext.BaseDirectory, "ThirdParty", "7-Zip", "x64", "7za.exe");

    public async Task<OperationErrorAggregator?> CreateAsync(IReadOnlyList<string> sources, string destination,
        ArchiveCreationOptions options, bool overwrite, IProgress<ArchiveCreationProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        options.Validate();
        string[] selection = sources.ToArray();
        // Enumeration, path validation and final replacement can all touch a network drive.
        return await Task.Run(() => CreateCoreAsync(selection, destination, options, overwrite,
            progress, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    internal static string SuggestDestination(IReadOnlyList<string> sources, ArchiveCreationOptions options,
        CancellationToken cancellationToken = default, string? outputFolder = null, TimeProvider? timeProvider = null,
        bool appendDateTime = true)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(options);
        if (sources.Count == 0) throw new ArgumentException("Select at least one file or folder.", nameof(sources));
        string source = NormalizeSource(sources[0]);
        bool directory = (File.GetAttributes(source) & FileAttributes.Directory) != 0;
        string parent = Path.GetDirectoryName(source)!;
        // Name the archive after the source folder, independently of the output
        // folder. Drive and share roots keep the first selected item's name.
        string name = Path.GetDirectoryName(parent) is null
            ? (directory ? Path.GetFileName(source) : Path.GetFileNameWithoutExtension(source))
            : Path.GetFileName(parent);
        if (string.IsNullOrEmpty(name)) name = "Archive";
        // Capture local time once so every collision candidate keeps the same
        // timestamp, independent of the user's display culture or calendar.
        string timestamp = appendDateTime
            ? "-" + (timeProvider ?? TimeProvider.System).GetLocalNow()
                .ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)
            : string.Empty;
        string extension = options.Extension;
        if (!string.IsNullOrWhiteSpace(outputFolder))
        {
            try
            {
                // A deleted output folder is still a useful preference: creation
                // recreates it. Only malformed saved paths fall back to the source.
                if (Path.IsPathFullyQualified(outputFolder)) parent = Path.GetFullPath(outputFolder);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                AppLog.Debug(ex, "Archive destination", "Ignoring an invalid saved output folder.");
            }
        }
        for (int number = 1; ; number++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string suffix = number == 1 ? string.Empty : $" ({number})";
            // Leave room for any container/filter chosen later in Additional options.
            int stemLength = Math.Min(name.Length,
                MaximumFileNameLength - timestamp.Length - suffix.Length - MaximumExtensionLength);
            // Keep UTF-16 surrogate pairs intact when shortening a generated name.
            if (stemLength < name.Length && stemLength > 0
                && char.IsHighSurrogate(name[stemLength - 1]) && char.IsLowSurrogate(name[stemLength]))
                stemLength--;
            string path = Path.Combine(parent, $"{name[..stemLength]}{timestamp}{suffix}{extension}");
            if (!File.Exists(path) && !Directory.Exists(path)) return path;
        }
    }

    internal static string SuggestQuickDestination(IReadOnlyList<string> sources, ArchiveCreationOptions options,
        CancellationToken cancellationToken = default, string? outputFolder = null, TimeProvider? timeProvider = null,
        bool appendDateTime = true)
    {
        string destination = SuggestDestination(sources, options, cancellationToken, outputFolder,
            timeProvider, appendDateTime);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            VerifyOutputDirectoryWritable(Path.GetDirectoryName(destination)!);
        }
        catch (UnauthorizedAccessException) when (outputFolder is null && sources.Count == 1
            && Directory.Exists(sources[0]))
        {
            // Tree/search selections normally use their parent. A top-level
            // folder can be writable even when its drive root rejects new files.
            // Keep the archive with that selected folder instead of requiring
            // permission to write in its protected parent.
            cancellationToken.ThrowIfCancellationRequested();
            destination = SuggestDestination(sources, options, cancellationToken,
                NormalizeSource(sources[0]), timeProvider, appendDateTime);
            VerifyOutputDirectoryWritable(Path.GetDirectoryName(destination)!);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return destination;
    }

    private static void VerifyOutputDirectoryWritable(string directory)
    {
        string probePath = Path.Combine(directory, $".MultiExplorer-write-{Guid.NewGuid():N}.tmp");
        using var probe = new FileStream(probePath, FileMode.CreateNew, FileAccess.Write,
            FileShare.None, bufferSize: 1, FileOptions.DeleteOnClose);
    }

    private async Task<OperationErrorAggregator?> CreateCoreAsync(string[] sources, string destination,
        ArchiveCreationOptions options, bool overwrite, IProgress<ArchiveCreationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var errorAggregator = new OperationErrorAggregator("Archive creation");
        try
        {
            await CreateCoreAsyncImpl(sources, destination, options, overwrite, progress, cancellationToken, errorAggregator);
        }
        finally
        {
            if (errorAggregator.HasErrors)
            {
                // Don't log via AppLog.Warn - let caller decide how to present errors
                // AppLog.Warn would fire MessageLogged event and show in status bar
                AppLog.Debug(null, "Create archive", errorAggregator.GetDetailsForLog());
            }
        }
        return errorAggregator.HasErrors ? errorAggregator : null;
    }

    private async Task CreateCoreAsyncImpl(string[] sources, string destination,
        ArchiveCreationOptions options, bool overwrite, IProgress<ArchiveCreationProgress>? progress,
        CancellationToken cancellationToken, OperationErrorAggregator errorAggregator)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(destination))
            throw new ArgumentException("Enter a full archive destination path.", nameof(destination));
        destination = Path.GetFullPath(destination);
        string parent = Path.GetDirectoryName(destination)
            ?? throw new ArgumentException("Choose a destination filename.", nameof(destination));
        if (Directory.Exists(destination)) throw new IOException("The destination is a folder. Choose an archive filename.");
        if (!overwrite && File.Exists(destination)) throw new IOException("The destination archive already exists.");
        if (!File.Exists(WriterExecutable))
            throw new FileNotFoundException("The bundled archive writer is missing. Repair or reinstall MultiExplorer.", WriterExecutable);

        progress?.Report(new("Preparing files and folders…"));
        string[] roots = sources.Select(NormalizeSource).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (roots.Length == 0) throw new ArgumentException("Select at least one file or folder.", nameof(sources));
        if (roots.Contains(destination, StringComparer.OrdinalIgnoreCase))
            throw new IOException("The destination archive cannot replace one of the selected files.");
        string workingDirectory = FindCommonParent(roots);
        List<string> entries = CollectEntries(roots, workingDirectory, destination, cancellationToken, errorAggregator);
        cancellationToken.ThrowIfCancellationRequested();
        // An incomplete selection must never become a successful replacement,
        // including TAR, whose writer only sees the entries collected here.
        if (errorAggregator.HasErrors) return;
        // Create all missing ancestors only after validating the selection.
        // This runs on the worker thread, including for network destinations.
        Directory.CreateDirectory(parent);
        cancellationToken.ThrowIfCancellationRequested();

        // Create temporary files after enumeration and exclude them explicitly
        // from native traversal when an output lives inside a selected folder.
        string temporary = Path.Combine(parent, $".MultiExplorer-{Guid.NewGuid():N}.tmp");
        string listPath = temporary + ".list";
        try
        {
            progress?.Report(new($"Compressing {entries.Count:N0} files and folders…"));
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (options.Format != ArchiveCreationFormat.Tar)
                {
                    string? processDirectory = _resolveWriterDirectory(workingDirectory);
                    bool fullPaths = processDirectory is null;
                    await File.WriteAllLinesAsync(listPath,
                        roots.Select(path => fullPaths ? path : Path.GetRelativePath(workingDirectory, path)),
                        new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
                    var arguments = new List<string>
                    {
                        "a", options.Format == ArchiveCreationFormat.Zip ? "-tzip" : "-t7z",
                        "-mx=" + (options.Method == ArchiveCompressionMethod.Store ? "0" : options.Level.ToString(CultureInfo.InvariantCulture)),
                        (options.Format == ArchiveCreationFormat.Zip ? "-mm=" : "-m0=") + (options.Method switch
                        {
                            ArchiveCompressionMethod.Store => "Copy",
                            ArchiveCompressionMethod.LZMA1 => "LZMA",
                            _ => options.Method.ToString(),
                        }),
                        "-scsUTF-8", "-sccUTF-8", "-spd", "-r-", "-snl", "-y", "-bb1", "-bso1", "-bse2", "-bsp1",
                    };
                    // SharpCompress's solid Deflate reader can misalign consecutive
                    // entries. Independent streams retain compatibility with browsing.
                    if (options.Format == ArchiveCreationFormat.SevenZip && options.Method == ArchiveCompressionMethod.Deflate)
                        arguments.Add("-ms=off");
                    if (fullPaths) arguments.Add("-spf2");
                    // Literal path matching (-spd), including leading '-' and '@'
                    // filenames in the UTF-8 list. No command shell is involved.
                    foreach (string excluded in new[] { destination, temporary, listPath })
                    {
                        string relative = Path.GetRelativePath(workingDirectory, excluded);
                        if (!Path.IsPathFullyQualified(relative) && relative != ".."
                            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                            arguments.Add("-x!" + (fullPaths ? GetVolumeRelativePath(excluded) : relative));
                    }
                    arguments.Add(temporary);
                    arguments.Add("@" + listPath);
                    await RunWriterAsync(arguments, processDirectory ?? Environment.SystemDirectory,
                        null, null, cancellationToken, progress).ConfigureAwait(false);
                    if (fullPaths)
                        await RestoreRelativeArchivePathsAsync(roots, workingDirectory, temporary, listPath,
                            cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await using var archiveOutput = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                        FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    if (options.Method == ArchiveCompressionMethod.None)
                        await WriteTarAsync(archiveOutput, workingDirectory, entries, progress, cancellationToken).ConfigureAwait(false);
                    else if (options.Method == ArchiveCompressionMethod.Zstandard)
                    {
                        int level = new[] { 1, 2, 3, 5, 7, 10, 13, 16, 19 }[options.Level - 1];
                        await using var compressed = new SharpCompress.Compressors.ZStandard.CompressionStream(
                            archiveOutput, level, leaveOpen: true);
                        await WriteTarAsync(compressed, workingDirectory, entries, progress, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        string filter = options.Method switch
                        {
                            ArchiveCompressionMethod.BZip2 => "bzip2",
                            ArchiveCompressionMethod.Gzip => "gzip",
                            _ => "xz",
                        };
                        string[] arguments = ["a", "-t" + filter, "-mx=" + options.Level.ToString(CultureInfo.InvariantCulture),
                            "-siarchive.tar", "-so", "-bd", "-bso2", "-bse2", "-bsp0", temporary + "." + filter];
                        await RunWriterAsync(arguments, Environment.SystemDirectory,
                            stream => WriteTarAsync(stream, workingDirectory, entries, progress, cancellationToken),
                            archiveOutput, cancellationToken).ConfigureAwait(false);
                    }
                    await archiveOutput.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            catch (IOException ex)
            {
                // Archive creation failed - add to error aggregator instead of throwing
                errorAggregator.AddError("(archive writer)", ex.Message);
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new("Finishing archive…"));
            cancellationToken.ThrowIfCancellationRequested();
            // Never delete/truncate the old archive first. A cancelled/failed
            // compression leaves both the sources and the old archive intact.
            File.Move(temporary, destination, overwrite);
        }
        finally
        {
            foreach (string path in new[] { temporary, listPath })
            {
                try { File.Delete(path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AppLog.Warn(ex, "Create archive", $"Could not remove temporary archive '{path}'.");
                }
            }
        }
    }

    private static async Task WriteTarAsync(Stream destination, string parent, List<string> entries,
        IProgress<ArchiveCreationProgress>? progress, CancellationToken cancellationToken)
    {
        await using var writer = new TarWriter(destination, TarEntryFormat.Pax, leaveOpen: true);
        for (int index = 0; index < entries.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Report every file start. UI consumers coalesce reports; throttling
            // here can leave a small file displayed throughout the next large one.
            progress?.Report(new($"Compressing: {index:N0} of {entries.Count:N0} files and folders",
                (int)((long)index * 100 / entries.Count), entries[index]));
            await WriteSourceEntryAsync(writer, Path.Combine(parent, entries[index]), entries[index],
                cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task WriteSourceEntryAsync(TarWriter writer, string path, string name,
        CancellationToken cancellationToken)
    {
        FileAttributes attributes = File.GetAttributes(path);
        bool directory = (attributes & FileAttributes.Directory) != 0;
        FileSystemInfo info = directory ? new DirectoryInfo(path) : new FileInfo(path);
        string? linkTarget = (attributes & FileAttributes.ReparsePoint) != 0 ? info.LinkTarget : null;
        bool link = linkTarget is not null;
        var entry = new PaxTarEntry(link ? TarEntryType.SymbolicLink
            : directory ? TarEntryType.Directory : TarEntryType.RegularFile, name)
        {
            // Windows has no Unix owner/group names.
            UserName = "root",
            GroupName = "root",
            ModificationTime = info.LastWriteTimeUtc,
            Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead
                | (directory ? UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute : 0),
        };
        if (link)
            entry.LinkName = linkTarget!;
        if (directory || link)
        {
            await writer.WriteEntryAsync(entry, cancellationToken).ConfigureAwait(false);
            return;
        }
        // Own the stream explicitly, including broken-pipe and cancellation paths.
        await using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        entry.DataStream = source;
        await writer.WriteEntryAsync(entry, cancellationToken).ConfigureAwait(false);
    }

    private static string GetVolumeRelativePath(string path) =>
        Path.GetRelativePath(Path.GetPathRoot(path)!, path);

    private static async Task RestoreRelativeArchivePathsAsync(string[] roots, string workingDirectory,
        string temporary, string listPath, CancellationToken cancellationToken)
    {
        // Volumes without short names cannot supply a short current directory.
        // Read absolute inputs, then rename their archive roots in one metadata
        // update. This preserves hierarchy and avoids command-line length limits.
        await File.WriteAllLinesAsync(listPath, roots.SelectMany(path => new[]
        {
            GetVolumeRelativePath(path), Path.GetRelativePath(workingDirectory, path),
        }), new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        DirectoryInfo staging = Directory.CreateTempSubdirectory("MultiExplorer.ArchiveWriter.");
        try
        {
            string[] arguments = ["rn", "-scsUTF-8", "-spd", "-bd", "-bso0", "-bse2", "-bsp0",
                "-w" + staging.FullName, temporary, "@" + listPath];
            await RunWriterAsync(arguments, Environment.SystemDirectory,
                null, null, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            string expectedParent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(staging.FullName)), expectedParent,
                    StringComparison.OrdinalIgnoreCase))
                throw new IOException("Refusing to remove an unexpected archive staging directory.");
            staging.Delete(recursive: true);
        }
    }

    private static async Task RunWriterAsync(IReadOnlyList<string> arguments, string workingDirectory,
        Func<Stream, Task>? writeInput, Stream? destination, CancellationToken cancellationToken,
        IProgress<ArchiveCreationProgress>? progress = null)
    {
        var start = new ProcessStartInfo(WriterExecutable)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = workingDirectory,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = start };
        if (!process.Start()) throw new IOException("Could not start the archive writer.");
        using CancellationTokenRegistration stopWriter = cancellationToken.Register(() => StopWriter(process));
        Task<string> errors = ReadDiagnosticAsync(process.StandardError);
        // Compressed TAR writes binary stdout. Only ZIP/7z text output is parsed.
        Task output = CopyArchiveOutputAsync(process, destination, progress, cancellationToken);
        try
        {
            IOException? inputFailure = null;
            try
            {
                if (writeInput is not null) await writeInput(process.StandardInput.BaseStream).ConfigureAwait(false);
            }
            catch (IOException ex) { inputFailure = ex; }
            finally { process.StandardInput.Close(); }
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            string diagnostic = await errors.ConfigureAwait(false);
            await output.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            // Warnings also fail: never silently create an archive missing files.
            if (process.ExitCode != 0)
                throw new IOException("The archive could not be created. "
                    + (string.IsNullOrWhiteSpace(diagnostic) ? $"Archive writer exit code: {process.ExitCode}." : diagnostic.Trim())
                    + "\nNo existing archive was replaced.");
            if (inputFailure is not null)
                throw new IOException("A selected file could not be read. No existing archive was replaced.", inputFailure);
        }
        finally
        {
            if (!process.HasExited)
            {
                StopWriter(process);
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
            await Task.WhenAll(errors, output).ConfigureAwait(false);
        }
    }

    private static async Task CopyArchiveOutputAsync(Process process, Stream? destination,
        IProgress<ArchiveCreationProgress>? progress, CancellationToken cancellationToken)
    {
        try
        {
            if (destination is null && progress is not null)
                await ArchiveCreationProgressReader.ReadAsync(process.StandardOutput, progress, cancellationToken).ConfigureAwait(false);
            else
                await process.StandardOutput.BaseStream.CopyToAsync(destination ?? Stream.Null, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // A full disk or disconnected destination must also stop the input
            // producer, otherwise the writer can block on its full output pipe.
            StopWriter(process);
            throw;
        }
    }

    private static void StopWriter(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { /* The process already exited. */ }
        catch (Win32Exception ex) { AppLog.Debug(ex, "Stop archive writer"); }
    }

    private static string NormalizeSource(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("Select files using full filesystem paths.", nameof(path));
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (string.IsNullOrEmpty(Path.GetFileName(full)))
            throw new ArgumentException("Select files or folders inside a drive, rather than the drive itself.", nameof(path));
        return full;
    }

    private static string FindCommonParent(string[] sources)
    {
        if (sources.Select(Path.GetPathRoot).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 1)
            throw new ArgumentException("Choose files and folders on the same drive or network share.", nameof(sources));
        string parent = Path.GetDirectoryName(sources[0])!;
        foreach (string path in sources)
        {
            while (!path.StartsWith(Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
            {
                parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(parent))
                    ?? throw new ArgumentException("Choose files and folders on the same drive or network share.", nameof(sources));
            }
        }
        return parent;
    }

    private static List<string> CollectEntries(string[] roots, string parent, string destination, CancellationToken cancellationToken, OperationErrorAggregator? errorAggregator = null)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>(roots.Reverse());
        while (pending.TryPop(out string? path))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (path.Equals(destination, StringComparison.OrdinalIgnoreCase) || !seen.Add(path)) continue;
            try
            {
                FileAttributes attributes = File.GetAttributes(path);
                result.Add(Path.GetRelativePath(parent, path).Replace('\\', '/'));
                // Preserve links without following them outside the selection or
                // recursing through junction cycles. Empty folders get entries too.
                if ((attributes & FileAttributes.Directory) == 0) continue;
                if ((attributes & FileAttributes.ReparsePoint) != 0 && new DirectoryInfo(path).LinkTarget is not null) continue;
                foreach (string child in Directory.EnumerateFileSystemEntries(path))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    pending.Push(child);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errorAggregator?.AddError(path, ex.Message);
            }
        }
        return result;
    }

    private static async Task<string> ReadDiagnosticAsync(StreamReader reader)
    {
        var message = new StringBuilder();
        var buffer = new char[2048];
        int count;
        while ((count = await reader.ReadAsync(buffer).ConfigureAwait(false)) != 0)
        {
            // Drain both pipes even after the diagnostic limit, so a failing
            // writer can never block on a full redirected output buffer.
            int take = Math.Min(count, Math.Max(0, 16000 - message.Length));
            message.Append(buffer, 0, take);
        }
        return message.ToString();
    }
}
