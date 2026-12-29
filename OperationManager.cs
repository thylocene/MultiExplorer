using System.Diagnostics;
using System.Collections.Concurrent;
using System.Text;
using System.Windows.Forms;

namespace MultiExplorer;

internal sealed class OperationManager : IDisposable
{
    private static readonly TimeSpan OperationArtifactRetention = TimeSpan.FromDays(1);
    private static readonly TimeSpan ArtifactCleanupInterval = TimeSpan.FromHours(1);

    private readonly object _gate = new();
    private readonly Dictionary<Guid, FileOperationState> _states = new();
    private readonly Dictionary<Guid, FileOperationRequest> _requests = new();
    private readonly System.Windows.Forms.Timer _pollTimer;
    private readonly Func<string, FileOperationState?> _readState;
    private readonly CancellationTokenSource _pollingCancellation = new();
    private Task _refreshTask = Task.CompletedTask;
    private readonly ConcurrentQueue<Action> _pendingPublications = new();
    private bool _discoveryPending = true;
    private bool _initialDiscoveryComplete;
    private readonly SynchronizationContext? _uiContext;
    private readonly Control? _eventOwner;
    private readonly Func<OperationWindowPlacement?> _windowPlacementProvider;
    private readonly Func<FileOperationKind, IReadOnlyList<string>, bool>?
        _deletionConfirmation;
    private readonly Func<IReadOnlyList<string>, Task<bool>>? _prepareDeletion;
    private readonly Func<bool> _useFastLocalCopy;
    private readonly Func<bool> _useFastCopyForCompressedDestinations;
    private readonly Func<bool> _useFastLocalMove;
    private DateTime _nextArtifactCleanupUtc;
    private volatile bool _disposed;

    internal static OperationManager? Current { get; private set; }

    internal event EventHandler? OperationsChanged;
    internal event EventHandler? OperationsBecameIdle;
    internal event Action<FileOperationRequest, FileOperationState>? OperationFinished;
    internal bool InitialDiscoveryComplete => Volatile.Read(ref _initialDiscoveryComplete);

    internal OperationManager(
        Func<OperationWindowPlacement?> windowPlacementProvider,
        Func<FileOperationKind, IReadOnlyList<string>, bool>?
            deletionConfirmation = null,
        Func<IReadOnlyList<string>, Task<bool>>? prepareDeletion = null,
        Func<bool>? useFastLocalCopy = null,
        Func<bool>? useFastLocalMove = null,
        Func<bool>? useFastCopyForCompressedDestinations = null,
        Func<string, FileOperationState?>? stateReader = null,
        Control? eventOwner = null)
    {
        ArgumentNullException.ThrowIfNull(windowPlacementProvider);
        if (Current != null)
            throw new InvalidOperationException("Only one operation manager may be active.");

        Current = this;
        _uiContext = SynchronizationContext.Current;
        _eventOwner = eventOwner;
        _windowPlacementProvider = windowPlacementProvider;
        _deletionConfirmation = deletionConfirmation;
        _prepareDeletion = prepareDeletion;
        _useFastLocalCopy = useFastLocalCopy ?? (() => false);
        _useFastCopyForCompressedDestinations = useFastCopyForCompressedDestinations ?? (() => true);
        _useFastLocalMove = useFastLocalMove ?? (() => false);
        _readState = stateReader ?? FileOperationStore.TryReadState;
        _nextArtifactCleanupUtc = DateTime.UtcNow + ArtifactCleanupInterval;
        _pollTimer = new System.Windows.Forms.Timer { Interval = 500 };
        _pollTimer.Tick += PollTimer_Tick;
        _pollTimer.Start();
    }

    internal int ActiveCount
    {
        get
        {
            lock (_gate) return _states.Values.Count(state => !state.IsTerminal);
        }
    }

    internal IReadOnlyList<FileOperationState> ActiveOperations
    {
        get
        {
            lock (_gate)
                return _states.Values.Where(state => !state.IsTerminal)
                    .Select(Clone).ToArray();
        }
    }

