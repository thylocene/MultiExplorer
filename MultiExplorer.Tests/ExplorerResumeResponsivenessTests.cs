using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Xunit.Abstractions;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class ExplorerResumeResponsivenessTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(ApplicationTheme.Dark, false, false, false, false)]
    [InlineData(ApplicationTheme.Light, false, false, false, false)]
    [InlineData(ApplicationTheme.Dark, true, false, false, false)]
    [InlineData(ApplicationTheme.Light, true, false, false, false)]
    [InlineData(ApplicationTheme.Dark, false, true, false, false)]
    [InlineData(ApplicationTheme.Light, true, true, false, false)]
    [InlineData(ApplicationTheme.Dark, false, false, true, false)]
    [InlineData(ApplicationTheme.Light, false, false, true, false)]
    [InlineData(ApplicationTheme.Dark, false, false, false, true)]
    [InlineData(ApplicationTheme.Light, false, false, false, true)]
    public async Task HotkeyTrayRestore_DoesNotWaitForABusyBrowser(
        ApplicationTheme theme, bool nativeFocus, bool hideWhileRecovering, bool hiddenBrowser, bool switchForeground)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.BusyTrayRestore.");
        string? previousOperations = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, Path.Combine(root.FullName, "operations"));
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                ApplicationTheme previous = ThemeManager.Current;
                ThemeManager.SetCurrent(theme);
                var settings = new AppSettings
                {
                    FileViewer = "Disabled", LeftPanelPath = root.FullName, RightPanelPath = root.FullName,
                    LeftPanelTabs = [root.FullName], RightPanelTabs = [root.FullName],
                    WindowWidth = 1280, WindowHeight = 720, MinimizeToTray = false,
                    WindowState = hideWhileRecovering ? "Maximized" : "Normal",
                    UseDirect3DRendering = false,
                    ShowWindowModifiers = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
                    ShowWindowVk = (int)Keys.F23,
                };
                using var main = new MainForm(settings, false, startupFolder: null,
                    synchronizeStartupRegistration: static () => Task.CompletedTask, saveSettings: static _ => { });
                const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
                var left = (PanelView)typeof(MainForm).GetField("_leftPanel", fields)!.GetValue(main)!;
                var right = (PanelView)typeof(MainForm).GetField("_rightPanel", fields)!.GetValue(main)!;
                using var invisibleRegion = new Region(Rectangle.Empty);
                main.Region = invisibleRegion;
                TrayRestoreProgress? otherWindow = null;
                try
                {
                    main.StartPosition = FormStartPosition.Manual;
                    main.Location = new Point(-30000, -30000);
                    var readyLeft = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var readyRight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    left.InitialBrowserReady += (_, _) => readyLeft.TrySetResult();
                    right.InitialBrowserReady += (_, _) => readyRight.TrySetResult();
                    // Match Program's unowned application window.
                    main.Show();
                    await Task.WhenAll(readyLeft.Task, readyRight.Task).WaitAsync(TimeSpan.FromSeconds(15));
                    var focusThread = (BrowserThread)typeof(ExplorerHost).GetField("_browserThread", fields)!.GetValue(left.ActiveHost!)!;
                    if (nativeFocus)
                    {
                        left.ActiveHost!.FocusShellView();
                        await focusThread.InvokeAsync(static () => { }).WaitAsync(TimeSpan.FromSeconds(3));
                        await Task.Delay(50);
                        IntPtr focus = NativeMethods.GetFocus();
                        Assert.True(focus == left.ActiveHost.Handle || NativeMethods.IsChild(left.ActiveHost.Handle, focus));
                    }
                    else left.FocusPaneContent();
                    if (hiddenBrowser)
                        typeof(MainForm).GetMethod("ToggleCollapseRight", fields)!.Invoke(main, null);
                    ExplorerHost waitedHost = hiddenBrowser ? right.ActiveHost! : left.ActiveHost!;
                    var thread = (BrowserThread)typeof(ExplorerHost).GetField("_browserThread", fields)!.GetValue(waitedHost)!;
                    object? originalBrowser = typeof(ExplorerHost).GetField("_browser", fields)!.GetValue(waitedHost);
                    typeof(MainForm).GetMethod("HideMainWindowToTray", fields)!.Invoke(main, null);
                    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    thread.Post(() => { entered.TrySetResult(); Thread.Sleep(2500); });
                    await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                    var elapsed = Stopwatch.StartNew();
                    Message hotkey = Message.Create(main.Handle, NativeMethods.WM_HOTKEY, (IntPtr)0x3001, IntPtr.Zero);
                    typeof(MainForm).GetMethod("WndProc", fields)!.Invoke(main, [hotkey]);
                    output.WriteLine($"{theme}, native focus={nativeFocus}: restore returned in {elapsed.ElapsedMilliseconds} ms.");
                    Assert.True(elapsed.ElapsedMilliseconds < 500,
                        $"Restoring the window blocked the UI for {elapsed.ElapsedMilliseconds} ms.");
                    await Task.Delay(1300);
                    output.WriteLine($"UI continuation ran after {elapsed.ElapsedMilliseconds} ms.");
                    Assert.True(elapsed.ElapsedMilliseconds < 2200,
                        "Restore completion waited for the busy browser before returning to the message pump.");
                    Assert.False(main.Visible);
                    var progress = Assert.IsType<TrayRestoreProgress>(typeof(MainForm)
                        .GetField("_trayRestoreProgress", fields)!.GetValue(main));
                    Assert.NotEqual(IntPtr.Zero, progress.WindowHandle);
                    Assert.True(NativeMethods.IsWindowVisible(progress.WindowHandle));
                    Assert.NotEqual(IntPtr.Zero, SendMessageTimeout(progress.WindowHandle, 0, IntPtr.Zero, IntPtr.Zero, 2, 250, out _));
                    // Synthetic WM_HOTKEY dispatch does not grant the foreground
                    // permission Windows gives a real registered hotkey.
                    NativeMethods.SetForegroundWindow(progress.WindowHandle);
                    Assert.Equal(progress.WindowHandle, NativeMethods.GetForegroundWindow());
                    Assert.Equal(hideWhileRecovering ? FormWindowState.Maximized : FormWindowState.Normal, main.WindowState);
                    Assert.Equal(0, NativeMethods.GetWindowLong(main.Handle, NativeMethods.GWL_EXSTYLE) & 0x08000000);
                    Assert.Equal(0, DwmGetWindowAttribute(main.Handle, 14, out int cloaked, sizeof(int)));
                    Assert.Equal(0, cloaked);
                    if (switchForeground)
                    {
                        otherWindow = new TrayRestoreProgress(NativeMethods.GetForegroundWindow(), static () => { });
                        using var shownTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                        while (otherWindow.WindowHandle == IntPtr.Zero) await Task.Delay(10, shownTimeout.Token);
                        NativeMethods.SetForegroundWindow(otherWindow.WindowHandle);
                        Assert.Equal(otherWindow.WindowHandle, NativeMethods.GetForegroundWindow());
                    }
                    if (hideWhileRecovering)
                    {
                        typeof(MainForm).GetMethod("WndProc", fields)!.Invoke(main, [hotkey]);
                        Assert.False(main.Visible);
                    }
                    await thread.InvokeAsync(static () => { }).WaitAsync(TimeSpan.FromSeconds(5));
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    while (typeof(MainForm).GetField("_trayRestoreCancellation", fields)!.GetValue(main) is not null)
                        await Task.Delay(20, timeout.Token);
                    await progress.Completion.WaitAsync(TimeSpan.FromSeconds(3));
                    Assert.Equal(!hideWhileRecovering && !switchForeground, main.Visible);
                    if (switchForeground) Assert.Equal(otherWindow!.WindowHandle, NativeMethods.GetForegroundWindow());
                    Assert.Equal(root.FullName, waitedHost.GetCurrentPath());
                    Assert.Same(originalBrowser, typeof(ExplorerHost).GetField("_browser", fields)!.GetValue(waitedHost));
                }
                finally
                {
                    otherWindow?.Dispose();
                    if (otherWindow is not null) await otherWindow.Completion.WaitAsync(TimeSpan.FromSeconds(3));
                    await Task.WhenAll(left.PrepareForDisposalAsync(), right.PrepareForDisposalAsync())
                        .WaitAsync(TimeSpan.FromSeconds(8));
                    main.Close();
                    ThemeManager.SetCurrent(previous);
                }
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previousOperations);
            root.Delete(recursive: true);
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, IntPtr lParam,
        uint flags, uint timeout, out IntPtr result);

    [Fact]
    public async Task RecreatingTheNativeViewRestoresTheFolderAfterTeardown()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.RecreateBrowser.");
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                using var panel = new PanelView { Dock = DockStyle.Fill };
                owner.Controls.Add(panel);
                var initial = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                panel.InitialBrowserReady += (_, _) => initial.TrySetResult();
                panel.Launch([root.FullName]);
                await initial.Task.WaitAsync(TimeSpan.FromSeconds(12));
                ExplorerHost host = panel.ActiveHost!;
                var threadField = typeof(ExplorerHost).GetField("_browserThread", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var launchedField = typeof(ExplorerHost).GetField("_browserWasLaunched", BindingFlags.Instance | BindingFlags.NonPublic)!;
                using var initialTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                while (!(bool)launchedField.GetValue(host)!) await Task.Delay(20, initialTimeout.Token);
                object previous = Assert.IsType<BrowserThread>(threadField.GetValue(host));
                var recreated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                host.BrowserLayoutAvailable += (_, _) =>
                {
                    if (threadField.GetValue(host) is { } current && !ReferenceEquals(previous, current)) recreated.TrySetResult();
                };
                host.RecreateForTheme();
                try { await recreated.Task.WaitAsync(TimeSpan.FromSeconds(8)); }
                catch (TimeoutException)
                {
                    object? Read(string name) => typeof(ExplorerHost).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host);
                    Assert.Fail($"Browser did not recreate: handle={host.IsHandleCreated}, disposed={host.IsDisposed}, launched={Read("_browserWasLaunched")}, closing={Read("_shutdownForDisposal")}, launchPending={Read("_launchAfterTeardown")}, oldThread={ReferenceEquals(previous, threadField.GetValue(host))}, teardown={host.BrowserTeardown.Status}, browser={Read("_browser") is not null}, size={host.Size}.");
                }
                var currentThread = Assert.IsType<BrowserThread>(threadField.GetValue(host));
                var queryPath = typeof(ExplorerHost).GetMethod("QueryLivePath", BindingFlags.Instance | BindingFlags.NonPublic)!;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                string? livePath = null;
                while (!string.Equals(livePath, root.FullName, StringComparison.OrdinalIgnoreCase))
                {
                    await currentThread.InvokeAsync(() => livePath = queryPath.Invoke(host, null) as string, timeout.Token);
                    if (livePath != root.FullName) await Task.Delay(20, timeout.Token);
                }
                Assert.Equal(root.FullName, host.GetCurrentPath());
                await panel.PrepareForDisposalAsync();
            });
        }
        finally
        {
            Assert.StartsWith(Path.GetTempPath(), root.FullName, StringComparison.OrdinalIgnoreCase);
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ApplicationExitPreparesBusyBrowsersBeforeDestroyingTheWindow()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.BusyExit.");
        string? previousStore = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, Path.Combine(root.FullName, "operations"));
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                var settings = new AppSettings
                {
                    LeftPanelPath = root.FullName, RightPanelPath = root.FullName,
                    LeftPanelTabs = [root.FullName], RightPanelTabs = [root.FullName], MinimizeToTray = false,
                };
                using var main = new MainForm(settings, false, startupFolder: null,
                    synchronizeStartupRegistration: static () => Task.CompletedTask, saveSettings: static _ => { });
                var left = (PanelView)typeof(MainForm).GetField("_leftPanel", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main)!;
                var right = (PanelView)typeof(MainForm).GetField("_rightPanel", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main)!;
                var readyLeft = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var readyRight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                left.InitialBrowserReady += (_, _) => readyLeft.TrySetResult();
                right.InitialBrowserReady += (_, _) => readyRight.TrySetResult();
                main.StartPosition = FormStartPosition.Manual;
                main.Location = new Point(-30000, -30000);
                main.Show(owner);
                await Task.WhenAll(readyLeft.Task, readyRight.Task).WaitAsync(TimeSpan.FromSeconds(12));
                var thread = (BrowserThread)typeof(ExplorerHost).GetField("_browserThread", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(left.ActiveHost!)!;
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                main.FormClosed += (_, _) => closed.TrySetResult();
                thread.Post(() => { entered.TrySetResult(); Thread.Sleep(800); });
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                var elapsed = Stopwatch.StartNew();
                main.Close();
                elapsed.Stop();
                Assert.True(elapsed.ElapsedMilliseconds < 250, $"Exit blocked the UI for {elapsed.ElapsedMilliseconds} ms.");
                Assert.True(main.Enabled);
                var key = Message.Create(main.Handle, 0x0100, (IntPtr)Keys.A, IntPtr.Zero);
                Assert.True(main.PreFilterMessage(ref key));
                await Task.Delay(50);
                Assert.False(closed.Task.IsCompleted);
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.True(main.IsDisposed);
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previousStore);
            Assert.StartsWith(Path.GetTempPath(), root.FullName, StringComparison.OrdinalIgnoreCase);
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefreshAndDisposalDoNotWaitForABusyBrowser(bool dispose)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.BusyBrowser.");
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                panel.Launch([root.FullName]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
                ExplorerHost host = panel.ActiveHost!;
                var thread = (BrowserThread)typeof(ExplorerHost).GetField("_browserThread",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                thread.Post(() => { entered.TrySetResult(); Thread.Sleep(800); });
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                var elapsed = Stopwatch.StartNew();
                Task? shutdown = null;
                if (dispose) shutdown = panel.PrepareForDisposalAsync();
                else
                {
                    host.RefreshShellView();
                    host.SelectAll();
                    _ = host.GetSelectedItemPath();
                }
                elapsed.Stop();
                Assert.True(elapsed.ElapsedMilliseconds < 250,
                    $"The UI waited {elapsed.ElapsedMilliseconds} ms for a busy browser (dispose={dispose}).");
                if (dispose)
                {
                    await Task.Delay(50);
                    Assert.False(shutdown!.IsCompleted, "The busy browser should still be shutting down while the UI pumps messages.");
                    await shutdown.WaitAsync(TimeSpan.FromSeconds(5));
                    elapsed.Restart();
                    panel.Dispose();
                    Assert.True(elapsed.ElapsedMilliseconds < 250, "Disposal must not wait for native children after asynchronous preparation.");
                }
                else await thread.InvokeAsync(static () => { }).WaitAsync(TimeSpan.FromSeconds(5));
            });
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task ApplicationExit_CancelsWhenNativeDetachmentStallsAndRestoresTheBrowser()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.DetachmentTimeout.");
        string? previousStore = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, Path.Combine(root.FullName, "operations"));
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
                var settings = new AppSettings
                {
                    FileViewer = "Disabled", LeftPanelPath = root.FullName, RightPanelPath = root.FullName,
                    MinimizeToTray = false, UseDirect3DRendering = false,
                };
                using var main = new MainForm(settings, false, startupFolder: null,
                    synchronizeStartupRegistration: static () => Task.CompletedTask, saveSettings: static _ => { });
                typeof(MainForm).GetField("_explorerPanelsLaunched", fields)!.SetValue(main, true);
                main.StartPosition = FormStartPosition.Manual;
                main.Location = new Point(-30000, -30000);
                main.Show(owner);
                var panel = (PanelView)typeof(MainForm).GetField("_leftPanel", fields)!.GetValue(main)!;
                panel.Launch([root.FullName], deferNativeBrowser: true);
                ExplorerHost host = panel.ActiveHost!;
                using var native = new BrowserThread(host.Handle, 100, 100);
                FieldInfo threadField = typeof(ExplorerHost).GetField("_browserThread", fields)!;
                threadField.SetValue(host, native);
                using var release = new ManualResetEventSlim();
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                main.FormClosed += (_, _) => closed.TrySetResult();
                native.Post(() =>
                {
                    entered.TrySetResult();
                    if (!release.Wait(TimeSpan.FromSeconds(12))) throw new TimeoutException("The detachment test gate was not released.");
                });
                try
                {
                    await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                    main.Close();
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    while (!main.BrowserShutdownTimedOut) await Task.Delay(20, timeout.Token);
                    Assert.False(main.IsDisposed);
                    Assert.True(main.Enabled);
                    Assert.False(native.ParentDetached.IsCompleted);
                    Assert.False(closed.Task.IsCompleted);
                    var key = Message.Create(main.Handle, 0x0100, (IntPtr)Keys.A, IntPtr.Zero);
                    Assert.False(main.PreFilterMessage(ref key));
                    Assert.False((bool)typeof(ExplorerHost).GetField("_shutdownForDisposal", fields)!.GetValue(host)!);
                    release.Set();
                    string? livePath = null;
                    MethodInfo query = typeof(ExplorerHost).GetMethod("QueryLivePath", fields)!;
                    using var recovery = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                    while (livePath != root.FullName)
                    {
                        if (threadField.GetValue(host) is BrowserThread current && !ReferenceEquals(current, native))
                            await current.InvokeAsync(() => livePath = query.Invoke(host, null) as string, recovery.Token);
                        if (livePath != root.FullName) await Task.Delay(20, recovery.Token);
                    }
                    Assert.Equal(root.FullName, host.GetCurrentPath());
                }
                finally
                {
                    release.Set();
                    await panel.PrepareForDisposalAsync().WaitAsync(TimeSpan.FromSeconds(8));
                    main.Close();
                    await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
                }
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previousStore);
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ApplicationExit_DoesNotWaitIndefinitelyAfterNativeChildrenDetach()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.DetachedExit.");
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
                var settings = new AppSettings
                {
                    FileViewer = "Disabled", LeftPanelPath = root.FullName, RightPanelPath = root.FullName,
                    MinimizeToTray = false,
                };
                using var main = new MainForm(settings, false, startupFolder: null,
                    synchronizeStartupRegistration: () => Task.CompletedTask, saveSettings: _ => { });
                typeof(MainForm).GetField("_explorerPanelsLaunched", fields)!.SetValue(main, true);
                main.StartPosition = FormStartPosition.Manual;
                main.Location = new Point(-30000, -30000);
                main.Show(owner);
                var panel = (PanelView)typeof(MainForm).GetField("_leftPanel", fields)!.GetValue(main)!;
                panel.Launch([root.FullName], deferNativeBrowser: true);
                ExplorerHost host = panel.ActiveHost!;
                using var native = new BrowserThread(host.Handle, 100, 100);
                typeof(ExplorerHost).GetField("_browserThread", fields)!.SetValue(host, native);
                using var release = new ManualResetEventSlim();
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Task cleanup = native.ShutdownAsync(() =>
                {
                    entered.TrySetResult();
                    if (!release.Wait(TimeSpan.FromSeconds(12))) throw new TimeoutException("The test cleanup gate was not released.");
                }, detachFromParent: true);
                try
                {
                    await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                    await native.ParentDetached;
                    Assert.Equal(IntPtr.Zero, NativeMethods.GetParent(native.Handle));
                    var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    main.FormClosed += (_, _) => closed.TrySetResult();
                    main.Close();
                    await closed.Task.WaitAsync(TimeSpan.FromSeconds(6));
                    Assert.True(main.BrowserShutdownTimedOut);
                    Assert.True(main.IsDisposed);
                    Assert.False(cleanup.IsCompleted);
                }
                finally { release.Set(); await cleanup.WaitAsync(TimeSpan.FromSeconds(3)); }
            });
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeFocusRequest_DoesNotBlockTheUiWhileTheBrowserIsBusy(bool busy)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.ResumeFocus.");
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                panel.Launch([root.FullName]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
                ExplorerHost host = panel.ActiveHost!;
                var thread = (BrowserThread)typeof(ExplorerHost).GetField("_browserThread",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                thread.Post(() =>
                {
                    entered.TrySetResult();
                    // Model a native Shell/provider call that has not returned
                    // after resume; deliberately stall only its dedicated STA.
                    if (busy) Thread.Sleep(800);
                });
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                var elapsed = Stopwatch.StartNew();
                host.FocusShellView();
                elapsed.Stop();
                await thread.InvokeAsync(static () => { }).WaitAsync(TimeSpan.FromSeconds(4));
                await Task.Delay(100);
                IntPtr focus = NativeMethods.GetFocus();
                Assert.True(focus == host.Handle || NativeMethods.IsChild(host.Handle, focus),
                    $"Native focus was not applied: focus=0x{focus.ToInt64():X} host=0x{host.Handle.ToInt64():X}.");
                Assert.True(elapsed.ElapsedMilliseconds < 250,
                    $"The UI waited {elapsed.ElapsedMilliseconds} ms for the native browser's focus request.");
            });
        }
        finally { root.Delete(recursive: true); }
    }
}
