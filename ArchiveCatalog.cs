using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace MultiExplorer;

internal sealed record ArchiveItem(string Path, string Name, bool IsDirectory,
    long Length, DateTimeOffset Modified, int EntryIndex);

internal sealed record ArchiveExtractionProgress(string Name, int Completed, int Total, bool IsFileInProgress = false);
internal sealed record ArchiveExtractionResult(int Extracted, int Skipped);

internal interface IArchiveExtractionActivity
{
    void FileStarted(string name, int completed, int total);
}

/// <summary>A closed-file archive index. Archive paths always use forward slashes.</summary>
internal sealed partial class ArchiveCatalog
{
    private readonly Dictionary<string, ArchiveItem> _items;
    private readonly Dictionary<string, ArchiveItem[]> _children;
    private readonly long _length;
    private readonly DateTime _lastWriteUtc;
    private readonly ArchiveType _type;
    private readonly bool _encrypted;

    internal string FilePath { get; }
    internal static bool IsSupported(string path) =>
        System.IO.Path.GetExtension(path).ToLowerInvariant() is ".zip" or ".7z" or ".rar"
        || GetTarCompression(path) is not null;

    private ArchiveCatalog(string filePath, long length, DateTime lastWriteUtc,
        Dictionary<string, ArchiveItem> items, ArchiveType type, bool encrypted)
    {
        FilePath = filePath;
        _length = length;
        _lastWriteUtc = lastWriteUtc;
        _items = items;
        _type = type;
        _encrypted = encrypted;
        _children = items.Values.GroupBy(item => Parent(item.Path), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key,
                group => group.OrderBy(item => !item.IsDirectory)
                    .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray(),
                StringComparer.OrdinalIgnoreCase);
    }

    internal static string Parent(string path)
    {
        int slash = path.LastIndexOf('/');
        return slash < 0 ? string.Empty : path[..slash];
    }

    internal IReadOnlyList<ArchiveItem> GetChildren(string folder) =>
        _children.TryGetValue(folder, out ArchiveItem[]? children) ? children : [];

    internal bool ContainsFolder(string path) => path.Length == 0
        || (_items.TryGetValue(path, out ArchiveItem? item) && item.IsDirectory);

