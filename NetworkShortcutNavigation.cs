using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace MultiExplorer;

internal static class NetworkShortcutNavigation
{
    internal static string? TryGetTarget(string? path, string shortcutsRoot,
        Func<string, string?>? readTarget = null)
    {
        ArgumentNullException.ThrowIfNull(shortcutsRoot);
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(shortcutsRoot)
            || !Path.IsPathFullyQualified(path) || !Path.IsPathFullyQualified(shortcutsRoot))
            return null;

        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(shortcutsRoot));
        string candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!string.Equals(Path.GetDirectoryName(candidate), root,
                StringComparison.OrdinalIgnoreCase)
            || ExplorerHost.IsNetworkPath(shortcutsRoot))
            return null;

        readTarget ??= ReadTarget;
        try
        {
            string? target = readTarget(Path.Combine(candidate, "target.lnk"));
            return !string.IsNullOrWhiteSpace(target) && Path.IsPathFullyQualified(target)
                && !ExplorerHost.PathsReferToSameFolder(target, candidate)
                ? target : null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or COMException)
        {
            // Missing or inaccessible local metadata does not prove that the
            // Shell namespace item or its network destination was removed.
            AppLog.Debug(ex, nameof(TryGetTarget),
                "Could not read the network location's saved shortcut target.");
            return null;
        }
    }

    private static string? ReadTarget(string shortcutPath)
    {
        Type linkType = Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"),
            throwOnError: true)!;
        object linkObject = Activator.CreateInstance(linkType)
            ?? throw new IOException("Windows could not read the network location shortcut.");
        try
        {
            ((IPersistFile)linkObject).Load(shortcutPath, 0 /* STGM_READ */);
            IntPtr buffer = Marshal.AllocHGlobal(32768 * sizeof(char));
            try
            {
                Marshal.WriteInt16(buffer, 0);
                int result = ((NativeMethods.IShellLinkW)linkObject).GetPath(
                    buffer, 32768, IntPtr.Zero, 4 /* SLGP_RAWPATH */);
                if (result < 0) Marshal.ThrowExceptionForHR(result);
                return Marshal.PtrToStringUni(buffer);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        finally { Marshal.FinalReleaseComObject(linkObject); }
    }
}
