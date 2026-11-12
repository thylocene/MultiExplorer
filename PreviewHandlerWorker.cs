using System.Runtime.InteropServices;

namespace MultiExplorer;

/// <summary>
/// Owns preview COM objects on one pumped STA. No caller waits synchronously for
/// a third-party handler, including during resize, cancellation, or disposal.
/// </summary>
internal sealed class PreviewHandlerWorker : IDisposable
{
    private readonly IPreviewHandlerFactory _factory;
    private readonly TaskCompletionSource<Control> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _boundsGate = new();
    private NativeMethods.IPreviewHandler? _handler;
    private NativeMethods.RECT _bounds;
    private bool _resizeQueued;
    private int _disposed;
    private readonly object _workGate = new();
    private readonly LinkedList<Action> _work = [];
    private bool _clearQueued;
    private int _failed;

    internal PreviewHandlerWorker(IPreviewHandlerFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
        var thread = new Thread(Run) { IsBackground = true, Name = "MultiExplorer.Preview" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    internal Task Completion => _stopped.Task;
    internal bool HasFailed => Volatile.Read(ref _failed) != 0;

    private void Run()
    {
        bool oleInitialized = false;
        try
        {
            Marshal.ThrowExceptionForHR(NativeMethods.OleInitialize(IntPtr.Zero));
            oleInitialized = true;
            using var dispatcher = new Control();
            _ = dispatcher.Handle;
            _ready.TrySetResult(dispatcher);
            Application.Run();
        }
        catch (Exception ex)
        {
            _ready.TrySetException(ex);
            AppLog.Warn(ex, nameof(PreviewHandlerWorker), "The preview thread failed.");
        }
        finally
        {
            ReleaseHandler();
            if (oleInitialized) NativeMethods.OleUninitialize();
            _stopped.TrySetResult();
        }
    }

    internal Task<bool> ShowAsync(string path, IntPtr parent, NativeMethods.RECT bounds,
        Color background, Color foreground, CancellationToken token) => InvokeAsync(() =>
    {
        ReleaseHandler();
        Volatile.Write(ref _failed, 0);
        token.ThrowIfCancellationRequested();
        // Includes metadata, registry lookup, stream initialization and COM activation.
        if (!File.Exists(path)) return false;
        NativeMethods.IPreviewHandler? pending = null;
        try
        {
            pending = _factory.Create(path);
            token.ThrowIfCancellationRequested();
            if (pending is null) return false;
            Marshal.ThrowExceptionForHR(pending.SetWindow(parent, ref bounds));
            token.ThrowIfCancellationRequested();
            Marshal.ThrowExceptionForHR(pending.SetRect(ref bounds));
            ApplyVisuals(pending, background, foreground);
            token.ThrowIfCancellationRequested();
            Marshal.ThrowExceptionForHR(pending.DoPreview());
            token.ThrowIfCancellationRequested();
            ThemeManager.ApplyNativeWindow(parent);
            ApplyVisuals(pending, background, foreground);
            _handler = pending;
            pending = null;
            return true;
        }
        finally { Release(pending); }
    }, token);

    internal Task ClearAsync()
    {
        lock (_workGate)
        {
            if (_clearQueued) return Task.CompletedTask;
            _clearQueued = true;
        }
        return InvokeAsync(() =>
        {
            lock (_workGate) _clearQueued = false;
            ReleaseHandler();
            return true;
        }, CancellationToken.None);
    }

    internal void Resize(NativeMethods.RECT bounds)
    {
        lock (_boundsGate)
        {
            _bounds = bounds;
            if (_resizeQueued || Volatile.Read(ref _disposed) != 0) return;
            _resizeQueued = true;
        }
        _ = ResizeAsync();
    }

    private async Task ResizeAsync()
    {
        try
        {
            await InvokeAsync(() =>
            {
                NativeMethods.RECT bounds;
                lock (_boundsGate) { bounds = _bounds; _resizeQueued = false; }
                try
                {
                    if (_handler is { } handler) Marshal.ThrowExceptionForHR(handler.SetRect(ref bounds));
                }
                catch
                {
                    ReleaseHandler();
                    Volatile.Write(ref _failed, 1);
                    throw;
                }
                return true;
            }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            lock (_boundsGate) _resizeQueued = false;
            AppLog.Debug(ex, nameof(PreviewHandlerWorker), "Could not resize the preview.");
        }
    }

    private async Task<T> InvokeAsync<T>(Func<T> action, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var node = new LinkedListNode<Action>(() =>
        {
            try
            {
                token.ThrowIfCancellationRequested();
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                done.TrySetResult(action());
            }
            catch (OperationCanceledException) { done.TrySetCanceled(token); }
            catch (Exception ex) { done.TrySetException(ex); }
        });
        lock (_workGate) _work.AddLast(node);
        // Remove superseded requests even while another handler is blocked.
        // Cancellation must release queued file paths and closures immediately.
        using CancellationTokenRegistration registration = token.Register(() =>
        {
            lock (_workGate)
                if (node.List is not null) _work.Remove(node);
            done.TrySetCanceled(token);
        });
        try
        {
            Control dispatcher = await _ready.Task.WaitAsync(token).ConfigureAwait(false);
            dispatcher.BeginInvoke((MethodInvoker)DrainWork);
            // Cancelling a pane's await releases its controls even if a COM server is
            // slow to return. The worker still owns and eventually releases that COM object.
            return await done.Task.WaitAsync(token).ConfigureAwait(false);
        }
        finally
        {
            // Startup/dispatcher failures must not retain pending paths or closures.
            lock (_workGate)
                if (node.List is not null) _work.Remove(node);
        }
    }

    private void DrainWork()
    {
        while (true)
        {
            Action action;
            lock (_workGate)
            {
                if (_work.First is not { } first) return;
                action = first.Value;
                _work.RemoveFirst();
            }
            action();
        }
    }

    private static void ApplyVisuals(NativeMethods.IPreviewHandler handler, Color background, Color foreground)
    {
        if (handler is not NativeMethods.IPreviewHandlerVisuals visuals) return;
        try
        {
            Marshal.ThrowExceptionForHR(visuals.SetBackgroundColor(ColorTranslator.ToWin32(background)));
            Marshal.ThrowExceptionForHR(visuals.SetTextColor(ColorTranslator.ToWin32(foreground)));
        }
        catch (COMException ex)
        {
            AppLog.Debug(ex, nameof(PreviewHandlerWorker), "The preview handler did not accept host colours.");
        }
    }

    private void ReleaseHandler()
    {
        var handler = _handler;
        _handler = null;
        Release(handler);
    }

    private static void Release(NativeMethods.IPreviewHandler? handler)
    {
        if (handler is null) return;
        try { Marshal.ThrowExceptionForHR(handler.Unload()); }
        catch (Exception ex) { AppLog.Debug(ex, nameof(PreviewHandlerWorker), "Preview unload failed."); }
        try
        {
            if (handler is IDisposable disposable) disposable.Dispose();
            else if (Marshal.IsComObject(handler)) Marshal.ReleaseComObject(handler);
        }
        catch (Exception ex) { AppLog.Debug(ex, nameof(PreviewHandlerWorker), "Preview release failed."); }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _ = StopAsync();
    }

    private async Task StopAsync()
    {
        try
        {
            Control dispatcher = await _ready.Task.ConfigureAwait(false);
            dispatcher.BeginInvoke((MethodInvoker)(() => { DrainWork(); Application.ExitThread(); }));
        }
        catch (Exception ex)
        {
            AppLog.Debug(ex, nameof(PreviewHandlerWorker), "The preview thread already stopped.");
        }
    }
}
