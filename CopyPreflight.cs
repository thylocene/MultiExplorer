using System.Collections.Concurrent;
using System.Threading.Channels;

namespace MultiExplorer;

internal enum CopyConflictChoice { Ask, Replace, Skip, ChoosePerFile }

internal sealed class CopyCandidate(string source, string destination)
{
    internal string Source { get; } = source;
    internal string Destination { get; } = destination;
    internal long ItemCount;
    internal long Bytes;
    internal bool ReplaceExisting { get; init; }
    internal bool KeepBoth { get; init; }
    internal bool IsDirectory { get; init; }
    internal bool UseShellCopy { get; init; }
}

internal sealed record CopyEntryInfo(string FullPath, FileAttributes Attributes,
    long Length, DateTime LastWriteTimeUtc)
{
    internal bool IsDirectory => (Attributes & FileAttributes.Directory) != 0;
    internal static CopyEntryInfo From(FileSystemInfo item) => new(item.FullName,
        item.Attributes, item is FileInfo file ? Math.Max(0, file.Length) : 0, item.LastWriteTimeUtc);
}

internal sealed record CopyConflict(CopyCandidate Candidate, CopyEntryInfo Source, CopyEntryInfo Destination)
{
    internal bool SameDateAndSize => !Source.IsDirectory && !Destination.IsDirectory
        && ((Source.Attributes | Destination.Attributes) & FileAttributes.ReparsePoint) == 0
        && Source.Length == Destination.Length && Source.LastWriteTimeUtc == Destination.LastWriteTimeUtc;
}

internal sealed record CopyScanProgress(long Files, long Folders, long Conflicts, string CurrentPath);

internal sealed record CopyPlan(
    FileOperationSourceMetrics Metrics,
    long Conflicts,
    IReadOnlyList<CopyCandidate> NonConflictingItems)
{
    internal IReadOnlyList<CopyConflict> ConflictItems { get; init; } = [];
    internal IReadOnlyList<CopyCandidate> ReviewedItems { get; init; } = [];
    internal IReadOnlyList<string> MergedSourceDirectories { get; init; } = [];
    internal bool RequiresShellCopy { get; init; }
    internal bool RequiresWholeShellCopy { get; init; }
    // Only outermost special items are retained. Ordinary neighbours can still
    // use native copying; a special directory remains one indivisible Shell job.
    internal IReadOnlyDictionary<string, CopyCandidate> ShellItems { get; init; }
        = new Dictionary<string, CopyCandidate>(StringComparer.OrdinalIgnoreCase);
    internal long FastCopyFileCount { get; init; }
    internal CopyPathProfile? PathProfile { get; init; }

    internal FileOperationSourceMetrics GetMetrics(CopyConflictChoice choice) =>
        choice is not (CopyConflictChoice.Skip or CopyConflictChoice.ChoosePerFile) ? Metrics
            : Measure(choice == CopyConflictChoice.Skip ? NonConflictingItems : ReviewedItems);

    internal FileOperationSourceMetrics Measure(IEnumerable<CopyCandidate> items) => new(
        (int)Math.Min(int.MaxValue, items.Sum(item => item.ItemCount)),
        (ulong)items.Sum(item => item.Bytes), Metrics.IsComplete);

    internal IEnumerable<CopyCandidate> GetItems(FileOperationRequest request, CopyConflictChoice choice) => choice switch
    {
        CopyConflictChoice.Skip => NonConflictingItems,
        CopyConflictChoice.ChoosePerFile => ReviewedItems,
        _ => request.GetCopyItems().Select(static item => new CopyCandidate(item.Source, item.Destination)),
    };
}

/// <summary>
/// Counts source items and checks destination names in the same traversal. Only
/// directories are queued; a fixed number of workers share the queue. Destination
/// directories are enumerated once rather than probing the network for each file.
/// </summary>
internal static class CopyPreflight
{
    private const int SelectiveSourceLimit = 32;
    private const int DestinationLookaheadLimit = 128;

    internal static int GetWorkerCount(FileOperationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.GetCopyItems().SelectMany(static item => new[] { item.Source, item.Destination })
            .Any(FileOperationFailurePresentation.IsNetworkPath) ? 2 : 4;
    }

