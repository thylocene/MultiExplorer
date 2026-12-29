using System.Runtime.CompilerServices;

namespace MultiExplorer.Tests;

internal static class TestUiEnvironment
{
    // Match Program.RunUi before any parallel fixture initializes WinForms.
    // Otherwise Control.DeviceDpi depends on which test creates the first HWND.
    [ModuleInitializer]
    internal static void Initialize() => Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
}
