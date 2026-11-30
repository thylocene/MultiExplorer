using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MultiExplorer;

internal sealed class OperationBrokerContext : ApplicationContext
{
    private static readonly TimeSpan ProgressDisplayDelay = TimeSpan.FromSeconds(1);
    private readonly Dictionary<Guid, OperationWorker> _activeOperations = [];
    private readonly HashSet<Guid> _reportedFailures = [];
    private readonly OperationProgressForm _progressForm;
    private readonly System.Windows.Forms.Timer _refreshTimer;
    private readonly bool _exitWhenIdle;
    private readonly OperationBrokerPoller _poller;
    private readonly CancellationTokenSource _pollCancellation = new();
    private Task? _refreshTask;
    private bool _hasScanned;
    private bool _shutdownRequested;
    private bool _disposed;

    internal OperationBrokerContext(bool exitWhenIdle, OperationBrokerPoller? poller = null)
    {
        _exitWhenIdle = exitWhenIdle;
        _poller = poller ?? new OperationBrokerPoller();
        _progressForm = new OperationProgressForm();
        _progressForm.CancellationRequested += OnCancellationRequested;
        _progressForm.PauseRequested += OnPauseRequested;
        _progressForm.ResumeRequested += OnResumeRequested;
        _progressForm.ShutdownRequested += OnShutdownRequested;
        // Create a hidden top-level HWND immediately. WiX CloseApplication can
        // then deliver its session-shutdown messages even while the broker is idle
        // and the progress window has never been shown.
        _ = _progressForm.Handle;
        _refreshTimer = new System.Windows.Forms.Timer { Interval = 125 };
        _refreshTimer.Tick += OnRefreshTimerTick;
        _refreshTimer.Start();
    }

    private async void OnRefreshTimerTick(object? sender, EventArgs e)
    {
        try { await RefreshAsync(); }
        catch (OperationCanceledException) when (_disposed || _shutdownRequested) { Debug.WriteLine("Broker polling stopped."); }
        catch (Exception ex) { Debug.WriteLine($"Could not refresh operation progress: {ex}"); }
    }

    internal Task RefreshAsync()
    {
        if (_disposed) return Task.CompletedTask;
        if (_shutdownRequested)
        {
            ExitThread();
            return Task.CompletedTask;
        }
        if (_refreshTask is { IsCompleted: false }) return _refreshTask;
        HashSet<Guid> completedIds = _activeOperations
            .Where(static operation => operation.Value.Task.IsCompleted)
            .Select(static operation => operation.Key).ToHashSet();
        _refreshTask = PollAndPublishAsync(_activeOperations.Keys.ToHashSet(), completedIds, _pollCancellation.Token);
        return _refreshTask;
    }

    private async Task PollAndPublishAsync(IReadOnlySet<Guid> activeIds, IReadOnlySet<Guid> completedIds,
        CancellationToken cancellationToken)
    {
        OperationBrokerSnapshot result = await Task.Run(() => _poller.Read(activeIds, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (!_progressForm.InvokeRequired) { Publish(result, completedIds); return; }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _progressForm.BeginInvoke((MethodInvoker)(() =>
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Publish(result, completedIds);
                    completion.TrySetResult();
                }
                catch (Exception ex) { completion.TrySetException(ex); }
            }));
        }
        catch (InvalidOperationException) when (_disposed || cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return;
        }
        await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private void Publish(OperationBrokerSnapshot result, IReadOnlySet<Guid> completedIds)
    {
        if (_disposed || _shutdownRequested) return;
        _hasScanned = true;
        foreach (FileOperationRequest request in result.NewRequests)
        {
            if (_activeOperations.ContainsKey(request.Id)) continue;
            if (ThemeManager.Current != request.Theme)
            {
                ThemeManager.SetCurrent(request.Theme);
                _progressForm.ApplyTheme();
            }
            _activeOperations.Add(request.Id, new OperationWorker(
                request, ExecuteOperationAsync(request, _progressForm), Stopwatch.GetTimestamp()));
        }
        RefreshProgressWindow(result.States, completedIds);
        if (_exitWhenIdle && _hasScanned && _activeOperations.Count == 0 && !result.HasPendingRequests)
            ExitThread();
    }

