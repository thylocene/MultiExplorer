using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace MultiExplorer;

/// <summary>A bounded local and network copy pipeline. The Shell handles special filesystem
/// objects before this starts; never retry through the Shell after writing.</summary>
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
            || !plan.Metrics.IsComplete || plan.RequiresShellCopy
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
        Func<CopyDirectoryMetadata, CancellationToken, Task>? preserveDirectoryMetadataAsync = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(state);
        cancellationToken.ThrowIfCancellationRequested();
        FileOperationSourceMetrics metrics = plan.GetMetrics(choice);
        state.TotalItems = metrics.ItemCount;
        state.TotalBytes = metrics.TotalBytes;
        state.ItemCountIsComplete = metrics.IsComplete;
        state.UsedFastCopy = true;
        state.Phase = FileOperationPhase.Transferring;
        state.Status = FileOperationStatus.Running;
        state.TotalWork = AddSaturating(metrics.TotalBytes, (ulong)metrics.ItemCount);

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var finishMonitoring = new CancellationTokenSource();
        CopyTransferLimits limits = CopyTransferLimits.Create(plan.PathProfile?.UsesNetwork == true, Environment.ProcessorCount);
        using var largeFileGate = new SemaphoreSlim(limits.LargeFiles, limits.LargeFiles);
        CancellationToken token = cancellation.Token;
        FileAttributes unsupportedDestination = request.UseFastCopyForCompressedDestinations
            ? SpecialDestinationAttributes : SpecialAttributes;
        int workerCount = limits.FileWorkers;
        var progress = new TransferProgress(state, workerCount, publishState ?? FileOperationStore.WriteState);
        var queue = Channel.CreateBounded<FileWork>(new BoundedChannelOptions(workerCount * 64)
        {
            SingleWriter = true, FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false,
        });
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
                var pending = new Stack<(FileSystemInfo Source, string Target, bool KeepBoth, DirectoryCompletion? Parent)>();
                foreach (CopyCandidate item in items.Reverse())
                {
                    FileAttributes attributes = File.GetAttributes(item.Source);
                    FileSystemInfo source = (attributes & FileAttributes.Directory) != 0
                        ? new DirectoryInfo(item.Source) : new FileInfo(item.Source);
                    pending.Push((source, Path.Combine(item.Destination,
                        names.GetValueOrDefault(item) ?? source.Name), item.KeepBoth, null));
                }
                var options = new EnumerationOptions
                {
                    AttributesToSkip = 0, IgnoreInaccessible = false, BufferSize = 64 * 1024,
                };
                while (pending.TryPop(out var work))
                {
                    await progress.WaitForResumeAsync(token).ConfigureAwait(false);
                    FileSystemInfo source = work.Source;
                    FileAttributes attributes = source.Attributes;
                    CheckOrdinaryItem(source.FullName, attributes);
                    if (source is FileInfo file)
                    {
                        await queue.Writer.WriteAsync(new(file.FullName, work.Target, file.Length,
                            replacements.Contains(file.FullName), file.CreationTimeUtc,
                            file.LastAccessTimeUtc, file.LastWriteTimeUtc, work.Parent), token).ConfigureAwait(false);
                        continue;
                    }
                    // Reserve keep-both roots atomically; never merge into a
                    // numbered folder created by another process after review.
                    bool created = CreateDirectory(work.Target, allowMerge: !work.KeepBoth, unsupported: unsupportedDestination);
                    var completion = new DirectoryCompletion(source.FullName, work.Parent,
                        created ? new(work.Target, source.CreationTimeUtc,
                            source.LastWriteTimeUtc, source.LastAccessTimeUtc, attributes) : null,
                        ready =>
                        {
                            if (!directoryQueue.Writer.TryWrite(ready))
                                throw new InvalidOperationException("The folder-completion queue closed before copying finished.");
                        });
                    Interlocked.Increment(ref pendingDirectories);
                    var children = new List<DirectoryInfo>();
                    foreach (FileSystemInfo child in ((DirectoryInfo)source).EnumerateFileSystemInfos("*", options))
                    {
                        await progress.WaitForResumeAsync(token).ConfigureAwait(false);
                        CheckOrdinaryItem(child.FullName, child.Attributes);
                        completion.AddChild();
                        if (child is DirectoryInfo directory) children.Add(directory);
                        else
                        {
                            var childFile = (FileInfo)child;
                            await queue.Writer.WriteAsync(new(child.FullName, Path.Combine(work.Target, child.Name),
                                childFile.Length, replacements.Contains(child.FullName), child.CreationTimeUtc,
                                child.LastAccessTimeUtc, child.LastWriteTimeUtc, completion), token).ConfigureAwait(false);
                        }
                    }
                    foreach (DirectoryInfo child in children)
                        pending.Push((child, Path.Combine(work.Target, child.Name), false, completion));
                    completion.CompleteChild(); // Release the enumeration sentinel.
                }
            }
            finally
            {
                queue.Writer.TryComplete();
                Volatile.Write(ref producerFinished, 1);
                CompleteDirectoryQueueIfFinished();
            }
        }

        async Task CopyWorkerAsync(int index)
        {
            ulong completedBytes = 0;
            await foreach (FileWork file in queue.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                await progress.WaitForResumeAsync(token).ConfigureAwait(false);
                bool large = file.Length >= LargeFileThreshold;
                if (large) await largeFileGate.WaitAsync(token).ConfigureAwait(false);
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
                finally { if (large) largeFileGate.Release(); }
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
        async Task CompleteTransfersAsync()
        {
            await Task.WhenAll(workers.Append(producer)).ConfigureAwait(false);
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
        state.CompletedItems = state.TotalItems;
        state.BytesCompleted = state.TotalBytes;
        state.WorkCompleted = state.TotalWork;
        state.UpdatedUtc = DateTime.UtcNow;
        (publishState ?? FileOperationStore.WriteState)(state);
    }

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
        internal void CompleteFile() => Interlocked.Increment(ref _completedItems);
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
            ulong bytes = 0;
            for (int index = 0; index < _workerBytes.Length; index++)
                bytes = AddSaturating(bytes, (ulong)Interlocked.Read(ref _workerBytes[index]));
            state.Status = status;
            state.Phase = phase;
            state.CurrentItem = Volatile.Read(ref _currentItem);
            state.BytesCompleted = Math.Max(state.BytesCompleted, Math.Min(state.TotalBytes, bytes));
            state.CompletedItems = (int)Math.Min(state.TotalItems, Interlocked.Read(ref _completedItems));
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
