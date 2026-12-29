using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MultiExplorer;

internal static class NativeFileCopy
{
    private const uint FailIfExists = 0x00000001;
    private const uint FsctlSetCompression = 0x0009C040;
    private const uint IoctlStorageQueryProperty = 0x002D1400;
    private const uint StorageDeviceSeekPenaltyProperty = 7;
    private const int ChunkFinished = 2;
    private const int TotalBytesTransferredOffset = 72;

    internal static CopyVolumeFeatures? GetVolumeFeatures(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        if (!GetVolumeInformationW(root, IntPtr.Zero, 0, out _, out _, out uint flags, IntPtr.Zero, 0))
            return null;
        return new((flags & 0x00040000) != 0, (flags & 0x00080000) != 0,
            IsSolidState: IsSolidStateVolume(root));
    }

    internal static bool IsSolidStateVolume(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        // Query local volume devices only. UNC/mapped shares retain the network
        // limits; unsupported devices and access failures retain conservative limits.
        if (root.Length != 3 || !char.IsAsciiLetter(root[0]) || root[1] != ':' || root[2] != '\\')
            return false;
        using SafeFileHandle volume = CreateFileW(@"\\.\" + root[..2], 0, 0x7,
            IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (volume.IsInvalid) return false;
        var query = new StoragePropertyQuery { PropertyId = StorageDeviceSeekPenaltyProperty };
        uint size = (uint)Marshal.SizeOf<SeekPenaltyDescriptor>();
        return DeviceIoControl(volume, IoctlStorageQueryProperty, in query, (uint)Marshal.SizeOf<StoragePropertyQuery>(),
            out SeekPenaltyDescriptor descriptor, size, out uint returned, IntPtr.Zero)
            && returned >= size && descriptor.Version >= size && descriptor.Size >= size
            && descriptor.IncursSeekPenalty == 0;
    }

    internal static bool IsLocalFixedPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string? root = Path.GetPathRoot(path);
        return root is not null && Path.IsPathFullyQualified(path)
            && !root.StartsWith(@"\\", StringComparison.Ordinal)
            && new DriveInfo(root).DriveType == DriveType.Fixed;
    }