    private static async Task ExecuteOperationAsync(
        FileOperationRequest request,
        IWin32Window ownerWindow)
    {
        // Register the worker before any cached/fast preparation can open a
        // modal dialog and re-enter the request timer. Otherwise that timer
        // can mistake this live operation for an abandoned request.
        await Task.Yield();
        string stage = "Prepare and execute file operation";
        try
        {
            FileOperationState state = await FileOperationRunner.ExecuteAsync(
                request,
                showNativeProgressDialog: false,
                ownerWindow);
            if (state.IsTerminal)
                await Task.Run(() => FileOperationStore.RemoveTransientArtifacts(request.Id));
        }
        catch (Exception ex)
        {
            await Task.Run(() => OperationBrokerPoller.WriteFailure(request, ex, stage));
        }
    }

    private void RefreshProgressWindow(IReadOnlyDictionary<Guid, FileOperationState?> states,
        IReadOnlySet<Guid> completedIds)
    {
        var visibleStates = new List<FileOperationState>(_activeOperations.Count);
        var failures = new List<(FileOperationRequest Request, FileOperationState State)>();
        foreach ((Guid id, OperationWorker worker) in _activeOperations.ToArray())
        {
            states.TryGetValue(id, out FileOperationState? state);
            // Time each worker independently, excluding broker startup. Quick
            // operations finish without creating progress rows or showing a
            // window; the file work itself is never delayed.
            bool showProgress = !worker.Task.IsCompleted
                && Stopwatch.GetElapsedTime(worker.StartTimestamp) >= ProgressDisplayDelay;
            if (state is { IsTerminal: false } && showProgress)
                visibleStates.Add(state);
            else if (state?.Status == FileOperationStatus.Failed
                     && _reportedFailures.Add(id))
                failures.Add((worker.Request, state));
            else if (state is null && showProgress)
                visibleStates.Add(CreateQueuedState(worker.Request));

            // A worker can finish after this poll read its state. Keep it until
            // a poll started after completion so its final state is presented.
            if (completedIds.Contains(id))
            {
                _activeOperations.Remove(id);
            }
        }

        OperationWindowPlacement? placement = _activeOperations.Values
            .Select(static worker => worker.Request)
            .Where(static request => request.WindowPlacement is not null)
            .OrderByDescending(static request => request.CreatedUtc)
            .Select(static request => request.WindowPlacement)
            .FirstOrDefault();
        foreach ((FileOperationRequest request, FileOperationState state) in failures)
            _progressForm.ShowFailure(request, state);
        _progressForm.UpdateOperations(visibleStates, placement);
    }

    private static FileOperationState CreateQueuedState(FileOperationRequest request) =>
        OperationBrokerPoller.CreateQueuedState(request);

    private void OnCancellationRequested(object? sender, Guid operationId)
    {
        try
        {
            FileOperationStore.RequestCancellation(operationId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Could not cancel operation {operationId:N}: {ex}");
        }
    }

    private static void OnPauseRequested(object? sender, Guid operationId)
    {
        try
        {
            FileOperationStore.RequestPause(operationId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Could not pause operation {operationId:N}: {ex}");
        }
    }

    private static void OnResumeRequested(object? sender, Guid operationId)
    {
        try
        {
            FileOperationStore.RequestResume(operationId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Could not resume operation {operationId:N}: {ex}");
        }
    }

    private void OnShutdownRequested(object? sender, EventArgs e)
    {
        if (_shutdownRequested) return;

        _shutdownRequested = true;
        foreach (Guid operationId in _activeOperations.Keys.ToArray())
        {
            try
            {
                FileOperationStore.RequestCancellation(operationId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine(
                    $"Could not cancel operation {operationId:N} during shutdown: {ex}");
            }
        }

        _progressForm.BeginInvoke((MethodInvoker)ExitThread);
    }

    protected override void ExitThreadCore()
    {
        DisposeResources();
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) DisposeResources();
        base.Dispose(disposing);
    }

    private void DisposeResources()
    {
        if (!_disposed)
        {
            _disposed = true;
            _pollCancellation.Cancel();
            _refreshTimer.Stop();
            _refreshTimer.Dispose();
            _progressForm.CancellationRequested -= OnCancellationRequested;
            _progressForm.PauseRequested -= OnPauseRequested;
            _progressForm.ResumeRequested -= OnResumeRequested;
            _progressForm.ShutdownRequested -= OnShutdownRequested;
            _progressForm.Dispose();
            _pollCancellation.Dispose();
        }

    }

    private sealed record OperationWorker(
        FileOperationRequest Request, Task Task, long StartTimestamp);
}
