namespace MultiExplorer;

internal static class FileClipboard
{
    private static readonly uint[] ShellFormats =
    [
        NativeMethods.RegisterClipboardFormatW("Shell IDList Array"),
        NativeMethods.RegisterClipboardFormatW("FileGroupDescriptorW"),
        NativeMethods.RegisterClipboardFormatW("FileGroupDescriptor"),
    ];

    // Inspect advertised formats without opening the clipboard or asking an
    // external application to render its data on the UI thread.
    internal static bool ContainsFiles =>
        NativeMethods.IsClipboardFormatAvailable(15) // CF_HDROP
        || ShellFormats.Any(format => format != 0
            && NativeMethods.IsClipboardFormatAvailable(format));
}
