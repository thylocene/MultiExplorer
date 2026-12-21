using System.Runtime.InteropServices;

namespace MultiExplorer;

// Keep independent operation windows above their application without entering
// the desktop's topmost band or tying their lifetime to the main window.
internal static class OperationWindowOrder
{
    private const uint PositionFlags = 0x0001 | 0x0002 | 0x0010 | 0x0200;
    private const uint GwHwndPrev = 3;
    private const int GwlExStyle = -20;
    private const int WsExTopMost = 0x00000008;

    internal static IntPtr FindOwner(OperationWindowPlacement? placement)
    {
        if (placement is not { OwnerWindowHandle: not 0, OwnerProcessId: > 0 })
            return IntPtr.Zero;

        IntPtr owner = new(placement.OwnerWindowHandle);
        GetWindowThreadProcessId(owner, out uint processId);
        return processId == (uint)placement.OwnerProcessId ? owner : IntPtr.Zero;
    }

    internal static bool KeepAbove(IntPtr window, IntPtr owner, bool positionInitially = false)
    {
        if (IsTopMost(window)
            && !SetWindowPos(window, new IntPtr(-2), 0, 0, 0, 0, PositionFlags))
            return false;

        if (owner == IntPtr.Zero || owner == window || !IsWindowVisible(owner) || IsIconic(owner))
            return true;

        if (!positionInitially)
        {
            // Preserve any unrelated applications already above the operation.
            for (IntPtr above = GetWindow(owner, GwHwndPrev);
                 above != IntPtr.Zero; above = GetWindow(above, GwHwndPrev))
            {
                if (above == window) return true;
            }
        }

        IntPtr insertAfter = GetWindow(owner, GwHwndPrev);
        if (insertAfter == window) return true;
        if (insertAfter == IntPtr.Zero || IsTopMost(insertAfter))
            insertAfter = IntPtr.Zero; // HWND_TOP: the top of the normal window band.
        return SetWindowPos(window, insertAfter, 0, 0, 0, 0, PositionFlags);
    }

    internal static bool KeepBelow(IntPtr window, IntPtr popup)
    {
        for (IntPtr above = GetWindow(window, GwHwndPrev);
             above != IntPtr.Zero; above = GetWindow(above, GwHwndPrev))
        {
            if (above == popup) return true;
        }
        return SetWindowPos(window, popup, 0, 0, 0, 0, PositionFlags);
    }

    private static bool IsTopMost(IntPtr window) =>
        (GetWindowLong(window, GwlExStyle) & WsExTopMost) != 0;

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter,
        int x, int y, int width, int height, uint flags);
}
