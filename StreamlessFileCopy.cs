using System.Runtime.InteropServices;

namespace MultiExplorer;

internal static class StreamlessFileCopy
{
    private const uint CopyFileFailIfExists = 0x00000001;
    private const uint CopyFileSkipAlternateStreams = 0x00008000;
    private const int ChunkFinished = 2;
    private const int TotalBytesTransferredOffset = 72;

    internal static void Copy(string source, string destination, bool overwrite,
        Action<ulong> reportProgress, Func<bool> cancellationRequested)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        ArgumentNullException.ThrowIfNull(reportProgress);
        ArgumentNullException.ThrowIfNull(cancellationRequested);

        if (cancellationRequested()) throw new OperationCanceledException();
        string? temporary = overwrite ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination))!,
            $".multiexplorer-copy-{Guid.NewGuid():N}.tmp") : null;
        try
        {
            CopyCore(source, temporary ?? destination, reportProgress, cancellationRequested);
            if (temporary is null) return;
            if (cancellationRequested()) throw new OperationCanceledException();
            File.Move(temporary, destination, overwrite: true);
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
                    System.Diagnostics.Trace.TraceWarning($"Could not remove incomplete WSL copy '{temporary}': {ex.Message}");
                }
            }
        }
    }

    private static void CopyCore(string source, string destination,
        Action<ulong> reportProgress, Func<bool> cancellationRequested)
    {
        Exception? callbackFailure = null;
        CopyFile2ProgressRoutine callback = (message, _) =>
        {
            try
            {
                if (cancellationRequested())
                    return 1; // COPYFILE2_PROGRESS_CANCEL removes the partial target.
                if (Marshal.ReadInt32(message) == ChunkFinished)
                    reportProgress(checked((ulong)Marshal.ReadInt64(
                        message, TotalBytesTransferredOffset)));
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
            CopyFlags = CopyFileSkipAlternateStreams | CopyFileFailIfExists,
            ProgressRoutine = callback,
        };

        int result = CopyFile2(source, destination, ref parameters);
        GC.KeepAlive(callback);
        if (callbackFailure is not null)
            throw new IOException("The WSL copy progress callback failed.",
                callbackFailure);
        if (cancellationRequested())
            throw new OperationCanceledException();
        if (result < 0)
            Marshal.ThrowExceptionForHR(result);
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
}