    internal static async Task<CopyPlan> ScanAsync(FileOperationRequest request,
        Action<CopyScanProgress> reportProgress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(reportProgress);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Destination);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken token = cancellation.Token;
        var queue = Channel.CreateUnbounded<DirectoryWork>(new UnboundedChannelOptions
        {
            AllowSynchronousContinuations = false,
        });
        var candidates = new ConcurrentBag<CopyCandidate>();
        var conflictItems = new ConcurrentBag<CopyConflict>();
        ConcurrentBag<string>? mergedSourceDirectories = request.Kind == FileOperationKind.Move ? new() : null;
        var shellItems = new ConcurrentDictionary<string, CopyCandidate>(StringComparer.OrdinalIgnoreCase);
        long fastCopyFiles = 0;
        long pending = 1, files = 0, folders = 0, bytes = 0, conflicts = 0;
        CopyPathProfile? profile = request.UseFastLocalCopy
            ? await Task.Run(() => CopyPathProfile.Create(request), token).ConfigureAwait(false) : null;
        int incomplete = 0, requiresShellCopy = profile is { CanFastCopy: false } ? 1 : 0;
        int requiresWholeShellCopy = 0;
        FileAttributes unsupportedDestination = FileAttributes.ReparsePoint | FileAttributes.Encrypted
            | FileAttributes.Offline | FileAttributes.SparseFile;
        if (!request.UseFastCopyForCompressedDestinations) unsupportedDestination |= FileAttributes.Compressed;
        Exception? workerFailure = null;
        long nextReport = 0;
        var reportGate = new object();
        StringComparer comparer = WslCopyPolicy.IsWslDestination(request.Destination)
            ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false, IgnoreInaccessible = false,
            AttributesToSkip = 0, ReturnSpecialDirectories = false,
            BufferSize = 64 * 1024,
        };

        void Report(string path, bool force = false)
        {
            if (!force && Environment.TickCount64 < Volatile.Read(ref nextReport)) return;
            lock (reportGate)
            {
                if (!force && Environment.TickCount64 < nextReport) return;
                nextReport = Environment.TickCount64 + 150;
                reportProgress(new(Interlocked.Read(ref files), Interlocked.Read(ref folders),
                    Interlocked.Read(ref conflicts), path));
            }
        }

        Dictionary<string, DestinationEntry> ReadDestination(string path,
            IReadOnlyList<FileSystemInfo>? selected = null)
        {
            bool wsl = WslCopyPolicy.IsWslDestination(path);
            StringComparer destinationComparer = wsl ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
            var entries = new Dictionary<string, DestinationEntry>(destinationComparer);
            HashSet<string>? selectedNames = selected?.Select(static entry => entry.Name).ToHashSet(destinationComparer);
            if (selectedNames is { Count: 0 }) return entries;
            int inspected = 0;
            foreach (FileSystemInfo entry in new DirectoryInfo(path).EnumerateFileSystemInfos("*", options))
            {
                token.ThrowIfCancellationRequested();
                if (selectedNames is null || selectedNames.Contains(entry.Name))
                    entries[entry.Name] = DestinationEntry.From(entry);
                Report(path);
                if (selectedNames is null) continue;
                if (wsl && entries.Count == selectedNames.Count) return entries;
                if (inspected >= DestinationLookaheadLimit || ++inspected != DestinationLookaheadLimit) continue;
                // Enumeration is cheaper for small destinations. Only switch to
                // direct queries after bounded lookahead, and only when Windows
                // confirms those queries preserve this folder's name matching.
                if (wsl || NativeFileCopy.IsCaseSensitiveDirectory(path) is not false) continue;
                foreach (string name in selectedNames)
                {
                    token.ThrowIfCancellationRequested();
                    if (entries.ContainsKey(name)) continue;
                    string target = Path.Combine(path, name);
                    if (ReadAttributesIfPresent(target) is { } attributes)
                        entries[name] = DestinationEntry.From((attributes & FileAttributes.Directory) != 0
                            ? new DirectoryInfo(target) : new FileInfo(target));
                    Report(path);
                }
                return entries;
            }
            return entries;
        }

        void Inspect(FileSystemInfo source, string destination,
            DestinationEntry? targetItem, CopyCandidate? group, bool checkDestination,
            CopyCandidate? shellGroup = null)
        {
            token.ThrowIfCancellationRequested();
            FileAttributes attributes = source.Attributes;
            bool directory = (attributes & FileAttributes.Directory) != 0;
            bool link = (attributes & FileAttributes.ReparsePoint) != 0;
            FileAttributes? targetAttributes = targetItem?.Attributes;
            bool hasSpecialStreams = !link && profile?.MustCheckStreams(source.FullName, directory) == true
                && NativeFileCopy.HasAlternateStreams(source.FullName);
            // Keep directory-stream semantics entirely with the established
            // Shell path. Unlike file streams these are not copied uniformly
            // by all Shell/filesystem combinations.
            if (directory && hasSpecialStreams) Interlocked.Exchange(ref requiresWholeShellCopy, 1);
            bool needsShell = (attributes & (FileAttributes.ReparsePoint | FileAttributes.Encrypted
                    | FileAttributes.Offline | FileAttributes.SparseFile | FileAttributes.Compressed
                    | FileAttributes.Device)) != 0
                || hasSpecialStreams
                || targetAttributes is { } existingAttributes
                    && ((existingAttributes & unsupportedDestination) != 0
                        || directory != ((existingAttributes & FileAttributes.Directory) != 0));
            if (targetAttributes is { } readOnlyTarget
                && (readOnlyTarget & FileAttributes.Directory) == 0
                && (readOnlyTarget & FileAttributes.ReadOnly) != 0)
                needsShell = true;
            if (needsShell)
            {
                Interlocked.Exchange(ref requiresShellCopy, 1);
                if (shellGroup is null)
                {
                    shellGroup = new(source.FullName, destination) { IsDirectory = directory };
                    shellItems.TryAdd(source.FullName, shellGroup);
                }
            }
            if (!directory && shellGroup is null) Interlocked.Increment(ref fastCopyFiles);
            bool merge = directory && !link && targetAttributes is { } target
                && (target & FileAttributes.Directory) != 0
                && (target & FileAttributes.ReparsePoint) == 0;
            bool conflict = checkDestination && targetAttributes.HasValue && !merge;
            if (checkDestination && merge) mergedSourceDirectories?.Add(source.FullName);
            if (conflict)
            {
                Interlocked.Increment(ref conflicts);
                group = new CopyCandidate(source.FullName, destination)
                {
                    IsDirectory = directory, UseShellCopy = shellGroup is not null,
                };
                DestinationEntry existing = targetItem!.Value;
                conflictItems.Add(new(group, CopyEntryInfo.From(source), new(
                    Path.Combine(destination, source.Name), existing.Attributes, existing.Length, existing.LastWriteTimeUtc)));
            }

            if (group is null && checkDestination && !targetAttributes.HasValue)
            {
                group = new CopyCandidate(source.FullName, destination)
                {
                    IsDirectory = directory, UseShellCopy = shellGroup is not null,
                };
                candidates.Add(group);
            }
            if (directory) Interlocked.Increment(ref folders);
            else Interlocked.Increment(ref files);
            long length = source is FileInfo file ? Math.Max(0, file.Length) : 0;
            Interlocked.Add(ref bytes, length);
            if (group is not null)
            {
                Interlocked.Increment(ref group.ItemCount);
                Interlocked.Add(ref group.Bytes, length);
            }
            if (shellGroup is not null)
            {
                Interlocked.Increment(ref shellGroup.ItemCount);
                Interlocked.Add(ref shellGroup.Bytes, length);
            }
            Report(source.FullName);
            if (link) Interlocked.Exchange(ref incomplete, 1);
            if (!directory || link) return;

            Interlocked.Increment(ref pending);
            queue.Writer.TryWrite(new(source.FullName,
                Path.Combine(destination, source.Name), group,
                checkDestination && merge, shellGroup));
        }

        async Task WorkAsync()
        {
            try
            {
                await foreach (DirectoryWork work in queue.Reader.ReadAllAsync(token))
                {
                    // Keep source lookahead bounded; large directories continue
                    // through the existing streaming scan and destination index.
                    using IEnumerator<FileSystemInfo> children = new DirectoryInfo(work.SourceDirectory)
                        .EnumerateFileSystemInfos("*", options).GetEnumerator();
                    List<FileSystemInfo> buffered = [];
                    if (work.CheckDestination)
                        while (buffered.Count <= SelectiveSourceLimit && children.MoveNext())
                        {
                            token.ThrowIfCancellationRequested();
                            buffered.Add(children.Current);
                        }
                    Dictionary<string, DestinationEntry>? targets = work.CheckDestination
                        ? ReadDestination(work.TargetDirectory,
                            buffered.Count <= SelectiveSourceLimit ? buffered : null) : null;
                    // Prefer the faster framework metadata enumerator here.
                    // The compact struct path reduced allocation but slowed preparation.
                    int bufferedIndex = 0;
                    while (bufferedIndex < buffered.Count || children.MoveNext())
                    {
                        FileSystemInfo child = bufferedIndex < buffered.Count
                            ? buffered[bufferedIndex++] : children.Current;
                        DestinationEntry? target = targets is { Count: > 0 }
                            && targets.TryGetValue(child.Name, out DestinationEntry found) ? found : null;
                        Inspect(child, work.TargetDirectory, target, work.Group,
                            work.CheckDestination, work.ShellGroup);
                    }
                    if (Interlocked.Decrement(ref pending) == 0) queue.Writer.TryComplete();
                }
            }
            catch (Exception ex)
            {
                if (ex is not OperationCanceledException)
                    Interlocked.CompareExchange(ref workerFailure, ex, null);
                cancellation.Cancel();
                throw;
            }
        }

        Task[] workers = Enumerable.Range(0, GetWorkerCount(request))
            .Select(_ => Task.Run(WorkAsync, token)).ToArray();
        try
        {
            await Task.Run(() =>
            {
                Report(request.Destination, force: true);
                // A copy commonly selects just one folder in a very large parent.
                // Probe that small selection rather than enumerating unrelated siblings.
                foreach (IGrouping<string, FileOperationCopyItem> group in request.GetCopyItems()
                             .GroupBy(static item => item.Destination, StringComparer.OrdinalIgnoreCase))
                {
                    string destination = group.Key;
                    FileOperationCopyItem[] items = group.ToArray();
                    StringComparer destinationComparer = WslCopyPolicy.IsWslDestination(destination)
                        ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
                    Dictionary<string, DestinationEntry> targets;
                    if (items.Length <= 32)
                    {
                        targets = new Dictionary<string, DestinationEntry>(destinationComparer);
                        foreach (FileOperationCopyItem item in items)
                        {
                            token.ThrowIfCancellationRequested();
                            string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(item.Source));
                            string targetPath = Path.Combine(destination, name);
                            if (ReadAttributesIfPresent(targetPath) is { } attributes)
                                targets[name] = DestinationEntry.From((attributes & FileAttributes.Directory) != 0
                                    ? new DirectoryInfo(targetPath) : new FileInfo(targetPath));
                        }
                    }
                    else targets = ReadDestination(destination);
                    foreach (FileOperationCopyItem item in items)
                    {
                        token.ThrowIfCancellationRequested();
                        FileAttributes attributes = File.GetAttributes(item.Source);
                        FileSystemInfo source = (attributes & FileAttributes.Directory) != 0
                            ? new DirectoryInfo(item.Source) : new FileInfo(item.Source);
                        string targetPath = Path.GetFullPath(Path.Combine(destination, source.Name));
                        string sourcePath = Path.TrimEndingDirectorySeparator(source.FullName);
                        sourcePath = profile?.GetComparisonPath(sourcePath) ?? sourcePath;
                        targetPath = profile?.GetComparisonPath(targetPath) ?? targetPath;
                        bool samePath = destinationComparer.Equals(sourcePath, targetPath);
                        if ((attributes & FileAttributes.Directory) != 0
                            && targetPath.StartsWith(sourcePath + Path.DirectorySeparatorChar,
                                StringComparison.OrdinalIgnoreCase))
                            throw new IOException("A folder cannot be copied into itself.");
                        DestinationEntry? target = !samePath
                            && targets.TryGetValue(source.Name, out DestinationEntry found) ? found : null;
                        Inspect(source, destination, target, group: null, checkDestination: true);
                    }
                }
            }, token).ConfigureAwait(false);
            if (Interlocked.Decrement(ref pending) == 0) queue.Writer.TryComplete();
            await Task.WhenAll(workers).ConfigureAwait(false);
        }
        catch
        {
            cancellation.Cancel();
            queue.Writer.TryComplete();
            // Observe every worker before returning; no callbacks may outlive the scan.
            try { await Task.WhenAll(workers).ConfigureAwait(false); }
            catch (Exception workerError) { System.Diagnostics.Debug.WriteLine(workerError); }
            if (workerFailure is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(workerFailure).Throw();
            throw;
        }
        Report(string.Empty, force: true);
        return new(new((int)Math.Min(int.MaxValue, files + folders), (ulong)bytes,
            IsComplete: incomplete == 0), conflicts, candidates.ToArray())
        {
            ConflictItems = conflictItems.OrderBy(item => item.Source.FullPath, comparer).ToArray(),
            RequiresShellCopy = requiresShellCopy != 0,
            RequiresWholeShellCopy = requiresWholeShellCopy != 0,
            PathProfile = profile,
            ShellItems = shellItems,
            FastCopyFileCount = fastCopyFiles,
            MergedSourceDirectories = mergedSourceDirectories?.OrderByDescending(static path => path.Length).ToArray() ?? [],
        };
    }

    private sealed record DirectoryWork(string SourceDirectory, string TargetDirectory,
        CopyCandidate? Group, bool CheckDestination, CopyCandidate? ShellGroup);

    // Enumeration already supplies this metadata. Keep a compact snapshot, not
    // thousands of FileSystemInfo objects and full paths for unrelated targets.
    private readonly record struct DestinationEntry(FileAttributes Attributes, long Length, DateTime LastWriteTimeUtc)
    {
        internal static DestinationEntry From(FileSystemInfo item) => new(item.Attributes,
            item is FileInfo file ? Math.Max(0, file.Length) : 0, item.LastWriteTimeUtc);
    }

    private static FileAttributes? ReadAttributesIfPresent(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
}