    internal Guid? Start(
        FileOperationKind kind, IEnumerable<string> sources, string? destination = null)
    {
        ArgumentNullException.ThrowIfNull(sources);
        if (_disposed) return null;
        if (kind is not (FileOperationKind.Delete or FileOperationKind.DeletePermanently)
            || _prepareDeletion is null)
            return StartCore(kind, sources, destination);

        string[] paths = NormalizeSources(sources);
        if (paths.Length == 0 || !ConfirmDeletion(kind, paths)) return null;

        // The caller needs an operation ID immediately, but an open shell view
        // must leave a folder before the operation host can remove it.
        Guid id = Guid.NewGuid();
        _ = StartPreparedDeletionAsync(kind, paths, id);
        return id;
    }

    internal async Task<Guid?> StartAsync(
        FileOperationKind kind, IEnumerable<string> sources, string? destination = null)
    {
        ArgumentNullException.ThrowIfNull(sources);
        if (_disposed) return null;
        if (kind is not (FileOperationKind.Delete or FileOperationKind.DeletePermanently)
            || _prepareDeletion is null)
            return StartCore(kind, sources, destination);

        string[] paths = NormalizeSources(sources);
        if (paths.Length == 0 || !ConfirmDeletion(kind, paths)) return null;
        return await StartPreparedDeletionAsync(kind, paths, Guid.NewGuid());
    }

