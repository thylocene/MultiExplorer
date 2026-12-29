// GPL-3.0-or-later. Hosts renderer content inside MultiExplorer's WinForms window.
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using QuickLook.Common.Plugin;

namespace MultiExplorer.ViewerHost;

internal sealed class PreviewContentWindow : Window
{
    private readonly IntPtr _parent;
    private int _width;
    private int _height;
    internal ContextObject Context { get; }
    internal IntPtr NativeHandle => new WindowInteropHelper(this).Handle;

    internal PreviewContentWindow(IntPtr parent, int width, int height, bool dark)
    {
        _parent = parent;
        _width = Math.Max(1, width);
        _height = Math.Max(1, height);
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        double scale = Math.Max(1, GetDpiForWindow(parent)) / 96d;
        Width = _width / scale;
        Height = _height / scale;
        Left = 0;
        Top = 0;
        Context = new ContextObject { Source = this };
        var content = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        content.SetBinding(ContentControl.ContentProperty, new Binding(nameof(ContextObject.ViewerContent)) { Source = Context });
        Content = content;
        ApplyTheme(dark);
        SourceInitialized += (_, _) => Attach();
    }

    private void Attach()
    {
        IntPtr handle = NativeHandle;
        int style = GetWindowLong(handle, -16);
        SetWindowLong(handle, -16, (style & ~unchecked((int)0x80C40000)) | 0x40000000);
        SetParent(handle, _parent);
        if (GetParent(handle) != _parent)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Could not attach the preview to MultiExplorer.");
        ResizeViewport(_width, _height);
    }

    internal void ResizeViewport(int width, int height)
    {
        _width = Math.Max(1, width);
        _height = Math.Max(1, height);
        if (NativeHandle != IntPtr.Zero && !MoveWindow(NativeHandle, 0, 0, _width, _height, true))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }

    internal void ApplyTheme(bool dark)
    {
        var background = new SolidColorBrush(dark ? Color.FromRgb(30, 35, 43) : Color.FromRgb(250, 250, 250));
        var foreground = new SolidColorBrush(dark ? Color.FromRgb(231, 236, 243) : Color.FromRgb(25, 25, 25));
        background.Freeze();
        foreground.Freeze();
        Background = background;
        Foreground = foreground;
        if (Context.Theme != (dark ? Themes.Dark : Themes.Light)) Context.Theme = dark ? Themes.Dark : Themes.Light;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr window, int index, int value);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool MoveWindow(IntPtr window, int x, int y, int width, int height, bool repaint);
}
