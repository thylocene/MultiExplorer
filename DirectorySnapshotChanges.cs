using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using FileTime = System.Runtime.InteropServices.ComTypes.FILETIME;

namespace MultiExplorer;

/// <summary>Reads changed names directly, retaining immutable metadata for other entries.</summary>
internal static class DirectorySnapshotChanges
{
    internal static DirectorySnapshot Apply(DirectorySnapshot previous,
        IReadOnlyCollection<string> paths, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(paths);
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(previous.Path))
            throw new DirectoryNotFoundException($"The folder '{previous.Path}' is no longer available.");

        var changes = new Dictionary<string, DirectorySnapshotItem?>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string fullPath = Path.GetFullPath(path);
            if (!string.Equals(Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(fullPath)!),
                previous.Path, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The changed entry is outside the observed folder.");
            changes[fullPath] = Read(fullPath, previous.Path);
        }

        var items = new List<DirectorySnapshotItem>(previous.Items.Count + changes.Count);
        var applied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (DirectorySnapshotItem item in previous.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!changes.TryGetValue(item.FullPath, out DirectorySnapshotItem? replacement))
            {
                items.Add(item);
                continue;
            }
            // A case-sensitive directory can contain both names. Also use a
            // full scan for case-only renames and ambiguous deletion casing.
            if (!applied.Add(item.FullPath)
                || (replacement is { } renamed && renamed.Name != item.Name)
                || (replacement is null && !paths.Contains(item.FullPath, StringComparer.Ordinal)))
                throw new IOException("The changed name needs a full directory scan.");
            if (replacement is { } changed) items.Add(changed);
        }
        foreach ((string path, DirectorySnapshotItem? item) in changes)
            if (!applied.Contains(path) && item is { } added) items.Add(added);

        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(previous.Path))
            throw new DirectoryNotFoundException($"The folder '{previous.Path}' is no longer available.");
        return new(previous.Path, DateTime.UtcNow, items)
        {
            FullyScannedUtc = previous.FullyScannedUtc,
            IncrementalBaseIdentity = previous.Identity,
            ChangedItems = changes,
        };
    }

    private static DirectorySnapshotItem? Read(string path, string directory)
    {
        // FindFirstFile with an exact name obtains canonical casing and metadata
        // in one query, including for links and protected/hidden entries.
        string nativePath = path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path
            : path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
        using FindHandle handle = FindFirstFileW(nativePath, out FindData data);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            if (error is 2 or 3) return null;
            throw new IOException($"Could not read changed entry '{path}': {new Win32Exception(error).Message}",
                unchecked((int)(0x80070000u | (uint)error)));
        }
        if (string.IsNullOrEmpty(data.Name) || data.Name is "." or "..")
            throw new IOException("The changed entry has no usable file name.");
        if (!string.Equals(data.Name, Path.GetFileName(path), StringComparison.OrdinalIgnoreCase))
            throw new IOException("The notification uses a file-name alias and needs a full directory scan.");
        return new(data.Name, Path.Combine(directory, data.Name),
            ToDateTime(data.Modified), ToDateTime(data.Created), data.Attributes,
            (data.Attributes & FileAttributes.Directory) != 0 ? 0
                : checked((long)(((ulong)data.SizeHigh << 32) | data.SizeLow)));
    }

    private static DateTime ToDateTime(FileTime value) =>
        DateTime.FromFileTimeUtc(((long)(uint)value.dwHighDateTime << 32)
            | (uint)value.dwLowDateTime).ToLocalTime();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FindData
    {
        internal FileAttributes Attributes;
        internal FileTime Created, Accessed, Modified;
        internal uint SizeHigh, SizeLow, Reserved0, Reserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string? Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] internal string? AlternateName;
    }

    private sealed class FindHandle() : SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        protected override bool ReleaseHandle() => FindClose(handle);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern FindHandle FindFirstFileW(string path, out FindData data);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(IntPtr handle);
}
