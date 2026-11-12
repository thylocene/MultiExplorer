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
    private bool _hasScanned;
    private bool _shutdownRequested;
    private bool _disposed;

    internal OperationBrokerContext(bool exitWhenIdle)
    {
        _exitWhenIdle = exitWhenIdle;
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

    private void OnRefreshTimerTick(object? sender, EventArgs e)
    {
        if (_shutdownRequested)
        {
            ExitThread();
            return;
        }

        ScanRequests();
        RefreshProgressWindow();

        if (_exitWhenIdle
            && _hasScanned
            && _activeOperations.Count == 0
            && !HasPendingRequests())
            ExitThread();
    }

    private void ScanRequests()
    {
        _hasScanned = true;
        try
        {
            Directory.CreateDirectory(FileOperationStore.DirectoryPath);
            foreach (string requestPath in Directory.EnumerateFiles(
                         FileOperationStore.DirectoryPath, "*.request.json"))
            {
                FileOperationRequest request;
                try
                {
                    request = FileOperationStore.ReadRequest(requestPath);
                }
                catch (Exception ex) when (ex is IOException
                                           or UnauthorizedAccessException
                                           or System.Text.Json.JsonException)
                {
                    Debug.WriteLine(
                        $"Could not read operation request '{requestPath}': {ex}");
                    continue;
                }

                if (_activeOperations.ContainsKey(request.Id))
                    continue;

                FileOperationState? previousState = FileOperationStore.TryReadState(
                    FileOperationStore.StatePath(request.Id));
                if (previousState != null)
                {
                    if (previousState.IsTerminal)
                    {
                        FileOperationStore.RemoveTransientArtifacts(request.Id);
                    }
                    else
                    {
                        TryWriteFailure(request, new InvalidOperationException(
                            "The previous operation host stopped before completing the operation."));
                    }
                    continue;
                }

                if (FileOperationStore.HasStartupAcknowledgementTimedOut(
                        request.CreatedUtc, DateTime.UtcNow))
                {
                    TryWriteFailure(request, new TimeoutException(
                        "The file-operation request expired before an operation host acknowledged it."));
                    continue;
                }

                FileOperationState queuedState = CreateQueuedState(request);
                if (!FileOperationStore.TryWriteInitialState(queuedState))
                    continue;

                if (ThemeManager.Current != request.Theme)
                {
                    ThemeManager.SetCurrent(request.Theme);
                    _progressForm.ApplyTheme();
                }
                _activeOperations.Add(request.Id, new OperationWorker(
                    request, ExecuteOperationAsync(request, _progressForm), Stopwatch.GetTimestamp()));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Could not scan operation requests: {ex}");
        }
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
                FileOperationStore.RemoveTransientArtifacts(request.Id);
        }
        catch (Exception ex)
        {
            TryWriteFailure(request, ex, stage);
        }
    }

    private void RefreshProgressWindow()
    {
        var visibleStates = new List<FileOperationState>(_activeOperations.Count);
        var failures = new List<(FileOperationRequest Request, FileOperationState State)>();
        foreach ((Guid id, OperationWorker worker) in _activeOperations.ToArray())
        {
            FileOperationState? state = FileOperationStore.TryReadState(
                FileOperationStore.StatePath(id));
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

            if (worker.Task.IsCompleted)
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

    private static FileOperationState CreateQueuedState(FileOperationRequest request)
    {
        var state = new FileOperationState
        {
            Id = request.Id,
            Kind = request.Kind,
            Status = FileOperationStatus.Queued,
            TotalItems = request.Sources.Length,
            HostProcessId = Environment.ProcessId,
            CreatedUtc = request.CreatedUtc,
            UpdatedUtc = DateTime.UtcNow,
        };
        FileOperationPresentation.ApplyRequestContext(state, request);
        return state;
    }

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

    private static bool HasPendingRequests()
    {
        try
        {
            return Directory.Exists(FileOperationStore.DirectoryPath)
                && Directory.EnumerateFiles(
                    FileOperationStore.DirectoryPath, "*.request.json").Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Could not check pending operation requests: {ex}");
            return true;
        }
    }

    private static void TryWriteFailure(
        FileOperationRequest request, Exception exception,
        string? failureStage = null)
    {
        try
        {
            var state = new FileOperationState
            {
                Id = request.Id,
                Kind = request.Kind,
                Status = FileOperationStatus.Failed,
                TotalItems = request.Sources.Length,
                Error = exception.Message,
                FailureStage = failureStage,
                FailureExceptionType = exception.GetType().FullName,
                Result = exception.HResult,
                HostProcessId = Environment.ProcessId,
                CreatedUtc = request.CreatedUtc,
                UpdatedUtc = DateTime.UtcNow,
            };
            FileOperationPresentation.ApplyRequestContext(state, request);
            FileOperationStore.WriteState(state);
            FileOperationStore.RemoveTransientArtifacts(request.Id);
        }
        catch (Exception cleanupException)
        {
            Debug.WriteLine(
                $"Could not publish operation failure state: {cleanupException}");
        }
    }

    protected override void ExitThreadCore()
    {
        if (!_disposed)
        {
            _disposed = true;
            _refreshTimer.Stop();
            _refreshTimer.Dispose();
            _progressForm.CancellationRequested -= OnCancellationRequested;
            _progressForm.PauseRequested -= OnPauseRequested;
            _progressForm.ResumeRequested -= OnResumeRequested;
            _progressForm.ShutdownRequested -= OnShutdownRequested;
            _progressForm.Dispose();
        }

        base.ExitThreadCore();
    }

    private sealed record OperationWorker(
        FileOperationRequest Request, Task Task, long StartTimestamp);
}
