using System.Runtime.InteropServices;
using System.Text;

namespace MultiExplorer;

/// <summary>Preserves Shell folders that have no filesystem directory.</summary>
internal static class ShellLocation
{
    internal const string RecycleBin = "::{645FF040-5081-101B-9F08-00AA002F954E}";

    internal static bool IsVirtualFolder(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.Length >= 40 && path.StartsWith("::{", StringComparison.Ordinal)
            && Guid.TryParse(path.AsSpan(2, 38), out _)
            && (path.Length == 40 || path[40] == '\\');
    }

    internal static string GetDisplayName(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.Equals(RecycleBin, StringComparison.OrdinalIgnoreCase) ? "Recycle Bin" : path;
    }

    internal static string? GetPath(IntPtr pidl)
    {
        if (pidl == IntPtr.Zero) return null;
        var buffer = new StringBuilder(32768);
        if (NativeMethods.SHGetPathFromIDList(pidl, buffer) && buffer.Length > 0)
            return buffer.ToString();

        int result = NativeMethods.SHGetNameFromIDList(pidl,
            0x80028000 /* SIGDN_DESKTOPABSOLUTEPARSING */, out IntPtr name);
        try
        {
            return result >= 0 && name != IntPtr.Zero
                ? Marshal.PtrToStringUni(name) : null;
        }
        finally { NativeMethods.CoTaskMemFree(name); }
    }
}