    internal static Task<ArchiveCatalog> LoadAsync(string filePath, CancellationToken cancellationToken,
        ArchivePasswordSession? passwords = null, IProgress<ArchiveLoadingProgress>? progress = null)
    {
        Task<ArchiveCatalog> LoadWithPassword(string? password) => Task.Run(async () =>
        {
            try { return await Load(filePath, cancellationToken, password, new ArchiveLoadingReporter(progress)).ConfigureAwait(false); }
            catch (Exception ex) when (ArchivePasswordException.IsMissingPassword(ex)
                || (password is not null && ex is not InvalidDataException
                    && ArchivePasswordException.IsDecryptionFailure(ex)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new ArchivePasswordException(password is not null);
            }
        }, cancellationToken);
        return passwords is null ? LoadWithPassword(null) : passwords.RunAsync(LoadWithPassword, cancellationToken);
    }

    private static async Task<ArchiveCatalog> Load(string filePath, CancellationToken cancellationToken, string? password,
        ArchiveLoadingReporter progress)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var info = new FileInfo(filePath);
        using FileStream stream = File.Open(info.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (GetTarCompression(info.FullName) is not null)
            return await LoadTarAsync(info, stream, progress, cancellationToken).ConfigureAwait(false);
        await using IAsyncArchive archive = await OpenArchiveAsync(stream, cancellationToken, password).ConfigureAwait(false);
        var items = new Dictionary<string, ArchiveItem>(StringComparer.OrdinalIgnoreCase);
        int index = 0;
        bool encrypted = false;
        await foreach (IArchiveEntry entry in archive.EntriesAsync.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            int entryIndex = index++;
            bool directory = entry.IsDirectory;
            encrypted |= HasEncryptedContent(entry, archive.Type);
            int attributes = entry.Attrib ?? 0;
            if (!string.IsNullOrEmpty(entry.LinkTarget)
                || ((attributes >> 16) & 0xF000) == 0xA000 || (attributes & 0xF000) == 0xA000
                || (attributes & (int)FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"Archive links are not supported: {entry.Key}");
            if (!entry.IsComplete || entry.IsSplitAfter || entry.VolumeIndexFirst != entry.VolumeIndexLast)
                throw new NotSupportedException("Multi-part archives are not supported. Use a single ZIP, 7z, RAR or TAR file.");
            string path = NormalizeEntryPath(entry.Key ?? string.Empty);
            AddItem(items, path, directory,
                directory ? 0 : entry.Size,
                entry.LastModifiedTime is DateTime modified ? new DateTimeOffset(modified) : default, entryIndex);
            progress.EntryRead(index, path);
        }
        var catalog = new ArchiveCatalog(info.FullName, stream.Length, info.LastWriteTimeUtc, items, archive.Type, encrypted);
        progress.Complete();
        return catalog;
    }

    private static void AddItem(Dictionary<string, ArchiveItem> items, string path, bool directory,
        long length, DateTimeOffset modified, int index)
    {
        var item = new ArchiveItem(path, path[(path.LastIndexOf('/') + 1)..], directory, length, modified, index);
        if (items.TryGetValue(path, out ArchiveItem? existing)
            && !(existing.IsDirectory && directory))
            throw new InvalidDataException($"The archive has conflicting names: {path}");
        items[path] = item;
        for (string parent = Parent(path); parent.Length > 0; parent = Parent(parent))
        {
            if (items.TryGetValue(parent, out existing))
            {
                if (!existing.IsDirectory)
                    throw new InvalidDataException($"A file is also used as a folder: {parent}");
                continue;
            }
            items.Add(parent, new ArchiveItem(parent, parent[(parent.LastIndexOf('/') + 1)..],
                true, 0, default, -1));
        }
    }

    private static async ValueTask<IAsyncArchive> OpenArchiveAsync(Stream stream, CancellationToken cancellationToken,
        string? password, ArchiveType? type = null)
    {
        var options = new ReaderOptions { LeaveStreamOpen = true, Password = password };
        // Reopen using the detected format. ZIP auto-detection can swallow a bad
        // AES password and incorrectly report an unrecognised archive type.
        IAsyncArchive archive = type switch
        {
            ArchiveType.Zip => await SharpCompress.Archives.Zip.ZipArchive.OpenAsyncArchive(stream, options, cancellationToken).ConfigureAwait(false),
            ArchiveType.SevenZip => await SharpCompress.Archives.SevenZip.SevenZipArchive.OpenAsyncArchive(stream, options, cancellationToken).ConfigureAwait(false),
            ArchiveType.Rar => await SharpCompress.Archives.Rar.RarArchive.OpenAsyncArchive(stream, options, cancellationToken).ConfigureAwait(false),
            _ => await ArchiveFactory.OpenAsyncArchive(stream, options, cancellationToken).ConfigureAwait(false),
        };
        if (archive.Type is ArchiveType.Zip or ArchiveType.SevenZip or ArchiveType.Rar) return archive;
        await archive.DisposeAsync().ConfigureAwait(false);
        throw new NotSupportedException("Only ZIP, 7z, RAR and TAR archives are supported.");
    }

    private static bool HasEncryptedContent(IEntry entry, ArchiveType type) =>
        // Empty 7z files have no packed data. SharpCompress 0.50.5 reports
        // them as encrypted when their compression folder is absent.
        entry.IsEncrypted && (type != ArchiveType.SevenZip || entry.Size != 0);

    internal static string NormalizeEntryPath(string name)
    {
        string normalized = name.Replace('\\', '/');
        if (normalized.EndsWith('/')) normalized = normalized[..^1];
        if (normalized.Length == 0)
            throw new InvalidDataException("The archive contains an empty entry name.");
        foreach (string segment in normalized.Split('/'))
        {
            string stem = segment.Split('.')[0];
            bool reserved = stem.Equals("CON", StringComparison.OrdinalIgnoreCase)
                || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
                || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase)
                || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase)
                || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                    || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
                    && "123456789¹²³".Contains(stem[3]));
            if (segment.Length == 0 || segment is "." or ".." || reserved
                || segment.EndsWith(' ') || segment.EndsWith('.')
                || segment.Any(ch => ch < 32 || "<>:\"|?*".Contains(ch)))
                throw new InvalidDataException($"This archive contains a name that cannot be safely extracted on Windows: {name}");
        }
        return normalized;
    }

    private static void ValidateIndexedEntry(ArchiveItem item, IArchiveEntry entry)
    {
        int attributes = entry.Attrib ?? 0;
        DateTimeOffset modified = entry.LastModifiedTime is DateTime time ? new(time) : default;
        if (!string.Equals(NormalizeEntryPath(entry.Key ?? string.Empty), item.Path, StringComparison.Ordinal)
            || entry.IsDirectory != item.IsDirectory || (!item.IsDirectory && entry.Size != item.Length)
            || modified != item.Modified || !entry.IsComplete || entry.IsSplitAfter
            || entry.VolumeIndexFirst != entry.VolumeIndexLast || !string.IsNullOrEmpty(entry.LinkTarget)
            || ((attributes >> 16) & 0xF000) == 0xA000 || (attributes & 0xF000) == 0xA000
            || (attributes & (int)FileAttributes.ReparsePoint) != 0)
            throw new IOException("The archive has changed. Close and reopen it before extracting.");
    }

    internal Task<ArchiveExtractionResult> ExtractAsync(string destination, string currentFolder,
        IReadOnlyCollection<string>? selectedPaths, bool overwrite,
        IProgress<ArchiveExtractionProgress>? progress, CancellationToken cancellationToken,
        ArchivePasswordSession? passwords = null)
    {
        // A retry may follow some successful files (including ZIPs with different
        // passwords per entry). Keep those results and do not overwrite them again.
        HashSet<string> finished = new(StringComparer.OrdinalIgnoreCase);
        int extracted = 0, skipped = 0;
        Task<ArchiveExtractionResult> ExtractAttempt(string? password) => Task.Run(async () =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(destination);
            string root = System.IO.Path.GetFullPath(destination);
            string prefix = currentFolder.Length == 0 ? string.Empty : currentFolder + "/";
            if (currentFolder.Length > 0
                && (!_items.TryGetValue(currentFolder, out ArchiveItem? folder) || !folder.IsDirectory))
                throw new ArgumentException("Unknown archive folder.", nameof(currentFolder));
            HashSet<string>? selection = selectedPaths?.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (selection is not null && selection.Any(path => !_items.ContainsKey(path)
                || !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("The selection does not belong to this archive folder.", nameof(selectedPaths));
            ArchiveItem[] entries = _items.Values.Where(item => item.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && item.Path.Length > prefix.Length
                && (selection is null || IsSelected(item.Path, selection)))
                .OrderBy(item => item.Path.Count(ch => ch == '/')).ThenBy(item => !item.IsDirectory).ToArray();
            cancellationToken.ThrowIfCancellationRequested();
            using FileStream source = File.Open(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (source.Length != _length || File.GetLastWriteTimeUtc(FilePath) != _lastWriteUtc)
                throw new IOException("The archive has changed. Close and reopen it before extracting.");
            await using IAsyncArchive? archive = _type == ArchiveType.Tar ? null
                : await OpenArchiveAsync(source, cancellationToken, password, _type).ConfigureAwait(false);
            bool solid = archive is not null && await archive.IsSolidAsync().ConfigureAwait(false);
            List<IArchiveEntry>? archiveEntries = null;
            if (archive is not null && !solid)
            {
                archiveEntries = [];
                await foreach (IArchiveEntry entry in archive.EntriesAsync.WithCancellation(cancellationToken).ConfigureAwait(false))
                    archiveEntries.Add(entry);
                // Validate all selected ordinals before touching the destination.
                foreach (ArchiveItem item in entries.Where(item => item.EntryIndex >= 0))
                {
                    if (item.EntryIndex >= archiveEntries.Count)
                        throw new IOException("The archive has changed. Close and reopen it before extracting.");
                    ValidateIndexedEntry(item, archiveEntries[item.EntryIndex]);
                }
            }
            Directory.CreateDirectory(root);
            int completed = 0;
            long lastReport = 0;

            string GetTarget(ArchiveItem item)
            {
                string relative = item.Path[prefix.Length..].Replace('/', System.IO.Path.DirectorySeparatorChar);
                string target = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, relative));
                if (!target.StartsWith(System.IO.Path.TrimEndingDirectorySeparator(root)
                    + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("An archive entry would escape the extraction folder.");
                EnsureNoReparsePoints(root, relative);
                return target;
            }

            void Report(ArchiveItem item)
            {
                completed++;
                long now = Environment.TickCount64;
                if (now - lastReport >= 100 || completed == entries.Length)
                {
                    progress?.Report(new ArchiveExtractionProgress(item.Path, completed, entries.Length));
                    lastReport = now;
                }
            }

            async Task WriteFileAsync(ArchiveItem item, Func<string, ValueTask> write)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string target = GetTarget(item);
                if (finished.Contains(item.Path)) { Report(item); return; }
                if (File.Exists(target) && !overwrite) { skipped++; finished.Add(item.Path); Report(item); return; }
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
                string temporary = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(target)!,
                    $".multiexplorer-{Guid.NewGuid():N}.tmp");
                try
                {
                    // Use the library's checked extraction API, including CRC/authentication
                    // validation, before promoting the temporary file to its final name.
                    if (progress is IArchiveExtractionActivity activity)
                        activity.FileStarted(item.Path, completed, entries.Length);
                    await write(temporary).ConfigureAwait(false);
                    if (new FileInfo(temporary).Length != item.Length)
                        throw new InvalidDataException($"The extracted file has an unexpected length: {item.Path}");
                    cancellationToken.ThrowIfCancellationRequested();
                    if (item.Modified != default) File.SetLastWriteTimeUtc(temporary, item.Modified.UtcDateTime);
                    GetTarget(item); // Re-check links after decompressing and before replacing a destination.
                    if (overwrite && File.Exists(target)) NativeFileCopy.CommitReplacement(temporary, target);
                    else File.Move(temporary, target, overwrite: false);
                    extracted++;
                    finished.Add(item.Path);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
                Report(item);
            }

            foreach (ArchiveItem directory in entries.Where(item => item.IsDirectory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                Directory.CreateDirectory(GetTarget(directory));
                Report(directory);
            }

            var files = entries.Where(item => !item.IsDirectory).ToDictionary(item => item.Path, StringComparer.OrdinalIgnoreCase);
            var options = new ExtractionOptions { Overwrite = false, CheckCrc = true, PreserveFileTime = false };
            async ValueTask DecryptAsync(IEntry entry, Func<ValueTask> read)
            {
                bool encrypted = HasEncryptedContent(entry, _type);
                if (encrypted && password is null) throw new ArchivePasswordException(false);
                try { await read().ConfigureAwait(false); }
                catch (Exception ex) when (encrypted && ArchivePasswordException.IsDecryptionFailure(ex))
                {
                    throw new ArchivePasswordException(password is not null);
                }
            }
            if (_type == ArchiveType.Tar)
            {
                await using Stream tar = OpenTarReadStream(source, FilePath, cancellationToken);
                await ExtractTarFilesAsync(tar, files, WriteFileAsync, cancellationToken).ConfigureAwait(false);
            }
            else if (solid)
            {
                // A solid 7z/RAR block must be decompressed in order, once. Opening
                // each file separately would repeatedly decode the same block.
                await using IAsyncReader reader = await archive!.ExtractAllEntriesAsync().ConfigureAwait(false);
                try
                {
                    while (files.Count > 0 && await reader.MoveToNextEntryAsync(cancellationToken).ConfigureAwait(false))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        string key = NormalizeEntryPath(reader.Entry.Key ?? string.Empty);
                        if (files.Remove(key, out ArchiveItem? item))
                            await WriteFileAsync(item, temporary => DecryptAsync(reader.Entry,
                                () => reader.WriteEntryToFileAsync(temporary, options, cancellationToken))).ConfigureAwait(false);
                        else if (!reader.Entry.IsDirectory)
                            await DecryptAsync(reader.Entry,
                                () => reader.WriteEntryToAsync(Stream.Null, cancellationToken)).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) { reader.Cancel(); throw; }
                if (files.Count > 0) throw new InvalidDataException("The archive ended before all selected files could be extracted.");
            }
            else
            {
                foreach (ArchiveItem item in files.Values)
                    await WriteFileAsync(item, temporary => DecryptAsync(archiveEntries![item.EntryIndex],
                        () => archiveEntries![item.EntryIndex].WriteToFileAsync(temporary, options, cancellationToken))).ConfigureAwait(false);
            }
            return new ArchiveExtractionResult(extracted, skipped);
        }, cancellationToken);
        async Task<ArchiveExtractionResult> ExtractWithPassword(string? password)
        {
            try { return await ExtractAttempt(password).ConfigureAwait(false); }
            catch (Exception ex) when (ArchivePasswordException.IsMissingPassword(ex)
                || (_encrypted && ArchivePasswordException.IsDecryptionFailure(ex)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new ArchivePasswordException(password is not null);
            }
        }
        return passwords is null ? ExtractWithPassword(null) : passwords.RunAsync(ExtractWithPassword, cancellationToken);
    }

    private static void EnsureNoReparsePoints(string root, string relative)
    {
        string current = root;
        foreach (string part in relative.Split(System.IO.Path.DirectorySeparatorChar))
        {
            current = System.IO.Path.Combine(current, part);
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"Extraction cannot write through a filesystem link: {current}");
            }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
        }
    }

    private static bool IsSelected(string path, HashSet<string> selection)
    {
        for (string current = path; current.Length > 0; current = Parent(current))
            if (selection.Contains(current)) return true;
        return false;
    }
}
