using System.Diagnostics;
using System.Reflection;
using Xunit.Abstractions;

namespace MultiExplorer.Tests;

[CollectionDefinition("MainForm startup", DisableParallelization = true)]
public sealed class MainFormStartupCollection;

[Collection("MainForm startup")]
public sealed class MainFormStartupTests(ITestOutputHelper output)
{
    private const BindingFlags PrivateInstance =
        BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData("normal")]
    [InlineData("left collapsed")]
    [InlineData("right collapsed")]
    [InlineData("start in tray")]
    [InlineData("restore startup from taskbar")]
    [InlineData("restore normal launch from taskbar")]
    [InlineData("hide and reopen while loading")]
    [InlineData("remain hidden while loading")]
    public async Task MainWindow_PaintsBeforeNativeLoadingAndPreservesWindowState(
        string scenario)
    {
        StartupTimingMark[] marks = [];
        bool startsInTray = scenario is "start in tray" or "restore startup from taskbar";
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.Startup.");
        try
        {
            await RunOnStaAsync(() =>
            {
                DateTimeOffset started = DateTimeOffset.UtcNow;
                var timing = new StartupTiming(started, started,
                    TimeProvider.System.GetTimestamp(), TimeProvider.System);
                var settings = new AppSettings
                {
                    LeftPanelPath = folder.FullName,
                    RightPanelPath = folder.FullName,
                    LeftPanelTabs = [folder.FullName],
                    RightPanelTabs = [folder.FullName],
                    LeftPanelCollapsed = scenario == "left collapsed",
                    RightPanelCollapsed = scenario == "right collapsed",
                    WindowWidth = 1280,
                    WindowHeight = 720,
                };
                using var form = new MainForm(settings,
                    startInSystemTray: startsInTray,
                    startupFolder: null, timing,
                    synchronizeStartupRegistration: static () => Task.CompletedTask,
                    saveSettings: static _ => { });
                // Exercise real HWND creation, painting, and native browsers
                // without putting a diagnostic window over the user's desktop.
                form.Location = new Point(-32000, -32000);
                PanelView left = GetField<PanelView>(form, "_leftPanel");
                PanelView right = GetField<PanelView>(form, "_rightPanel");
                using var context = new ApplicationContext(form);
                using var watchdog = new System.Windows.Forms.Timer { Interval = 25 };
                var elapsed = Stopwatch.StartNew();
                Exception? failure = null;
                bool trayWasOpened = false;
                bool hiddenDuringLoad = false;

                if (scenario is "hide and reopen while loading"
                    or "remain hidden while loading")
                {
                    left.InitialNativeNavigationCompleted += (_, _) =>
                    {
                        try
                        {
                            Assert.True(GetField<bool>(form, "_initialPresentationPending"));
                            // Model HideMainWindowToTray's UI state without its
                            // settings persistence (tests must not edit user settings).
                            GetField<System.Windows.Forms.Timer>(form, "_pathPollTimer").Stop();
                            SetField(form, "_isInSystemTray", true);
                            form.Hide();
                            hiddenDuringLoad = true;
                            if (scenario == "hide and reopen while loading")
                            {
                                Invoke(form, "ShowMainWindow");
                                Assert.True(form.Visible);
                                Assert.True(GetField<System.Windows.Forms.Timer>(
                                    form, "_pathPollTimer").Enabled);
                            }
                        }
                        catch (Exception ex)
                        {
                            failure = ex;
                            context.ExitThread();
                        }
                    };
                }

                watchdog.Tick += (_, _) =>
                {
                    try
                    {
                        if (startsInTray && !trayWasOpened
                            && GetField<bool>(form, "_isInSystemTray"))
                        {
                            Assert.False(form.Visible);
                            Assert.True(GetField<NotifyIcon>(form, "_trayIcon").Visible);
                            Assert.False(GetField<bool>(form, "_explorerPanelsLaunched"));
                            if (scenario == "restore startup from taskbar")
                            {
                                Assert.True(NativeMethods.PostMessage(
                                    NativeMethods.HWND_BROADCAST, Program.WM_SHOW_INSTANCE,
                                    IntPtr.Zero, IntPtr.Zero));
                            }
                            else
                            {
                                Invoke(form, "ShowMainWindow");
                            }
                            trayWasOpened = true;
                        }

                        if (timing.GetSnapshot().Any(mark => mark.Stage == "BothPanesReady"))
                        {
                            if (scenario == "restore normal launch from taskbar" && !trayWasOpened)
                            {
                                Invoke(form, "HideMainWindowToTray");
                                Assert.False(form.Visible);
                                Assert.True(GetField<NotifyIcon>(form, "_trayIcon").Visible);
                                Assert.True(NativeMethods.PostMessage(
                                    NativeMethods.HWND_BROADCAST, Program.WM_SHOW_INSTANCE,
                                    IntPtr.Zero, IntPtr.Zero));
                                trayWasOpened = true;
                                return;
                            }
                            if (scenario == "restore normal launch from taskbar" && !form.Visible
                                && elapsed.Elapsed < TimeSpan.FromSeconds(25))
                                return;
                            Assert.False(left.IsInitialLoading);
                            Assert.False(right.IsInitialLoading);
                            Assert.Equal(folder.FullName, left.CurrentPath());
                            Assert.Equal(folder.FullName, right.CurrentPath());
                            Assert.Equal(scenario != "remain hidden while loading", form.Visible);
                            Assert.True(form.ShowInTaskbar);
                            Assert.Equal(scenario == "remain hidden while loading",
                                GetField<bool>(form, "_isInSystemTray"));
                            Assert.False(GetField<NotifyIcon>(form, "_trayIcon").Visible);
                            Assert.Equal(scenario != "left collapsed" && form.Visible, left.Visible);
                            Assert.Equal(scenario != "right collapsed" && form.Visible, right.Visible);
                            Assert.Equal(1, form.Opacity);
                            if (scenario is "hide and reopen while loading"
                                or "remain hidden while loading")
                                Assert.True(hiddenDuringLoad);
                            context.ExitThread();
                        }
                        else if (elapsed.Elapsed > TimeSpan.FromSeconds(25))
                        {
                            throw new TimeoutException("Native startup did not finish: "
                                + string.Join(", ", timing.GetSnapshot().Select(mark => mark.Stage)));
                        }
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                        context.ExitThread();
                    }
                };

                watchdog.Start();
                try
                {
                    Application.Run(context);
                    if (failure is not null) throw failure;
                    marks = timing.GetSnapshot();
                    int firstPaint = Array.FindIndex(marks, mark => mark.Stage == "MainWindowPainted");
                    int firstNativeLaunch = Array.FindIndex(marks, mark => mark.Stage == "LeftPaneLaunchStarted");
                    int leftNavigation = Array.FindIndex(marks, mark => mark.Stage == "LeftNavigationReady");
                    int rightNativeLaunch = Array.FindIndex(marks, mark => mark.Stage == "RightPaneLaunchStarted");
                    Assert.True(firstPaint >= 0 && firstPaint < firstNativeLaunch);
                    Assert.True(leftNavigation >= 0 && leftNavigation < rightNativeLaunch);
                    Assert.Contains(marks, mark => mark.Stage == "BothPanesReady");
                }
                finally
                {
                    watchdog.Stop();
                    // Dispose directly to avoid FormClosing's settings write.
                    // Clean up the non-control components normally closed there.
                    GetField<System.Windows.Forms.Timer>(form, "_pathPollTimer").Dispose();
                    GetField<System.Windows.Forms.Timer>(form, "_statusClearTimer").Dispose();
                    GetField<NotifyIcon>(form, "_trayIcon").Dispose();
                    GetField<ContextMenuStrip>(form, "_trayMenu").Dispose();
                    AppLog.MessageLogged -= (Action<LogEntry>)Delegate.CreateDelegate(
                        typeof(Action<LogEntry>), form,
                        typeof(MainForm).GetMethod("OnLogMessage", PrivateInstance)!);
                    Application.RemoveMessageFilter(form);
                }
            });
        }
        finally
        {
            folder.Delete(recursive: true);
        }

        output.WriteLine($"Warm test harness ({scenario}); timings start immediately before MainForm construction:");
        foreach (StartupTimingMark mark in marks)
            output.WriteLine($"{mark.Stage}: {mark.ManagedElapsed.TotalMilliseconds:F1} ms");
    }

    private static T GetField<T>(MainForm form, string name) =>
        (T)typeof(MainForm).GetField(name, PrivateInstance)!.GetValue(form)!;

    private static void SetField(MainForm form, string name, object value) =>
        typeof(MainForm).GetField(name, PrivateInstance)!.SetValue(form, value);

    private static void Invoke(MainForm form, string name) =>
        typeof(MainForm).GetMethod(name, PrivateInstance)!.Invoke(form, null);

    private static Task RunOnStaAsync(Action action)
    {
        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                action();
                completion.SetResult();
            }
            catch (Exception ex) { completion.SetException(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }
}
