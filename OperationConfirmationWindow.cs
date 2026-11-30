using System.ComponentModel;
using System.Runtime.InteropServices;

namespace MultiExplorer;

// HWND properties are visible across the main application and operation host.
// Register for the handle's lifetime so closing or recreating a dialog cannot
// leave progress permanently suppressed.
internal static class OperationConfirmationWindow
{
    private const string PropertyName = "MultiExplorer.OperationConfirmation";

    internal static void Register(IntPtr window)
    {
        if (!SetProp(window, PropertyName, new IntPtr(1)))
            throw new Win32Exception(Marshal.GetLastWin32Error(),
                "Could not register the file operation confirmation window.");
    }

    internal static void Unregister(IntPtr window) => RemoveProp(window, PropertyName);

    internal static IntPtr FindVisible()
    {
        IntPtr confirmation = IntPtr.Zero;
        EnumWindows((window, _) =>
        {
            if (IsWindowVisible(window) && GetProp(window, PropertyName) != IntPtr.Zero)
                confirmation = window;
            // Keep the lowest confirmation in z-order so progress stays below
            // every confirmation when multiple application windows are open.
            return true;
        }, IntPtr.Zero);
        return confirmation;
    }

    private delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProp(IntPtr window, string name, IntPtr value);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr RemoveProp(IntPtr window, string name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetProp(IntPtr window, string name);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);
}
