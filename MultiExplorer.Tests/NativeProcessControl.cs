using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MultiExplorer.Tests;

/// <summary>
/// Freezes a helper process for tests that need an unresponsive worker: the
/// process stays alive with its pipes open, so a pending read cannot complete.
/// Killing it instead would close the pipes and let the read finish normally.
/// </summary>
internal static class NativeProcessControl
{
    private const int AllAccess = 0x1F0FFF;

    internal static bool Suspend(int processId) => WithHandle(processId, NtSuspendProcess);

    internal static void ResumeAndKill(int processId)
    {
        if (processId == 0) return;
        WithHandle(processId, NtResumeProcess);
        try
        {
            using Process process = Process.GetProcessById(processId);
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException
            or System.ComponentModel.Win32Exception)
        {
            // The renderer already stopped the worker, which is the expected path.
        }
    }

    private static bool WithHandle(int processId, Func<IntPtr, int> action)
    {
        if (processId == 0) return false;
        IntPtr handle = OpenProcess(AllAccess, false, processId);
        if (handle == IntPtr.Zero) return false;
        try { return action(handle) == 0; }
        finally { CloseHandle(handle); }
    }

    [DllImport("ntdll.dll")] private static extern int NtSuspendProcess(IntPtr process);

    [DllImport("ntdll.dll")] private static extern int NtResumeProcess(IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(int access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
