using System.Diagnostics;
using System.Reflection;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class ExplorerResumeResponsivenessTests
{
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
