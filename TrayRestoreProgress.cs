namespace MultiExplorer;

/// <summary>A cancellable restore indicator isolated from the Shell's input queues.</summary>
internal sealed class TrayRestoreProgress : IDisposable
{
    private readonly CancellationTokenSource _closed = new();
    private IntPtr _window;
    internal IntPtr WindowHandle => Volatile.Read(ref _window);
    internal Task Completion => _completed.Task;
    private readonly TaskCompletionSource _completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _disposed;

    internal TrayRestoreProgress(IntPtr previousForeground, Action cancelRestore)
    {
        ArgumentNullException.ThrowIfNull(cancelRestore);
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new TrayRestoreProgressForm(
                    NativeMethods.GetForegroundWindow() == previousForeground);
                form.Shown += (_, _) =>
                {
                    Volatile.Write(ref _window, form.Handle);
                    if (_closed.IsCancellationRequested) form.Close();
                };
                using CancellationTokenRegistration registration = _closed.Token.Register(() =>
                {
                    if (!form.IsHandleCreated) return;
                    try { form.BeginInvoke((Action)form.Close); }
                    catch (InvalidOperationException ex)
                    { AppLog.Debug(ex, nameof(TrayRestoreProgress), "The restore indicator already closed."); }
                });
                Application.Run(form);
                if (!_closed.IsCancellationRequested) cancelRestore();
            }
            catch (Exception ex)
            { AppLog.Debug(ex, nameof(TrayRestoreProgress), "Could not display the restore indicator."); }
            finally
            {
                Volatile.Write(ref _window, IntPtr.Zero);
                _completed.TrySetResult();
            }
        }) { IsBackground = true, Name = "MultiExplorer restore indicator" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _closed.Cancel();
        _ = DisposeCancellationAsync();
    }

    private async Task DisposeCancellationAsync()
    {
        await Completion.ConfigureAwait(false);
        _closed.Dispose();
    }
}
