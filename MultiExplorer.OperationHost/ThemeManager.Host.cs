namespace MultiExplorer;

internal static partial class ThemeManager
{
    static partial void ReportNativeThemeWarning(Exception exception, string message)
        => System.Diagnostics.Trace.TraceWarning($"{message} {exception}");
}
