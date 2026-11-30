using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace MultiExplorer;

/// <summary>Keeps the file manager in the desktop user's drive-mapping session.</summary>
internal static class DesktopSessionLauncher
{
    internal const string RelaunchArgument = "--desktop-session";

    internal static bool ShouldRelaunch(IEnumerable<string> arguments, bool elevated)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        return elevated && !arguments.Contains(RelaunchArgument, StringComparer.OrdinalIgnoreCase);
    }

    internal static bool TryRelaunch(IEnumerable<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        string[] commandArguments = arguments.ToArray();
        if (!ShouldRelaunch(commandArguments, IsCurrentProcessElevated())) return false;
        string? executablePath = Environment.ProcessPath;
        return executablePath is not null
            && TryStart(executablePath, [.. commandArguments, RelaunchArgument]);
    }

    internal static bool IsCurrentProcessElevated()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return IsElevated(identity.AccessToken);
    }

    internal static bool TryStart(string executablePath, IEnumerable<string> arguments,
        int showCommand = 1 /* SW_SHOWNORMAL */)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentNullException.ThrowIfNull(arguments);
        string fullPath = Path.GetFullPath(executablePath);
        string commandLine = string.Join(' ', arguments.Select(PackageIdentityLauncher.QuoteCommandLineArgument));
        object? windowsObject = null;
        object? desktopObject = null;
        object? documentObject = null;
        object? applicationObject = null;
        try
        {
            // Use Explorer's existing automation object. Creating Shell.Application
            // here instead would still enumerate this elevated logon's drive letters.
            Type windowsType = Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"),
                throwOnError: true)!;
            windowsObject = Activator.CreateInstance(windowsType)
                ?? throw new COMException("The desktop Shell is unavailable.");
            object location = 0;
            object root = 0;
            int desktopHandle = 0;
            desktopObject = ((dynamic)windowsObject).FindWindowSW(ref location, ref root,
                8 /* SWC_DESKTOP */, out desktopHandle, 1 /* SWFO_NEEDDISPATCH */);
            if (desktopObject is null || desktopHandle == 0
                || !IsSameUnelevatedDesktop(new IntPtr(desktopHandle))) return false;

            documentObject = ((dynamic)desktopObject).Document;
            applicationObject = ((dynamic)documentObject).Application;
            ((dynamic)applicationObject).ShellExecute(fullPath, commandLine,
                Path.GetDirectoryName(fullPath)!, "open", showCommand);
            return true;
        }
        catch (Exception ex) when (ex is COMException or Win32Exception or InvalidOperationException or ArgumentException
            or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            // A missing/restarting desktop must not prevent application startup.
            AppLog.Warn(ex, nameof(TryStart), "Could not launch in the desktop user's drive-mapping session.");
            return false;
        }
        finally
        {
            Release(applicationObject);
            Release(documentObject);
            Release(desktopObject);
            Release(windowsObject);
        }
    }

    private static bool IsSameUnelevatedDesktop(IntPtr desktopWindow)
    {
        NativeMethods.GetWindowThreadProcessId(desktopWindow, out uint processId);
        using Process desktop = Process.GetProcessById(checked((int)processId));
        using Process current = Process.GetCurrentProcess();
        if (desktop.SessionId != current.SessionId) return false;
        if (!OpenProcessToken(desktop.SafeHandle, 0x0008 /* TOKEN_QUERY */, out SafeAccessTokenHandle token))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        using (token)
        using (var desktopIdentity = new WindowsIdentity(token.DangerousGetHandle()))
        using (WindowsIdentity currentIdentity = WindowsIdentity.GetCurrent())
        {
            // Never hand an elevated administrator's command line to another user.
            return currentIdentity.User is { } user && user == desktopIdentity.User && !IsElevated(token);
        }
    }

    private static bool IsElevated(SafeAccessTokenHandle token)
    {
        if (!GetTokenInformation(token, 20 /* TokenElevation */, out int elevated, sizeof(int), out _))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return elevated != 0;
    }

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access,
        out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass,
        out int information, int length, out int returnedLength);
}
