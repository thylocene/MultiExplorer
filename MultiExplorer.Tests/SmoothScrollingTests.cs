using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class SmoothScrollingTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void MotionAccumulatesReversesAndClampsWithoutDependingOnFrameRate()
    {
        var frequent = new ScrollMotion();
        var sparse = new ScrollMotion();
        Assert.True(frequent.Add(0, 100, 500, 0));
        Assert.True(sparse.Add(0, 100, 500, 0));
        foreach (int time in Enumerable.Range(1, 6).Select(index => index * 10)) frequent.Advance(time);
        Assert.Equal(frequent.Position, sparse.Advance(60), 8);
        Assert.InRange(frequent.Position, 1, 99);
        Assert.True(frequent.Add(0, 100, 500, 60));
        Assert.Equal(200, frequent.Target);
        double beforeReverse = frequent.Advance(70);
        Assert.True(frequent.Add(beforeReverse, -40, 500, 70));
        Assert.Equal(beforeReverse - 40, frequent.Target, 8);
        Assert.Equal(frequent.Target, frequent.Advance(190));
        Assert.False(frequent.Active);
        Assert.True(frequent.Add(frequent.Position, 10000, 500, 200));
        Assert.Equal(500, frequent.Advance(400));
        Assert.False(frequent.Add(500, 1, 500, 500));
        Assert.True(frequent.Add(500, -10000, 500, 500));
        Assert.Equal(0, frequent.Advance(700));
        Assert.False(frequent.Add(0, double.NaN, 500, 700));
    }

    [Theory]
    [InlineData("panel")]
    [InlineData("list")]
    [InlineData("tree")]
    [InlineData("text")]
    [InlineData("textbox")]
    [InlineData("grid")]
    [InlineData("listbox")]
    public Task PostedWheelMessagesAnimateSupportedControlsAndStopAtIdle(string kind) =>
        PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            using var scrolling = new SmoothWheelMessageFilter(motionEnabled: () => true);
            using Control control = CreateControl(kind);
            control.Dock = DockStyle.Fill;
            form.Controls.Add(control);
            control.CreateControl();
            await Task.Delay(30);
            if (control is ListBox box) box.TopIndex = 0;
            int initial = Position(control);
            Message firstWheel = Message.Create(control.Handle, 0x020A, (nint)(-120 << 16), 0);
            Assert.True(scrolling.PreFilterMessage(ref firstWheel), $"{kind} must use the animated adapter: "
                + $"owner={Control.FromChildHandle(control.Handle)?.GetType().Name}, size={control.Size}, position={initial}, "
                + $"keys={Control.ModifierKeys}, lines={SystemInformation.MouseWheelScrollLines}.");
            Assert.Equal(initial, Position(control));
            Assert.True(PostMessage(control.Handle, 0x020A, (nint)(-120 << 16), 0));
            await NavigationPolishTests.Until(() => Position(control) > initial);
            await Task.Delay(180);
            int settled = Position(control);
            Assert.True(settled > initial);
            await Task.Delay(100);
            Assert.Equal(settled, Position(control));
            Assert.True(PostMessage(control.Handle, 0x020A, (nint)(120 << 16), 0));
            await NavigationPolishTests.Until(() => Position(control) < settled);
            await Task.Delay(180);
            Assert.InRange(Position(control), 0, settled - 1);
        });

    [Fact]
    public Task DisabledPolicyLeavesNativeWheelMessagesUntouchedAndStopsActiveMotion() =>
        PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            bool enabled = false;
            using var scrolling = new SmoothWheelMessageFilter(motionEnabled: () => enabled);
            using var panel = new Panel { Dock = DockStyle.Fill, AutoScroll = true, AutoScrollMinSize = new(3000, 6000) };
            form.Controls.Add(panel);
            Message wheel = Message.Create(panel.Handle, 0x020A, (nint)(-120 << 16), 0);
            Assert.False(scrolling.PreFilterMessage(ref wheel));
            enabled = true;
            Assert.True(scrolling.PreFilterMessage(ref wheel));
            enabled = false;
            Point before = panel.AutoScrollPosition;
            await Task.Delay(180);
            Assert.Equal(before, panel.AutoScrollPosition);
        });

    [Fact]
    public Task NativeThreadPolicyScrollsAStandaloneTreeWithoutAnExplorerBrowser() =>
        PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            using var policy = new SmoothWheelMessageFilter(registerWithApplication: false, motionEnabled: () => true);
            Application.AddMessageFilter(policy);
            try
            {
                using var tree = CreateTree();
                tree.Dock = DockStyle.Fill;
                form.Controls.Add(tree);
                Message firstWheel = Message.Create(tree.Handle, 0x020A, (nint)(-120 << 16), 0);
                Assert.True(policy.PreFilterMessage(ref firstWheel));
                PostMessage(tree.Handle, 0x020A, (nint)(-120 << 16), 0);
                await NavigationPolishTests.Until(() => Position(tree) > 0);
                await Task.Delay(180);
                Assert.True(Position(tree) > 0);
            }
            finally { Application.RemoveMessageFilter(policy); }
        });

    [Fact]
    public Task PixelPanelsKeepAxesIndependentAndInputCancelsPendingMotion() =>
        PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            using var scrolling = new SmoothWheelMessageFilter(motionEnabled: () => true);
            using var panel = new Panel { Dock = DockStyle.Fill, AutoScroll = true, AutoScrollMinSize = new(4000, 4000) };
            form.Controls.Add(panel);
            PostMessage(panel.Handle, 0x020A, (nint)(-120 << 16), 0);
            await NavigationPolishTests.Until(() => -panel.AutoScrollPosition.Y > 0);
            await Task.Delay(180);
            int vertical = panel.AutoScrollPosition.Y;
            PostMessage(panel.Handle, 0x020E, (nint)(120 << 16), 0);
            await NavigationPolishTests.Until(() => -panel.AutoScrollPosition.X > 0);
            await Task.Delay(180);
            Assert.Equal(vertical, panel.AutoScrollPosition.Y);
            Assert.True(panel.AutoScrollPosition.X < 0);
            Message zoom = Message.Create(panel.Handle, 0x020A, (nint)((-120 << 16) | 8), 0);
            Assert.False(scrolling.PreFilterMessage(ref zoom));
            Message wheel = Message.Create(panel.Handle, 0x020A, (nint)(-120 << 16), 0);
            Assert.True(scrolling.PreFilterMessage(ref wheel));
            Message key = Message.Create(panel.Handle, 0x0100, (nint)Keys.Home, 0);
            scrolling.PreFilterMessage(ref key);
            Point stopped = panel.AutoScrollPosition;
            await Task.Delay(180);
            Assert.Equal(stopped, panel.AutoScrollPosition);
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task BreadcrumbsAndTabStripsAnimateOverflowWithoutChangingSelection(bool tabs) =>
        PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            using var scrolling = new SmoothWheelMessageFilter(motionEnabled: () => true);
            using Control bar = tabs ? new TabBar() : new PathBar();
            bar.Width = 400;
            form.Controls.Add(bar);
            if (bar is TabBar tabBar)
                tabBar.SetTabs(Enumerable.Range(0, 20).Select(index => $"Folder {index}").ToArray(),
                    Enumerable.Range(0, 20).Select(index => $"Folder {index}").ToArray(), 0);
            else ((PathBar)bar).SetPath(@"C:\one\two\three\four\five\six\seven\eight\nine\ten\eleven\twelve");
            _ = bar.Handle;
            await Task.Delay(30);
            using (var bitmap = new Bitmap(bar.Width, bar.Height))
                bar.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
            int before = Offset(bar);
            int direction = tabs ? -120 : 120;
            Message firstWheel = Message.Create(bar.Handle, 0x020A, (nint)(direction << 16), 0);
            Assert.True(scrolling.PreFilterMessage(ref firstWheel), $"Overflow must be scrollable: {bar.GetType().Name}.");
            PostMessage(bar.Handle, 0x020A, (nint)(direction << 16), 0);
            await Task.Delay(180);
            output.WriteLine($"{bar.GetType().Name} offset: {before} -> {Offset(bar)}");
            Assert.True(tabs ? Offset(bar) > before : Offset(bar) < before);
        });

    [Theory]
    [InlineData(96)] [InlineData(144)] [InlineData(192)] [InlineData(240)]
    public Task Direct3DRowsMoveByFractionalPixelsAndClickTargetsFollowTheirPosition(int dpi) =>
        PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            string root = Directory.CreateTempSubdirectory("MultiExplorer.PixelScrolling.").FullName;
            try
            {
                var snapshot = new DirectorySnapshot(root, DateTime.UtcNow, Enumerable.Range(0, 1000)
                    .Select(index => new DirectorySnapshotItem($"file-{index:D4}.txt", Path.Combine(root, $"file-{index:D4}.txt"),
                        DateTime.Today, DateTime.Today, FileAttributes.Normal, 1)).ToArray());
                using var list = new ManagedDetailsListView((_, _) => Task.FromResult(snapshot)) { Dock = DockStyle.Fill };
                form.Controls.Add(list);
                using var font = new Font("Segoe UI", 9f * dpi / 96);
                list.Font = font;
                typeof(Control).GetField("_deviceDpi", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(list, dpi);
                typeof(ManagedDetailsListView).GetMethod("UpdateRowHeight", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(list, null);
                list.SetDirect3DRendering(true);
                list.ShowDirectory(root, true);
                await NavigationPolishTests.Until(() => list.HasLoadedDirectory(root) && list.Direct3DRenderingActive);
                const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
                var surface = (Control)typeof(ManagedDetailsListView).GetField("_direct3DOverlay", hidden)!.GetValue(list)!;
                Direct3DScene before = list.BuildDirect3DScene(surface.Bounds)!;
                double distance = before.Rows[0].Height / 2d;
                typeof(ManagedDetailsListView).GetMethod("ApplySmoothWheel", hidden)!.Invoke(list, [distance]);
                Direct3DScene moved = list.BuildDirect3DScene(surface.Bounds)!;
                Assert.Equal(before.Rows[0].Top - distance, moved.Rows[0].Top, 3);
                Assert.Equal(before.Rows[0].Height, moved.Rows[0].Height);
                Assert.InRange(moved.Rows.Count, list.ClientSize.Height / (int)moved.Rows[0].Height, 100);
                // Click in the exposed upper half of row 1, above its native unshifted top.
                int y = (int)(list.Items[1].Bounds.Top - distance / 2);
                nint point = (nint)((y << 16) | 80);
                PostMessage(list.Handle, 0x0201, 1, point);
                PostMessage(list.Handle, 0x0202, 0, point);
                await NavigationPolishTests.Until(() => list.SelectedPath == snapshot.Items[1].FullPath
                    && (double)typeof(ManagedDetailsListView).GetField("_smoothPixelOffset", hidden)!.GetValue(list)! == 0);
                Assert.Equal(snapshot.Items[1].FullPath, list.SelectedPath);
                Assert.Equal(0d, typeof(ManagedDetailsListView).GetField("_smoothPixelOffset", hidden)!.GetValue(list));
                ManagedContextMenuEventArgs? menu = null;
                list.ContextMenuRequested += (_, args) => menu = args;
                typeof(ManagedDetailsListView).GetMethod("ApplySmoothWheel", hidden)!.Invoke(list, [distance]);
                // Native NM_RCLICK uses the physical cursor position, which is
                // intentionally outside this off-screen test form. Verify the
                // translated event's target and original popup coordinates.
                object[] mouseUp = [Message.Create(list.Handle, 0x0205, 0, point)];
                typeof(ManagedDetailsListView).GetMethod("PrepareSmoothWheelInput", hidden)!.Invoke(list, mouseUp);
                var translated = (Message)mouseUp[0];
                int translatedY = unchecked((short)(translated.LParam.ToInt64() >> 16));
                typeof(ManagedDetailsListView).GetMethod("OnMouseUp", hidden, null,
                    [typeof(object), typeof(MouseEventArgs)], null)!.Invoke(list,
                        [list, new MouseEventArgs(MouseButtons.Right, 1, 80, translatedY, 0)]);
                Assert.NotNull(menu);
                Assert.Equal(snapshot.Items[1].FullPath, menu!.Path);
                Assert.Equal(new Point(80, y), menu.Location);
                using var scrolling = new SmoothWheelMessageFilter(motionEnabled: () => true);
                PostMessage(list.Handle, 0x020A, (nint)(-120 << 16), 0);
                await NavigationPolishTests.Until(() => NativeMethods.GetScrollPos(list.Handle, NativeMethods.SB_VERT) > 0);
                await Task.Delay(180);
                list.SetDirect3DRendering(false);
                Assert.Equal(0d, typeof(ManagedDetailsListView).GetField("_smoothPixelOffset", hidden)!.GetValue(list));
            }
            finally { Directory.Delete(root, recursive: true); }
        });

    private static Control CreateControl(string kind) => kind switch
    {
        "panel" => new Panel { AutoScroll = true, AutoScrollMinSize = new(3000, 6000) },
        "list" => CreateList(),
        "tree" => CreateTree(),
        "text" => new RichTextBox { Text = string.Join('\n', Enumerable.Range(0, 500).Select(index => $"Line {index}")) },
        "textbox" => new TextBox { Multiline = true, ScrollBars = ScrollBars.Both,
            Text = string.Join("\r\n", Enumerable.Range(0, 500).Select(index => $"Line {index}")) },
        "grid" => CreateGrid(),
        "listbox" => CreateListBox(),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
    private static ListView CreateList()
    {
        var list = new ListView { View = View.Details };
        list.Columns.Add("Name", 300);
        list.Items.AddRange(Enumerable.Range(0, 500).Select(index => new ListViewItem($"Item {index}")).ToArray());
        return list;
    }
    private static TreeView CreateTree()
    {
        var tree = new TreeView();
        tree.Nodes.AddRange(Enumerable.Range(0, 500).Select(index => new TreeNode($"Item {index}")).ToArray());
        return tree;
    }
    private static DataGridView CreateGrid() => new()
    {
        AutoGenerateColumns = true,
        DataSource = new BindingList<Row>(Enumerable.Range(0, 500).Select(index => new Row(index)).ToList()),
    };
    private sealed record Row(int Value);
    private static ListBox CreateListBox()
    {
        var box = new ListBox();
        box.Items.AddRange(Enumerable.Range(0, 500).Select(index => (object)$"Item {index}").ToArray());
        return box;
    }
    private static int Position(Control control) => control switch
    {
        Panel panel => -panel.AutoScrollPosition.Y,
        DataGridView grid => grid.FirstDisplayedScrollingRowIndex,
        RichTextBox text => text.GetLineFromCharIndex(text.GetCharIndexFromPosition(new(1, 1))),
        TextBox text => text.GetLineFromCharIndex(text.GetCharIndexFromPosition(new(1, 1))),
        ListBox box => box.TopIndex,
        _ => NativeMethods.GetScrollPos(control.Handle, NativeMethods.SB_VERT),
    };
    private static int Offset(Control control) => (int)control.GetType()
        .GetField("_scrollOffset", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(control)!;
    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(nint window, uint message, nint first, nint second);
}
