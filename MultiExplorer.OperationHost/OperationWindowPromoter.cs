using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MultiExplorer;

/// <summary>
/// Keeps Shell operation prompts above their operation window without activating
/// them or covering unrelated applications.
/// </summary>
internal sealed class OperationWindowPromoter : IDisposable
{
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpShowWindow = 0x0040;
    private const uint PositionFlags = SwpNoSize | SwpNoMove
        | SwpNoActivate | SwpShowWindow;

    private readonly object _gate = new();
    private readonly HashSet<IntPtr> _promotedWindows = [];
    private readonly System.Threading.Timer _timer;
    private readonly OperationWindowPlacement? _placement;
    private readonly IntPtr _ownerWindow;
    private readonly uint _operationThreadId;
    private bool _disposed;
    private int _callbackActive;

    internal OperationWindowPromoter(OperationWindowPlacement? placement, IntPtr ownerWindow = default)
    {
        _placement = placement;
        _ownerWindow = ownerWindow;
        _operationThreadId = GetCurrentThreadId();
        _timer = new System.Threading.Timer(
            static state => ((OperationWindowPromoter)state!).Poll(),
            this, TimeSpan.Zero, TimeSpan.FromMilliseconds(75));
    }

    private void Poll()
    {
        if (Interlocked.Exchange(ref _callbackActive, 1) != 0) return;

        try
        {
            lock (_gate)
            {
                if (_disposed) return;

                foreach (IntPtr window in _promotedWindows
                             .Where(static window => !IsWindow(window))
                             .ToArray())
                    _promotedWindows.Remove(window);

                EnumWindows((window, _) =>
                {
                    uint windowThreadId = GetWindowThreadProcessId(window, out uint processId);
                    if (processId != (uint)Environment.ProcessId
                        || windowThreadId != _operationThreadId
                        || !IsWindowVisible(window))
                        return true;

                    bool wasPromoted = _promotedWindows.Contains(window);
                    if (PromoteAndPosition(window, reposition: !wasPromoted))
                        _promotedWindows.Add(window);

                    return true;
                }, IntPtr.Zero);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Could not promote an operation window: {ex}");
        }
        finally
        {
            Volatile.Write(ref _callbackActive, 0);
        }
    }

    private bool PromoteAndPosition(IntPtr window, bool reposition)
    {
        uint flags = PositionFlags;
        int x = 0;
        int y = 0;
        if (reposition
            && _placement is not null
            && GetWindowRect(window, out WindowRectangle bounds)
            && _placement.TryCalculateLocation(
                bounds.Right - bounds.Left,
                bounds.Bottom - bounds.Top,
                out x,
                out y))
        {
            flags &= ~SwpNoMove;
        }

        if ((flags & SwpNoMove) == 0
            && !SetWindowPos(window, IntPtr.Zero, x, y, 0, 0, flags | SwpNoZOrder))
            return false;
        IntPtr owner = _ownerWindow != IntPtr.Zero && IsWindow(_ownerWindow)
            ? _ownerWindow : OperationWindowOrder.FindOwner(_placement);
        bool aboveMain = OperationWindowOrder.KeepAbove(window,
            OperationWindowOrder.FindOwner(_placement), positionInitially: reposition);
        return OperationWindowOrder.KeepAbove(window, owner) && aboveMain;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;

            _disposed = true;
            _timer.Dispose();
            _promotedWindows.Clear();
        }
    }

    private delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRectangle
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsCallback callback,
        IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window,
        out uint processId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window,
        out WindowRectangle rectangle);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window,
        IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
