using System.Runtime.InteropServices;
using System.Text;

namespace MultiExplorer;

internal static class ArchiveWriterWorkingDirectory
{
    internal static string? Resolve(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string normalized = RemoveExtendedPrefix(Path.GetFullPath(path));
        // Win32 process startup still limits its current-directory string.
        if (normalized.Length < 259) return normalized;
        string extended = normalized.StartsWith(@"\\", StringComparison.Ordinal)
            ? @"\\?\UNC\" + normalized[2..] : @"\\?\" + normalized;
        var buffer = new StringBuilder(32768);
        uint length = GetShortPathName(extended, buffer, (uint)buffer.Capacity);
        if (length == 0 || length >= buffer.Capacity) return null;
        string shortPath = RemoveExtendedPrefix(buffer.ToString());
        return shortPath.Length < 259 ? shortPath : null;
    }

    private static string RemoveExtendedPrefix(string path) => path switch
    {
        _ when path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) => @"\\" + path[8..],
        _ when path.StartsWith(@"\\?\", StringComparison.Ordinal) => path[4..],
        _ => path,
    };

    [DllImport("kernel32.dll", EntryPoint = "GetShortPathNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetShortPathName(string longPath, StringBuilder shortPath, uint capacity);
}
