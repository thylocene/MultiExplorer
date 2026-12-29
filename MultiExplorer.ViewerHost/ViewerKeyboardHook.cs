// GPL-3.0-or-later. Input is handled only while this helper owns the foreground window.
using System.Runtime.InteropServices;
using System.Windows.Input;

namespace MultiExplorer.ViewerHost;

internal sealed class ViewerKeyboardHook : IDisposable
{
    private delegate IntPtr KeyboardCallback(int code, IntPtr message, IntPtr data);
    private readonly KeyboardCallback _callback;
    private readonly Action _close;
    private readonly Func<IntPtr> _owner;
    private readonly uint _processId = GetCurrentProcessId();
    private IntPtr _hook;

    internal ViewerKeyboardHook(Action close, Func<IntPtr> owner)
    {
        _close = close ?? throw new ArgumentNullException(nameof(close));
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _callback = Filter;
        _hook = SetWindowsHookEx(13, _callback, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }

    private IntPtr Filter(int code, IntPtr message, IntPtr data)
    {
        if (code < 0) return CallNextHookEx(_hook, code, message, data);
        int key = Marshal.ReadInt32(data);
        if (!PreviewKeyboardPolicy.IsCloseKey(KeyInterop.KeyFromVirtualKey(key), ModifierKeys.None))
            return CallNextHookEx(_hook, code, message, data);
        IntPtr foreground = GetAncestor(GetForegroundWindow(), 2);
        GetWindowThreadProcessId(foreground, out uint process);
        if (process != _processId && foreground != _owner()) return CallNextHookEx(_hook, code, message, data);
        foreach (int modifier in new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C })
            if ((GetAsyncKeyState(modifier) & 0x8000) != 0) return CallNextHookEx(_hook, code, message, data);
        if (message == (IntPtr)0x0100)
        {
            _close();
            return (IntPtr)1;
        }
        return CallNextHookEx(_hook, code, message, data);
    }

    public void Dispose()
    {
        if (_hook == IntPtr.Zero) return;
        UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, KeyboardCallback callback, IntPtr module, uint threadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? module);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();
}
