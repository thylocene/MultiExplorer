using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MultiExplorer;

/// <summary>
/// Owns a dedicated STA thread that hosts a single native child window and pumps
/// its own message loop. The embedded <c>IExplorerBrowser</c> is created against
/// this window (see <see cref="ExplorerHost"/>).
///
/// Why this exists
/// ---------------
/// A native shell copy / move / delete initiated inside the hosted view runs a
/// nested modal message loop on the thread that owns the view's window. When the
/// browser was hosted directly on the application's UI thread, that nested loop
/// suspended the whole application until the operation finished or was cancelled.
///
/// By giving the browser its own thread and pump, the shell's nested loop blocks
/// only this thread; the application's UI thread keeps running and stays
/// responsive. All COM interaction with the browser is marshalled onto this
/// thread via <see cref="Invoke"/> so every call executes in the apartment that
/// owns the object.
/// </summary>
internal sealed class BrowserThread : IDisposable
{
    // A single shared window class for every browser-thread host window.
    private static readonly object _classLock = new();
    private static bool _classRegistered;
    private static readonly ConcurrentDictionary<IntPtr, BrowserThread> _hosts = new();
    private const string ClassName = "MultiExplorerBrowserHost";

    // Keep the WndProc delegate alive for the process lifetime so the thunk that
    // the class registration points at is never collected.
    private static NativeMethods.WndProcDelegate? _sharedWndProc;

    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly ConcurrentQueue<Action> _work = new();
    private readonly object _workGate = new();
    private readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _nativeCleanup = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _parentDetached = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Optional hook invoked on the browser thread for every message retrieved by
    /// the pump, before TranslateMessage/DispatchMessage. Return true to mark the
    /// message handled and skip default dispatch. This is how <see cref="ExplorerHost"/>
    /// intercepts shell keyboard/mouse input now that the shell windows live on this
    /// thread rather than the application UI thread.
    /// </summary>
    public Func<NativeMethods.MSG, bool>? MessageHook { get; set; }

    private IntPtr _hwnd;
    private uint   _threadId;
    private volatile bool _disposed;
    private Exception? _startupError;

    /// <summary>The native child window handle owned by the browser thread.</summary>
    public IntPtr Handle => _hwnd;

    /// <summary>The Win32 id of the STA thread that owns the host window.</summary>
    public uint ThreadId => _threadId;

    internal bool IsStopping => _disposed;
    internal Task ParentDetached => _parentDetached.Task;

    /// <summary>
    /// Starts the thread and creates the host window as a child of
    /// <paramref name="parent"/> with the given initial client size. Blocks until
    /// the window exists (or startup fails).
    /// </summary>
    public BrowserThread(IntPtr parent, int width, int height, bool initiallyVisible = true)
    {
        EnsureClassRegistered();

        _thread = new Thread(() => ThreadMain(width, height))
        {
            IsBackground = true,
            Name         = "MultiExplorer.BrowserThread",
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();

        _ready.Wait();
        if (_startupError != null)
            throw new InvalidOperationException(
                "Failed to start the browser host thread.", _startupError);

        // Creating a cross-thread child while the UI thread waits for _ready can
        // deadlock: CreateWindow sends synchronous parent notifications. Create
        // the window unparented on its STA first, then attach it after that STA's
        // message pump is available.
        int childStyle = (int)(NativeMethods.WS_CHILD
            | NativeMethods.WS_CLIPCHILDREN | NativeMethods.WS_CLIPSIBLINGS);
        if (initiallyVisible) childStyle |= (int)NativeMethods.WS_VISIBLE;
        NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_STYLE, childStyle);
        NativeMethods.SetParent(_hwnd, parent);
        NativeMethods.MoveWindow(_hwnd, 0, 0, Math.Max(1, width), Math.Max(1, height), true);
    }

