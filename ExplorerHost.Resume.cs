using System.Runtime.InteropServices;

namespace MultiExplorer;

public sealed partial class ExplorerHost
{
    private int _shellFocusRequest;

    private void QueueShellFocus(BrowserThread thread)
    {
        IntPtr window = Handle;
        IntPtr expectedFocus = NativeMethods.GetFocus();
        IntPtr expectedForeground = NativeMethods.GetForegroundWindow();
        uint uiThread = NativeMethods.GetWindowThreadProcessId(window, out _);
        int request = Interlocked.Increment(ref _shellFocusRequest);
        thread.Post(() =>
        {
            if (request != Volatile.Read(ref _shellFocusRequest)
                || !ReferenceEquals(thread, _browserThread) || _browser is null
                || !NativeMethods.IsWindowVisible(window)
                || !StillOwnsFocus()) return;
            if (!ActivateShellView(takeFocus: true))
                PostToUi(() => { if (StillOwnsFocus()) Focus(); });
        });

        bool StillOwnsFocus()
        {
            var info = new GuiThreadFocus { Size = Marshal.SizeOf<GuiThreadFocus>() };
            return NativeMethods.GetForegroundWindow() == expectedForeground
                && GetGUIThreadInfo(uiThread, ref info) && info.Focus == expectedFocus;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadFocus
    {
        internal int Size, Flags;
        internal IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        internal NativeMethods.RECT CaretBounds;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadFocus info);
}
