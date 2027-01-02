using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows.Forms;

namespace MultiExplorer;

static class Program
{
    // An identity-only launch does not need user32 or a registered window message.
    // The holder registers it once when a UI instance or its notification needs it.
    internal static uint WM_SHOW_INSTANCE => ShowInstanceMessage.Value;

    [STAThread]
    static void Main(string[] args)
    {
        Bootstrap(args);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Bootstrap(string[] args)
    {
        // The explicit Settings action runs once with administrator permission,
        // without package activation, a second window or the instance mutex.
        if (WindowsLongPathSupport.TryGetConfigurationCommand(args, out bool longPathsEnabled))
        {
            Environment.ExitCode = WindowsLongPathSupport.SetEnabledForThisMachine(longPathsEnabled);
            return;
        }
        // Drive letters belong to the user's logon session. Inheriting elevation
        // from a terminal or installer otherwise hides the desktop's mapped drives.
        // Keep the explicit machine-configuration command above in its elevated process.
        if (DesktopSessionLauncher.TryRelaunch(args)) return;
        if (ShouldRelaunchWithIdentity(args)
            && PackageIdentityLauncher.TryRelaunchWithIdentity(args))
            return;

        // Must be set before the first top-level window is created so the
        // taskbar cannot group MultiExplorer under a folder-pin shortcut.
        PackageIdentityLauncher.ConfigureProcessApplicationUserModelId();

        string? activationPath = StartPinService.DecodeActivationPath(args);
        if (activationPath is not null && File.Exists(activationPath))
        {
            try
            {
                using Process? process = Process.Start(FileLaunch.CreateStartInfo(activationPath));
            }
            catch (Exception ex) when (
                ex is InvalidOperationException or
                System.ComponentModel.Win32Exception)
            {
                AppLog.Error(ex, nameof(Main),
                    $"Could not open '{activationPath}'.");
            }
            return;
        }

        bool startedWithWindows = IsStartupLaunch(args);

        // Single-instance guard: if another instance is already running, signal it to
        // show its window and then exit immediately. A Windows sign-in launch is
        // intentionally silent if the application is already running.
        using var mutex = new Mutex(false, SingleInstanceMutexName);
        if (!TryAcquireMainWindowMutex(mutex))
        {
            if (activationPath is not null)
                ActivationRequestStore.TryWriteFolder(activationPath);
            if (!startedWithWindows)
                NativeMethods.PostMessage(NativeMethods.HWND_BROADCAST, WM_SHOW_INSTANCE,
                                          IntPtr.Zero, IntPtr.Zero);
            return;
        }

        bool mainWindowOwnsMutex = true;
        void ReleaseMainWindowMutex()
        {
            if (!mainWindowOwnsMutex) return;
            ReleaseMainWindowOwnership(mutex.ReleaseMutex);
            mainWindowOwnsMutex = false;
        }
        // A running application keeps its operation broker resident so repeated
        // operations reuse one host. Its exit withdraws that reservation.
        SetBrokerReservation(reserved: true);
        try { RunUi(startedWithWindows, activationPath, ReleaseMainWindowMutex); }
        finally { ReleaseMainWindowMutex(); }
        EndWithoutPdfTeardownIfLoaded();
    }

    /// <summary>
    /// Windows.Data.Pdf (used for first-page PDF previews) keeps a static
    /// Direct3D device that it releases from its DLL-detach destructor. During
    /// ExitProcess the display driver has already been torn down, so that
    /// release reads freed driver memory and the process ends with an access
    /// violation or exception 0x87a. Once all application state is saved and the
    /// log is flushed, end the process without running DLL-detach destructors.
    /// </summary>
    private static void EndWithoutPdfTeardownIfLoaded()
    {
        if (GetModuleHandle("Windows.Data.Pdf.dll") == IntPtr.Zero) return;
        AppLog.Debug(nameof(Program), "Ending without native teardown because the PDF preview API is loaded.");
        AppLog.FlushForExit();
        TerminateProcess(GetCurrentProcess(), unchecked((uint)Environment.ExitCode));
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string moduleName);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);

    /// <summary>
    /// Hands this instance's ownership over. The broker reservation is withdrawn
    /// before the mutex is released, so an instance that takes ownership next
    /// cannot have its own reservation revoked by this exiting process.
    /// </summary>
    internal static void ReleaseMainWindowOwnership(Action releaseMutex)
    {
        ArgumentNullException.ThrowIfNull(releaseMutex);
        SetBrokerReservation(reserved: false);
        releaseMutex();
    }

    private static void SetBrokerReservation(bool reserved)
    {
        try
        {
            if (reserved) FileOperationStore.CancelBrokerRelease();
            else FileOperationStore.RequestBrokerRelease();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Debug(ex, nameof(SetBrokerReservation), reserved
                ? "Could not keep the operation host resident."
                : "Could not ask the operation host to exit; it will close after its reuse window.");
        }
    }

    internal static bool TryAcquireMainWindowMutex(Mutex mutex)
    {
        ArgumentNullException.ThrowIfNull(mutex);
        // A background compression process can retain the named object after
        // releasing ownership. Object creation does not tell us who owns it.
        try { return mutex.WaitOne(0); }
        catch (AbandonedMutexException) { return true; }
    }

    // The preliminary installed process normally exits after package activation.
    // Keeping WinForms in a separate non-inline method avoids loading its UI
    // dependency graph in that process and on other early-exit launch paths.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RunUi(bool startedWithWindows, string? activationPath, Action mainWindowClosed)
    {
        // Must be called before any window is created.
        // ApplicationHighDpiMode in the csproj generates a manifest entry but
        // does NOT call this method unless ApplicationConfiguration.Initialize()
        // is used.  Our hand-written Main() must call it explicitly so WinForms
        // opts into per-monitor DPI handling rather than bitmap-scaling content.
        var settings = SettingsManager.Load();
        ThemeManager.SetCurrent(ThemeManager.Parse(settings.ApplicationTheme));

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var form = new MainForm(settings, startedWithWindows,
            activationPath);
        form.FormClosed += (_, _) => mainWindowClosed();
        using var context = new ViewerApplicationContext(form);
        using var scrolling = new SmoothWheelMessageFilter();
        Application.Run(context);
    }

    internal static bool IsStartupLaunch(IEnumerable<string> args) =>
        args.Any(arg => string.Equals(arg, "--startup", StringComparison.OrdinalIgnoreCase));

    internal static bool ShouldRelaunchWithIdentity(IEnumerable<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
#if DEBUG
        // The installed package points to its own executable. A developer build
        // must run directly so testing it never starts the installed version.
        return false;
#else
        return !args.Any(static argument =>
            argument.Equals("--no-identity-relaunch",
                StringComparison.OrdinalIgnoreCase));
#endif
    }

    internal static string SingleInstanceMutexName =>
#if DEBUG
        "MultiExplorer.SingleInstance.Debug.v1";
#else
        "MultiExplorer.SingleInstance.v1";
#endif

    private static class ShowInstanceMessage
    {
        internal static readonly uint Value;

        // An explicit constructor prevents beforefieldinit from moving the
        // user32 call ahead of the first request for the registered message.
        static ShowInstanceMessage()
        {
            Value =
#if DEBUG
                NativeMethods.RegisterWindowMessage("MultiExplorer.ShowInstance.Debug.v1");
#else
                NativeMethods.RegisterWindowMessage("MultiExplorer.ShowInstance.v1");
#endif
        }
    }
}
