using System.Diagnostics;

namespace MultiExplorer;

internal static class FileLaunch
{
    internal static ProcessStartInfo CreateStartInfo(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);
        return new ProcessStartInfo(fullPath)
        {
            UseShellExecute = true,
            WorkingDirectory = GetWorkingDirectory(fullPath),
        };
    }

    internal static string GetWorkingDirectory(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);
        // A file manager's own installation folder is unrelated to the item
        // being opened. Keep relative paths local to the selected item instead.
        return Path.GetDirectoryName(fullPath) ?? fullPath;
    }
}
