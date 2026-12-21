using System.Runtime.InteropServices;

namespace MultiExplorer;

internal static partial class ThemeManager
{
    /// <summary>Call before the first HWND is created, then again for live changes.</summary>
    internal static void SetCurrent(ApplicationTheme theme)
    {
        RefreshSystemPalette();
        Current = theme;
        NativeDarkMode.SetPreferredMode(IsDark);
    }


    // Shared with the operation host so its windows use the same native theme.
    internal static void ApplyDialogWindowTheme(IntPtr handle, bool topLevel)
    {
        NativeDarkMode.AllowForWindow(handle, IsDark);
        if (topLevel)
        {
            int dark = IsDark ? 1 : 0;
            if (DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int)) != 0)
                DwmSetWindowAttribute(handle, 19, ref dark, sizeof(int));
        }
        SetDialogWindowTheme(handle, IsDark ? "DarkMode_Explorer" : "Explorer", null);
        if (Control.FromHandle(handle) is TextBoxBase or ListBox or ScrollableControl { AutoScroll: true })
            NativeTextScrollBars.Attach(handle);
    }

    internal static void ApplyLightViewerWindowTheme(IntPtr handle)
    {
        NativeDarkMode.AllowForWindow(handle, false);
        int light = 0;
        if (DwmSetWindowAttribute(handle, 20, ref light, sizeof(int)) != 0)
            DwmSetWindowAttribute(handle, 19, ref light, sizeof(int));
        SetDialogWindowTheme(handle, "Explorer", null);
    }

    static partial void ReportNativeThemeWarning(Exception exception, string message);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);

    [DllImport("uxtheme.dll", EntryPoint = "SetWindowTheme", CharSet = CharSet.Unicode)]
    private static extern int SetDialogWindowTheme(IntPtr handle, string theme, string? subIdList);

    private static class NativeDarkMode
    {
        private static int _preferredModeWarningReported;
        private static int _windowModeWarningReported;

        internal static void SetPreferredMode(bool dark)
        {
            try
            {
                SetPreferredAppMode(dark ? 2 : 3); // ForceDark / ForceLight
                FlushMenuThemes();
            }
            catch (Exception ex) when (ex is EntryPointNotFoundException
                                       or DllNotFoundException)
            {
                ReportOnce(ref _preferredModeWarningReported, ex,
                    "Windows dark-mode integration is unavailable. Some native "
                    + "menus may not match the selected theme. See app.log for details.");
            }
        }

        internal static void AllowForWindow(IntPtr hwnd, bool dark)
        {
            try { AllowDarkModeForWindow(hwnd, dark); }
            catch (Exception ex) when (ex is EntryPointNotFoundException
                                       or DllNotFoundException)
            {
                ReportOnce(ref _windowModeWarningReported, ex,
                    "Windows could not apply the selected theme to a native window. "
                    + "See app.log for details.");
            }
        }

        private static void ReportOnce(
            ref int warningReported, Exception exception, string message)
        {
            if (Interlocked.Exchange(ref warningReported, 1) == 0)
                ReportNativeThemeWarning(exception, message);
        }

        [DllImport("uxtheme.dll", EntryPoint = "#135")]
        private static extern int SetPreferredAppMode(int appMode);

        [DllImport("uxtheme.dll", EntryPoint = "#133")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AllowDarkModeForWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool allow);

        [DllImport("uxtheme.dll", EntryPoint = "#136")]
        private static extern void FlushMenuThemes();
    }
}
