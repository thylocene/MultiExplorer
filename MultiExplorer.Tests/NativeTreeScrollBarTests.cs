namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class NativeTreeScrollBarTests
{
    [Fact]
    public async Task NavigationTrackMatchesSharedPaletteAndKeepsNativeScrolling()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            ThemeManager.SetCurrent(ApplicationTheme.Dark);
            try
            {
                owner.TopMost = true;
                Rectangle working = Screen.FromControl(owner).WorkingArea;
                owner.Location = new Point(working.Left + 40, working.Top + 40);
                using var tree = CreateTree();
                tree.Dock = DockStyle.Fill;
                owner.Controls.Add(tree);
                ThemeManager.ApplyNativeWindow(tree.Handle);
                // WinForms subclasses SysTreeView32 with its own class name;
                // attach explicitly to this controlled, non-Shell test tree.
                NativeTreeScrollBar.Attach(tree.Handle);
                owner.Update();
                await Task.Delay(80);
                Control surface = Assert.Single(Surfaces(owner.Handle));
                Assert.True(surface.Visible);
                Assert.Equal(NativeMethods.GetParent(tree.Handle), NativeMethods.GetParent(surface.Handle));
                Assert.Equal((IntPtr)(-1), NativeMethods.SendMessageI(surface.Handle, 0x0084, IntPtr.Zero, IntPtr.Zero));
                AssertTrack(surface);
                tree.SelectedNode = tree.Nodes[0];
                int before = NativeMethods.GetScrollPos(tree.Handle, NativeMethods.SB_VERT);
                NativeMethods.SendMessageI(tree.Handle, 0x0115 /* WM_VSCROLL */, (IntPtr)3 /* SB_PAGEDOWN */, IntPtr.Zero);
                Assert.True(NativeMethods.GetScrollPos(tree.Handle, NativeMethods.SB_VERT) > before);
                Assert.Same(tree.Nodes[0], tree.SelectedNode);
                AssertTrack(surface);
                await Task.Delay(80);
                using (var image = new Bitmap(surface.Width, surface.Height))
                {
                    using (Graphics graphics = Graphics.FromImage(image))
                        graphics.CopyFromScreen(surface.PointToScreen(Point.Empty), Point.Empty, image.Size);
                    Assert.Equal(ThemeManager.Surface.ToArgb(), image.GetPixel(0, image.Height / 2).ToArgb());
                }
                string? diagnostics = Environment.GetEnvironmentVariable("MULTIEXPLORER_NAV_SCROLL_DIAGNOSTICS");
                if (diagnostics is not null)
                {
                    Directory.CreateDirectory(diagnostics);
                    using var image = new Bitmap(owner.Width, owner.Height);
                    using (Graphics graphics = Graphics.FromImage(image))
                        graphics.CopyFromScreen(owner.Location, Point.Empty, image.Size);
                    image.Save(Path.Combine(diagnostics, "navigation-scrollbar-dark.png"));
                }
                ThemeManager.ApplyNativeWindow(tree.Handle);
                Assert.Single(Surfaces(owner.Handle));
                ThemeManager.SetCurrent(ApplicationTheme.Light);
                ThemeManager.ApplyNativeWindow(tree.Handle);
                Assert.False(surface.Visible);
                ThemeManager.SetCurrent(ApplicationTheme.Dark);
                ThemeManager.ApplyNativeWindow(tree.Handle);
                Assert.True(surface.Visible);
                AssertTrack(surface);
                tree.Nodes.Clear();
                tree.Update();
                Assert.False(surface.Visible);
                tree.Nodes.AddRange(Enumerable.Range(0, 100).Select(index => new TreeNode($"Folder {index:000}")).ToArray());
                tree.Update();
                Assert.True(surface.Visible);
                tree.Dispose();
                Assert.True(surface.IsDisposed);
                Assert.Empty(Surfaces(owner.Handle));
            }
            finally { ThemeManager.SetCurrent(previous); }
        });
    }

    [Fact]
    public async Task NativeParentAndScrollbarRemainOnTheBrowserThread()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            ThemeManager.SetCurrent(ApplicationTheme.Dark);
            using var browser = new BrowserThread(owner.Handle, 300, 160);
            TreeView? tree = null;
            Control? surface = null;
            try
            {
                await browser.InvokeAsync(() =>
                {
                    tree = CreateTree();
                    tree.Bounds = new Rectangle(0, 0, 280, 140);
                    NativeMethods.SetParent(tree.Handle, browser.Handle);
                    NativeMethods.ShowWindow(tree.Handle, 5 /* SW_SHOW */);
                    ThemeManager.ApplyNativeWindow(browser.Handle);
                    NativeTreeScrollBar.Attach(tree.Handle);
                    tree.Update();
                    surface = Assert.Single(Surfaces(browser.Handle));
                    Assert.Equal(NativeMethods.GetWindowThreadProcessId(tree.Handle, out _),
                        NativeMethods.GetWindowThreadProcessId(surface.Handle, out _));
                    AssertTrack(surface);
                });
                Assert.Throws<InvalidOperationException>(() => NativeTreeScrollBar.Attach(tree!.Handle));
            }
            finally
            {
                await browser.InvokeAsync(() => tree?.Dispose());
                if (surface is not null) Assert.True(surface.IsDisposed);
                await browser.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(3));
                ThemeManager.SetCurrent(previous);
            }
        });
    }

    private static TreeView CreateTree()
    {
        var tree = new TreeView { BackColor = ThemeManager.NavigationPane, ForeColor = ThemeManager.Text };
        tree.Nodes.AddRange(Enumerable.Range(0, 100).Select(index => new TreeNode($"Folder {index:000}")).ToArray());
        return tree;
    }

    private static List<Control> Surfaces(IntPtr parent)
    {
        var surfaces = new List<Control>();
        NativeMethods.EnumChildWindows(parent, (window, _) =>
        {
            if (Control.FromHandle(window) is { Name: "navigationScrollBarTheme" } surface)
                surfaces.Add(surface);
            return true;
        }, IntPtr.Zero);
        return surfaces;
    }

    private static void AssertTrack(Control surface)
    {
        using var image = new Bitmap(surface.Width, surface.Height);
        surface.DrawToBitmap(image, surface.ClientRectangle);
        Assert.Equal(ThemeManager.Surface.ToArgb(), image.GetPixel(0, image.Height / 2).ToArgb());
    }
}
