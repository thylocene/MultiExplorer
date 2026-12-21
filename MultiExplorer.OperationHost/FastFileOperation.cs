using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace MultiExplorer;

/// <summary>A bounded local and network copy pipeline with staged Shell handling
/// for special items. Never retry a partially written batch through the Shell.</summary>
internal static class FastFileOperation
{
    internal const long LargeFileThreshold = 32L * 1024 * 1024;
    private const FileAttributes SpecialAttributes = FileAttributes.ReparsePoint
        | FileAttributes.Encrypted | FileAttributes.Offline | FileAttributes.SparseFile
        | FileAttributes.Compressed | FileAttributes.Device;
    // CopyFile2 supports a destination's inherited NTFS compression. Source
    // compression and the other special filesystem cases still use the Shell.
    private const FileAttributes SpecialDestinationAttributes = SpecialAttributes & ~FileAttributes.Compressed;

    internal static bool CanExecute(FileOperationRequest request, CopyPlan plan)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(plan);
        if (!request.UseFastLocalCopy || request.Kind != FileOperationKind.Copy
            || request.Sources.Length == 0 || string.IsNullOrWhiteSpace(request.Destination)
            || !plan.Metrics.IsComplete || plan.RequiresWholeShellCopy
            || plan.RequiresShellCopy && (plan.ShellItems.Count == 0 || plan.FastCopyFileCount == 0)
            || plan.PathProfile is not { CanFastCopy: true } profile) return false;
        FileOperationCopyItem[] items = request.GetCopyItems().ToArray();
        string[] destinations = items.Select(static item => item.Destination)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var destinationPaths = destinations.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!request.Sources.Concat(destinations).All(profile.ContainsPath)) return false;
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var checkedParents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        FileAttributes unsupportedDestination = request.UseFastCopyForCompressedDestinations
            ? SpecialDestinationAttributes : SpecialAttributes;
        foreach (string path in request.Sources.Concat(destinations))
        {
            // Preflight already checked selected entries. Check their ancestors
            // once, avoiding another network stat for every selected file.
            string fullPath = Path.GetFullPath(path);
            bool isDestination = destinationPaths.Contains(path);
            if (!isDestination && plan.ShellItems.ContainsKey(fullPath)) continue;
            FileAttributes unsupported = isDestination ? unsupportedDestination : SpecialAttributes;
            string? firstParent = isDestination
                ? fullPath : Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(fullPath));
            for (string? parent = firstParent; parent is not null;
                 parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(parent)))
            {
                if (!checkedParents.Add(parent)) break;
                if ((File.GetAttributes(parent) & unsupported) != 0) return false;
            }
        }
        foreach (FileOperationCopyItem item in items)
        {
            string fullSource = profile.GetComparisonPath(item.Source);
            string destination = profile.GetComparisonPath(item.Destination);
            string name = Path.GetFileName(fullSource);
            if (name.Length == 0 || !names.Add(Path.Combine(destination, name)) || !roots.Add(fullSource)
                || string.Equals(fullSource, Path.Combine(destination, name), StringComparison.OrdinalIgnoreCase)
                || destination.StartsWith(fullSource + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        foreach (string source in roots)
            for (string? parent = Path.GetDirectoryName(source); parent is not null;
                 parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(parent)))
                if (roots.Contains(parent)) return false;
        return true;
    }

    internal static async Task CopyAsync(FileOperationRequest request, CopyPlan plan,
        CopyConflictChoice choice, FileOperationState state, CancellationToken cancellationToken = default,
        Action<FileOperationState>? publishState = null,
        Func<CopyDirectoryMetadata, CancellationToken, Task>? preserveDirectoryMetadataAsync = null,
        Func<ShellCopyBatch, Action<FileOperationState>, CancellationToken, Task<FileOperationState>>? copyShellBatchAsync = null,
        nint ownerWindow = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(state);
        cancellationToken.ThrowIfCancellationRequested();
        FileOperationSourceMetrics metrics = plan.GetMetrics(choice);
        state.TotalItems = metrics.ItemCount;
        state.TotalBytes = metrics.TotalBytes;
        state.ByteProgressIsEstimated = false;
        state.ItemCountIsComplete = metrics.IsComplete;
        state.UsedFastCopy = true;
        state.Phase = FileOperationPhase.Transferring;
        state.Status = FileOperationStatus.Running;
        state.TotalWork = AddSaturating(metrics.TotalBytes, (ulong)metrics.ItemCount);

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var finishMonitoring = new CancellationTokenSource();
        CopyTransferLimits limits = CopyTransferLimits.Create(plan.PathProfile?.UsesNetwork == true,
            plan.PathProfile?.UsesSameVolume == true, metrics.ItemCount, metrics.TotalBytes, Environment.ProcessorCount,
            solidState: plan.PathProfile?.UsesOnlySolidStateStorage == true);
        CancellationToken token = cancellation.Token;
        FileAttributes unsupportedDestination = request.UseFastCopyForCompressedDestinations
            ? SpecialDestinationAttributes : SpecialAttributes;
        int workerCount = limits.FileWorkers;
        var progress = new TransferProgress(state, workerCount, publishState ?? FileOperationStore.WriteState);
        var queue = new CopyFileQueue<FileWork>(workerCount * 64, limits.LargeFiles);
        var shellQueue = Channel.CreateBounded<ShellWork>(new BoundedChannelOptions(64)
        {
            SingleWriter = true, FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false,
        });
        copyShellBatchAsync ??= static (batch, publish, token) => batch.ExecuteAsync(publish, token);
        var directoryQueue = Channel.CreateUnbounded<DirectoryCompletion>(new UnboundedChannelOptions
        {
            AllowSynchronousContinuations = false,
        });
        long pendingDirectories = 0;
        int producerFinished = 0;
        preserveDirectoryMetadataAsync ??= (metadata, _) =>
        {
            NativeFileCopy.PreserveDirectoryMetadata(metadata.Path, metadata.CreatedUtc,
                metadata.AccessedUtc, metadata.ModifiedUtc, metadata.Attributes);
            return Task.CompletedTask;
        };
        var replacements = plan.ConflictItems.Where(_ => choice == CopyConflictChoice.Replace)
            .Select(item => item.Source.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        CopyCandidate[] items = plan.GetItems(request, choice).ToArray();
        foreach (CopyCandidate item in items.Where(item => item.ReplaceExisting)) replacements.Add(item.Source);
        Exception? firstFailure = null;
        long transferStarted = Stopwatch.GetTimestamp();
        long transfersFinished = 0;

        ValueTask QueueFileAsync(FileWork file) => queue.WriteAsync(file,
            file.Length >= LargeFileThreshold, token);

        ValueTask QueueShellAsync(FileSystemMetadata source, string target, bool keepBoth, DirectoryCompletion? parent,
            CopyCandidate scanned)
        {
            return shellQueue.Writer.WriteAsync(new(new(source.FullPath, Path.GetDirectoryName(target)!)
            {
                ItemCount = scanned.ItemCount, Bytes = scanned.Bytes, IsDirectory = source.IsDirectory,
                KeepBoth = keepBoth, ReplaceExisting = choice == CopyConflictChoice.Replace
                    || replacements.Contains(source.FullPath),
            }, Path.GetFileName(target), parent), token);
        }

        void CompleteDirectoryQueueIfFinished()
        {
            if (Volatile.Read(ref producerFinished) != 0 && Interlocked.Read(ref pendingDirectories) == 0)
                directoryQueue.Writer.TryComplete();
        }

        async Task GuardAsync(Func<Task> action)
        {
            try { await action().ConfigureAwait(false); }
            catch (Exception ex)
            {
                if (ex is not OperationCanceledException)
                    Interlocked.CompareExchange(ref firstFailure, ex, null);
                cancellation.Cancel();
                throw;
            }
        }

        async Task MonitorAsync()
        {
            var control = new ShellFileOperation.OperationControlProbe(request.Id);
            try
            {
                while (!finishMonitoring.IsCancellationRequested)
                {
                    if (control.IsCancellationRequested()) cancellation.Cancel();
                    progress.IsPaused = control.IsPauseRequested();
                    progress.Publish();
                    if (token.IsCancellationRequested) return;
                    await Task.Delay(75, finishMonitoring.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (finishMonitoring.IsCancellationRequested)
            {
                // All producers and native callbacks have finished.
            }
        }

        async Task ProduceAsync()
        {
            try
            {
                Dictionary<CopyCandidate, string> names = CopyNameAllocator.Allocate(items,
                    () => token.IsCancellationRequested);
                var pending = new Stack<(FileSystemMetadata Source, string Target, bool KeepBoth,
                    DirectoryCompletion? Parent, CopyCandidate? ShellItem)>();
                foreach (CopyCandidate item in items.Reverse())
                {
                    FileSystemMetadata source = FileSystemMetadata.Read(item.Source);
                    pending.Push((source, Path.Combine(item.Destination,
                        names.GetValueOrDefault(item) ?? source.Name), item.KeepBoth, null,
                        item.UseShellCopy ? item : null));
                }
                var options = new EnumerationOptions
                {
                    AttributesToSkip = 0, IgnoreInaccessible = false, BufferSize = 64 * 1024,
                };
                while (pending.TryPop(out var work))
                {
                    await progress.WaitForResumeAsync(token).ConfigureAwait(false);
                    FileSystemMetadata source = work.Source;
                    FileAttributes attributes = source.Attributes;
                    if (work.ShellItem is { } shellItem || plan.ShellItems.TryGetValue(source.FullPath, out shellItem))
                    {
                        await QueueShellAsync(source, work.Target, work.KeepBoth, work.Parent, shellItem).ConfigureAwait(false);
                        continue;
                    }
                    CheckOrdinaryItem(source.FullPath, attributes);
                    if (!source.IsDirectory)
                    {
                        await QueueFileAsync(new(source.FullPath, work.Target, source.Length,
                            replacements.Contains(source.FullPath), source.CreationTimeUtc,
                            source.LastAccessTimeUtc, source.LastWriteTimeUtc, work.Parent)).ConfigureAwait(false);
                        continue;
                    }
                    // Reserve keep-both roots atomically; never merge into a
                    // numbered folder created by another process after review.
                    bool created = CreateDirectory(work.Target, allowMerge: !work.KeepBoth, unsupported: unsupportedDestination);
                    var completion = new DirectoryCompletion(source.FullPath, work.Parent,
                        created ? new(work.Target, source.CreationTimeUtc,
                            source.LastWriteTimeUtc, source.LastAccessTimeUtc, attributes) : null,
                        ready =>
                        {
                            if (!directoryQueue.Writer.TryWrite(ready))
                                throw new InvalidOperationException("The folder-completion queue closed before copying finished.");
                        });
                    Interlocked.Increment(ref pendingDirectories);
                    var children = new List<FileSystemMetadata>();
                    // Enumerate live again after review: new files, links and
                    // metadata changes must not be hidden by a stale copy plan.
                    foreach (FileSystemMetadata child in FileSystemMetadata.Enumerate(
                                 source.FullPath, options, token, FileMetadataTimestamps.All))
                    {
                        await progress.WaitForResumeAsync(token).ConfigureAwait(false);
                        completion.AddChild();
                        if (plan.ShellItems.TryGetValue(child.FullPath, out CopyCandidate? shellChild))
                            await QueueShellAsync(child, Path.Combine(work.Target, child.Name), false, completion,
                                shellChild).ConfigureAwait(false);
                        else if (child.IsDirectory)
                        {
                            CheckOrdinaryItem(child.FullPath, child.Attributes);
                            children.Add(child);
                        }
                        else
                        {
                            CheckOrdinaryItem(child.FullPath, child.Attributes);
                            await QueueFileAsync(new(child.FullPath, Path.Combine(work.Target, child.Name),
                                child.Length, replacements.Contains(child.FullPath), child.CreationTimeUtc,
                                child.LastAccessTimeUtc, child.LastWriteTimeUtc, completion)).ConfigureAwait(false);
                        }
                    }
                    foreach (FileSystemMetadata child in children)
                        pending.Push((child, Path.Combine(work.Target, child.Name), false, completion, null));
                    completion.CompleteChild(); // Release the enumeration sentinel.
                }
            }
            finally
            {
                queue.Complete();
                shellQueue.Writer.TryComplete();
                Volatile.Write(ref producerFinished, 1);
                CompleteDirectoryQueueIfFinished();
            }
        }

        async Task CopyWorkerAsync(int index)
        {
            ulong completedBytes = 0;
            while (await queue.ReadAsync(token).ConfigureAwait(false) is { } entry)
            {
                FileWork file = entry.Item;
                try
                {
                    await progress.WaitForResumeAsync(token).ConfigureAwait(false);
                    progress.SetCurrentItem(file.Source);
                    // A replacement approved during scanning must not be
                    // redirected through a new symbolic link at execution time.
                    if (file.Overwrite && ReadAttributesIfPresent(file.Target) is { } attributes)
                        CheckOrdinaryItem(file.Target, attributes, unsupportedDestination);
                    NativeFileCopy.Copy(file.Source, file.Target, file.Overwrite,
                        bytes => progress.SetWorkerBytes(index, AddSaturating(completedBytes,
                            Math.Min(bytes, (ulong)file.Length))),
                        () => progress.CheckNativeControl(token));
                    NativeFileCopy.PreserveFileTimes(file.Target, file.CreatedUtc, file.AccessedUtc, file.ModifiedUtc);
                    completedBytes = AddSaturating(completedBytes, (ulong)file.Length);
                    progress.SetWorkerBytes(index, completedBytes);
                    progress.CompleteFile();
                    file.Parent?.CompleteChild();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw new IOException($"Could not copy '{file.Source}' to '{file.Target}': {ex.Message}", ex);
                }
                finally { queue.CompleteItem(entry); }
            }
        }

        async Task CopyShellItemsAsync()
        {
            ulong completedBytes = 0;
            int completedItems = 0;
            while (await shellQueue.Reader.WaitToReadAsync(token).ConfigureAwait(false))
            {
                await progress.WaitForResumeAsync(token).ConfigureAwait(false);
                var work = new List<ShellWork>(64);
                while (work.Count < 64 && shellQueue.Reader.TryRead(out ShellWork? item)) work.Add(item);
                CopyCandidate[] candidates = work.Select(static item => item.Candidate).ToArray();
                var names = work.ToDictionary(static item => item.Candidate, static item => item.Name);
                var batch = new ShellCopyBatch(request, candidates, names, ownerWindow);
                FileOperationState result = await copyShellBatchAsync(batch, value =>
                    progress.SetShellProgress(AddSaturating(completedBytes, value.BytesCompleted),
                        completedItems + value.CompletedItems, value.CurrentItem), token).ConfigureAwait(false);
                if (result.Status == FileOperationStatus.Cancelled) throw new OperationCanceledException();
                if (result.Status != FileOperationStatus.Completed)
                    throw new IOException($"Windows could not copy a special item: {result.Error}",
                        result.Result < 0 ? result.Result : unchecked((int)0x80004005));
                foreach (ShellWork item in work)
                {
                    completedBytes = AddSaturating(completedBytes, (ulong)item.Candidate.Bytes);
                    completedItems += (int)item.Candidate.ItemCount;
                    item.Parent?.CompleteChild();
                }
                progress.SetShellProgress(completedBytes, completedItems, result.CurrentItem);
                if (!string.IsNullOrWhiteSpace(result.Warning)) progress.AddWarning(result.Warning);
            }
        }

        async Task CompleteDirectoriesAsync()
        {
            await foreach (DirectoryCompletion directory in directoryQueue.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                await progress.WaitForResumeAsync(token).ConfigureAwait(false);
                progress.SetCurrentItem(directory.Source);
                if (directory.Metadata is { } metadata)
                {
                    try { await preserveDirectoryMetadataAsync(metadata, token).ConfigureAwait(false); }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        throw new IOException($"Could not finish the destination folder '{metadata.Path}': {ex.Message}", ex);
                    }
                }
                progress.CompleteDirectory(directory.Source);
                directory.Parent?.CompleteChild();
                Interlocked.Decrement(ref pendingDirectories);
                CompleteDirectoryQueueIfFinished();
            }
        }

        // Run the first control check before any worker can touch the destination.
        Task monitor = GuardAsync(MonitorAsync);
        Task producer = Task.Run(() => GuardAsync(ProduceAsync), CancellationToken.None);
        Task[] workers = Enumerable.Range(0, workerCount)
            .Select(index => Task.Run(() => GuardAsync(() => CopyWorkerAsync(index)), CancellationToken.None)).ToArray();
        Task[] directoryWorkers = Enumerable.Range(0, limits.DirectoryWorkers)
            .Select(_ => Task.Run(() => GuardAsync(CompleteDirectoriesAsync), CancellationToken.None)).ToArray();
        Task shellWorker = Task.Run(() => GuardAsync(CopyShellItemsAsync), CancellationToken.None);
        async Task CompleteTransfersAsync()
        {
            await Task.WhenAll(workers.Append(producer).Append(shellWorker)).ConfigureAwait(false);
            transfersFinished = Stopwatch.GetTimestamp();
            state.CopyTransferMilliseconds = Stopwatch.GetElapsedTime(transferStarted, transfersFinished).TotalMilliseconds;
            progress.FinishTransfers();
        }
        try
        {
            await Task.WhenAll(directoryWorkers.Append(CompleteTransfersAsync())).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }
        catch
        {
            if (firstFailure is not null) ExceptionDispatchInfo.Capture(firstFailure).Throw();
            throw;
        }
        finally
        {
            finishMonitoring.Cancel();
            await monitor.ConfigureAwait(false);
        }
        state.Status = FileOperationStatus.Completed;
        state.CopyFinalizationMilliseconds = Stopwatch.GetElapsedTime(transfersFinished).TotalMilliseconds;
        progress.ApplyCounters();
        state.CompletedItems = state.TotalItems;
        state.BytesCompleted = state.TotalBytes;
        state.WorkCompleted = state.TotalWork;
        state.UpdatedUtc = DateTime.UtcNow;
        (publishState ?? FileOperationStore.WriteState)(state);
    }

    private sealed record ShellWork(CopyCandidate Candidate, string Name, DirectoryCompletion? Parent);

    private static void CheckOrdinaryItem(string path, FileAttributes attributes, FileAttributes unsupported = SpecialAttributes)
    {
        if ((attributes & unsupported) != 0)
            throw new IOException($"The item changed to a special filesystem item during copying: {path}");
    }

    private static FileAttributes? ReadAttributesIfPresent(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static bool CreateDirectory(string path, bool allowMerge, FileAttributes unsupported)
    {
        if (CreateDirectoryW(path, IntPtr.Zero)) return true;
        int error = Marshal.GetLastWin32Error();
        if (allowMerge && error == 183)
        {
            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.Directory) != 0 && (attributes & unsupported) == 0)
                return false;
        }
        throw new IOException($"Could not create the destination folder '{path}': {new Win32Exception(error).Message}");
    }

    private static ulong AddSaturating(ulong left, ulong right) =>
        ulong.MaxValue - left < right ? ulong.MaxValue : left + right;

    private sealed record FileWork(string Source, string Target, long Length, bool Overwrite,
        DateTime CreatedUtc, DateTime AccessedUtc, DateTime ModifiedUtc, DirectoryCompletion? Parent);

    private sealed class DirectoryCompletion(string source, DirectoryCompletion? parent,
        CopyDirectoryMetadata? metadata, Action<DirectoryCompletion> whenReady)
    {
        // Keep one sentinel until enumeration ends: quick files may finish
        // before their siblings have even been discovered by the producer.
        private long _remaining = 1;
        internal string Source { get; } = source;
        internal DirectoryCompletion? Parent { get; } = parent;
        internal CopyDirectoryMetadata? Metadata { get; } = metadata;
        internal void AddChild() => Interlocked.Increment(ref _remaining);
        internal void CompleteChild()
        {
            if (Interlocked.Decrement(ref _remaining) == 0) whenReady(this);
        }
    }

    private sealed class TransferProgress(FileOperationState state, int workerCount,
        Action<FileOperationState> publishState)
    {
        private readonly long[] _workerBytes = new long[workerCount];
        private long _completedItems;
        private int _fastFiles;
        private long _shellBytes;
        private int _shellItems;
        private int _hasShellProgress;
        private string? _warning;
        private string? _currentItem;
        private int _paused;
        private int _transfersFinished;
        private long _nextPublishAt;
        private FileOperationStatus? _publishedStatus;
        private FileOperationPhase? _publishedPhase;

        internal bool IsPaused
        {
            get => Volatile.Read(ref _paused) != 0;
            set => Volatile.Write(ref _paused, value ? 1 : 0);
        }

        internal void SetCurrentItem(string path) => Volatile.Write(ref _currentItem, path);
        internal void SetWorkerBytes(int index, ulong bytes) =>
            Interlocked.Exchange(ref _workerBytes[index], (long)Math.Min((ulong)long.MaxValue, bytes));
        internal void CompleteFile()
        {
            Interlocked.Increment(ref _fastFiles);
            Interlocked.Increment(ref _completedItems);
        }
        internal void SetShellProgress(ulong bytes, int items, string? currentItem)
        {
            Volatile.Write(ref _hasShellProgress, 1);
            Interlocked.Exchange(ref _shellBytes, (long)Math.Min((ulong)long.MaxValue, bytes));
            Volatile.Write(ref _shellItems, items);
            if (currentItem is not null) SetCurrentItem(currentItem);
        }
        internal void AddWarning(string warning) => _warning = string.IsNullOrWhiteSpace(_warning)
            ? warning : _warning + " " + warning;
        internal void ApplyCounters()
        {
            state.FastCopyFiles = Volatile.Read(ref _fastFiles);
            state.ShellCopyItems = Volatile.Read(ref _shellItems);
            state.ByteProgressIsEstimated = Volatile.Read(ref _hasShellProgress) != 0;
            state.Warning = _warning;
        }
        internal void FinishTransfers() => Volatile.Write(ref _transfersFinished, 1);
        internal void CompleteDirectory(string path)
        {
            SetCurrentItem(path);
            Interlocked.Increment(ref _completedItems);
        }

        internal async Task WaitForResumeAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            while (IsPaused) await Task.Delay(75, token).ConfigureAwait(false);
        }

        internal bool CheckNativeControl(CancellationToken token)
        {
            // Native callbacks are synchronous. Only a background copy worker
            // waits here; the async monitor and broker UI remain responsive.
            while (IsPaused && !token.IsCancellationRequested) Thread.Sleep(50);
            return token.IsCancellationRequested;
        }

        internal void Publish()
        {
            FileOperationStatus status = IsPaused ? FileOperationStatus.Paused : FileOperationStatus.Running;
            FileOperationPhase phase = Volatile.Read(ref _transfersFinished) != 0
                ? FileOperationPhase.Finalizing : FileOperationPhase.Transferring;
            long now = Environment.TickCount64;
            if (now < _nextPublishAt && _publishedStatus == status && _publishedPhase == phase) return;
            _nextPublishAt = now + 150;
            _publishedStatus = status;
            _publishedPhase = phase;
            ulong bytes = (ulong)Interlocked.Read(ref _shellBytes);
            for (int index = 0; index < _workerBytes.Length; index++)
                bytes = AddSaturating(bytes, (ulong)Interlocked.Read(ref _workerBytes[index]));
            state.Status = status;
            state.Phase = phase;
            state.CurrentItem = Volatile.Read(ref _currentItem);
            state.BytesCompleted = Math.Max(state.BytesCompleted, Math.Min(state.TotalBytes, bytes));
            state.CompletedItems = (int)Math.Min(state.TotalItems,
                Interlocked.Read(ref _completedItems) + Volatile.Read(ref _shellItems));
            ApplyCounters();
            state.WorkCompleted = Math.Min(state.TotalWork,
                AddSaturating(state.BytesCompleted, (ulong)state.CompletedItems));
            state.UpdatedUtc = DateTime.UtcNow;
            publishState(state);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryW(string path, IntPtr securityAttributes);
}

internal sealed record CopyDirectoryMetadata(string Path, DateTime CreatedUtc,
    DateTime ModifiedUtc, DateTime AccessedUtc, FileAttributes Attributes);
