using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.InteropServices;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class NetworkDetailsSpacingTests
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public async Task UnchangedNetworkPaneLayout_KeepsScrollBarZOrderStable()
    {
        await WithPanelAsync(async (panel, host, list, _) =>
        {
            string share = NewSharePath();
            DateTime modified = new(2020, 1, 2, 3, 4, 5);
            var rows = new DirectorySnapshot(share, DateTime.UtcNow,
                Enumerable.Range(0, 2048).Select(index => new DirectorySnapshotItem(
                    $"file-{index:D4}.txt", Path.Combine(share, $"file-{index:D4}.txt"),
                    modified, modified, FileAttributes.Normal, index + 1)).ToArray());
            using var snapshot = new CachedSnapshot(share, (_, _) => Task.FromResult(rows));
            SetLocation(host, share, NetworkPathStatus.Available);
            Invoke(panel, "RefreshManagedDetailsView", true);
            await WaitUntilAsync(() => list.HasCompletedLoad(share) && list.Visible);
            Assert.True(list.VirtualMode);
            list.Items[200].Selected = true;
            list.TopItem = list.Items[120];
            list.Update();
            var scrollbar = GetField<object>(list, "_verticalScrollBar");
            var surface = GetField<Control>(scrollbar, "_verticalSurface");
            Assert.True(surface.Visible);
            surface.Update();
            int topIndex = list.TopItem!.Index;
            string? selection = list.SelectedPath;
            Rectangle bounds = list.Bounds;
            int visibilityChanges = 0;
            surface.VisibleChanged += (_, _) => visibilityChanges++;
            using var listChanges = new ZOrderProbe(list);
            using var scrollbarChanges = new ZOrderProbe(surface);

            // These layout calls run on every path poll and browser-layout event,
            // including while another pane receives copy progress and changes.
            for (int index = 0; index < 20; index++)
            {
                Invoke(panel, "PositionExplorerCommandBand");
                Invoke(panel, "PositionManagedDetailsView");
                list.Update();
                surface.Update();
            }

            Assert.Equal(bounds, list.Bounds);
            Assert.Equal(topIndex, list.TopItem!.Index);
            Assert.Equal(selection, list.SelectedPath);
            Assert.Equal(0, visibilityChanges);
            Assert.True(surface.Parent!.Controls.GetChildIndex(surface)
                < surface.Parent.Controls.GetChildIndex(list));
            Assert.True(listChanges.Changes + scrollbarChanges.Changes == 0,
                $"Unchanged layout reordered the file list {listChanges.Changes} times and its scrollbar {scrollbarChanges.Changes} times.");

            // A newly raised native browser must still be covered by the list
            // and command band, with the scrollbar surface above the list.
            host.BringToFront();
            Invoke(panel, "PositionExplorerCommandBand");
            Invoke(panel, "PositionManagedDetailsView");
            Control parent = list.Parent!;
            Assert.True(parent.Controls.GetChildIndex(list) < parent.Controls.GetChildIndex(host));
            Assert.True(parent.Controls.GetChildIndex(GetField<Control>(panel, "_explorerCommandBand"))
                < parent.Controls.GetChildIndex(host));
            Assert.True(parent.Controls.GetChildIndex(surface) < parent.Controls.GetChildIndex(list));
            Assert.True(surface.Visible);
            Assert.Equal(topIndex, list.TopItem!.Index);
            Assert.Equal(selection, list.SelectedPath);
        });
    }

    private sealed class ZOrderProbe : NativeWindow, IDisposable
    {
        internal int Changes { get; private set; }
        internal ZOrderProbe(Control control) => AssignHandle(control.Handle);
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0047 /* WM_WINDOWPOSCHANGED */
                && message.LParam != IntPtr.Zero
                && (Marshal.PtrToStructure<WindowPosition>(message.LParam).Flags & 0x0004 /* SWP_NOZORDER */) == 0)
                Changes++;
            base.WndProc(ref message);
        }
        public void Dispose() => ReleaseHandle();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPosition
    {
        internal IntPtr Window, InsertAfter;
        internal int X, Y, Width, Height;
        internal uint Flags;
    }

    [Theory]
    [InlineData(96, true)]
    [InlineData(144, true)]
    [InlineData(192, true)]
    [InlineData(240, true)]
    [InlineData(96, false)]
    [InlineData(144, false)]
    [InlineData(192, false)]
    [InlineData(240, false)]
    public async Task NetworkDetails_MatchLocalRowSpacingRegardlessOfFolderSort(int dpi, bool compact)
    {
        await WithPanelAsync(async (panel, host, list, localFolder) =>
        {
            if (host.CompactViewEnabled != compact)
                panel.ExecuteCommand(CommandBar.Cmd.ShowCompactView);
            using var normalFont = new Font("Segoe UI", 9f);
            SetDpi(list, 96, normalFont);
            int normalDpiHeight = RowHeight(list);
            using var scaledFont = new Font("Segoe UI", 9f * dpi / 96);
            SetDpi(list, dpi, scaledFont);
            int localHeight = RowHeight(list);
            Assert.True(localHeight >= (compact ? 24 : 32) * dpi / 96);
            string[] localColumns = list.Columns.Cast<ColumnHeader>()
                .Select(column => column.Name ?? string.Empty).ToArray();

            string share = NewSharePath();
            var loaded = new TaskCompletionSource<DirectorySnapshot>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            int reads = 0;
            using var snapshot = new CachedSnapshot(share, (_, _) =>
            {
                Interlocked.Increment(ref reads);
                return loaded.Task;
            });
            SetLocation(host, share, NetworkPathStatus.Available);
            Invoke(panel, "PositionManagedDetailsView");
            Invoke(panel, "RefreshManagedDetailsView", true);
            await WaitUntilAsync(() => Volatile.Read(ref reads) == 1);
            Assert.False(list.Visible); // Keep the Shell view until rows are ready.

            loaded.SetResult(CreateSnapshot(share));
            await WaitUntilAsync(() => list.HasLoadedDirectory(share) && list.Visible);
            Assert.Equal(localHeight, RowHeight(list));
            Assert.Equal("z-folder", list.Items[0].Text); // Default: folders first.
            Assert.NotNull(GetField<object?>(list, "_folderWatchSubscription"));

            list.SetSortState("Name", ascending: true);
            list.Items[0].Selected = true;
            string? selection = list.SelectedPath;
            panel.SetSortFoldersWithFilesByName(true);
            // The user's Shell setting can hide extensions in the displayed name.
            Assert.Equal("a.txt", Path.GetFileName((string)list.Items[0].Tag!));
            Assert.Equal(selection, list.SelectedPath);
            panel.SetSortFoldersWithFilesByName(false);
            Assert.Equal("z-folder", list.Items[0].Text);
            Assert.True(list.Visible);
            Assert.Equal(localHeight, RowHeight(list));
            Assert.Equal(1, reads); // Changing sort must not re-enumerate a share.

            panel.ExecuteCommand(CommandBar.Cmd.ShowCompactView);
            int changedHeight = RowHeight(list);
            Assert.True(compact ? changedHeight > localHeight : changedHeight < localHeight);
            panel.ExecuteCommand(CommandBar.Cmd.ShowCompactView);
            Assert.Equal(localHeight, RowHeight(list));

            // Exercise moving back to a 100% monitor, then returning to this DPI.
            SetDpi(list, 96, normalFont);
            Assert.Equal(normalDpiHeight, RowHeight(list));
            SetDpi(list, dpi, scaledFont);
            Assert.Equal(localHeight, RowHeight(list));

            SetLocation(host, localFolder, NetworkPathStatus.NotNetwork);
            Invoke(panel, "RefreshManagedDetailsView", true);
            await WaitUntilAsync(() => list.HasLoadedDirectory(localFolder) && list.Visible);
            Assert.Equal(localHeight, RowHeight(list));
            Assert.Equal(localColumns, list.Columns.Cast<ColumnHeader>().Select(column => column.Name));
        });
    }

    [Fact]
    public async Task FailedNetworkLoad_LeavesShellVisibleWithoutShowingPreviousFolderRows()
    {
        await WithPanelAsync(async (panel, host, list, _) =>
        {
            string share = NewSharePath();
            using var snapshot = new CachedSnapshot(share, (_, _) =>
                Task.FromException<DirectorySnapshot>(new IOException("Share disconnected.")));
            SetLocation(host, share, NetworkPathStatus.Available);
            Invoke(panel, "RefreshManagedDetailsView", true);
            await WaitUntilAsync(() => list.HasCompletedLoad(share));
            Assert.False(list.HasLoadedDirectory(share));
            Assert.False(list.Visible);

            // Server roots and non-Details views must never start a filesystem scan.
            SetLocation(host, @"\\spacing-test-server", NetworkPathStatus.Available);
            Invoke(panel, "RefreshManagedDetailsView", true);
            Assert.False(list.Visible);
            Assert.False(list.HasCompletedLoad(share));
            SetLocation(host, share, NetworkPathStatus.Available);
            SetField(panel, "_managedDetailsOverlaySuppressed", true);
            Invoke(panel, "RefreshManagedDetailsView", true);
            Assert.False(list.Visible);
            Assert.False(list.HasCompletedLoad(share));
        });
    }

    [Fact]
    public async Task RecreatedHandle_ReappliesImageListRowMetrics()
    {
        await WithPanelAsync((_, _, list, _) =>
        {
            Size expected = list.SmallImageList!.ImageSize;
            // Image lists are unmanaged resources and do not automatically adopt
            // their new window's DPI. A recreated handle must correct stale metrics.
            list.SmallImageList.ImageSize = new Size(16, 16);
            typeof(Control).GetMethod("RecreateHandle", Instance)!.Invoke(list, null);
            Assert.Equal(expected, list.SmallImageList.ImageSize);
            return Task.CompletedTask;
        });
    }

    private static int RowHeight(ListView list) =>
        list.GetItemRect(1).Top - list.GetItemRect(0).Top;

    private static void SetDpi(ManagedDetailsListView list, int dpi, Font font)
    {
        // Supply an effective monitor DPI without changing the user's displays.
        // The base DPI event re-reads the physical HWND's DPI, so exercise the
        // row-metric update it invokes with the simulated value directly.
        list.Font = font;
        typeof(Control).GetField("_deviceDpi", Instance)!.SetValue(list, dpi);
        Assert.Equal(dpi, list.DeviceDpi);
        Invoke(list, "UpdateRowHeight");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task CheckingCoverLastsUntilRowsFinishAndReleasesOnSuccessOrFailure(bool fail) =>
        WithPanelAsync(async (panel, host, list, _) =>
        {
            string share = NewSharePath();
            int reads = 0;
            var loaded = new TaskCompletionSource<DirectorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var snapshot = new CachedSnapshot(share, (_, _) =>
            {
                Interlocked.Increment(ref reads);
                return loaded.Task;
            });
            var cover = GetField<Control>(panel, "_networkUnavailableOverlay");
            SetLocation(host, share, NetworkPathStatus.Checking);
            Invoke(panel, "OnHostNetworkPathStatusChanged", host, EventArgs.Empty);
            Assert.True(cover.Visible);
            SetLocation(host, share, NetworkPathStatus.Available);
            Invoke(panel, "OnHostNetworkPathStatusChanged", host, EventArgs.Empty);
            await WaitUntilAsync(() => Volatile.Read(ref reads) == 1);
            Assert.True(cover.Visible);
            Assert.False(list.Visible);
            if (fail) loaded.SetException(new IOException("Synthetic folder read failed."));
            else loaded.SetResult(CreateSnapshot(share));
            await WaitUntilAsync(() => list.HasCompletedLoad(share));
            Assert.Equal(!fail, list.Visible);
            Assert.Equal(!fail, list.HasLoadedDirectory(share));
            Assert.False(cover.Visible);
            Assert.False(list.UseWaitCursor);
        });

    [Fact]
    public Task LeavingACoveredLoadIgnoresItsLateRowsAndKeepsTheNewFolderVisible() =>
        WithPanelAsync(async (panel, host, list, localFolder) =>
        {
            string share = NewSharePath();
            int reads = 0;
            var loaded = new TaskCompletionSource<DirectorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var snapshot = new CachedSnapshot(share, (_, _) =>
            {
                Interlocked.Increment(ref reads);
                return loaded.Task;
            });
            var cover = GetField<Control>(panel, "_networkUnavailableOverlay");
            SetLocation(host, share, NetworkPathStatus.Checking);
            Invoke(panel, "OnHostNetworkPathStatusChanged", host, EventArgs.Empty);
            SetLocation(host, share, NetworkPathStatus.Available);
            Invoke(panel, "OnHostNetworkPathStatusChanged", host, EventArgs.Empty);
            await WaitUntilAsync(() => Volatile.Read(ref reads) == 1);
            Assert.True(cover.Visible);
            SetLocation(host, localFolder, NetworkPathStatus.NotNetwork);
            Invoke(panel, "OnHostNetworkPathStatusChanged", host, EventArgs.Empty);
            await WaitUntilAsync(() => list.HasCompletedLoad(localFolder) && list.Visible);
            loaded.SetResult(CreateSnapshot(share));
            await Task.Delay(100);
            Assert.True(list.HasLoadedDirectory(localFolder));
            Assert.False(list.HasLoadedDirectory(share));
            Assert.False(list.HasCompletedLoad(share));
            Assert.True(list.Visible);
            Assert.False(cover.Visible);
            Assert.False(list.UseWaitCursor);
        });

    private static string NewSharePath() => $@"\\spacing-test-server\share\{Guid.NewGuid():N}";

    private static DirectorySnapshot CreateSnapshot(string path)
    {
        DateTime now = DateTime.Now;
        return new(path, DateTime.UtcNow,
        [
            new("a.txt", Path.Combine(path, "a.txt"), now, now, FileAttributes.Normal, 3),
            new("z-folder", Path.Combine(path, "z-folder"), now, now, FileAttributes.Directory, 0),
        ]);
    }

    private static void SetLocation(ExplorerHost host, string path, NetworkPathStatus status)
    {
        SetField(host, "_nextNetworkCheckTick", long.MaxValue);
        SetField(host, "_currentPath", path);
        SetField(host, "_networkPathStatus", status);
    }

    // Supply deterministic network snapshots while exercising the real async
    // pane/load/column/visibility path. No server or administrative share is needed.
    private sealed class CachedSnapshot : IDisposable
    {
        private static readonly ConcurrentDictionary<string, DirectorySnapshotCache.SnapshotState>
            Snapshots = (ConcurrentDictionary<string, DirectorySnapshotCache.SnapshotState>)
                typeof(DirectorySnapshotCache).GetField("Snapshots",
                    BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        private readonly string _path;

        internal CachedSnapshot(string path, Func<string, CancellationToken, Task<DirectorySnapshot>> loader)
        {
            _path = path;
            Assert.True(Snapshots.TryAdd(path, new(path, loader)));
        }

        public void Dispose() => Snapshots.TryRemove(_path, out _);
    }

    private static T GetField<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, Instance)!.GetValue(instance)!;

    private static void SetField(object instance, string name, object value) =>
        instance.GetType().GetField(name, Instance)!.SetValue(instance, value);

    private static void Invoke(object instance, string name, params object[] args) =>
        instance.GetType().GetMethod(name, Instance)!.Invoke(instance, args);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }

    private static async Task WithPanelAsync(
        Func<PanelView, ExplorerHost, ManagedDetailsListView, string, Task> action)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.RowSpacing.");
        await File.WriteAllTextAsync(Path.Combine(folder.FullName, "a.txt"), "abc");
        Directory.CreateDirectory(Path.Combine(folder.FullName, "z-folder"));
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            IntPtr previousDpiContext = SetThreadDpiAwarenessContext(new IntPtr(-4));
            try
            {
                using var form = new Form
                {
                    ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
                    Location = new(-30000, -30000), ClientSize = new(900, 650),
                    AutoScaleDimensions = new(96, 96), AutoScaleMode = AutoScaleMode.Dpi,
                };
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                form.Shown += async (_, _) =>
                {
                    try
                    {
                        var ready = new TaskCompletionSource(
                            TaskCreationOptions.RunContinuationsAsynchronously);
                        panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                        panel.Launch([folder.FullName]);
                        await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
                        var list = GetField<ManagedDetailsListView>(panel, "_managedDetailsListView");
                        await WaitUntilAsync(() => list.Visible && list.HasLoadedDirectory(folder.FullName));
                        ExplorerHost host = panel.GetTabHost(0);
                        await action(panel, panel.GetTabHost(0), list, folder.FullName);
                        completed.TrySetResult();
                    }
                    catch (Exception ex) { completed.TrySetException(ex); }
                    finally { form.Close(); }
                };
                Application.Run(form);
            }
            catch (Exception ex) { completed.TrySetException(ex); }
            finally
            {
                if (previousDpiContext != IntPtr.Zero)
                    SetThreadDpiAwarenessContext(previousDpiContext);
                exited.TrySetResult();
            }
        }) { IsBackground = true, Name = "MultiExplorer.NetworkRowSpacingTest" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await completed.Task.WaitAsync(TimeSpan.FromSeconds(45)); }
        finally
        {
            await exited.Task.WaitAsync(TimeSpan.FromSeconds(10));
            DirectorySnapshotCache.Invalidate(folder.FullName);
            folder.Delete(recursive: true);
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
}
