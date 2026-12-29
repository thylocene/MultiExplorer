using System.Reflection;
using System.Text;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class ExplorerStartupThemeTests
{
    [Fact]
    public async Task DarkNavigation_KeepsCommandBandCoveredWhileNativeViewIsReplaced()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.DarkNavigation.");
        DirectoryInfo first = folder.CreateSubdirectory("First");
        DirectoryInfo second = folder.CreateSubdirectory("Second");
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                ApplicationTheme previous = ThemeManager.Current;
                ThemeManager.SetCurrent(ApplicationTheme.Dark);
                try
                {
                    using var pane = new PanelView { Dock = DockStyle.Fill };
                    form.Controls.Add(pane);
                    var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    pane.InitialBrowserReady += (_, _) => ready.TrySetResult();
                    pane.Launch([folder.FullName]);
                    await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
                    var band = GetField<ExplorerCommandBand>(pane, "_explorerCommandBand");
                    ExplorerHost host = pane.ActiveHost!;
                    BrowserThread browser = GetField<BrowserThread>(host, "_browserThread");
                    Assert.True(band.Visible);
                    Rectangle bandBounds = band.Bounds;
                    IntPtr view = IntPtr.Zero;
                    Rectangle original = Rectangle.Empty;
                    await browser.InvokeAsync(() =>
                    {
                        NativeMethods.EnumChildWindows(host.Handle, (child, _) =>
                        {
                            var name = new StringBuilder(64);
                            NativeMethods.GetClassName(child, name, name.Capacity);
                            if (name.ToString() != "SHELLDLL_DefView") return true;
                            view = child;
                            return false;
                        }, IntPtr.Zero);
                        Assert.NotEqual(IntPtr.Zero, view);
                        Assert.True(NativeMethods.GetWindowRect(view, out var bounds));
                        var origin = new NativeMethods.POINT(bounds.Left, bounds.Top);
                        NativeMethods.ScreenToClient(NativeMethods.GetParent(view), ref origin);
                        original = new(origin.x, origin.y, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
                        // Reproduce the unavailable file-view bounds between old
                        // view teardown and the new folder's initial layout.
                        NativeMethods.MoveWindow(view, 0, 0, 0, 0, false);
                    });
                    try
                    {
                        Assert.False(host.TryGetFileViewBounds(out _));
                        typeof(PanelView).GetMethod("PositionExplorerCommandBand",
                            BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(pane, null);
                        Assert.True(band.Visible, "The legacy white toolbar was exposed during navigation.");
                        Assert.Equal(bandBounds, band.Bounds);
                        Assert.Equal(ThemeManager.Surface, band.BackColor);
                    }
                    finally
                    {
                        await browser.InvokeAsync(() => NativeMethods.MoveWindow(view,
                            original.X, original.Y, original.Width, original.Height, true));
                    }

                    var visibilityChanges = new List<bool>();
                    band.VisibleChanged += (_, _) => visibilityChanges.Add(band.Visible);
                    var list = GetField<ManagedDetailsListView>(pane, "_managedDetailsListView");
                    foreach (string path in new[] { first.FullName, second.FullName, folder.FullName })
                    {
                        host.NavigateTo(path);
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                        while (!list.HasLoadedDirectory(path)) await Task.Delay(20, timeout.Token);
                        Assert.True(band.Visible);
                        Assert.Equal(ThemeManager.Surface, band.BackColor);
                    }
                    Assert.DoesNotContain(false, visibilityChanges);
                }
                finally { ThemeManager.SetCurrent(previous); }
            });
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public async Task DarkStartup_ThemesTreeAndCoversLegacyBandBeforeFirstNativeShow()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.DarkStartup.");
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                ApplicationTheme previous = ThemeManager.Current;
                ThemeManager.SetCurrent(ApplicationTheme.Dark);
                try
                {
                    using var pane = new PanelView { Dock = DockStyle.Fill };
                    form.Controls.Add(pane);
                    pane.BeginInitialLoading(folder.FullName);
                    pane.Launch([folder.FullName], deferNativeBrowser: true);
                    var band = GetField<ExplorerCommandBand>(pane, "_explorerCommandBand");
                    Assert.True(band.Visible);
                    Assert.Equal(ThemeManager.Surface, band.BackColor);
                    var newFolder = band.Items.Cast<ToolStripItem>()
                        .Single(item => item.Text == "New folder");
                    Assert.False(newFolder.Enabled);
                    Assert.DoesNotContain(GetField<CommandBar>(pane, "_commandBar")
                        .Items.Cast<ToolStripItem>(), item => item.Text == "New folder");

                    ExplorerHost host = Assert.IsType<ExplorerHost>(pane.ActiveHost);
                    BrowserThread? browser = null;
                    RevealObserver? observer = null;
                    var firstShow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    bool attached = false;
                    Color background = ThemeManager.NavigationPane;
                    host.BrowserLayoutAvailable += (_, _) =>
                    {
                        if (attached) return;
                        attached = true;
                        try
                        {
                            browser = GetField<BrowserThread>(host, "_browserThread");
                            Assert.False(NativeMethods.IsWindowVisible(browser.Handle));
                            Assert.True(band.Visible);
                            Assert.Equal(0, band.Left);
                            Assert.Equal(host.Width, band.Width);
                            browser.Post(() => observer = new RevealObserver(
                                browser.Handle, background, firstShow));
                        }
                        catch (Exception ex) { firstShow.TrySetException(ex); }
                    };
                    try
                    {
                        pane.LaunchPreparedBrowser();
                        await firstShow.Task.WaitAsync(TimeSpan.FromSeconds(15));
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                        while (pane.IsInitialLoading) await Task.Delay(20, timeout.Token);
                        Assert.True(newFolder.Enabled);
                    }
                    finally
                    {
                        if (browser is not null)
                            await browser.InvokeAsync(() => observer?.ReleaseHandle());
                    }
                }
                finally { ThemeManager.SetCurrent(previous); }
            });
        }
        finally { folder.Delete(recursive: true); }
    }

    private static T GetField<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name,
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;

    private sealed class RevealObserver : NativeWindow
    {
        private readonly Color _background;
        private readonly TaskCompletionSource _firstShow;

        internal RevealObserver(IntPtr window, Color background, TaskCompletionSource firstShow)
        {
            _background = background;
            _firstShow = firstShow;
            AssignHandle(window);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0018 && m.WParam != IntPtr.Zero) // WM_SHOWWINDOW
            {
                try
                {
                    IntPtr tree = IntPtr.Zero;
                    NativeMethods.EnumChildWindows(Handle, (child, _) =>
                    {
                        var className = new StringBuilder(64);
                        NativeMethods.GetClassName(child, className, className.Capacity);
                        if (className.ToString() != "SysTreeView32") return true;
                        tree = child;
                        return false;
                    }, IntPtr.Zero);
                    Assert.NotEqual(IntPtr.Zero, tree);
                    int expected = _background.R | (_background.G << 8) | (_background.B << 16);
                    Assert.Equal((IntPtr)expected,
                        NativeMethods.SendMessageI(tree, 0x111F, IntPtr.Zero, IntPtr.Zero)); // TVM_GETBKCOLOR
                    _firstShow.TrySetResult();
                }
                catch (Exception ex) { _firstShow.TrySetException(ex); }
            }
            base.WndProc(ref m);
        }
    }
}