    internal static bool? IsCaseSensitiveDirectory(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using SafeFileHandle directory = CreateFileW(path, 0x80, 0x7,
            IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        if (directory.IsInvalid) return null;
        // FileCaseSensitiveInfo = 23; FILE_CS_FLAG_CASE_SENSITIVE_DIR = 1.
        return GetFileInformationByHandleEx(directory, 23, out uint flags, sizeof(uint))
            ? (flags & 1) != 0 : null;
    }

    internal static bool HasAlternateStreams(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using StreamSearchHandle search = FindFirstStreamW(Path.TrimEndingDirectorySeparator(path), 0, out StreamData data, 0);
        if (search.IsInvalid) return Marshal.GetLastWin32Error() != 38; // ERROR_HANDLE_EOF: no streams.
        do
        {
            if (!string.Equals(data.Name, "::$DATA", StringComparison.Ordinal)) return true;
        } while (FindNextStreamW(search, out data));
        // Unknown filesystem support or access errors stay on the Shell path.
        return Marshal.GetLastWin32Error() != 38;
    }

    internal static void PreserveFileTimes(string destination, DateTime createdUtc,
        DateTime accessedUtc, DateTime modifiedUtc) =>
        PreserveTimes(destination, createdUtc, accessedUtc, modifiedUtc, directory: false);

    internal static void PreserveDirectoryMetadata(string destination, DateTime createdUtc,
        DateTime accessedUtc, DateTime modifiedUtc, FileAttributes attributes)
    {
        PreserveTimes(destination, createdUtc, accessedUtc, modifiedUtc, directory: true);
        // A new ordinary folder already has the Directory attribute. Avoid an
        // extra open/set/close for the overwhelmingly common default case.
        if ((attributes & ~FileAttributes.Directory) != 0) File.SetAttributes(destination, attributes);
    }

    private static void PreserveTimes(string destination, DateTime createdUtc,
        DateTime accessedUtc, DateTime modifiedUtc, bool directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        // FILE_WRITE_ATTRIBUTES permits restoring times even on a read-only
        // copy. Set all three through one handle instead of opening it three times.
        using SafeFileHandle handle = CreateFileW(destination, 0x100, 0x7,
            IntPtr.Zero, 3, 0x00200000U | (directory ? 0x02000000U : 0U), IntPtr.Zero);
        if (handle.IsInvalid) Marshal.ThrowExceptionForHR(Marshal.GetHRForLastWin32Error());
        long created = createdUtc.ToFileTimeUtc();
        long accessed = accessedUtc.ToFileTimeUtc();
        long modified = modifiedUtc.ToFileTimeUtc();
        if (!SetFileTime(handle, in created, in accessed, in modified))
            Marshal.ThrowExceptionForHR(Marshal.GetHRForLastWin32Error());
    }

    internal static void Copy(string source, string destination, bool overwrite,
        Action<ulong> reportProgress, Func<bool> cancellationRequested)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        ArgumentNullException.ThrowIfNull(reportProgress);
        ArgumentNullException.ThrowIfNull(cancellationRequested);
        // A cancelled CopyFile2 deletes its target, including a file it replaced.
        // Stage replacements beside the destination and promote only a full copy.
        string? temporary = overwrite ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination))!,
            $".multiexplorer-copy-{Guid.NewGuid():N}.tmp") : null;
        try
        {
            // An existing file may have a different compression state from its
            // folder. Prepare an empty replacement before writing its payload,
            // avoiding a second full-file compression pass after the copy.
            using (SafeFileHandle? compressionGuard = temporary is null
                ? null : PrepareReplacementCompression(destination, temporary))
            {
                CopyCore(source, temporary ?? destination, reportProgress, cancellationRequested,
                    failIfExists: compressionGuard is null);
            }
            if (temporary is null) return;
            if (cancellationRequested()) throw new OperationCanceledException();
            CommitReplacement(temporary, destination);
        }
        finally
        {
            if (temporary is not null)
            {
                try
                {
                    if (File.Exists(temporary))
                    {
                        FileAttributes attributes = File.GetAttributes(temporary);
                        if ((attributes & FileAttributes.ReadOnly) != 0)
                            File.SetAttributes(temporary, attributes & ~FileAttributes.ReadOnly);
                        File.Delete(temporary);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Trace.TraceWarning($"Could not remove incomplete copy '{temporary}': {ex.Message}");
                }
            }
        }
    }

    internal static void CommitReplacement(string temporary, string destination, string? recoveryPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(temporary);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        // Retain the destination's DACL and compression, and keep its previous
        // contents recoverable until every part of the replacement succeeds.
        // ReplaceFile cannot rename a read-only replacement. Temporarily clear
        // that bit on our staging file and restore it on the completed copy.
        FileAttributes replacementAttributes = File.GetAttributes(temporary);
        if ((replacementAttributes & FileAttributes.ReadOnly) != 0)
            File.SetAttributes(temporary, replacementAttributes & ~FileAttributes.ReadOnly);
        string recovery = recoveryPath ?? temporary + ".recovery";
        bool committed = false;
        try
        {
            try
            {
                File.Replace(temporary, destination, recovery);
            }
            catch (FileNotFoundException) when (File.Exists(temporary) && !Path.Exists(destination))
            {
                // Never overwrite a new arrival after the reviewed file vanished.
                File.Move(temporary, destination, overwrite: false);
            }
            File.SetAttributes(destination, replacementAttributes);
            committed = true;
        }
        catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException)
            && File.Exists(recovery))
        {
            throw new IOException($"The replacement could not be completed. The previous destination was kept at '{recovery}'.", ex);
        }
        finally
        {
            if (committed && File.Exists(recovery))
            {
                try { File.Delete(recovery); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Trace.TraceWarning($"Could not remove completed-copy backup '{recovery}': {ex.Message}");
                }
            }
        }
    }

    internal static void MatchReplacementCompression(string destination, string staged)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        ArgumentException.ThrowIfNullOrWhiteSpace(staged);
        FileAttributes targetAttributes;
        try { targetAttributes = File.GetAttributes(destination); }
        catch (FileNotFoundException) { return; }
        bool compressed = (targetAttributes & FileAttributes.Compressed) != 0;
        FileAttributes stagedAttributes = File.GetAttributes(staged);
        if (compressed == ((stagedAttributes & FileAttributes.Compressed) != 0)) return;
        bool readOnly = (stagedAttributes & FileAttributes.ReadOnly) != 0;
        if (readOnly) File.SetAttributes(staged, stagedAttributes & ~FileAttributes.ReadOnly);
        try
        {
            using SafeFileHandle handle = File.OpenHandle(staged, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
            SetCompression(handle, compressed, destination);
        }
        finally
        {
            if (readOnly) File.SetAttributes(staged, File.GetAttributes(staged) | FileAttributes.ReadOnly);
        }
    }

    private static void CopyCore(string source, string destination,
        Action<ulong> reportProgress, Func<bool> cancellationRequested, bool failIfExists = true)
    {
        Exception? callbackFailure = null;
        CopyFile2ProgressRoutine callback = (message, _) =>
        {
            try
            {
                if (cancellationRequested()) return 1; // Cancel removes the partial target.
                if (Marshal.ReadInt32(message) == ChunkFinished)
                    reportProgress(checked((ulong)Marshal.ReadInt64(message, TotalBytesTransferredOffset)));
                return 0;
            }
            catch (Exception ex)
            {
                callbackFailure = ex;
                return 1;
            }
        };
        var parameters = new CopyFile2ExtendedParameters
        {
            Size = (uint)Marshal.SizeOf<CopyFile2ExtendedParameters>(),
            CopyFlags = failIfExists ? FailIfExists : 0,
            ProgressRoutine = callback,
        };
        int result = CopyFile2(source, destination, ref parameters);
        GC.KeepAlive(callback);
        if (callbackFailure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(callbackFailure).Throw();
        if (cancellationRequested()) throw new OperationCanceledException();
        if (result < 0) Marshal.ThrowExceptionForHR(result);
    }

    private static SafeFileHandle? PrepareReplacementCompression(string destination, string temporary)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(destination); }
        catch (FileNotFoundException) { return null; }
        bool compressed = (attributes & FileAttributes.Compressed) != 0;
        bool inheritedCompression = (File.GetAttributes(Path.GetDirectoryName(temporary)!)
            & FileAttributes.Compressed) != 0;
        if (compressed == inheritedCompression) return null;

        // Deny delete/rename sharing until CopyFile2 finishes: disabling its
        // fail-if-exists flag is safe only for this exclusively owned path.
        SafeFileHandle handle = File.OpenHandle(temporary, FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.ReadWrite);
        try
        {
            SetCompression(handle, compressed, destination);
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    private static void SetCompression(SafeFileHandle handle, bool compressed, string destination)
    {
        ushort format = compressed ? (ushort)1 : (ushort)0; // DEFAULT / NONE
        if (!DeviceIoControl(handle, FsctlSetCompression, in format, sizeof(ushort),
            IntPtr.Zero, 0, out _, IntPtr.Zero))
        {
            int error = Marshal.GetLastWin32Error();
            throw new IOException($"Could not preserve compression for '{destination}': {new Win32Exception(error).Message}",
                unchecked((int)(0x80070000u | (uint)error)));
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int CopyFile2ProgressRoutine(IntPtr message, IntPtr context);

    [StructLayout(LayoutKind.Sequential)]
    private struct CopyFile2ExtendedParameters
    {
        public uint Size;
        public uint CopyFlags;
        public IntPtr Cancel;
        [MarshalAs(UnmanagedType.FunctionPtr)]
        public CopyFile2ProgressRoutine? ProgressRoutine;
        public IntPtr Context;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CopyFile2(string source, string destination,
        ref CopyFile2ExtendedParameters parameters);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformationW(string root, IntPtr volumeName, uint volumeNameSize,
        out uint serialNumber, out uint maximumComponentLength, out uint flags, IntPtr filesystemName, uint filesystemNameSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share,
        IntPtr securityAttributes, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileTime(SafeFileHandle file,
        in long created, in long accessed, in long modified);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass,
        out uint information, uint bufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint controlCode,
        in ushort input, uint inputSize, IntPtr output, uint outputSize,
        out uint bytesReturned, IntPtr overlapped);

    [StructLayout(LayoutKind.Sequential)]
    private struct StoragePropertyQuery
    {
        public uint PropertyId;
        public uint QueryType;
        public byte AdditionalParameters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SeekPenaltyDescriptor
    {
        public uint Version;
        public uint Size;
        public byte IncursSeekPenalty;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint controlCode,
        in StoragePropertyQuery input, uint inputSize, out SeekPenaltyDescriptor output, uint outputSize,
        out uint bytesReturned, IntPtr overlapped);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StreamData
    {
        public long Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)]
        public string? Name;
    }

    private sealed class StreamSearchHandle() : SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        protected override bool ReleaseHandle() => FindClose(handle);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern StreamSearchHandle FindFirstStreamW(string path, int level, out StreamData data, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindNextStreamW(StreamSearchHandle search, out StreamData data);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(IntPtr search);
}
