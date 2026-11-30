using System.Collections.Concurrent;

using System.IO.Enumeration;

namespace MultiExplorer;

/// <summary>
/// Immutable metadata captured by a single, non-recursive directory enumeration.
/// The snapshot is shared by the managed Details view, item counts, and filtering.
/// </summary>
internal sealed class DirectorySnapshot(
    string path,
    DateTime capturedUtc,
    IReadOnlyList<DirectorySnapshotItem> items)
{
    private static long _nextIdentity;
    internal long Identity { get; } = Interlocked.Increment(ref _nextIdentity);
    internal long IncrementalBaseIdentity { get; init; }
    internal IReadOnlyDictionary<string, DirectorySnapshotItem?>? ChangedItems { get; init; }
    internal string Path { get; } = path;
    internal DateTime CapturedUtc { get; } = capturedUtc;
    internal DateTime FullyScannedUtc { get; init; } = capturedUtc;
    internal IReadOnlyList<DirectorySnapshotItem> Items { get; } = items;
    private readonly DirectoryItemCount?[] _counts = new DirectoryItemCount?[4];

    internal DirectoryItemCount CountItems(
        bool showHiddenItems,
        bool showProtectedSystemItems)
    {
        int key = (showHiddenItems ? 1 : 0) | (showProtectedSystemItems ? 2 : 0);
        lock (_counts)
        {
            if (_counts[key] is { } cached) return cached;
        int fileCount = 0;
        int folderCount = 0;
        foreach (DirectorySnapshotItem item in Items)
        {
            if (!showHiddenItems && item.Attributes.HasFlag(FileAttributes.Hidden))
                continue;
            if (!showProtectedSystemItems && item.Attributes.HasFlag(FileAttributes.System))
                continue;

            if (item.IsDirectory)
                folderCount++;
            else
                fileCount++;
        }

            var count = new DirectoryItemCount(fileCount, folderCount);
            _counts[key] = count;
            return count;
        }
    }
}

internal readonly record struct DirectorySnapshotItem(
    string Name,
    string FullPath,
    DateTime LastWriteTime,
    DateTime CreationTime,
    FileAttributes Attributes,
    long Length)
{
    internal bool IsDirectory => Attributes.HasFlag(FileAttributes.Directory);
    internal string Extension => IsDirectory ? string.Empty : System.IO.Path.GetExtension(Name);
}

