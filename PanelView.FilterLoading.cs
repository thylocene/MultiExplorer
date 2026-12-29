namespace MultiExplorer;

public sealed partial class PanelView
{
    private int _filterLoadSequence;

    [System.Diagnostics.Conditional("DEBUG")]
    private static void TraceFilterLoad(int request, string folder, string query, string stage, int count = -1) =>
        AppLog.Debug(null, "FilterLoad",
            $"Request {request}: {stage}; folder=\"{folder}\"; query=\"{query}\"; count={count}.");

    private Task RunFilterUiAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (IsDisposed || Disposing || !IsHandleCreated) return Task.CompletedTask;
        if (!InvokeRequired)
        {
            action();
            return Task.CompletedTask;
        }

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            BeginInvoke((MethodInvoker)(() =>
            {
                try
                {
                    if (!IsDisposed && !Disposing) action();
                    completion.TrySetResult();
                }
                catch (Exception ex) { completion.TrySetException(ex); }
            }));
        }
        catch (InvalidOperationException ex)
        {
            AppLog.Debug(ex, nameof(RunFilterUiAsync), "The filter panel closed before its update could be posted.");
            completion.TrySetResult();
        }
        return completion.Task;
    }
}
