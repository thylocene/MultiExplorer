using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MultiExplorer;

internal static class NativePermanentDelete
{
    internal static bool SupportsReadOnlyFiles(string volumeRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(volumeRoot);
        return OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362)
            && new DriveInfo(volumeRoot).DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase);
    }

    internal static void DeleteReadOnlyFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);
        string nativePath = fullPath.StartsWith(@"\\?\", StringComparison.Ordinal)
            ? fullPath : @"\\?\" + fullPath;
        // Request only deletion access. Do not clear ReadOnly: that would also
        // change any surviving hard links, including when deletion fails.
        using SafeFileHandle handle = CreateFileW(nativePath,
            0x00010000 /* DELETE */, 0x7 /* share read/write/delete */,
            IntPtr.Zero, 3 /* OPEN_EXISTING */, 0x00200000 /* OPEN_REPARSE_POINT */, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            if (Marshal.GetLastPInvokeError() is 2 or 3) return;
            Marshal.ThrowExceptionForHR(Marshal.GetHRForLastWin32Error());
        }

        uint flags = 0x1 /* FILE_DISPOSITION_FLAG_DELETE */
            | 0x10 /* FILE_DISPOSITION_FLAG_IGNORE_READONLY_ATTRIBUTE */;
        if (!SetFileInformationByHandle(handle, 21 /* FileDispositionInfoEx */,
                in flags, sizeof(uint)))
            Marshal.ThrowExceptionForHR(Marshal.GetHRForLastWin32Error());
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share,
        IntPtr security, uint disposition, uint attributes, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass,
        in uint information, uint size);
}
