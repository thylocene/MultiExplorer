using System.Collections.Concurrent;
using System.Reflection;

namespace MultiExplorer.Tests;

public sealed class Direct3DViewportTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Theory]
    [InlineData(96)]
    [InlineData(144)]
    [InlineData(192)]
    [InlineData(240)]
    public async Task ResizeBurst_ReusesGpuBuffersUntilFinalPaint(int dpi)
    {
        using var folder = new SnapshotFolder(100);
        await RunOnStaFormAsync(async form =>
        {
            using var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
            form.Controls.Add(list);
            using var font = new Font("Segoe UI", 9f * dpi / 96);
            list.Font = font;
            typeof(Control).GetField("_deviceDpi", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(list, dpi);
            form.ClientSize = new Size(800 * dpi / 96, 400 * dpi / 96);
            list.SetDirect3DRendering(true);
            list.ShowDirectory(folder.Path, true);
            await WaitUntilAsync(() => list.HasCompletedLoad(folder.Path) && list.Direct3DRenderingActive);
            var surface = (Control)typeof(ManagedDetailsListView)
                .GetField("_direct3DOverlay", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(list)!;
            surface.Update();
            var renderer = (Direct3DPaneRenderer)surface.GetType()
                .GetField("_renderer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(surface)!;
            var chain = (Vortice.DXGI.IDXGISwapChain1)typeof(Direct3DPaneRenderer)
                .GetField("_swapChain", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(renderer)!;
            uint initialWidth = chain.Description1.Width;
            float fontSize = list.BuildDirect3DScene(surface.Bounds)!.FontSizeInPixels;

            // Native column/layout messages may adjust the overlay more than
            // once per frame. No paint/message pump between these notifications.
            for (int step = 0; step < 24; step++)
                surface.Width = (650 + step * 10) * dpi / 96;
            Assert.Equal(initialWidth, chain.Description1.Width);

            // The regular viewport callback corrects the final bounds, without
            // another mouse event or an explicit Update/Refresh after this point.
            form.ClientSize = new Size(900 * dpi / 96, 400 * dpi / 96);
            await WaitUntilAsync(() => surface.Width == list.ClientSize.Width
                && chain.Description1.Width == (uint)surface.Width
                && chain.Description1.Height == (uint)surface.Height);
            Assert.Equal(fontSize, list.BuildDirect3DScene(surface.Bounds)!.FontSizeInPixels);
        });
    }

    [Theory]
    [InlineData(100, false, 96)]
    [InlineData(2048, false, 96)]
    [InlineData(2048, true, 96)]
    [InlineData(2048, false, 144)]
    [InlineData(2048, true, 192)]
    [InlineData(2048, false, 240)]
    public async Task ShiftPaging_RepaintsFinalViewportAndKeepsSelection(int count, bool checkBoxes, int dpi)
    {
        using var folder = new SnapshotFolder(count);
        await RunOnStaFormAsync(async form =>
        {
            using var list = new ManagedDetailsListView { Dock = DockStyle.Fill, CheckBoxes = checkBoxes };
            form.Controls.Add(list);
            using var scaledFont = new Font("Segoe UI", 9f * dpi / 96f);
            list.Font = scaledFont;
            typeof(Control).GetField("_deviceDpi", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(list, dpi);
            typeof(ManagedDetailsListView).GetMethod("UpdateRowHeight", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(list, null);
            form.ClientSize = new Size(800 * dpi / 96, 400 * dpi / 96);
            list.SetDirect3DRendering(true);
            list.ShowDirectory(folder.Path, showHiddenItems: true);
            await WaitUntilAsync(() => list.HasCompletedLoad(folder.Path) && list.Direct3DRenderingActive);
            list.Focus();
            list.Items[0].Selected = true;
            list.Items[0].Focused = true;
            NativeMethods.SendMessageI(list.Handle, 0x1043 /* LVM_SETSELECTIONMARK */, IntPtr.Zero, IntPtr.Zero);
            AssertSurfaceCoversRows(list);
            await Task.Delay(100);
            var overlay = (Control)typeof(ManagedDetailsListView)
                .GetField("_direct3DOverlay", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(list)!;
            bool keyReturned = false;
            int completedKeyRepaints = 0;
            int lastInvalidatedTop = -1;
            Rectangle lastInvalidatedBounds = Rectangle.Empty;
            Direct3DScene? repaintedScene = null;
            overlay.Invalidated += (_, args) =>
            {
                if (!keyReturned) return;
                completedKeyRepaints++;
                lastInvalidatedTop = NativeMethods.SendMessageI(list.Handle, 0x1027 /* LVM_GETTOPINDEX */,
                    IntPtr.Zero, IntPtr.Zero).ToInt32();
                lastInvalidatedBounds = args.InvalidRect;
                repaintedScene = list.BuildDirect3DScene(overlay.Bounds);
            };
            int previousFocus = 0;
            for (int page = 0; page < 10; page++)
            {
                bool down = page < 6;
                keyReturned = false;
                completedKeyRepaints = 0;
                repaintedScene = null;
                SendShiftPageKey(list, down ? Keys.PageDown : Keys.PageUp);
                keyReturned = true;
                // No mouse motion, Update(), Refresh() or forced paint: the
                // navigation itself must schedule the final full-surface frame.
                await Task.Delay(30);
                int top = NativeMethods.SendMessageI(list.Handle, 0x1027 /* LVM_GETTOPINDEX */,
                    IntPtr.Zero, IntPtr.Zero).ToInt32();
                int focused = list.FocusedItem!.Index;
                output.WriteLine($"Page {page + 1} ({(down ? "down" : "up")}): top={top}, focus={focused}, "
                    + $"selected={list.SelectedIndices.Count}, final repaints={completedKeyRepaints}.");
                Assert.True(down ? focused > previousFocus : focused < previousFocus);
                Assert.Equal(Enumerable.Range(0, focused + 1), list.SelectedIndices.Cast<int>());
                Assert.True(completedKeyRepaints > 0,
                    $"No complete frame was queued after native paging finished on page {page + 1}.");
                Assert.Equal(top, lastInvalidatedTop);
                Assert.True(lastInvalidatedBounds.Contains(overlay.ClientRectangle));
                Direct3DScene scene = Assert.IsType<Direct3DScene>(repaintedScene);
                Assert.Equal(list.Items[top].Text, scene.Rows[0].Cells[0].Text);
                Assert.Equal(list.Items[top].Bounds.Top - overlay.Top, scene.Rows[0].Top);
                Assert.True(scene.Rows[^1].Top + scene.Rows[^1].Height >= overlay.Height);
                for (int row = 0; row < scene.Rows.Count; row++)
                    Assert.Equal(top + row <= focused, scene.Rows[row].CheckboxChecked);
                previousFocus = focused;
            }

            // A queued refresh must be harmless if DirectX is turned off before
            // the callback runs, and the GDI list must keep its selection.
            keyReturned = false;
            SendShiftPageKey(list, Keys.PageDown);
            int[] selection = list.SelectedIndices.Cast<int>().ToArray();
            list.SetDirect3DRendering(false);
            await Task.Delay(30);
            Assert.False(list.Direct3DRenderingActive);
            Assert.Equal(selection, list.SelectedIndices.Cast<int>());
        });
    }

    private static void SendShiftPageKey(ListView list, Keys key)
    {
        byte[] original = new byte[256];
        Assert.True(NativeMethods.GetKeyboardState(original));
        try
        {
            byte[] keyboard = new byte[256];
            keyboard[(int)Keys.ShiftKey] = 0x80;
            Assert.True(NativeMethods.SetKeyboardState(keyboard));
            NativeMethods.SendMessageI(list.Handle, 0x0100 /* WM_KEYDOWN */, (IntPtr)key, (IntPtr)1);
            NativeMethods.SendMessageI(list.Handle, 0x0101 /* WM_KEYUP */, (IntPtr)key, IntPtr.Zero);
        }
        finally { NativeMethods.SetKeyboardState(original); }
    }


    [Fact]
    public async Task LargeDirectory_ReportsLoadAndRepeatedFrameCost()
    {
        using var folder = new SnapshotFolder(100000);
        await RunOnStaFormAsync(async form =>
        {
            using var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
            form.Controls.Add(list);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            list.ShowDirectory(folder.Path, showHiddenItems: true);
            await WaitUntilAsync(() => list.HasCompletedLoad(folder.Path));
            output.WriteLine($"100,000 cached entries loaded: {timer.Elapsed.TotalMilliseconds:N1} ms (excludes disk enumeration).");
            Assert.True(list.VirtualMode);
            Rectangle bounds = list.ClientRectangle;
            Direct3DScene scene = list.BuildDirect3DScene(bounds)!;
            Assert.NotEmpty(scene.Rows);
            Assert.True(scene.Rows.Count < 100);

            for (int frame = 0; frame < 20; frame++) list.BuildDirect3DScene(bounds);
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            timer.Restart();
            for (int frame = 0; frame < 400; frame++) list.BuildDirect3DScene(bounds);
            output.WriteLine($"Scene preparation: {timer.Elapsed.TotalMilliseconds / 400:N3} ms/frame; "
                + $"{(GC.GetAllocatedBytesForCurrentThread() - allocated) / 400:N0} bytes/frame.");

            using Direct3DPaneRenderer? renderer = Direct3DPaneRenderer.TryCreateCore(out string? error);
            Assert.True(renderer is not null, error);
            renderer.AttachSurface(form.Handle, bounds.Width, bounds.Height, list.DeviceDpi);
            for (int frame = 0; frame < 5; frame++) renderer.Render(scene);
            allocated = GC.GetAllocatedBytesForCurrentThread();
            timer.Restart();
            for (int frame = 0; frame < 100; frame++) renderer.Render(scene);
            output.WriteLine($"Repeated offscreen frame: {timer.Elapsed.TotalMilliseconds / 100:N3} ms/frame; "
                + $"{(GC.GetAllocatedBytesForCurrentThread() - allocated) / 100:N0} managed bytes/frame.");
        });
    }

    [Theory]
    [InlineData(100)]
    [InlineData(2034)]
    [InlineData(100000)]
    public async Task SelectionSnapshots_WalkSelectedRowsOnlyOnce(int count)
    {
        using var folder = new SnapshotFolder(count);
        await RunOnStaFormAsync(async form =>
        {
            using var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
            form.Controls.Add(list);
            list.ShowDirectory(folder.Path, showHiddenItems: true);
            await WaitUntilAsync(() => list.HasCompletedLoad(folder.Path));
            list.SelectAllItems();

            using var observer = new SelectionQueryObserver(list.Handle);
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            IReadOnlyList<string> paths = list.SelectedPaths;
            HashSet<string> collected = list.CollectSelectedPaths();
            stopwatch.Stop();
            output.WriteLine($"{count} selected rows: {observer.QueryCount:N0} native selection queries, "
                + $"{stopwatch.Elapsed.TotalMilliseconds:N1} ms for two snapshots.");
            Assert.Equal(count, paths.Count);
            Assert.True(collected.SetEquals(paths));
            Assert.True(observer.QueryCount <= 2 * count + 4,
                $"Reading {count} selected rows twice made {observer.QueryCount:N0} selection queries.");

            // A fresh read must follow sparse selections and clearing, without
            // materializing virtual rows or returning the earlier full selection.
            list.SelectedIndices.Clear();
            foreach (int index in new[] { 0, 2, count - 1 }) list.Items[index].Selected = true;
            string[] expected = [paths[0], paths[2], paths[count - 1]];
            Assert.Equal(expected, list.SelectedPaths);
            Assert.True(list.CollectSelectedPaths().SetEquals(expected));
            list.SelectedIndices.Clear();
            Assert.Empty(list.SelectedPaths);
            Assert.Empty(list.CollectSelectedPaths());
        });
    }

    [Fact]
    public async Task SelectionSnapshots_FilteredPaneWalksSelectedRowsOnlyOnce()
    {
        const int count = 2034;
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
        using var folder = new SnapshotFolder(count);
        await RunOnStaFormAsync(async form =>
        {
            using var pane = new PanelView { Dock = DockStyle.Fill };
            using var host = new ExplorerHost(folder.Path);
            form.Controls.Add(pane);
            var list = (ListView)typeof(PanelView).GetField("_filterListView", instance)!.GetValue(pane)!;
            object columns = typeof(PanelView).GetField("_filterColumns", instance)!.GetValue(pane)!;
            DirectorySnapshot snapshot = await DirectorySnapshotCache.GetAsync(folder.Path, CancellationToken.None);
            object rows = typeof(PanelView).GetMethod("BuildFilterItems", BindingFlags.Static
                | BindingFlags.NonPublic)!.Invoke(null, [snapshot, "file-", columns, CancellationToken.None, false])!;
            typeof(PanelView).GetMethod("SetFilterItems", instance)!.Invoke(pane, [rows]);
            list.Visible = true;
            Assert.True(list.Visible);
            var selection = new NativeMethods.LVITEMW
            {
                state = NativeMethods.LVIS_SELECTED,
                stateMask = NativeMethods.LVIS_SELECTED,
            };
            NativeMethods.SendMessageLv(list.Handle, NativeMethods.LVM_SETITEMSTATE, (IntPtr)(-1), ref selection);
            MethodInfo getPaths = typeof(PanelView).GetMethod("GetSelectedPaths", instance)!;
            using (var observer = new SelectionQueryObserver(list.Handle))
            {
                var paths = Assert.IsAssignableFrom<IReadOnlyList<string>>(getPaths.Invoke(pane, [host]));
                Assert.Equal(snapshot.Items.Select(item => item.FullPath).Order(), paths.Order());
                Assert.True(observer.QueryCount <= count + 3,
                    $"Reading {count} filtered selections made {observer.QueryCount:N0} selection queries.");
            }

            list.SelectedIndices.Clear();
            list.Items[count - 1].Selected = true;
            Assert.Equal(list.Items[count - 1].Tag,
                Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<string>>(getPaths.Invoke(pane, [host]))));
            list.SelectedIndices.Clear();
            Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<string>>(getPaths.Invoke(pane, [host])));
        });
    }

    [Fact]
    public async Task Overlay_CoversAllClientRowsWhenHorizontalScrollbarAppearsAndDisappears()
    {
        using var folder = new SnapshotFolder(640);
        await RunOnStaFormAsync(async form =>
        {
            using var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
            form.Controls.Add(list);
            list.SetDirect3DRendering(true);
            list.ShowDirectory(folder.Path, showHiddenItems: true);
            await WaitUntilAsync(() => list.HasCompletedLoad(folder.Path)
                && list.Direct3DRenderingActive);

            // Native scrollbars consume non-client space. The overlay must
            // reach the client edge, with or without horizontal scrolling.
            foreach (ColumnHeader column in list.Columns) column.Width = 80;
            AssertSurfaceCoversRows(list);
            int heightWithoutScrollbar = list.ClientSize.Height;
            Size originalSize = form.ClientSize;

            // Force overflow even after responsive column sizing runs.
            form.ClientSize = new Size(200, originalSize.Height);
            AssertSurfaceCoversRows(list);
            Assert.True(list.ClientSize.Height < heightWithoutScrollbar,
                "The fixture did not display a native horizontal scrollbar.");

            list.Items[639].EnsureVisible();
            AssertSurfaceCoversRows(list);
            form.ClientSize = new Size(180, originalSize.Height + 100);
            AssertSurfaceCoversRows(list);

            form.ClientSize = new Size(originalSize.Width, originalSize.Height + 100);
            AssertSurfaceCoversRows(list);
            Assert.Equal(heightWithoutScrollbar + 100, list.ClientSize.Height);
        });
    }

    [Theory]
    [InlineData(100, false)]
    [InlineData(100, true)]
    [InlineData(100000, false)]
    public async Task Scene_TracksVisibleSelectionWithoutWalkingOffscreenSelections(
        int count, bool checkBoxes)
    {
        using var folder = new SnapshotFolder(count);
        await RunOnStaFormAsync(async form =>
        {
            using var list = new ManagedDetailsListView
            {
                Dock = DockStyle.Fill,
                CheckBoxes = checkBoxes,
            };
            form.Controls.Add(list);
            list.ShowDirectory(folder.Path, showHiddenItems: true);
            await WaitUntilAsync(() => list.HasCompletedLoad(folder.Path));
            Assert.Equal(count >= 512, list.VirtualMode);
            list.SetInputFocus(true);

            AssertSceneSelection(list, _ => false, active: true);
            foreach (int index in new[] { 0, 2, count - 1 }) list.Items[index].Selected = true;
            list.Items[2].Focused = true;
            AssertSceneSelection(list, index => index is 0 or 2 || index == count - 1,
                active: true, focusedIndex: 2);

            list.SelectAllItems();
            AssertSceneSelection(list, _ => true, active: true, focusedIndex: 2);
            list.Items[count - 1].EnsureVisible();
            Assert.True(NativeMethods.GetScrollPos(list.Handle, NativeMethods.SB_VERT) > 0);
            AssertSceneSelection(list, _ => true, active: true, focusedIndex: 2);

            list.SetInputFocus(false);
            AssertSceneSelection(list, _ => true, active: false, focusedIndex: 2);
            list.SelectedIndices.Clear();
            AssertSceneSelection(list, _ => false, active: false);
        });
    }

    private static void AssertSurfaceCoversRows(ManagedDetailsListView list)
    {
        // Off-screen windows are clipped out of natural painting; deliver the
        // same message that synchronizes the surface in a visible window.
        NativeMethods.SendMessageI(list.Handle, 0x000F /* WM_PAINT */, IntPtr.Zero, IntPtr.Zero);
        var overlay = Assert.IsAssignableFrom<Control>(typeof(ManagedDetailsListView)
            .GetField("_direct3DOverlay", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(list));
        Assert.True(list.Direct3DRenderingActive);
        Assert.True(NativeMethods.GetClientRect(list.Handle, out var client));
        IntPtr header = NativeMethods.SendMessageI(list.Handle, 0x101F /* LVM_GETHEADER */,
            IntPtr.Zero, IntPtr.Zero);
        Assert.True(NativeMethods.GetWindowRect(header, out var headerBounds));
        int rowsTop = list.PointToClient(new Point(headerBounds.Left, headerBounds.Bottom)).Y;
        Assert.Equal(Rectangle.FromLTRB(0, rowsTop, client.Right, client.Bottom), overlay.Bounds);
        Direct3DScene scene = Assert.IsType<Direct3DScene>(list.BuildDirect3DScene(overlay.Bounds));
        Assert.NotEmpty(scene.Rows);
    }

    private static void AssertSceneSelection(ManagedDetailsListView list,
        Func<int, bool> isSelected, bool active, int focusedIndex = -1)
    {
        int topIndex = NativeMethods.GetScrollPos(list.Handle, NativeMethods.SB_VERT);
        Direct3DScene scene;
        int selectionQueries;
        using (var observer = new SelectionQueryObserver(list.Handle))
        {
            scene = Assert.IsType<Direct3DScene>(list.BuildDirect3DScene(list.ClientRectangle));
            selectionQueries = observer.QueryCount;
        }

        Assert.NotEmpty(scene.Rows);
        Assert.True(scene.Rows.Count < list.Items.Count);
        Assert.True(selectionQueries <= scene.Rows.Count + 2,
            $"Rendering {scene.Rows.Count} visible rows made {selectionQueries} selection queries.");
        for (int offset = 0; offset < scene.Rows.Count; offset++)
        {
            int index = topIndex + offset;
            bool selected = isSelected(index);
            Direct3DRowScene row = scene.Rows[offset];
            Assert.Equal(list.CheckBoxes, row.HasCheckbox);
            Assert.Equal(selected, row.CheckboxChecked);
            Assert.Equal(selected && index == focusedIndex, row.Focused);
            Assert.Equal(selected
                ? active ? ThemeManager.ActiveSelection : ThemeManager.InactiveSelection
                : ThemeManager.Window, row.Background);
        }
    }

    // Count actual native selection queries instead of asserting a flaky
    // timing threshold: snapshots scale with selection, painting with visible rows.
    private sealed class SelectionQueryObserver : NativeWindow, IDisposable
    {
        internal int QueryCount { get; private set; }

        internal SelectionQueryObserver(IntPtr handle) => AssignHandle(handle);

        protected override void WndProc(ref Message m)
        {
            if (m.Msg is 0x102C /* LVM_GETITEMSTATE */ or 0x1032 /* LVM_GETSELECTEDCOUNT */
                || m.Msg == NativeMethods.LVM_GETNEXTITEM
                    && (m.LParam.ToInt64() & 0x0002 /* LVNI_SELECTED */) != 0)
                QueryCount++;
            base.WndProc(ref m);
        }

        public void Dispose() => ReleaseHandle();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }

    private static async Task RunOnStaFormAsync(Func<Form, Task> action)
    {
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new Form
                {
                    ShowInTaskbar = false,
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(-30000, -30000),
                    ClientSize = new Size(800, 400),
                    AutoScaleDimensions = new SizeF(96f, 96f),
                    AutoScaleMode = AutoScaleMode.Dpi,
                };
                form.Shown += async (_, _) =>
                {
                    try { await action(form); complete.TrySetResult(); }
                    catch (Exception ex) { complete.TrySetException(ex); }
                    finally { form.Close(); }
                };
                Application.Run(form);
            }
            catch (Exception ex) { complete.TrySetException(ex); }
            finally { exited.TrySetResult(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await complete.Task.WaitAsync(TimeSpan.FromSeconds(45));
        await exited.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private sealed class SnapshotFolder : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("MultiExplorer.Direct3DViewport.");
        private readonly ConcurrentDictionary<string, DirectorySnapshotCache.SnapshotState> _snapshots =
            (ConcurrentDictionary<string, DirectorySnapshotCache.SnapshotState>)typeof(DirectorySnapshotCache)
                .GetField("Snapshots", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;

        internal string Path => _folder.FullName;

        internal SnapshotFolder(int count)
        {
            // Exercise a genuinely large virtual list without creating 100,000
            // disk files. No file operations are performed on these entries.
            var snapshot = new DirectorySnapshot(Path, DateTime.UtcNow,
                Enumerable.Range(0, count).Select(index => new DirectorySnapshotItem(
                    $"file-{index:D6}.txt", System.IO.Path.Combine(Path, $"file-{index:D6}.txt"),
                    DateTime.Today, DateTime.Today, FileAttributes.Normal, 1)).ToArray());
            Assert.True(_snapshots.TryAdd(Path,
                new DirectorySnapshotCache.SnapshotState(Path, (_, _) => Task.FromResult(snapshot))));
        }

        public void Dispose()
        {
            DirectorySnapshotCache.Invalidate(Path);
            _snapshots.TryRemove(Path, out _);
            _folder.Delete();
        }
    }
}
