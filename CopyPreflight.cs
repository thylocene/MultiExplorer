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
        _ => request.Sources.Select(path => new CopyCandidate(path, request.Destination ?? string.Empty)),
    };
}

/// <summary>
/// Counts source items and checks destination names in the same traversal. Only
/// directories are queued; a fixed number of workers share the queue. Destination
/// directories are enumerated once rather than probing the network for each file.
/// </summary>
internal static class CopyPreflight
{
    internal static int GetWorkerCount(FileOperationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Sources.Append(request.Destination ?? string.Empty)
            .Any(path => path.StartsWith(@"\\", StringComparison.Ordinal)) ? 2 : 4;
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
        long pending = 1, files = 0, folders = 0, bytes = 0, conflicts = 0;
        int incomplete = 0;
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

        Dictionary<string, DestinationEntry> ReadDestination(string path)
        {
            var entries = new Dictionary<string, DestinationEntry>(comparer);
            foreach (FileSystemInfo entry in new DirectoryInfo(path).EnumerateFileSystemInfos("*", options))
            {
                token.ThrowIfCancellationRequested();
                entries[entry.Name] = DestinationEntry.From(entry);
                Report(path);
            }
            return entries;
        }

        void Inspect(FileSystemInfo source, string destination,
            DestinationEntry? targetItem, CopyCandidate? group, bool checkDestination)
        {
            token.ThrowIfCancellationRequested();
            FileAttributes attributes = source.Attributes;
            bool directory = (attributes & FileAttributes.Directory) != 0;
            bool link = (attributes & FileAttributes.ReparsePoint) != 0;
            FileAttributes? targetAttributes = targetItem?.Attributes;
            bool merge = directory && !link && targetAttributes is { } target
                && (target & FileAttributes.Directory) != 0
                && (target & FileAttributes.ReparsePoint) == 0;
            bool conflict = checkDestination && targetAttributes.HasValue && !merge;
            if (conflict)
            {
                Interlocked.Increment(ref conflicts);
                group = new CopyCandidate(source.FullName, destination);
                DestinationEntry existing = targetItem!.Value;
                conflictItems.Add(new(group, CopyEntryInfo.From(source), new(
                    Path.Combine(destination, source.Name), existing.Attributes, existing.Length, existing.LastWriteTimeUtc)));
            }

            if (group is null && checkDestination && !targetAttributes.HasValue)
            {
                group = new CopyCandidate(source.FullName, destination);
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
            Report(source.FullName);
            if (link) Interlocked.Exchange(ref incomplete, 1);
            if (!directory || link) return;

            Interlocked.Increment(ref pending);
            queue.Writer.TryWrite(new(source.FullName,
                Path.Combine(destination, source.Name), group,
                checkDestination && merge));
        }

        async Task WorkAsync()
        {
            try
            {
                await foreach (DirectoryWork work in queue.Reader.ReadAllAsync(token))
                {
                    Dictionary<string, DestinationEntry>? targets = work.CheckDestination
                        ? ReadDestination(work.TargetDirectory) : null;
                    foreach (FileSystemInfo child in new DirectoryInfo(work.SourceDirectory)
                                 .EnumerateFileSystemInfos("*", options))
                    {
                        DestinationEntry? target = targets is not null
                            && targets.TryGetValue(child.Name, out DestinationEntry found) ? found : null;
                        Inspect(child, work.TargetDirectory, target, work.Group,
                            work.CheckDestination);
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
                Dictionary<string, DestinationEntry> targets;
                if (request.Sources.Length <= 32)
                {
                    targets = new Dictionary<string, DestinationEntry>(comparer);
                    foreach (string path in request.Sources)
                    {
                        token.ThrowIfCancellationRequested();
                        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
                        string targetPath = Path.Combine(request.Destination, name);
                        if (ReadAttributesIfPresent(targetPath) is { } attributes)
                            targets[name] = DestinationEntry.From((attributes & FileAttributes.Directory) != 0
                                ? new DirectoryInfo(targetPath) : new FileInfo(targetPath));
                    }
                }
                else targets = ReadDestination(request.Destination);
                foreach (string path in request.Sources)
                {
                    token.ThrowIfCancellationRequested();
                    FileAttributes attributes = File.GetAttributes(path);
                    FileSystemInfo source = (attributes & FileAttributes.Directory) != 0
                        ? new DirectoryInfo(path) : new FileInfo(path);
                    string targetPath = Path.GetFullPath(Path.Combine(request.Destination, source.Name));
                    string sourcePath = Path.TrimEndingDirectorySeparator(source.FullName);
                    bool samePath = comparer.Equals(sourcePath, targetPath);
                    if ((attributes & FileAttributes.Directory) != 0
                        && targetPath.StartsWith(sourcePath + Path.DirectorySeparatorChar,
                            StringComparison.OrdinalIgnoreCase))
                        throw new IOException("A folder cannot be copied into itself.");
                    DestinationEntry? target = !samePath
                        && targets.TryGetValue(source.Name, out DestinationEntry found) ? found : null;
                    Inspect(source, request.Destination, target, group: null, checkDestination: true);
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
        };
    }

    private sealed record DirectoryWork(string SourceDirectory, string TargetDirectory,
        CopyCandidate? Group, bool CheckDestination);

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