    private async Task<Guid?> StartPreparedDeletionAsync(
        FileOperationKind kind, string[] paths, Guid id)
    {
        try
        {
            if (_prepareDeletion is null || !await _prepareDeletion(paths))
            {
                AppLog.Warn(null, nameof(StartPreparedDeletionAsync),
                    "Deletion was stopped because a tab could not leave the folder being deleted.");
                return null;
            }

            return StartCore(kind, paths, destination: null,
                deletionAlreadyConfirmed: true, id);
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(StartPreparedDeletionAsync),
                "Could not prepare the open tabs for deletion.");
            return null;
        }
    }

    private static string[] NormalizeSources(IEnumerable<string> sources) =>
        sources.Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    internal Guid? StartCopyBatch(IReadOnlyList<FileOperationCopyItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (_disposed || items.Count == 0) return null;
        foreach (FileOperationCopyItem item in items)
        {
            ArgumentNullException.ThrowIfNull(item);
            ArgumentException.ThrowIfNullOrWhiteSpace(item.Source);
            ArgumentException.ThrowIfNullOrWhiteSpace(item.Destination);
        }
        FileOperationCopyItem[] copies = items.Select(static item => new FileOperationCopyItem(
            Path.GetFullPath(item.Source), Path.GetFullPath(item.Destination))).ToArray();
        return StartCore(FileOperationKind.Copy, copies.Select(static item => item.Source),
            copies[0].Destination, copyItems: copies);
    }

    internal async Task<bool> StartFolderMergeAsync(string source, string destination,
        CancellationToken cancellationToken)
    {
        string[] items = await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            FolderMerge.ValidateRoots(source, destination);
            return Directory.GetFileSystemEntries(source);
        }, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (_disposed) return false;
        if (items.Length == 0)
        {
            await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                FolderMerge.ValidateRoots(source, destination);
                Directory.Delete(source, recursive: false);
                DirectorySnapshotCache.Invalidate(Path.GetDirectoryName(source)!);
            }, cancellationToken);
            return true;
        }
        return StartCore(FileOperationKind.Move, items, destination, mergeSourceDirectory: source) is not null;
    }

    private Guid? StartCore(
        FileOperationKind kind, IEnumerable<string> sources, string? destination,
        bool deletionAlreadyConfirmed = false, Guid? id = null,
        FileOperationCopyItem[]? copyItems = null, string? mergeSourceDirectory = null)
    {
        if (_disposed)
        {
            return null;
        }

        string[] paths = NormalizeSources(sources);
        if (paths.Length == 0)
        {
            return null;
        }
        if (kind is FileOperationKind.Copy or FileOperationKind.Move
            && string.IsNullOrWhiteSpace(destination))
            return null;
        if (!deletionAlreadyConfirmed
            && kind is (FileOperationKind.Delete
                or FileOperationKind.DeletePermanently)
            && !ConfirmDeletion(kind, paths))
            return null;

        var request = new FileOperationRequest
        {
            Id = id ?? Guid.NewGuid(),
            Kind = kind,
            Sources = paths,
            Destination = destination,
            CopyItems = copyItems ?? [],
            MergeSourceDirectory = mergeSourceDirectory,
            UseFastLocalCopy = kind == FileOperationKind.Copy && _useFastLocalCopy(),
            UseFastCopyForCompressedDestinations = kind == FileOperationKind.Copy && _useFastCopyForCompressedDestinations(),
            UseFastLocalMove = kind == FileOperationKind.Move && _useFastLocalMove(),
            WindowPlacement = GetWindowPlacement(),
            Theme = ThemeManager.Current,
            SmoothScrollingEnabled = SmoothWheelMessageFilter.Enabled,
            CreatedUtc = DateTime.UtcNow,
        };
        var state = new FileOperationState
        {
            Id = request.Id,
            Kind = request.Kind,
            Status = FileOperationStatus.Queued,
            TotalItems = paths.Length,
            CreatedUtc = request.CreatedUtc,
            UpdatedUtc = DateTime.UtcNow,
        };
        FileOperationPresentation.ApplyRequestContext(state, request);

        bool requestWritten = false;
        try
        {
            FileOperationStore.WriteRequest(request);
            requestWritten = true;
            string hostPath = Path.Combine(AppContext.BaseDirectory,
                "MultiExplorer.OperationHost.exe");
            if (!File.Exists(hostPath))
                throw new FileNotFoundException("The MultiExplorer operation host is missing.", hostPath);

            lock (_gate)
            {
                _states[state.Id] = state;
                _requests[request.Id] = request;
            }
            Process? process = Process.Start(new ProcessStartInfo
            {
                FileName = hostPath,
                UseShellExecute = false,
                // The short-lived launcher also covers an idle-exit/crash race.
                // WriteRequest has already signalled any ready resident broker.
                ArgumentList = { "--broker", "--reuse" },
            });
            if (process == null)
                throw new InvalidOperationException("Windows did not start the operation host.");
            process.Dispose();
            RaiseChanged();
            return request.Id;
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                _states.Remove(state.Id);
                _requests.Remove(request.Id);
            }
            if (requestWritten)
                FileOperationStore.RemoveTransientArtifacts(request.Id);
            AppLog.Warn(ex, nameof(OperationManager), "Could not start the file operation.");
            RaiseChanged();
            return null;
        }
    }

    internal bool ConfirmDeletion(FileOperationKind kind,
        IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (kind is not (FileOperationKind.Delete
            or FileOperationKind.DeletePermanently))
            throw new ArgumentOutOfRangeException(nameof(kind));
        if (_disposed || paths.Count == 0) return false;
        if (_deletionConfirmation is null || _deletionConfirmation(kind, paths))
            return true;

        return false;
    }

    private OperationWindowPlacement? GetWindowPlacement()
    {
        try
        {
            return _windowPlacementProvider();
        }
        catch (Exception ex)
        {
            AppLog.Debug(ex, nameof(GetWindowPlacement),
                "Could not determine where to place the file-operation window.");
            return null;
        }
    }

    internal void CancelAll()
    {
        foreach (FileOperationState state in ActiveOperations)
        {
            try
            {
                FileOperationStore.RequestCancellation(state.Id);
                lock (_gate)
                {
                    if (_states.TryGetValue(state.Id, out FileOperationState? current))
                        current.Status = FileOperationStatus.Cancelling;
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn(ex, nameof(CancelAll),
                    $"Could not request cancellation for operation {state.Id:N}.");
            }
        }
        RaiseChanged();
    }

    internal string DescribeActiveOperations()
    {
        IReadOnlyList<FileOperationState> active = ActiveOperations;
        if (active.Count == 0) return "No file operations are active.";

        var text = new StringBuilder();
        foreach (FileOperationState state in active)
        {
            string action = state.Kind switch
            {
                FileOperationKind.Copy => "Copying",
                FileOperationKind.Move => "Moving",
                _ => "Deleting",
            };
            text.AppendLine($"{action}: {state.CompletedItems} of {state.TotalItems} item(s)" +
                (string.IsNullOrEmpty(state.CurrentItem)
                    ? string.Empty
                    : $" — {Path.GetFileName(state.CurrentItem)}"));
        }
        return text.ToString().TrimEnd();
    }

    private void DiscoverExistingOperations()
    {
        try
        {
            CleanupExpiredOperationArtifacts();
            if (!Directory.Exists(FileOperationStore.DirectoryPath)) return;
            foreach (string path in Directory.EnumerateFiles(
                         FileOperationStore.DirectoryPath, "*.state.json"))
            {
                if (_disposed) return;
                FileOperationState? state = _readState(path);
                if (state != null && !state.IsTerminal
                    && IsOperationHostRunning(state.HostProcessId, state.UpdatedUtc))
                {
                    lock (_gate)
                    {
                        if (_disposed) return;
                        _states.TryAdd(state.Id, state);
                    }
                    string requestPath = FileOperationStore.RequestPath(state.Id);
                    if (File.Exists(requestPath))
                    {
                        try
                        {
                            FileOperationRequest request = FileOperationStore.ReadRequest(requestPath);
                            lock (_gate)
                                if (!_disposed) _requests.TryAdd(state.Id, request);
                        }
                        catch (Exception ex) when (ex is IOException
                            or UnauthorizedAccessException
                            or System.Text.Json.JsonException)
                        {
                            AppLog.Debug(ex, nameof(DiscoverExistingOperations),
                                $"Could not read request for operation {state.Id:N}.");
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Debug(ex, nameof(DiscoverExistingOperations));
        }
    }

    /// <summary>
    /// Keeps completed status files briefly for diagnostics, while removing the
    /// request and cancellation files as soon as a job is terminal. The same pass
    /// converts jobs abandoned by a terminated helper process into retained failures.
    /// </summary>
    internal static void CleanupExpiredOperationArtifacts()
    {
        try
        {
            string directory = FileOperationStore.DirectoryPath;
            if (!Directory.Exists(directory)) return;

            DateTime cutoffUtc = DateTime.UtcNow - OperationArtifactRetention;
            foreach (string path in Directory.EnumerateFiles(directory, "*.state.json"))
            {
                FileOperationState? state = FileOperationStore.TryReadState(path);
                if (state == null)
                {
                    DeleteIfExpired(path, cutoffUtc);
                    continue;
                }

                if (state.IsTerminal)
                {
                    FileOperationStore.RemoveTransientArtifacts(state.Id);
                    if (IsExpired(path, cutoffUtc))
                        FileOperationStore.RemoveState(state.Id);
                    continue;
                }

                if (!IsOperationHostRunning(state.HostProcessId, state.UpdatedUtc))
                    MarkInterruptedOperationAsFailed(state);
            }

            CleanupOrphanedRequests(directory, cutoffUtc);
            CleanupExpiredControlFiles(directory, "*.cancel", cutoffUtc);
            CleanupExpiredControlFiles(directory, "*.pause", cutoffUtc);
            CleanupExpiredFiles(directory, "*.tmp", cutoffUtc);
        }
        catch (Exception ex)
        {
            AppLog.Debug(ex, nameof(CleanupExpiredOperationArtifacts));
        }
    }

    private static void CleanupOrphanedRequests(string directory, DateTime cutoffUtc)
    {
        foreach (string path in Directory.EnumerateFiles(directory, "*.request.json"))
        {
            if (!IsExpired(path, cutoffUtc)) continue;

            try
            {
                FileOperationRequest request = FileOperationStore.ReadRequest(path);
                if (!File.Exists(FileOperationStore.StatePath(request.Id)))
                {
                    FileOperationStore.WriteState(new FileOperationState
                    {
                        Id = request.Id,
                        Kind = request.Kind,
                        Status = FileOperationStatus.Failed,
                        TotalItems = request.Sources.Length,
                        Error = "The application exited before the operation host started.",
                        Result = unchecked((int)0x80004005),
                        UpdatedUtc = DateTime.UtcNow,
                    });
                    FileOperationStore.RemoveTransientArtifacts(request.Id);
                }
            }
            catch (Exception ex)
            {
                AppLog.Debug(ex, nameof(CleanupOrphanedRequests),
                    $"Could not reconcile operation request '{path}'.");
            }
        }
    }

    private static void MarkInterruptedOperationAsFailed(FileOperationState state)
    {
        state.Status = FileOperationStatus.Failed;
        state.Error = "The operation host exited before reporting completion.";
        state.Result = unchecked((int)0x80004005);
        state.UpdatedUtc = DateTime.UtcNow;
        FileOperationStore.WriteState(state);
        FileOperationStore.RemoveTransientArtifacts(state.Id);
    }

    private static void CleanupExpiredControlFiles(string directory, string searchPattern, DateTime cutoffUtc)
    {
        foreach (string path in Directory.EnumerateFiles(directory, searchPattern))
        {
            if (!IsExpired(path, cutoffUtc)) continue;
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out Guid id))
            {
                FileOperationState? state = FileOperationStore.TryReadState(FileOperationStore.StatePath(id));
                if (state is { IsTerminal: false } && IsOperationHostRunning(state.HostProcessId, state.UpdatedUtc))
                    continue;
                // An unreadable in-flight snapshot does not prove abandonment.
                if (state is null && (File.Exists(FileOperationStore.StatePath(id))
                    || File.Exists(FileOperationStore.RequestPath(id))))
                    continue;
            }
            FileOperationStore.TryDeleteFile(path);
        }
    }

    private static void CleanupExpiredFiles(string directory, string searchPattern, DateTime cutoffUtc)
    {
        foreach (string path in Directory.EnumerateFiles(directory, searchPattern))
            DeleteIfExpired(path, cutoffUtc);
    }

    private static void DeleteIfExpired(string path, DateTime cutoffUtc)
    {
        if (IsExpired(path, cutoffUtc))
            FileOperationStore.TryDeleteFile(path);
    }

    private static bool IsExpired(string path, DateTime cutoffUtc)
    {
        try
        {
            return File.GetLastWriteTimeUtc(path) <= cutoffUtc;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Debug(ex, nameof(IsExpired),
                $"Could not read the last-write time for operation artifact '{path}'.");
            return false;
        }
    }

    private async void PollTimer_Tick(object? sender, EventArgs e)
    {
        try
        {
            PublishPendingResults();
            await RefreshStatesAsync();
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (Exception ex) { AppLog.Warn(ex, nameof(RefreshStatesAsync), "Could not refresh file operation status."); }
    }

    internal Task RefreshStatesAsync()
    {
        lock (_gate)
        {
            if (_disposed) return Task.CompletedTask;
            if (!_refreshTask.IsCompleted) return _refreshTask;
            if (!_discoveryPending && _states.Count == 0 && DateTime.UtcNow < _nextArtifactCleanupUtc)
                return Task.CompletedTask;
            return _refreshTask = RefreshOnWorkerAsync(_pollingCancellation.Token,
                _uiContext ?? SynchronizationContext.Current);
        }
    }

    private async Task RefreshOnWorkerAsync(CancellationToken cancellationToken,
        SynchronizationContext? context)
    {
        PollResult result = await Task.Run(() => ReadStates(cancellationToken), cancellationToken).ConfigureAwait(false);
        if (_disposed) return;
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenRegistration registration = cancellationToken.Register(() => completed.TrySetCanceled(cancellationToken));
        void Publish()
        {
            try
            {
                if (!_disposed && _eventOwner is not { IsDisposed: true }) PublishResult(result);
                completed.TrySetResult();
            }
            catch (Exception ex) { completed.TrySetException(ex); }
        }
        _pendingPublications.Enqueue(Publish);
        try
        {
            // Dispatch through the live form, independently of an ambient
            // synchronization context left behind by a nested message loop.
            if (_eventOwner is { } owner)
            {
                if (owner.IsDisposed) PublishPendingResults();
                else if (owner.IsHandleCreated)
                {
                    if (owner.InvokeRequired) owner.BeginInvoke((Action)PublishPendingResults);
                    else PublishPendingResults();
                }
            }
            else if (context is not null) context.Post(_ => PublishPendingResults(), null);
            else PublishPendingResults();
        }
        catch (InvalidOperationException) when (_disposed || _eventOwner is { IsDisposed: true } or { IsHandleCreated: false })
        {
            // A hidden/restored form can briefly recreate its HWND. The next
            // timer tick publishes the queued result after that transition.
            if (_disposed) completed.TrySetCanceled(cancellationToken);
            else if (_eventOwner is { IsDisposed: true }) PublishPendingResults();
        }
        await completed.Task.ConfigureAwait(false);
    }

    private void PublishPendingResults()
    {
        if (_eventOwner is { IsDisposed: false } owner)
        {
            if (!owner.IsHandleCreated) return;
            if (owner.InvokeRequired)
            {
                owner.BeginInvoke((Action)PublishPendingResults);
                return;
            }
        }
        while (!_disposed && _pendingPublications.TryDequeue(out Action? publish)) publish();
    }

    private void PublishResult(PollResult result)
    {
        if (_disposed) return;
        foreach ((FileOperationRequest request, FileOperationState state) in result.Finished)
        {
            if (_disposed) return;
            OperationFinished?.Invoke(request, state);
        }
        if (_disposed) return;
        if (result.Changed) RaiseChanged();
        if (!_disposed && result.BecameIdle && ActiveCount == 0)
            OperationsBecameIdle?.Invoke(this, EventArgs.Empty);
    }

    private PollResult ReadStates(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool discovered;
        lock (_gate)
        {
            discovered = _discoveryPending;
            _discoveryPending = false;
        }
        if (discovered) DiscoverExistingOperations();
        cancellationToken.ThrowIfCancellationRequested();
        if (DateTime.UtcNow >= _nextArtifactCleanupUtc)
        {
            CleanupExpiredOperationArtifacts();
            _nextArtifactCleanupUtc = DateTime.UtcNow + ArtifactCleanupInterval;
        }

        bool wasActive;
        bool changed = discovered;
        var failures = new List<FileOperationState>();
        var warnings = new List<FileOperationState>();
        var shellCancellations = new List<FileOperationState>();
        var finishedRequests = new List<(FileOperationRequest Request, FileOperationState State)>();
        lock (_gate) wasActive = _states.Values.Any(state => !state.IsTerminal);

        Guid[] ids;
        lock (_gate) ids = _states.Keys.ToArray();
        foreach (Guid id in ids)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FileOperationState? state = _readState(
                FileOperationStore.StatePath(id));
            if (state == null)
            {
                lock (_gate)
                {
                    if (_states.TryGetValue(id, out FileOperationState? current))
                        state = Clone(current);
                }
                if (state == null)
                    continue;

                DateTime utcNow = DateTime.UtcNow;
                if (state.HostProcessId <= 0)
                {
                    if (!FileOperationStore.HasStartupAcknowledgementTimedOut(
                            state.CreatedUtc, utcNow))
                        continue;

                    state.Status = FileOperationStatus.Failed;
                    state.Error = "The operation host did not acknowledge the request before the startup timeout.";
                    state.Result = unchecked((int)0x80004005);
                    state.UpdatedUtc = utcNow;
                    try
                    {
                        if (!FileOperationStore.TryWriteInitialState(state))
                        {
                            state = _readState(
                                FileOperationStore.StatePath(id));
                            if (state == null)
                                continue;
                        }
                    }
                    catch (Exception ex) when (ex is IOException
                                               or UnauthorizedAccessException)
                    {
                        AppLog.Debug(ex, nameof(RefreshStatesAsync),
                            $"Could not persist the startup failure for operation {id:N}.");
                    }
                }
                else
                {
                    if (utcNow - state.UpdatedUtc <= TimeSpan.FromSeconds(3)
                        || IsOperationHostRunning(state.HostProcessId, state.UpdatedUtc))
                        continue;

                    state.Status = FileOperationStatus.Failed;
                    state.Error = "The operation host exited before starting the operation.";
                    state.Result = unchecked((int)0x80004005);
                    state.UpdatedUtc = utcNow;
                }
            }

            if (state == null)
                continue;

            if (!state.IsTerminal && state.HostProcessId > 0
                && DateTime.UtcNow - state.UpdatedUtc > TimeSpan.FromSeconds(3)
                && !IsOperationHostRunning(state.HostProcessId, state.UpdatedUtc))
            {
                state.Status = FileOperationStatus.Failed;
                state.Error = "The operation host exited before reporting completion.";
                state.Result = unchecked((int)0x80004005);
                state.UpdatedUtc = DateTime.UtcNow;
                try { FileOperationStore.WriteState(state); }
                catch (IOException ex)
                {
                    AppLog.Debug(ex, nameof(RefreshStatesAsync),
                        $"Could not persist the failed state for operation {state.Id:N}.");
                }
            }
            lock (_gate)
            {
                // Enqueue failure or disposal can remove ownership while the
                // worker is reading. An old result must not recreate that job.
                if (_disposed || !_states.TryGetValue(id, out FileOperationState? previous)) continue;
                if (previous.Status != state.Status
                    || previous.CompletedItems != state.CompletedItems
                    || previous.CurrentItem != state.CurrentItem
                    || previous.Warning != state.Warning)
                {
                    if (state.Status == FileOperationStatus.Failed
                        && previous?.Status != FileOperationStatus.Failed)
                        failures.Add(Clone(state));
                    if (state.Status == FileOperationStatus.Cancelled
                        && state.Result == FileOperationResultClassifier.CopyEngineUserCancelled
                        && previous?.Status != FileOperationStatus.Cancelled)
                        shellCancellations.Add(Clone(state));
                    if (!string.IsNullOrWhiteSpace(state.Warning)
                        && !string.Equals(previous?.Warning, state.Warning,
                            StringComparison.Ordinal))
                        warnings.Add(Clone(state));
                    _states[id] = state;
                    changed = true;
                }
            }

            if (state.IsTerminal)
            {
                FileOperationRequest? request;
                lock (_gate)
                {
                    _requests.TryGetValue(id, out request);
                    _requests.Remove(id);
                }
                // A failed or cancelled operation can leave partial changes,
                // even before its first item is counted as complete.
                if (request is not null)
                {
                    finishedRequests.Add((request, state));
                }
                FileOperationStore.RemoveTransientArtifacts(id);
                lock (_gate) _states.Remove(id);
            }
        }

        foreach (FileOperationState warning in warnings)
        {
            var exception = new InvalidOperationException(
                $"Operation {warning.Id:N}: {warning.Warning}");
            AppLog.Warn(exception, nameof(OperationManager),
                FileOperationPresentation.CreateCleanupWarningMessage(warning));
        }
        foreach (FileOperationState failure in failures)
            AppLog.Warn(null, nameof(OperationManager),
                FileOperationFailurePresentation.CreateLogMessage(failure));
        foreach (FileOperationState cancellation in shellCancellations)
        {
            string item = string.IsNullOrWhiteSpace(cancellation.CurrentItem)
                ? "the selected item"
                : $"'{cancellation.CurrentItem}'";
            AppLog.Warn(null, nameof(OperationManager),
                $"Windows cancelled deleting {item}. Check whether the item is in use or a Windows prompt was dismissed.");
        }

        bool isActive;
        lock (_gate) isActive = _states.Values.Any(state => !state.IsTerminal);
        Volatile.Write(ref _initialDiscoveryComplete, true);
        return new(changed, wasActive && !isActive, finishedRequests);
    }

    private sealed record PollResult(bool Changed, bool BecameIdle,
        IReadOnlyList<(FileOperationRequest Request, FileOperationState State)> Finished);

    private void RaiseChanged()
    {
        if (_eventOwner is { } owner)
        {
            if (_disposed || owner.IsDisposed) return;
            if (owner.InvokeRequired)
            {
                if (owner.IsHandleCreated)
                    owner.BeginInvoke((Action)(() => { if (!_disposed) OperationsChanged?.Invoke(this, EventArgs.Empty); }));
            }
            else OperationsChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (_uiContext != null && SynchronizationContext.Current != _uiContext)
        {
            _uiContext.Post(_ => OperationsChanged?.Invoke(this, EventArgs.Empty), null);
            return;
        }
        OperationsChanged?.Invoke(this, EventArgs.Empty);
    }

    private static bool IsOperationHostRunning(int processId, DateTime observedAliveUtc)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            if (process.HasExited) return false;
            // Windows recycles process ids. The host wrote the status being
            // checked, so a process that started after that write is a
            // different one and must not keep an abandoned operation alive.
            return observedAliveUtc == default
                || process.StartTime.ToUniversalTime() <= observedAliveUtc;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException
                                   or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static FileOperationState Clone(FileOperationState state) => new()
    {
        Id = state.Id,
        Kind = state.Kind,
        Status = state.Status,
        Phase = state.Phase,
        ScannedFiles = state.ScannedFiles,
        ScannedFolders = state.ScannedFolders,
        Conflicts = state.Conflicts,
        ConflictChoice = state.ConflictChoice,
        UsedFastCopy = state.UsedFastCopy,
        UsedFastMove = state.UsedFastMove,
        TotalItems = state.TotalItems,
        CompletedItems = state.CompletedItems,
        ProcessedItems = state.ProcessedItems,
        ItemCountIsComplete = state.ItemCountIsComplete,
        TotalWork = state.TotalWork,
        WorkCompleted = state.WorkCompleted,
        TotalBytes = state.TotalBytes,
        BytesCompleted = state.BytesCompleted,
        ByteProgressIsEstimated = state.ByteProgressIsEstimated,
        ProgressTimestampMilliseconds = state.ProgressTimestampMilliseconds,
        SourceDisplayName = state.SourceDisplayName,
        DestinationDisplayName = state.DestinationDisplayName,
        DestinationPath = state.DestinationPath,
        CurrentItem = state.CurrentItem,
        Error = state.Error,
        FailureStage = state.FailureStage,
        FailureExceptionType = state.FailureExceptionType,
        Warning = state.Warning,
        StateWriteRetries = state.StateWriteRetries,
        Result = state.Result,
        Aborted = state.Aborted,
        HostProcessId = state.HostProcessId,
        CreatedUtc = state.CreatedUtc,
        UpdatedUtc = state.UpdatedUtc,
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pollTimer.Stop();
        _pollTimer.Tick -= PollTimer_Tick;
        _pollTimer.Dispose();
        _pollingCancellation.Cancel();
        _pendingPublications.Clear();
        _pollingCancellation.Dispose();
        if (ReferenceEquals(Current, this)) Current = null;
    }
}