/// <summary>
/// Coalesces directory scans and owns one filesystem watcher per observed path.
/// A short maximum cache age provides a fallback when a filesystem does not emit
/// reliable change notifications.
/// </summary>
internal static class DirectorySnapshotCache
{
    private static readonly TimeSpan MaximumSnapshotAge = TimeSpan.FromSeconds(45);
    // OPTIMIZATION #9: Cache StringComparer instance
    private static readonly StringComparer CachedComparer = StringComparer.OrdinalIgnoreCase;
    private static readonly ConcurrentDictionary<string, SnapshotState> Snapshots =
        new(CachedComparer);
    private static readonly object WatchGate = new();
    private static readonly Dictionary<string, WatchRegistration> Watches =
        new(CachedComparer);
    private static long _nextSubscriptionId;
    internal const int MaximumUnwatchedSnapshots = 16;
    internal const int MaximumUnwatchedItems = 200_000;
    private static readonly System.Threading.Timer CleanupTimer = new(
        static _ => TrimUnusedSnapshots(DateTime.UtcNow), null,
        TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));

    internal static void TrimUnusedSnapshots(DateTime now)
    {
        lock (WatchGate)
        {
            var unused = Snapshots.Values.Where(state => !Watches.ContainsKey(state.Path))
                .OrderByDescending(state => state.LastAccessUtc).ToArray();
            long items = 0;
            int retained = 0;
            foreach (SnapshotState state in unused)
            {
                items += state.ItemCount;
                if (++retained <= MaximumUnwatchedSnapshots && items <= MaximumUnwatchedItems
                    && now - state.LastAccessUtc <= MaximumSnapshotAge)
                    continue;
                if (state.TryRetireIfIdle()) RemoveRetiredState(state);
            }
        }
    }

    internal static Task<DirectorySnapshot> GetAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();
        string normalizedPath = NormalizePath(path);
        TrimUnusedSnapshots(DateTime.UtcNow);
        lock (WatchGate)
        {
            if (Watches.TryGetValue(normalizedPath, out WatchRegistration? watch) && !watch.Ready.IsCompleted)
                return ReadAfterWatchReadyAsync(normalizedPath, watch.Ready, cancellationToken);
            while (true)
            {
                SnapshotState state = Snapshots.GetOrAdd(normalizedPath,
                    static value => new SnapshotState(value, onRetired: RemoveRetiredState));
                if (state.GetAsync(cancellationToken) is { } read)
                    return read;
                RemoveRetiredState(state);
            }
        }
    }

    private static async Task<DirectorySnapshot> ReadAfterWatchReadyAsync(string path, Task ready,
        CancellationToken cancellationToken)
    {
        await ready.WaitAsync(cancellationToken).ConfigureAwait(false);
        return await GetAsync(path, cancellationToken).ConfigureAwait(false);
    }

    private static void RemoveRetiredState(SnapshotState state) =>
        Snapshots.TryRemove(new KeyValuePair<string, SnapshotState>(state.Path, state));

    internal static DirectorySnapshot LoadSnapshot(
        string path,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();
        string normalizedPath = NormalizePath(path);
        var directory = new DirectoryInfo(normalizedPath);
        if (!directory.Exists)
            throw new DirectoryNotFoundException(
                $"The directory '{normalizedPath}' does not exist.");

        var options = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.None,
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            ReturnSpecialDirectories = false,
        };
        var items = new List<DirectorySnapshotItem>();
        // Windows enumeration already supplies these values. Transform them
        // directly instead of allocating a FileInfo/DirectoryInfo per entry.
        var entries = new FileSystemEnumerable<DirectorySnapshotItem>(normalizedPath,
            static (ref FileSystemEntry entry) => new DirectorySnapshotItem(
                entry.FileName.ToString(), entry.ToFullPath(),
                entry.LastWriteTimeUtc.LocalDateTime, entry.CreationTimeUtc.LocalDateTime,
                entry.Attributes, entry.IsDirectory ? 0 : entry.Length), options);
        foreach (DirectorySnapshotItem item in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            items.Add(item);
        }

        return new DirectorySnapshot(normalizedPath, DateTime.UtcNow, items);
    }

    internal static void Invalidate(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;

        string normalizedPath;
        try
        {
            normalizedPath = NormalizePath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException
                                   or PathTooLongException)
        {
            return;
        }

        lock (WatchGate)
            if (Snapshots.TryGetValue(normalizedPath, out SnapshotState? state))
                state.Invalidate();
    }

    internal static IDisposable Watch(string path, Action changed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(changed);
        string normalizedPath = NormalizePath(path);
        long subscriptionId = Interlocked.Increment(ref _nextSubscriptionId);

        lock (WatchGate)
        {
            bool firstWatcher = false;
            if (!Watches.TryGetValue(normalizedPath, out WatchRegistration? registration))
            {
                registration = new WatchRegistration(normalizedPath);
                Watches.Add(normalizedPath, registration);
                firstWatcher = true;
            }

            registration.Add(subscriptionId, changed);
            if (Snapshots.TryGetValue(normalizedPath, out SnapshotState? state))
            {
                // A cached, previously unwatched folder may have changed before
                // notification registration. Establish a fresh incremental base.
                if (firstWatcher) state.Invalidate();
                state.KeepAlive();
            }
        }

        return new WatchSubscription(normalizedPath, subscriptionId);
    }

    private static string NormalizePath(string path) =>
        System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));

    private static void Unsubscribe(string path, long subscriptionId)
    {
        WatchRegistration? registrationToDispose = null;
        lock (WatchGate)
        {
            if (!Watches.TryGetValue(path, out WatchRegistration? registration))
                return;

            registration.Remove(subscriptionId);
            if (registration.HasSubscribers) return;

            Watches.Remove(path);
            registrationToDispose = registration;
            if (Snapshots.TryGetValue(path, out SnapshotState? state)
                && state.RetireWhenIdle())
                RemoveRetiredState(state);
        }

        registrationToDispose.Dispose();
    }

    internal sealed class SnapshotState(
        string path,
        Func<string, CancellationToken, Task<DirectorySnapshot>>? loader = null,
        Action<SnapshotState>? onRetired = null,
        Func<DirectorySnapshot, IReadOnlyCollection<string>, CancellationToken, DirectorySnapshot>? changeLoader = null)
    {
        private readonly object _gate = new();
        private DirectorySnapshot? _snapshot;
        private DirectorySnapshot? _incrementalBase;
        private Dictionary<string, string>? _changedPaths;
        internal const int MaximumIncrementalChanges = 256;
        private LoadRequest? _active;
        private LoadRequest? _queued;
        private int _generation;
        private bool _retireWhenIdle;
        private bool _retired;
        private DateTime _lastAccessUtc = DateTime.UtcNow;

        internal string Path { get; } = path;
        internal DateTime LastAccessUtc { get { lock (_gate) return _lastAccessUtc; } }
        internal int ItemCount { get { lock (_gate) return (_snapshot ?? _incrementalBase)?.Items.Count ?? 0; } }
        internal DirectorySnapshot? CurrentSnapshot { get { lock (_gate) return _snapshot; } }

        internal bool TryRetireIfIdle()
        {
            lock (_gate)
            {
                if (_active is not null) return false;
                return RetireWhenIdle();
            }
        }

        internal Task<DirectorySnapshot>? GetAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LoadRequest request;
            bool start = false;
            lock (_gate)
            {
                if (_retired) return null;
                _lastAccessUtc = DateTime.UtcNow;
                if (_snapshot is { } snapshot
                    && DateTime.UtcNow - snapshot.FullyScannedUtc <= MaximumSnapshotAge)
                    return Task.FromResult(snapshot);

                if (_active is null)
                {
                    request = _active = new LoadRequest(_generation);
                    start = true;
                }
                else if (_active.Generation == _generation)
                {
                    request = _active;
                }
                else if (_queued is { } queued)
                {
                    request = queued;
                }
                else
                {
                    request = _queued = new LoadRequest(_generation);
                }
            }

            // Capture a stable task before starting the worker: a synchronous
            // loader may finish and clear _active before this method returns.
            Task<DirectorySnapshot> sharedTask = request.Completion.Task;
            if (start) _ = RunLoadsAsync(request);
            return cancellationToken.CanBeCanceled
                ? sharedTask.WaitAsync(cancellationToken)
                : sharedTask;
        }

        internal void Invalidate()
        {
            lock (_gate)
            {
                _generation++;
                _snapshot = null;
                _incrementalBase = null;
                _changedPaths = null;
                // Keep the active task. Readers arriving after this change
                // share one queued refresh instead of starting another scan.
            }
        }

        internal void RecordChanges(params string[] paths)
        {
            ArgumentNullException.ThrowIfNull(paths);
            lock (_gate)
            {
                if (_retired) return;
                DirectorySnapshot? previous = _incrementalBase ?? _snapshot;
                if (_active is not null || previous is null || paths.Length == 0
                    || DateTime.UtcNow - previous.FullyScannedUtc > MaximumSnapshotAge)
                {
                    Invalidate();
                    return;
                }
                _generation++;
                _incrementalBase = previous;
                _snapshot = null;
                _changedPaths ??= new(StringComparer.OrdinalIgnoreCase);
                foreach (string changedPath in paths)
                {
                    if (string.IsNullOrEmpty(changedPath)) { Invalidate(); return; }
                    _changedPaths[changedPath] = changedPath;
                    if (_changedPaths.Count > MaximumIncrementalChanges) { Invalidate(); return; }
                }
            }
        }

        internal void KeepAlive()
        {
            lock (_gate)
            {
                if (_retireWhenIdle)
                {
                    // Changes during the unwatched interval may have been missed,
                    // including by a queued scan that started during that interval.
                    _generation++;
                    _snapshot = null;
                    _incrementalBase = null;
                    _changedPaths = null;
                }
                _retireWhenIdle = false;
            }
        }

        internal bool RetireWhenIdle()
        {
            lock (_gate)
            {
                _generation++;
                _snapshot = null;
                _incrementalBase = null;
                _changedPaths = null;
                _retireWhenIdle = true;
                if (_active is not null) return false;
                _retired = true;
                return true;
            }
        }

        private async Task RunLoadsAsync(LoadRequest first)
        {
            LoadRequest? current = first;
            while (current is not null)
            {
                DirectorySnapshot? snapshot = null;
                Exception? failure = null;
                DirectorySnapshot? previous;
                string[]? changedPaths;
                lock (_gate)
                {
                    previous = current.Generation == _generation ? _incrementalBase : null;
                    changedPaths = previous is not null ? _changedPaths?.Values.ToArray() : null;
                    _incrementalBase = null;
                    _changedPaths = null;
                }
                try
                {
                    // Individual cancellation stops a reader's wait. Other
                    // readers still own this shared enumeration.
                    if (previous is not null && changedPaths is { Length: > 0 })
                    {
                        try
                        {
                            snapshot = await Task.Run(() => (changeLoader ?? DirectorySnapshotChanges.Apply)(
                                previous, changedPaths, CancellationToken.None)).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                        {
                            AppLog.Debug(ex, nameof(DirectorySnapshotCache), "Falling back to a full directory scan.");
                        }
                    }
                    snapshot ??= await (loader is null
                        ? Task.Run(() => LoadSnapshot(Path, CancellationToken.None))
                        : loader(Path, CancellationToken.None)).ConfigureAwait(false);
                }
                catch (Exception ex) { failure = ex; }

                LoadRequest? next;
                bool retired;
                lock (_gate)
                {
                    if (snapshot is not null && current.Generation == _generation)
                        _snapshot = snapshot;

                    next = _queued;
                    _queued = null;
                    _active = next;
                    if (next is not null)
                        next.Generation = _generation;

                    retired = next is null && _retireWhenIdle;
                    if (retired)
                    {
                        _snapshot = null;
                        _retired = true;
                    }
                }

                // Original readers can use their result even if a change arrived
                // during the scan. Only later readers wait for the queued pass;
                // continuous writes therefore cannot starve existing readers.
                if (failure is not null) current.Completion.TrySetException(failure);
                else current.Completion.TrySetResult(snapshot!);
                if (retired) onRetired?.Invoke(this);
                current = next;
            }
        }

        private sealed class LoadRequest(int generation)
        {
            internal int Generation { get; set; } = generation;
            internal TaskCompletionSource<DirectorySnapshot> Completion { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    private sealed class WatchRegistration : IDisposable
    {
        private readonly string _path;
        private readonly Dictionary<long, Action> _subscribers = [];
        private FileSystemWatcher? _watcher;
        private readonly object _watcherGate = new();
        private readonly CancellationTokenSource _cancellation = new();
        private readonly System.Threading.Timer? _pollTimer;
        private bool _disposed;
        private int _polling;
        private int _disposeRequested;
        internal Task Ready { get; }

        internal WatchRegistration(string path)
        {
            _path = path;
            if (ExplorerHost.IsNetworkPath(path))
                _pollTimer = new System.Threading.Timer(static state =>
                    _ = ((WatchRegistration)state!).PollAsync(), this,
                    TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
            Ready = _pollTimer is null ? Task.Run(TryCreateWatcher) : Task.CompletedTask;
        }

        internal bool HasSubscribers => _subscribers.Count > 0;

        internal void Add(long id, Action callback) => _subscribers.Add(id, callback);

        internal void Remove(long id) => _subscribers.Remove(id);

        private void TryCreateWatcher()
        {
            lock (_watcherGate)
            {
                if (_disposed || Volatile.Read(ref _disposeRequested) != 0) return;
                FileSystemWatcher? pending = null;
                try
                {
                    var watcher = pending = new FileSystemWatcher(_path)
                    {
                        IncludeSubdirectories = false,
                        NotifyFilter = NotifyFilters.FileName
                            | NotifyFilters.DirectoryName
                            | NotifyFilters.LastWrite
                            | NotifyFilters.Size
                            | NotifyFilters.Attributes,
                    };
                    watcher.Changed += OnChanged;
                    watcher.Created += OnChanged;
                    watcher.Deleted += OnChanged;
                    watcher.Renamed += OnRenamed;
                    watcher.Error += OnError;
                    watcher.EnableRaisingEvents = true;
                    _watcher = watcher;
                    pending = null;
                }
                catch (Exception ex) when (ex is ArgumentException
                                           or DirectoryNotFoundException
                                           or IOException
                                           or UnauthorizedAccessException
                                           or NotSupportedException)
                {
                    AppLog.Debug(ex, nameof(DirectorySnapshotCache),
                        $"Could not monitor '{_path}' for directory changes.");
                }
                finally { pending?.Dispose(); }
            }
        }

        // One shared, asynchronous poll per network directory. Never construct a
        // FileSystemWatcher on the UI thread for a potentially disconnected share.
        private async Task PollAsync()
        {
            if (Interlocked.Exchange(ref _polling, 1) != 0) return;
            try
            {
                CancellationToken token;
                DirectorySnapshot? previous;
                Task<DirectorySnapshot> read;
                lock (WatchGate)
                {
                    if (!Watches.TryGetValue(_path, out var current)
                        || !ReferenceEquals(current, this)) return;
                    token = _cancellation.Token;
                    previous = Snapshots.TryGetValue(_path, out var state)
                        ? state.CurrentSnapshot : null;
                    Invalidate(_path);
                    read = GetAsync(_path, token);
                }
                DirectorySnapshot snapshot = await read.ConfigureAwait(false);
                bool changed = await Task.Run(() => !HaveSameContents(previous, snapshot), token)
                    .ConfigureAwait(false);
                if (changed && !token.IsCancellationRequested) NotifyChanged(invalidate: false);
            }
            catch (OperationCanceledException) { /* The last subscriber left. */ }
            catch (Exception ex)
            {
                AppLog.Debug(ex, nameof(DirectorySnapshotCache), "Network directory refresh failed.");
            }
            finally { Volatile.Write(ref _polling, 0); }
        }

        internal static bool HaveSameContents(DirectorySnapshot? left, DirectorySnapshot right)
        {
            if (left is null || left.Items.Count != right.Items.Count) return false;
            if (left.Items.SequenceEqual(right.Items)) return true;
            // Enumeration order is not guaranteed by network filesystems.
            return left.Items.ToHashSet().SetEquals(right.Items);
        }

        private void OnChanged(object sender, FileSystemEventArgs e) => NotifyChanged(changedPaths: [e.FullPath]);

        private void OnRenamed(object sender, RenamedEventArgs e) => NotifyChanged(changedPaths: [e.OldFullPath, e.FullPath]);

        private void OnError(object sender, ErrorEventArgs e)
        {
            lock (_watcherGate)
            {
                if (_disposed) return;
                DisposeWatcher();
                TryCreateWatcher();
            }
            NotifyChanged();
        }

        private void NotifyChanged(bool invalidate = true, string[]? changedPaths = null)
        {
            Action[] callbacks;
            lock (WatchGate)
            {
                if (!Watches.TryGetValue(_path, out var current)
                    || !ReferenceEquals(current, this)) return;
                if (invalidate && Snapshots.TryGetValue(_path, out SnapshotState? state))
                {
                    if (changedPaths is null) state.Invalidate();
                    else state.RecordChanges(changedPaths);
                }
                callbacks = _subscribers.Values.ToArray();
            }

            foreach (Action callback in callbacks)
            {
                try
                {
                    callback();
                }
                catch (Exception ex)
                {
                    AppLog.Debug(ex, nameof(DirectorySnapshotCache),
                        "A directory snapshot subscriber failed.");
                }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposeRequested, 1) != 0) return;
            _ = DisposeAfterReadyAsync();
        }

        private async Task DisposeAfterReadyAsync()
        {
            await Ready.ConfigureAwait(false);
            await Task.Run(() =>
            {
            lock (_watcherGate)
            {
                if (_disposed) return;
                _disposed = true;
                _pollTimer?.Dispose();
                _cancellation.Cancel();
                _cancellation.Dispose();
                DisposeWatcher();
                _subscribers.Clear();
            }
            }).ConfigureAwait(false);
        }

        private void DisposeWatcher()
        {
            FileSystemWatcher? watcher = _watcher;
            _watcher = null;
            if (watcher is null) return;

            watcher.EnableRaisingEvents = false;
            watcher.Changed -= OnChanged;
            watcher.Created -= OnChanged;
            watcher.Deleted -= OnChanged;
            watcher.Renamed -= OnRenamed;
            watcher.Error -= OnError;
            watcher.Dispose();
        }
    }

    private sealed class WatchSubscription(string path, long subscriptionId) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Unsubscribe(path, subscriptionId);
        }
    }
}
