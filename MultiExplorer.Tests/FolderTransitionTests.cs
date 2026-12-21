using System.Reflection;
using System.Security.Cryptography;
using System.Runtime.InteropServices;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class FolderTransitionTests
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public Task PendingNavigationProvidesEveryVirtualSubitem() =>
        PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            using var folders = new Fixture();
            var ready = new TaskCompletionSource<DirectorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var list = new ManagedDetailsListView((path, token) => path == folders.First
                ? Task.FromResult(Snapshot(path, "before", 600)) : ready.Task.WaitAsync(token)) { Dock = DockStyle.Fill };
            form.Controls.Add(list);
            list.ShowDirectory(folders.First, true);
            await NavigationPolishTests.Until(() => list.HasLoadedDirectory(folders.First));
            Assert.True(list.VirtualMode);
            list.ShowDirectory(folders.Second, true);
            Assert.True(list.HasNavigationPresentation(folders.Second));
            Assert.Equal(600, list.VirtualListSize);
            Assert.Empty(list.SelectedPaths);

            list.SetVisibleColumns(
            [
                .. list.VisibleColumnDefinitions,
                new("System.StorageProviderState", "Availability", 140, 99),
                new("System.FilePlaceholderStatus", "Status", 140, 99),
            ]);
            foreach (int index in new[] { 0, 599 })
            {
                var request = new RetrieveVirtualItemEventArgs(index);
                typeof(ManagedDetailsListView).GetMethod("OnRetrieveVirtualItem", Hidden | BindingFlags.DeclaredOnly)!
                    .Invoke(list, [list, request]);
                Assert.NotNull(request.Item);
                Assert.True(request.Item.SubItems.Count >= list.Columns.Count);
                Assert.Null(request.Item.Tag);
                Assert.All(request.Item.SubItems.Cast<ListViewItem.ListViewSubItem>(), cell => Assert.Empty(cell.Text));
            }

            // Exercise the native request that previously reached WmReflectNotify
            // with an incomplete placeholder and opened the exception dialog.
            IntPtr text = Marshal.AllocHGlobal(128);
            try
            {
                Marshal.WriteInt16(text, 0);
                var item = new NativeMethods.LVITEMW
                {
                    iSubItem = list.Columns.Count - 1,
                    pszText = text,
                    cchTextMax = 64,
                };
                NativeMethods.SendMessageLv(list.Handle, 0x1073 /* LVM_GETITEMTEXTW */, IntPtr.Zero, ref item);
                Assert.Equal(string.Empty, Marshal.PtrToStringUni(text));
            }
            finally { Marshal.FreeHGlobal(text); }

            ready.SetResult(Snapshot(folders.Second, "after", 20));
            await NavigationPolishTests.Until(() => list.HasLoadedDirectory(folders.Second));
            Assert.Contains("after", list.Items[0].Text);
            Assert.True(list.Items[0].SubItems.Count >= list.Columns.Count);
        });

    [Fact]
    public Task ChangingVirtualColumnsRecreatesCachedRowValues() =>
        PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            using var folders = new Fixture();
            using var list = new ManagedDetailsListView((path, _) => Task.FromResult(Snapshot(path, "file", 600)))
                { Dock = DockStyle.Fill };
            form.Controls.Add(list);
            list.ShowDirectory(folders.First, true);
            await NavigationPolishTests.Until(() => list.HasLoadedDirectory(folders.First));
            Assert.True(list.VirtualMode);
            ListViewItem cached = list.Items[0];
            string name = cached.Text;
            string type = cached.SubItems[2].Text;
            var columns = list.VisibleColumnDefinitions.ToArray();
            list.SetVisibleColumns([columns[0], columns[2]]);
            ListViewItem changed = list.Items[0];
            Assert.NotSame(cached, changed);
            Assert.Equal(name, changed.Text);
            Assert.Equal(type, changed.SubItems[1].Text);
            list.SetVisibleColumns(
            [
                .. columns,
                new("System.StorageProviderState", "Availability", 140, 99),
            ]);
            Assert.True(list.Items[0].SubItems.Count >= list.Columns.Count);
            Assert.Equal(name, list.Items[0].Text);
        });

    [Fact]
    public Task SmallerFoldersKeepTheExistingVirtualHandleAndRenderer() =>
        PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            using var folders = new Fixture();
            using var list = new ManagedDetailsListView((path, _) => Task.FromResult(
                Snapshot(path, "file", path == folders.First ? 600 : 5))) { Dock = DockStyle.Fill };
            form.Controls.Add(list);
            list.ShowDirectory(folders.First, true);
            await NavigationPolishTests.Until(() => list.HasLoadedDirectory(folders.First));
            nint handle = list.Handle;
            list.ShowDirectory(folders.Second, true);
            await NavigationPolishTests.Until(() => list.HasLoadedDirectory(folders.Second));
            Assert.True(list.VirtualMode);
            Assert.Equal(5, list.VirtualListSize);
            Assert.Equal(handle, list.Handle);
            list.ShowDirectory(folders.First, true);
            await NavigationPolishTests.Until(() => list.HasLoadedDirectory(folders.First));
            Assert.Equal(handle, list.Handle);
        });

    [Theory]
    [InlineData(false, 96)] [InlineData(false, 144)] [InlineData(false, 192)] [InlineData(false, 240)]
    [InlineData(true, 96)] [InlineData(true, 144)] [InlineData(true, 192)] [InlineData(true, 240)]
    public Task PendingFolderKeepsItsFrameWithoutExposingOldPathsAndRevealsReadyRows(bool gpu, int dpi) =>
        PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            using var folders = new Fixture();
            var ready = new TaskCompletionSource<DirectorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            DirectorySnapshot first = Snapshot(folders.First, "before", 600);
            using var list = new ManagedDetailsListView((path, token) => path == folders.First
                ? Task.FromResult(first) : ready.Task.WaitAsync(token)) { Dock = DockStyle.Fill };
            form.Controls.Add(list);
            using var font = new Font("Segoe UI", 9f * dpi / 96);
            list.Font = font;
            typeof(Control).GetField("_deviceDpi", Hidden)!.SetValue(list, dpi);
            typeof(ManagedDetailsListView).GetMethod("UpdateRowHeight", Hidden)!.Invoke(list, null);
            list.SetDirect3DRendering(gpu);
            list.ShowDirectory(folders.First, true);
            await NavigationPolishTests.Until(() => list.HasLoadedDirectory(folders.First) && (!gpu || list.Direct3DRenderingActive));
            list.Items[5].Selected = true;
            using Bitmap? before = gpu ? null : Capture(list);
            object? priorScene = gpu ? Scene(list) : null;
            list.ShowDirectory(folders.Second, true);
            Assert.True(list.HasNavigationPresentation(folders.Second));
            Assert.True(list.Visible);
            Assert.Empty(list.SelectedPaths);
            Assert.Null(list.SelectedPath);
            Assert.Equal(600, list.VirtualListSize);
            if (gpu)
            {
                Direct3DScene held = Scene(list);
                Assert.Equal(((Direct3DScene)priorScene!).Rows.Select(row => row.Cells[0].Text),
                    held.Rows.Select(row => row.Cells[0].Text));
            }
            else
            {
                var surface = (FolderTransitionSurface)Field(list, "pnlFolderTransition");
                var held = (Bitmap)surface.GetType().GetField("_previous", Hidden)!.GetValue(surface)!;
                Assert.Equal(Hash(before!), Hash(held));
                Assert.True(HasInk(held, list.BackColor), "The retained frame must contain file rows, not a blank bitmap.");
            }
            // Waiting does not replace the held frame with an empty list.
            await Task.Delay(80);
            Assert.True(list.HasNavigationPresentation(folders.Second));
            ready.SetResult(Snapshot(folders.Second, "after", 700));
            await NavigationPolishTests.Until(() => list.HasLoadedDirectory(folders.Second));
            Assert.Equal(700, list.Items.Count);
            Assert.Contains("after", list.Items[0].Text);
            Assert.Empty(list.SelectedPaths);
            if (!gpu)
            {
                var surface = (FolderTransitionSurface)Field(list, "pnlFolderTransition");
                var next = (Bitmap)surface.GetType().GetField("_next", Hidden)!.GetValue(surface)!;
                Assert.True(HasInk(next, list.BackColor), "The prepared frame must contain the new folder's rows.");
                Assert.NotEqual(Hash(before!), Hash(next));
                string? captureRoot = Environment.GetEnvironmentVariable("MULTIEXPLORER_TRANSITION_CAPTURE");
                if (dpi == 96 && !string.IsNullOrWhiteSpace(captureRoot))
                {
                    Directory.CreateDirectory(captureRoot);
                    before!.Save(Path.Combine(captureRoot, "previous.png"));
                    next.Save(Path.Combine(captureRoot, "prepared.png"));
                    float progress = surface.Progress;
                    surface.Progress = 0.5f;
                    using var blend = new Bitmap(surface.Width, surface.Height);
                    surface.DrawToBitmap(blend, new Rectangle(Point.Empty, blend.Size));
                    blend.Save(Path.Combine(captureRoot, "blend.png"));
                    surface.Progress = progress;
                }
            }
            if (gpu)
            {
                var overlay = (Control)Field(list, "_direct3DOverlay");
                overlay.Update(); // Exercise the actual GPU layer/composition path.
                Assert.True(list.Direct3DRenderingActive);
            }
            await NavigationPolishTests.Until(() => !list.HasNavigationPresentation(folders.Second));
            Assert.False(list.NavigationPresentation.IsLoadingFrame);
            Assert.False(list.UseWaitCursor);
        });

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public Task NewInputEndsRevealAndCancellationReleasesTheHeldFrame(bool gpu) =>
        PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            using var folders = new Fixture();
            var ready = new TaskCompletionSource<DirectorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var list = new ManagedDetailsListView((path, token) => path == folders.First
                ? Task.FromResult(Snapshot(path, "before", 600)) : ready.Task.WaitAsync(token)) { Dock = DockStyle.Fill };
            form.Controls.Add(list);
            list.SetDirect3DRendering(gpu);
            list.ShowDirectory(folders.First, true);
            await NavigationPolishTests.Until(() => list.HasLoadedDirectory(folders.First) && (!gpu || list.Direct3DRenderingActive));
            list.ShowDirectory(folders.Second, true);
            Assert.True(list.HasNavigationPresentation(folders.Second));
            ready.SetResult(Snapshot(folders.Second, "after", 700));
            await NavigationPolishTests.Until(() => list.HasLoadedDirectory(folders.Second));
            NativeMethods.SendMessageI(list.Handle, 0x0100, (nint)Keys.Down, 0);
            Assert.False(list.HasNavigationPresentation(folders.Second));
            list.ShowDirectory(folders.First, true);
            await NavigationPolishTests.Until(() => list.HasLoadedDirectory(folders.First));
            list.CancelDirectoryLoad();
            Assert.False(list.HasNavigationPresentation(folders.First));
            Assert.False(((FolderTransitionSurface)Field(list, "pnlFolderTransition")).HasFrame);
            Assert.False(list.UseWaitCursor);
        });

    private static Bitmap Capture(ManagedDetailsListView list) =>
        (Bitmap)typeof(ManagedDetailsListView).GetMethod("CaptureNativeRows", Hidden)!.Invoke(list, null)!;
    private static object Field(object instance, string name) => instance.GetType().GetField(name, Hidden)!.GetValue(instance)!;
    private static Direct3DScene Scene(ManagedDetailsListView list) =>
        list.BuildDirect3DScene(((Control)Field(list, "_direct3DOverlay")).Bounds)!;
    private static string Hash(Bitmap bitmap)
    {
        using var data = new MemoryStream();
        bitmap.Save(data, System.Drawing.Imaging.ImageFormat.Png);
        return Convert.ToHexString(SHA256.HashData(data.ToArray()));
    }
    private static bool HasInk(Bitmap bitmap, Color background)
    {
        int contrasting = 0;
        for (int y = 50; y < Math.Min(250, bitmap.Height); y += 2)
            for (int x = 30; x < Math.Min(300, bitmap.Width); x += 2)
                if (bitmap.GetPixel(x, y).ToArgb() != background.ToArgb()) contrasting++;
        return contrasting > 30;
    }
    private static DirectorySnapshot Snapshot(string path, string prefix, int count) => new(path, DateTime.UtcNow,
        Enumerable.Range(0, count).Select(index => new DirectorySnapshotItem($"{prefix}-{index:D4}.txt",
            Path.Combine(path, $"{prefix}-{index:D4}.txt"), DateTime.Today, DateTime.Today, FileAttributes.Normal, index)).ToArray());
    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("MultiExplorer.FolderTransitionTest.");
        internal string First { get; }
        internal string Second { get; }
        internal Fixture()
        {
            First = Directory.CreateDirectory(Path.Combine(_root.FullName, "first")).FullName;
            Second = Directory.CreateDirectory(Path.Combine(_root.FullName, "second")).FullName;
        }
        public void Dispose() => _root.Delete(recursive: true);
    }
}
