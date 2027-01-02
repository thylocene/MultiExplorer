using System.Reflection;

namespace MultiExplorer.Tests;

public sealed class PanelInitialLoadingTests
{
    [Theory]
    [InlineData(1F)]
    [InlineData(1.5F)]
    [InlineData(2F)]
    [InlineData(2.5F)]
    public void LoadingOverlay_CoversContentAndKeepsNavigationBarsVisible(float scale)
    {
        RunOnSta(() =>
        {
            using var pane = new PanelView { Size = new Size(700, 600) };
            pane.BeginInitialLoading(@"C:\");
            pane.Scale(new SizeF(scale, scale));
            pane.PerformLayout();
            Control overlay = pane.Controls.Find("initialLoadingOverlay", true).Single();
            Label message = Assert.IsType<Label>(
                pane.Controls.Find("initialLoadingMessage", true).Single());
            CommandBar commandBar = pane.Controls.OfType<CommandBar>().Single();

            Assert.True(pane.IsInitialLoading);
            Assert.True(overlay.Visible);
            Assert.True(overlay.Top >= commandBar.Bottom);
            Assert.Equal(pane.DisplayRectangle.Bottom, overlay.Bottom);
            Assert.True(message.Width > 0 && message.Height > 0);
            Assert.False(pane.Controls.OfType<TabBar>().Single().Enabled);
            Assert.False(pane.Controls.OfType<PathBar>().Single().Enabled);
            Assert.True(commandBar.Enabled);
        });
    }

    [Fact]
    public void CompletingLoad_ClearsOverlayAndRestoresNavigation()
    {
        RunOnSta(() =>
        {
            using var pane = new PanelView { Size = new Size(700, 600) };
            pane.BeginInitialLoading(@"C:\");
            pane.CompleteInitialLoading();
            pane.CompleteInitialLoading();

            Assert.False(pane.IsInitialLoading);
            Assert.False(pane.Controls.Find("initialLoadingOverlay", true).Single().Visible);
            Assert.True(pane.Controls.OfType<TabBar>().Single().Enabled);
            Assert.True(pane.Controls.OfType<PathBar>().Single().Enabled);
        });
    }

    [Fact]
    public void LoadingPane_DefersFolderCommandsWhileExitRemainsAvailable()
    {
        RunOnSta(() =>
        {
            using var pane = new PanelView();
            bool exitRequested = false;
            pane.ExitRequested += (_, _) => exitRequested = true;
            pane.BeginInitialLoading(@"C:\");
            pane.ExecuteCommand(CommandBar.Cmd.NewTab);
            pane.ExecuteCommand(CommandBar.Cmd.Exit);

            Assert.Empty(pane.GetAllPaths());
            Assert.True(exitRequested);
        });
    }

    [Fact]
    public void Timeout_KeepsUnlaunchedPaneAndPendingActivationProtected()
    {
        RunOnSta(() =>
        {
            using var pane = new PanelView();
            pane.BeginInitialLoading(@"C:\");
            pane.NavigateTo(@"C:\Windows");
            pane.CompleteInitialLoading(requireActiveHost: true);
            pane.ExecuteCommand(CommandBar.Cmd.NewTab);

            Assert.True(pane.IsInitialLoading);
            Assert.Empty(pane.GetAllPaths());
            Assert.False(pane.Controls.OfType<TabBar>().Single().Enabled);
            Assert.Equal(@"C:\Windows", typeof(PanelView).GetField(
                "_pendingInitialNavigation", System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.NonPublic)!.GetValue(pane));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeferredBrowser_DisplaysRowsAndCountsWithoutStartingShellOrReleasingNavigation(
        bool directX)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.PreparedPane.");
        DirectoryInfo folder = root.CreateSubdirectory("source");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "sample.txt"), "sample");
            await RunOnStaAsync(async form =>
            {
                using var pane = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(pane);
                pane.SetDirect3DRendering(directX);
                int presentations = 0;
                pane.InitialFileListPresented += (_, _) => presentations++;
                pane.BeginInitialLoading(folder.FullName);
                pane.Launch([folder.FullName], deferNativeBrowser: true);
                ExplorerHost host = Assert.IsType<ExplorerHost>(pane.ActiveHost);
                var list = GetField<ManagedDetailsListView>(pane, "_managedDetailsListView");
                var countLabel = GetField<ToolStripStatusLabel>(pane, "_itemCountLabel");
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                while (!list.HasCompletedLoad(folder.FullName)
                    || countLabel.Text!.StartsWith("Counting", StringComparison.Ordinal))
                    await Task.Delay(20, timeout.Token);

                Assert.Single(list.Items.Cast<ListViewItem>());
                Assert.True(list.Visible);
                Assert.False(list.Direct3DRenderingActive);
                Assert.Equal(directX, GetField<bool>(list, "_direct3DRequested"));
                Assert.False(pane.Controls.Find("initialLoadingOverlay", true).Single().Visible);
                Assert.Equal(1, presentations);
                AssertEarlyListFillsFileView(pane, list);
                list.Items[0].Selected = true;
                pane.PollPath();
                Assert.Equal(1, presentations);
                Assert.Single(list.SelectedPaths);
                Assert.Null(GetField<BrowserThread?>(host, "_browserThread"));
                // Activating a folder from the early list must queue navigation,
                // rather than starting the right browser ahead of the left one.
                typeof(PanelView).GetMethod("OpenFileContextPaths",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(pane,
                    [new[] { Path.GetDirectoryName(folder.FullName)! }]);
                Assert.Null(GetField<BrowserThread?>(host, "_browserThread"));
                pane.CompleteInitialLoading(requireActiveHost: true);
                Assert.True(pane.IsInitialLoading);
                Assert.False(pane.Controls.OfType<TabBar>().Single().Enabled);
                Assert.Equal(folder.FullName, pane.CurrentPath());
                Assert.NotNull(GetField<string?>(pane, "_pendingInitialNavigation"));

                pane.LaunchPreparedBrowser();
                BrowserThread browser = Assert.IsType<BrowserThread>(
                    GetField<BrowserThread?>(host, "_browserThread"));
                pane.LaunchPreparedBrowser();
                Assert.Same(browser, GetField<BrowserThread?>(host, "_browserThread"));
                // The browser-thread snapshot can advance before the UI-thread
                // navigation callback updates the pane. Wait for both views of
                // the completed navigation, within the existing timeout.
                while (pane.IsInitialLoading || !ExplorerHost.PathsReferToSameFolder(
                    host.GetCommandSelectionSnapshot().FolderPath, Path.GetDirectoryName(folder.FullName))
                    || !ExplorerHost.PathsReferToSameFolder(
                        pane.CurrentPath(), Path.GetDirectoryName(folder.FullName)))
                    await Task.Delay(20, timeout.Token);
                Assert.Equal(Path.GetDirectoryName(folder.FullName), pane.CurrentPath());
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(folder.FullName);
            DirectorySnapshotCache.Invalidate(root.FullName);
            File.Delete(Path.Combine(folder.FullName, "sample.txt"));
            folder.Delete();
            root.Delete();
        }
    }

    [Theory]
    [InlineData(1F)]
    [InlineData(1.5F)]
    [InlineData(2F)]
    [InlineData(2.5F)]
    public async Task EmptyFolder_ShowsItsListBeforeShellAndFitsAfterScaling(float scale)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.EarlyList.");
        try
        {
            await RunOnStaAsync(async form =>
            {
                using var pane = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(pane);
                pane.BeginInitialLoading(folder.FullName);
                pane.Launch([folder.FullName], deferNativeBrowser: true);
                var list = GetField<ManagedDetailsListView>(pane, "_managedDetailsListView");
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while (!list.HasCompletedLoad(folder.FullName))
                    await Task.Delay(20, timeout.Token);
                pane.Scale(new SizeF(scale, scale));
                form.ClientSize = new Size(900, 600);
                Assert.True(list.Visible);
                Assert.Empty(list.Items);
                AssertEarlyListFillsFileView(pane, list);
                Assert.False(pane.Controls.Find("initialLoadingOverlay", true).Single().Visible);
                Assert.True(pane.IsInitialLoading);
                Assert.Null(GetField<BrowserThread?>(pane.ActiveHost!, "_browserThread"));
            });
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void DeferredNetworkPane_PollingDoesNotBypassSerializedBrowserStartup()
    {
        RunOnSta(() =>
        {
            const string path = @"\\multi-explorer.invalid\test";
            using var pane = new PanelView { Size = new Size(700, 600) };
            pane.BeginInitialLoading(path);
            pane.Launch([path], deferNativeBrowser: true);
            pane.PollPath();

            Assert.Equal(NetworkPathStatus.NotNetwork, pane.ActiveHost!.NetworkStatus);
            Assert.Null(GetField<BrowserThread?>(pane.ActiveHost, "_browserThread"));
            Assert.True(pane.IsInitialLoading);
        });
    }

    private static T GetField<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name,
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;

    private static void AssertEarlyListFillsFileView(
        PanelView pane, ManagedDetailsListView list)
    {
        ExplorerHost host = Assert.IsType<ExplorerHost>(pane.ActiveHost);
        // Browsers have no navigation tree or command band of their own; the
        // shared navigation pane sits outside the host, so the list fills it.
        Assert.Equal(host.Left, list.Left);
        Assert.Equal(host.Top, list.Top);
        Assert.Equal(host.Right, list.Right);
        Assert.Equal(host.Bottom, list.Bottom);
        Control overlay = pane.Controls.Find("initialLoadingOverlay", true).Single();
        Assert.Equal(list.PointToScreen(Point.Empty), overlay.PointToScreen(Point.Empty));
        Assert.Equal(list.Size, overlay.Size);
    }

    [Fact]
    public async Task NativeLayout_ExposesFileViewBeforeRowsAreReady()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.NavigationLayout.");
        try
        {
            await RunOnStaAsync(async form =>
            {
                using var pane = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(pane);
                pane.StartupContentLayout = new(220, 36);
                pane.BeginInitialLoading(folder.FullName);
                pane.Launch([folder.FullName], deferNativeBrowser: true);
                ExplorerHost host = Assert.IsType<ExplorerHost>(pane.ActiveHost);
                var list = GetField<ManagedDetailsListView>(pane, "_managedDetailsListView");
                // Hold row presentation back, as with a slow initial directory scan.
                typeof(PanelView).GetField("_managedDetailsOverlaySuppressed",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(pane, true);
                Control overlay = pane.Controls.Find("initialLoadingOverlay", true).Single();
                var frameAvailable = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                host.BrowserLayoutAvailable += (_, _) =>
                {
                    try
                    {
                        Assert.False(list.Visible);
                        Assert.True(overlay.Visible);
                        Assert.True(pane.IsInitialLoading);
                        Assert.False(GetField<bool>(pane, "_initialBrowserNavigationReady"));
                        Point origin = host.PointToScreen(Point.Empty);
                        Point loadingOrigin = overlay.PointToScreen(Point.Empty);
                        Assert.True(loadingOrigin.X >= origin.X);
                        Assert.True(loadingOrigin.Y >= origin.Y);
                        if (host.TryGetFileViewBounds(out Rectangle bounds))
                            Assert.Equal(host.PointToScreen(bounds.Location), loadingOrigin);
                        frameAvailable.TrySetResult();
                    }
                    catch (Exception ex) { frameAvailable.TrySetException(ex); }
                };
                pane.LaunchPreparedBrowser();
                await frameAvailable.Task.WaitAsync(TimeSpan.FromSeconds(15));
            });
        }
        finally { folder.Delete(recursive: true); }
    }

    internal static async Task RunOnStaAsync(Func<Form, Task> action)
    {
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new Form
                {
                    ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
                    Location = new Point(-30000, -30000), ClientSize = new Size(800, 500),
                    AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi,
                };
                form.Shown += async (_, _) =>
                {
                    try { await action(form); finished.TrySetResult(); }
                    catch (Exception ex) { finished.TrySetException(ex); }
                    finally { form.Close(); }
                };
                Application.Run(form);
            }
            catch (Exception ex) { finished.TrySetException(ex); }
            finally { exited.TrySetResult(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(25));
        await exited.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw failure;
    }
}