    private static void EnsureClassRegistered()
    {
        lock (_classLock)
        {
            if (_classRegistered) return;

            _sharedWndProc = StaticWndProc;
            var wc = new NativeMethods.WNDCLASS
            {
                lpfnWndProc   = Marshal.GetFunctionPointerForDelegate(_sharedWndProc),
                hInstance     = NativeMethods.GetModuleHandleW(null),
                lpszClassName = ClassName,
            };
            if (NativeMethods.RegisterClassW(ref wc) == 0)
                throw new InvalidOperationException(
                    "RegisterClassW failed for the browser host window class.",
                    new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
            _classRegistered = true;
        }
    }

    private void ThreadMain(int width, int height)
    {
        try
        {
            // The browser thread must be an OLE-initialised STA: the shell view
            // creates windows and uses drag-drop, both of which require it.
            NativeMethods.OleInitialize(IntPtr.Zero);

            _threadId = NativeMethods.GetCurrentThreadId();

            _hwnd = NativeMethods.CreateWindowExW(
                0,
                ClassName,
                null,
                NativeMethods.WS_POPUP | NativeMethods.WS_CLIPCHILDREN | NativeMethods.WS_CLIPSIBLINGS,
                0, 0, Math.Max(1, width), Math.Max(1, height),
                IntPtr.Zero, IntPtr.Zero, NativeMethods.GetModuleHandleW(null), IntPtr.Zero);

            if (_hwnd == IntPtr.Zero)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

            _hosts[_hwnd] = this;
        }
        catch (Exception ex)
        {
            _startupError = ex;
            _ready.Set();
            _exited.TrySetResult();
            return;
        }

        _ready.Set();

        // Classic pump. WM_APP_INVOKE wakes us to drain the work queue; WM_QUIT
        // (posted by Dispose via PostQuitMessage) ends the loop.
        using var scrolling = new SmoothWheelMessageFilter(registerWithApplication: false);
        while (NativeMethods.GetMessageW(out NativeMethods.MSG msg, IntPtr.Zero, 0, 0) > 0)
        {
            if (msg.message == NativeMethods.WM_APP_INVOKE)
            {
                DrainWork();
                continue;
            }

            if (_disposed && msg.message is >= 0x0100 and <= 0x0109 or >= 0x0200 and <= 0x020E
                or >= 0x00A0 and <= 0x00AD or >= 0x0240 and <= 0x024F)
                continue;

            var wheel = Message.Create(msg.hwnd, (int)msg.message, msg.wParam, msg.lParam);
            if (scrolling.PreFilterMessage(ref wheel)) continue;
            var hook = MessageHook;
            if (hook != null)
            {
                try { if (hook(msg)) continue; }
                catch (Exception ex) { AppLog.Debug(ex, nameof(BrowserThread), "Message hook threw."); }
            }

            NativeMethods.TranslateMessage(ref msg);
            NativeMethods.DispatchMessageW(ref msg);
        }

        // Drain any final queued work before tearing down the apartment.
        DrainWork(drainAll: true);

        DestroyHostWindow();
        // A native modal loop may have consumed WM_QUIT before the shutdown
        // marker ran. Once its host is gone the parent no longer depends on it.
        _nativeCleanup.TrySetResult();
        NativeMethods.OleUninitialize();
        _exited.TrySetResult();
    }

    internal void DestroyHostWindow()
    {
        if (NativeMethods.GetCurrentThreadId() != _threadId)
            throw new InvalidOperationException("The native host window must be destroyed on its owning STA.");
        IntPtr window = _hwnd;
        if (window == IntPtr.Zero) return;
        _hosts.TryRemove(new KeyValuePair<IntPtr, BrowserThread>(window, this));
        _hwnd = IntPtr.Zero;
        NativeMethods.DestroyWindow(window);
        _parentDetached.TrySetResult();
    }

    private void DetachHostWindow()
    {
        if (_hwnd != IntPtr.Zero)
        {
            NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_HIDE);
            NativeMethods.SetParent(_hwnd, IntPtr.Zero);
            NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_STYLE,
                unchecked((int)(NativeMethods.WS_POPUP | NativeMethods.WS_CLIPCHILDREN | NativeMethods.WS_CLIPSIBLINGS)));
            if (NativeMethods.GetParent(_hwnd) != IntPtr.Zero)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(),
                    "Could not detach the native browser before shutdown.");
        }
        _parentDetached.TrySetResult();
    }

    private void DrainWork(bool drainAll = false)
    {
        while (_work.TryDequeue(out Action? action))
        {
            try { action(); }
            catch (Exception ex) { AppLog.Debug(ex, nameof(BrowserThread), "Queued browser-thread work threw."); }
            // Let Shell messages produced by this command run before accepting
            // the next command; view-mode changes can rebuild their selection.
            if (!drainAll) break;
        }
    }

    /// <summary>
    /// Runs <paramref name="action"/> synchronously on the browser thread and
    /// returns once it has completed. Exceptions are propagated to the caller.
    /// If called from the browser thread itself, runs inline to avoid deadlock.
    /// </summary>
    public void Invoke(Action action)
    {
        if (_disposed) return;

        if (NativeMethods.GetCurrentThreadId() == _threadId)
        {
            action();
            return;
        }

        using var done = new ManualResetEventSlim(false);
        Exception? captured = null;
        _work.Enqueue(() =>
        {
            try { action(); }
            catch (Exception ex) { captured = ex; }
            finally { done.Set(); }
        });
        WakePump();
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            // Forced HWND destruction is synchronous. Keep its STA pumping COM
            // and window callbacks while the browser releases its native child;
            // a plain event wait can deadlock those callbacks against this UI.
            Marshal.ThrowExceptionForHR(NativeMethods.OleInitialize(IntPtr.Zero));
            try
            {
                IntPtr[] handles = [done.WaitHandle.SafeWaitHandle.DangerousGetHandle()];
                const uint dispatchPendingMessagesAndCalls = 4 | 8 | 16;
                Marshal.ThrowExceptionForHR(CoWaitForMultipleHandles(dispatchPendingMessagesAndCalls,
                    uint.MaxValue, 1, handles, out _));
            }
            finally { NativeMethods.OleUninitialize(); }
        }
        else done.Wait();

        if (captured != null)
            throw new System.Reflection.TargetInvocationException(captured);
    }

    /// <summary>Runs <paramref name="func"/> synchronously on the browser thread and returns its result.</summary>
    public T Invoke<T>(Func<T> func)
    {
        T result = default!;
        Invoke(() => { result = func(); });
        return result;
    }

    /// <summary>
    /// Runs <paramref name="action"/> on the browser thread without blocking the
    /// caller. Shell navigation can still be completing callbacks when it reports
    /// that a folder has loaded; awaiting asynchronously prevents a UI/browser
    /// cross-thread deadlock during that boundary.
    /// </summary>
    public async Task InvokeAsync(
        Action action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        cancellationToken.ThrowIfCancellationRequested();

        if (_disposed) return;
        if (NativeMethods.GetCurrentThreadId() == _threadId)
        {
            action();
            return;
        }

        var completion = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_workGate)
        {
            if (_disposed) return;
            _work.Enqueue(() =>
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    completion.TrySetCanceled(cancellationToken);
                    return;
                }

                try
                {
                    action();
                    completion.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    completion.TrySetException(ex);
                }
            });
            WakePump();
        }

        await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Queues work on the browser thread without waiting for it.  This is used
    /// for layout updates: if the shell is inside a modal drag/drop operation,
    /// resizing the WinForms surface must not make the UI thread wait for it.
    /// </summary>
    public void Post(Action action) => TryPost(action);

    internal bool TryPost(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (_workGate)
        {
            if (_disposed) return false;
            _work.Enqueue(action);
            WakePump();
            return true;
        }
    }

    private void WakePump()
    {
        // The parent HWND may already be gone during disposal. A thread message
        // still lets its STA release COM objects and stop when the current call ends.
        IntPtr window = _hwnd;
        // PostMessage(NULL, ...) targets the caller's queue, rather than failing.
        if (window == IntPtr.Zero
            || !NativeMethods.PostMessageW(window, NativeMethods.WM_APP_INVOKE, IntPtr.Zero, IntPtr.Zero))
            NativeMethods.PostThreadMessageW(_threadId, NativeMethods.WM_APP_INVOKE, IntPtr.Zero, IntPtr.Zero);
    }

    internal Task ShutdownAsync(Action? cleanup = null, bool detachFromParent = false)
    {
        Action? stopInline = null;
        lock (_workGate)
        {
            if (_disposed) return _nativeCleanup.Task;
            _disposed = true;
            MessageHook = null;
            Action stop = () =>
            {
                try
                {
                    // Detach on its owning STA before calling Shell teardown:
                    // notification deregistration can wait on Windows Explorer.
                    // The UI parent can then close without destroying a busy child.
                    if (detachFromParent) DetachHostWindow();
                    cleanup?.Invoke();
                    if (detachFromParent)
                    {
                        // Application exit: the host is already hidden and has no
                        // parent. Destroying it would close the Shell view's windows,
                        // which unregister change notifications with a synchronous
                        // SendMessage to a window outside this process and can wait
                        // for many seconds. Keep this background STA pumping instead
                        // (so cross-apartment calls made during exit are answered);
                        // FinishDetachedShutdown destroys the host later.
                        _detachedHostAlive = true;
                        _nativeCleanup.TrySetResult();
                        return;
                    }
                    DestroyHostWindow();
                    // The parent can now be disposed or recreated. OLE apartment
                    // rundown may continue independently after all owned UI and
                    // browser state has been released.
                    _nativeCleanup.TrySetResult();
                }
                catch (Exception ex)
                {
                    _parentDetached.TrySetException(ex);
                    _nativeCleanup.TrySetException(ex);
                    throw;
                }
                finally
                {
                    if (!detachFromParent || !_nativeCleanup.Task.IsCompletedSuccessfully)
                        NativeMethods.PostThreadMessageW(_threadId, NativeMethods.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
                }
            };
            // Once the host HWND is gone an OLE modal loop may ignore thread
            // messages. Complete teardown inline when already on its owning STA.
            if (NativeMethods.GetCurrentThreadId() == _threadId) stopInline = stop;
            else
            {
                _work.Enqueue(stop);
                WakePump();
            }
            _ready.Dispose();
        }
        stopInline?.Invoke();
        return _nativeCleanup.Task;
    }

    public void Dispose() => _ = ShutdownAsync();

    private bool _detachedHostAlive;

    /// <summary>
    /// Completes a shutdown that left its hidden host window alive (see
    /// <see cref="ShutdownAsync"/> with <c>detachFromParent</c>): destroys the host
    /// and ends the thread. Call once nothing on the UI thread can wait on this
    /// STA any more. Does not wait; the Shell's change-notification
    /// deregistration may take seconds on this background thread.
    /// </summary>
    internal void FinishDetachedShutdown()
    {
        lock (_workGate)
        {
            // Queued after the shutdown work item, so this sees its outcome.
            _work.Enqueue(() =>
            {
                if (!_detachedHostAlive) return;
                _detachedHostAlive = false;
                try { DestroyHostWindow(); }
                catch (Exception ex) { AppLog.Debug(ex, nameof(FinishDetachedShutdown), "Could not destroy the detached browser host."); }
                finally { NativeMethods.PostThreadMessageW(_threadId, NativeMethods.WM_QUIT, IntPtr.Zero, IntPtr.Zero); }
            });
            WakePump();
        }
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoWaitForMultipleHandles(uint flags, uint timeout, uint count,
        IntPtr[] handles, out uint index);

    // ── Shared WndProc ──────────────────────────────────────────────────────────
    // The host window is a plain child container; the browser paints over it and
    // handles input itself. We only need default processing here.
    private static IntPtr StaticWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        // OLE drag/drop replaces the outer pump with a nested modal loop. That
        // loop still dispatches messages to this HWND, so drain queued work here
        // as well; otherwise a synchronous query from the UI thread would wait
        // until the entire file operation completed.
        if (msg == NativeMethods.WM_APP_INVOKE && _hosts.TryGetValue(hWnd, out BrowserThread? host))
        {
            host.DrainWork();
            return IntPtr.Zero;
        }

        return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
    }
}
