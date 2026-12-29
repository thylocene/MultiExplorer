using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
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
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task StartupRestoresSavedFoldersWhenTabListsAreNull(bool nullLeft, bool nullRight)
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.NullTabs.").FullName;
        try
        {
            string leftFolder = Directory.CreateDirectory(Path.Combine(root, "left-folder")).FullName;
            string rightFolder = Directory.CreateDirectory(Path.Combine(root, "right-folder")).FullName;
            string leftTab = Directory.CreateDirectory(Path.Combine(root, "left-tab")).FullName;
            string rightTab = Directory.CreateDirectory(Path.Combine(root, "right-tab")).FullName;
            string json = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                [nameof(AppSettings.LeftPanelTabs)] = nullLeft ? null : new[] { leftTab },
                [nameof(AppSettings.RightPanelTabs)] = nullRight ? null : new[] { rightTab },
                [nameof(AppSettings.LeftPanelPath)] = leftFolder,
                [nameof(AppSettings.RightPanelPath)] = rightFolder,
                [nameof(AppSettings.WindowWidth)] = 1600,
                [nameof(AppSettings.FileViewer)] = "Disabled",
            });
            await RunOnStaAsync(() =>
            {
                using var form = new MainForm(SettingsManager.Deserialize(json), false, null,
                    synchronizeStartupRegistration: static () => Task.CompletedTask,
                    saveSettings: static _ => { });
                try
                {
                    // Run the real startup handler without starting native browsers.
                    SetField(form, "_explorerPanelsLaunched", true);
                    typeof(MainForm).GetMethod("OnShown", PrivateInstance | BindingFlags.DeclaredOnly)!
                        .Invoke(form, [form, EventArgs.Empty]);
                    Assert.Equal(new[] { nullLeft ? leftFolder : leftTab }, GetField<List<string>>(form, "_initialLeftPaths"));
                    Assert.Equal(new[] { nullRight ? rightFolder : rightTab }, GetField<List<string>>(form, "_initialRightPaths"));
                    var leftBar = GetField<PanelView>(form, "_leftPanel").Controls.OfType<CommandBar>().Single();
                    var rightBar = GetField<PanelView>(form, "_rightPanel").Controls.OfType<CommandBar>().Single();
                    ToolStripItem menu = Assert.Single(new[] { leftBar, rightBar }
                        .SelectMany(bar => bar.Items.Cast<ToolStripItem>())
                        .Where(item => item.AccessibleName == "More commands" && item.Available));
                    Assert.Same(rightBar, menu.Owner);
                }
                finally { DisposeNonControlResources(form); }
            });
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RequestedDirect3D_IsDeferredBeforeChildHandlesAreCreated(bool startInTray)
    {
        static T Read<T>(object instance, string field) =>
            (T)instance.GetType().GetField(field, PrivateInstance)!.GetValue(instance)!;

        await RunOnStaAsync(() =>
        {
            using var form = new MainForm(new AppSettings { UseDirect3DRendering = true },
                startInTray, startupFolder: null,
                synchronizeStartupRegistration: static () => Task.CompletedTask,
                saveSettings: static _ => { });
            try
            {
                foreach (string field in new[] { "_leftPanel", "_rightPanel" })
                {
                    PanelView pane = Read<PanelView>(form, field);
                    var list = Read<ManagedDetailsListView>(pane, "_managedDetailsListView");
                    Assert.True(Read<bool>(list, "_direct3DRequested"));
                    _ = list.Handle;
                    Assert.Null(Read<object?>(list, "_direct3DOverlay"));
                    Assert.True(Read<bool>(list, "_direct3DStartupDeferred"));
                }
            }
            finally { DisposeNonControlResources(form); }
        });
    }

    [Fact]
    public async Task ArchiveOutputFolderIsRestoredSharedAndSavedAcrossPanes()
    {
        await RunOnStaAsync(() =>
        {
            var settings = new AppSettings
            {
                ArchiveLastOutputFolder = @"C:\previous-output", ArchiveAppendDateTime = false,
            };
            int saves = 0;
            using var form = new MainForm(settings, false, startupFolder: null,
                synchronizeStartupRegistration: static () => Task.CompletedTask,
                saveSettings: saved => { Assert.Same(settings, saved); saves++; });
            try
            {
                PanelView left = GetField<PanelView>(form, "_leftPanel");
                PanelView right = GetField<PanelView>(form, "_rightPanel");
                var field = typeof(PanelView).GetField("_archivePreferences", PrivateInstance)!;
                var leftPreferences = Assert.IsType<ArchiveCreationPreferences>(field.GetValue(left));
                var rightPreferences = Assert.IsType<ArchiveCreationPreferences>(field.GetValue(right));
                Assert.Same(leftPreferences, rightPreferences);
                Assert.Equal(settings.ArchiveLastOutputFolder, leftPreferences.OutputFolder);
                Assert.False(leftPreferences.AppendDateTime);
                Assert.False(rightPreferences.AppendDateTime);
                settings.ArchiveAppendDateTime = true;
                Assert.True(leftPreferences.AppendDateTime);
                Assert.True(rightPreferences.AppendDateTime);
                leftPreferences.RememberDestination(@"C:\new-output\archive.zip");
                Assert.Equal(@"C:\new-output", rightPreferences.OutputFolder);
                Assert.Equal(@"C:\new-output", settings.ArchiveLastOutputFolder);
                Assert.Equal(1, saves);
            }
            finally { DisposeNonControlResources(form); }
        });
    }

    [Fact]
    public async Task StartupContentLayout_RestoresAndSavesEachPaneIndependently()
    {
        await RunOnStaAsync(() =>
        {
            var settings = new AppSettings
            {
                LeftExplorerContentLayout = new(220, 32),
                RightExplorerContentLayout = new(280, 40),
            };
            using var form = new MainForm(settings, false, startupFolder: null,
                synchronizeStartupRegistration: static () => Task.CompletedTask,
                saveSettings: static _ => { });
            try
            {
                PanelView left = GetField<PanelView>(form, "_leftPanel");
                PanelView right = GetField<PanelView>(form, "_rightPanel");
                Assert.Equal(settings.LeftExplorerContentLayout, left.StartupContentLayout);
                Assert.Equal(settings.RightExplorerContentLayout, right.StartupContentLayout);
                left.StartupContentLayout = new(240, 36);
                Invoke(form, "SaveSettings");
                Assert.Equal(new(240, 36), settings.LeftExplorerContentLayout);
                Assert.Equal(new(280, 40), settings.RightExplorerContentLayout);
            }
            finally { DisposeNonControlResources(form); }
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task EqualizePanes_FromEitherPaneRestoresAndPreservesHalfWidth(
        bool leftCollapsed, bool rightCollapsed)
    {
        await RunOnStaAsync(() =>
        {
            var settings = new AppSettings { WindowWidth = 1600, WindowHeight = 800 };
            using var form = new MainForm(settings, false, startupFolder: null,
                synchronizeStartupRegistration: static () => Task.CompletedTask,
                saveSettings: static _ => { });
            try
            {
                // Exercise the layout and command routing without launching native
                // browsers or writing the user's settings.
                SetField(form, "_explorerPanelsLaunched", true);
                form.Location = new Point(-32000, -32000);
                form.ShowInTaskbar = false;
                form.Show();
                Application.DoEvents(); // Deliver Shown, which initializes the saved splitter ratio.
                PanelView left = GetField<PanelView>(form, "_leftPanel");
                PanelView right = GetField<PanelView>(form, "_rightPanel");
                left.BeginInitialLoading(@"C:\");
                right.BeginInitialLoading(@"C:\");
                CommandBar.Cmd command = MainForm.GetApplicationShortcut(
                    0x0100, (IntPtr)Keys.M, Keys.Control)!.Value;
                Assert.True(PaneCommandState.IsAllowedInArchive(command));

                foreach (PanelView source in new[] { left, right })
                foreach (int width in new[] { 1600, 1601 })
                {
                    SetField(form, "_leftCollapsed", leftCollapsed);
                    SetField(form, "_rightCollapsed", rightCollapsed);
                    SetField(form, "_splitterRatio", 0.3);
                    SetField(form, "_focusedPanel", source);
                    form.ClientSize = new Size(width, 700);
                    Invoke(form, "ApplyLayout");

                    source.ExecuteCommand(command);
                    Assert.True(left.Visible && right.Visible);
                    Assert.InRange(Math.Abs(left.Width - right.Width), 0, 1);
                    Assert.Equal(width, left.Width + right.Width + SplitterBar.BarWidth);
                    Assert.Same(source, GetField<PanelView>(form, "_focusedPanel"));
                    Assert.Equal(0.5, GetField<double>(form, "_splitterRatio"));
                }

                form.ClientSize = new Size(1800, 700);
                Assert.Equal(left.Width, right.Width);
                Invoke(form, "SaveSettings");
                Assert.Equal(0.5, settings.SplitterRatio);
                Assert.Equal(left.Width, settings.SplitterDistance);
                Assert.False(settings.LeftPanelCollapsed);
                Assert.False(settings.RightPanelCollapsed);
            }
            finally { DisposeNonControlResources(form); }
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task MainWindow_RestoresAndSavesSecondaryMonitorPlacement(
        bool maximized, bool startInTray)
    {
        await RunOnStaAsync(() =>
        {
            Screen? secondary = Screen.AllScreens.FirstOrDefault(screen => !screen.Primary);
            if (secondary is null)
            {
                output.WriteLine("No secondary monitor connected; synthetic monitor geometry is covered separately.");
                return;
            }

            Rectangle area = secondary.WorkingArea;
            var expected = new Rectangle(area.Left + 40, area.Top + 40,
                Math.Min(1600, area.Width - 80), Math.Min(900, area.Height - 80));
            var settings = new AppSettings
            {
                WindowX = expected.X, WindowY = expected.Y,
                WindowWidth = expected.Width, WindowHeight = expected.Height,
                WindowState = maximized ? "Maximized" : "Normal",
            };
            int saves = 0;
            using var form = new MainForm(settings, startInTray, startupFolder: null,
                synchronizeStartupRegistration: static () => Task.CompletedTask,
                saveSettings: _ => saves++);
            try
            {
                Assert.Equal(maximized ? FormWindowState.Maximized : FormWindowState.Normal,
                    form.WindowState);
                Rectangle restored = maximized ? form.RestoreBounds : form.Bounds;
                Assert.Equal(expected, restored);
                Assert.Equal(secondary.DeviceName, Screen.FromRectangle(restored).DeviceName);

                Invoke(form, "SaveSettings");
                Assert.Equal(1, saves);
                Assert.Equal(expected, new Rectangle(settings.WindowX, settings.WindowY,
                    settings.WindowWidth, settings.WindowHeight));
                Assert.Equal(maximized ? "Maximized" : "Normal", settings.WindowState);
            }
            finally { DisposeNonControlResources(form); }
        });
    }

    [Theory]
    [InlineData("normal")]
    [InlineData("left collapsed")]
    [InlineData("right collapsed")]
    [InlineData("start in tray")]
    [InlineData("start in tray without notification")]
    [InlineData("start in tray without automatic startup")]
    [InlineData("restore startup from taskbar")]
    [InlineData("restore normal launch from taskbar")]
    [InlineData("hide and reopen while loading")]
    [InlineData("remain hidden while loading")]
    public async Task MainWindow_PaintsBeforeNativeLoadingAndPreservesWindowState(
        string scenario)
    {
        StartupTimingMark[] marks = [];
        bool startsInTray = scenario is "start in tray"
            or "start in tray without notification" or "start in tray without automatic startup"
            or "restore startup from taskbar";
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
                    ShowStartupNotification = scenario != "start in tray without notification",
                    StartWithWindows = startsInTray && scenario != "start in tray without automatic startup",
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
                                Assert.False(GetField<bool>(form, "_isInSystemTray"));
                            }
                        }
                        catch (Exception ex)
                        {
                            failure = ex;
                            watchdog.Stop();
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
                            Assert.Equal(settings.StartWithWindows && settings.ShowStartupNotification,
                                GetField<StartupTrayNotification?>(form, "_startupNotification") is not null);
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
                            if (GetField<CancellationTokenSource?>(form, "_trayRestoreCancellation") is not null
                                && elapsed.Elapsed < TimeSpan.FromSeconds(25)) return;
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
                            Assert.Null(GetField<StartupTrayNotification?>(form, "_startupNotification"));
                            Assert.Equal(scenario != "left collapsed" && form.Visible, left.Visible);
                            Assert.Equal(scenario != "right collapsed" && form.Visible, right.Visible);
                            Assert.Equal(1, form.Opacity);
                            if (scenario is "hide and reopen while loading"
                                or "remain hidden while loading")
                                Assert.True(hiddenDuringLoad);
                            watchdog.Stop();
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
                        watchdog.Stop();
                        context.ExitThread();
                    }
                };

                watchdog.Start();
                try
                {
                    Application.Run(context);
                    if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
                    marks = timing.GetSnapshot();
                    int firstPaint = Array.FindIndex(marks, mark => mark.Stage == "MainWindowPainted");
                    int firstNativeLaunch = Array.FindIndex(marks, mark => mark.Stage == "LeftPaneLaunchStarted");
                    int leftNavigation = Array.FindIndex(marks, mark => mark.Stage == "LeftNavigationReady");
                    int rightNativeLaunch = Array.FindIndex(marks, mark => mark.Stage == "RightPaneLaunchStarted");
                    int rightPreparation = Array.FindIndex(marks,
                        mark => mark.Stage == "RightPaneContentPreparationStarted");
                    Assert.True(firstPaint >= 0 && firstPaint < firstNativeLaunch);
                    Assert.True(firstPaint < rightPreparation && rightPreparation < firstNativeLaunch);
                    Assert.True(leftNavigation >= 0 && leftNavigation < rightNativeLaunch);
                    Assert.Contains(marks, mark => mark.Stage == "BothPanesReady");
                }
                finally
                {
                    watchdog.Stop();
                    // Dispose directly to avoid FormClosing's settings write.
                    // Clean up the non-control components normally closed there.
                    DisposeNonControlResources(form);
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

    [Fact]
    public async Task ReopeningTheWindowWithdrawsAPendingExitChoice()
    {
        await RunOnStaAsync(() =>
        {
            using var form = new MainForm(new AppSettings { MinimizeToTray = false }, false, null,
                synchronizeStartupRegistration: static () => Task.CompletedTask,
                saveSettings: static _ => { });
            try
            {
                // "Wait then exit" and "Cancel then exit" hide the window and arm
                // this flag. Reopening from the tray means the user is working
                // again, so a draining operation queue must not close the window.
                SetField(form, "_exitWhenOperationsComplete", true);
                var restoring = new CancellationTokenSource();
                SetField(form, "_trayRestoreCancellation", restoring);
                Invoke(form, "ShowMainWindow");
                Assert.False(GetField<bool>(form, "_exitWhenOperationsComplete"));

                typeof(MainForm).GetMethod("OnOperationsBecameIdle", PrivateInstance)!
                    .Invoke(form, [form, EventArgs.Empty]);
                Assert.False(GetField<bool>(form, "_forceClose"));
                Assert.False(form.IsDisposed);

                // The form disposes this token source itself on close.
                SetField(form, "_trayRestoreCancellation", null!);
                restoring.Dispose();
            }
            finally { DisposeNonControlResources(form); }
        });
    }

    private static void DisposeNonControlResources(MainForm form)
    {
        GetField<System.Windows.Forms.Timer>(form, "_pathPollTimer").Dispose();
        GetField<System.Windows.Forms.Timer>(form, "_statusClearTimer").Dispose();
        GetField<NotifyIcon>(form, "_trayIcon").Dispose();
        GetField<ContextMenuStrip>(form, "_trayMenu").Dispose();
        AppLog.MessageLogged -= (Action<LogEntry>)Delegate.CreateDelegate(
            typeof(Action<LogEntry>), form,
            typeof(MainForm).GetMethod("OnLogMessage", PrivateInstance)!);
        Application.RemoveMessageFilter(form);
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
