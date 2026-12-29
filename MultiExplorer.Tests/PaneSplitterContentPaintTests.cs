using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using Xunit.Abstractions;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class PaneSplitterContentPaintTests(ITestOutputHelper output)
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData(false, 1F)]
    [InlineData(true, 1F)]
    [InlineData(false, 1.5F)]
    [InlineData(true, 1.5F)]
    [InlineData(false, 2F)]
    [InlineData(true, 2F)]
    [InlineData(false, 2.5F)]
    [InlineData(true, 2.5F)]
    public Task DraggingDivider_CoalescesContentPaintsAndPreservesViewport(bool direct3D, float scale) =>
        OnStaFormAsync(async (form, folder) =>
        {
            form.ClientSize = new Size((int)(1800 * scale), (int)(700 * scale));
            PanelView[] panes = [GetField<PanelView>(form, "_leftPanel"), GetField<PanelView>(form, "_rightPanel")];
            var layout = GetField<Panel>(form, "_layoutPanel");
            var splitter = GetField<SplitterBar>(form, "_splitterBar");
            using var leftList = new ManagedDetailsListView { Dock = DockStyle.Fill };
            using var rightList = new ManagedDetailsListView { Dock = DockStyle.Fill };
            ManagedDetailsListView[] lists = [leftList, rightList];
            for (int index = 0; index < panes.Length; index++)
            {
                panes[index].CompleteInitialLoading();
                panes[index].Scale(new SizeF(scale, scale));
                Panel content = GetField<Panel>(panes[index], "_content");
                content.Controls.Add(lists[index]);
                lists[index].BringToFront();
                lists[index].SetDirect3DRendering(direct3D);
                lists[index].ShowDirectory(folder, showHiddenItems: true);
            }
            Invoke(form, "ApplyLayout");
            await WaitUntilAsync(() => lists.All(list => list.HasCompletedLoad(folder)
                && (!direct3D || list.Direct3DRenderingActive)));
            foreach (ManagedDetailsListView list in lists)
            {
                list.Items[100].Selected = true;
                list.Items[101].Selected = true;
                list.Items[101].Focused = true;
                list.EnsureVisible(110);
            }
            await Task.Delay(50);
            Control[] surfaces = direct3D
                ? lists.Select(list => GetField<Control>(list, "_direct3DOverlay")).ToArray()
                : lists;
            PaintProbe[] probes = surfaces.Select(surface => new PaintProbe(surface)).ToArray();
            int[] topIndices = lists.Select(TopIndex).ToArray();
            int[] heights = lists.Select(list => list.Height).ToArray();
            try
            {
                // A burst represents multiple input messages arriving before
                // the next paint opportunity. Only the final content frame is
                // useful; forcing every intermediate GPU/GDI frame adds stalls.
                var elapsed = Stopwatch.StartNew();
                for (int step = 0; step < 24; step++)
                {
                    int position = MainForm.SplitterLeftFromRatio(
                        .42 + .16 * (step < 12 ? step : 23 - step) / 11, layout.Width);
                    Invoke(form, "OnSplitterDragMoved", splitter, position);
                    Assert.Equal(position, splitter.Left);
                    Assert.Equal(panes[0].Right, splitter.Left);
                    Assert.Equal(splitter.Right, panes[1].Left);
                    Assert.Equal(layout.ClientSize.Width, panes[1].Right);
                }
                elapsed.Stop();
                int[] immediatePaints = probes.Select(probe => probe.Count).ToArray();
                output.WriteLine($"24 divider inputs ({(direct3D ? "Direct3D" : "GDI")}, {scale:P0}): "
                    + $"{elapsed.Elapsed.TotalMilliseconds:F2} ms; immediate content paints [{string.Join(",", immediatePaints)}].");

                // Keep the original immediate-header regressions separately.
                // Content must still repaint at its final size without mouse
                // movement, Refresh(), or a manually sent WM_PAINT.
                await WaitUntilAsync(() => probes.All(probe => probe.Count > 0));
                for (int index = 0; index < lists.Length; index++)
                {
                    Assert.Equal(new[] { 100, 101 }, lists[index].SelectedIndices.Cast<int>());
                    Assert.Equal(101, lists[index].FocusedItem!.Index);
                    Assert.Equal(topIndices[index], TopIndex(lists[index]));
                    Assert.Equal(GetField<Panel>(panes[index], "_content").ClientSize.Width, lists[index].Width);
                    Assert.Equal(heights[index], lists[index].Height);
                    if (direct3D)
                    {
                        Assert.True(lists[index].Direct3DRenderingActive);
                        Assert.Equal(lists[index].ClientSize.Width, surfaces[index].Width);
                        Assert.Equal(lists[index].ClientSize.Height, surfaces[index].Bottom);
                        Direct3DScene scene = Assert.IsType<Direct3DScene>(lists[index].BuildDirect3DScene(surfaces[index].Bounds));
                        Assert.Equal(lists[index].Items[topIndices[index]].Text, scene.Rows[0].Cells[0].Text);
                    }
                }
                Assert.All(immediatePaints, count => Assert.Equal(0, count));
            }
            finally { foreach (PaintProbe probe in probes) probe.Dispose(); }
        });

    private static int TopIndex(ListView list) => NativeMethods.SendMessageI(
        list.Handle, 0x1027 /* LVM_GETTOPINDEX */, IntPtr.Zero, IntPtr.Zero).ToInt32();

    private sealed class PaintProbe : NativeWindow, IDisposable
    {
        internal int Count { get; private set; }
        internal PaintProbe(Control control) => AssignHandle(control.Handle);
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x000F /* WM_PAINT */) Count++;
            base.WndProc(ref message);
        }
        public void Dispose() => ReleaseHandle();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!condition()) await Task.Delay(15, timeout.Token);
    }

    private static async Task OnStaFormAsync(Func<MainForm, string, Task> action)
    {
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            ApplicationTheme previousTheme = ThemeManager.Current;
            DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.SplitterContent.");
            var snapshots = (ConcurrentDictionary<string, DirectorySnapshotCache.SnapshotState>)typeof(DirectorySnapshotCache)
                .GetField("Snapshots", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            try
            {
                var snapshot = new DirectorySnapshot(folder.FullName, DateTime.UtcNow,
                    Enumerable.Range(0, 3000).Select(index => new DirectorySnapshotItem(
                        $"file-{index:D6}.txt", Path.Combine(folder.FullName, $"file-{index:D6}.txt"),
                        DateTime.Today, DateTime.Today, FileAttributes.Normal, 1)).ToArray());
                Assert.True(snapshots.TryAdd(folder.FullName,
                    new DirectorySnapshotCache.SnapshotState(folder.FullName, (_, _) => Task.FromResult(snapshot))));
                var settings = new AppSettings
                {
                    LeftPanelPath = folder.FullName, RightPanelPath = folder.FullName,
                    LeftPanelTabs = [folder.FullName], RightPanelTabs = [folder.FullName],
                    WindowWidth = 1800, WindowHeight = 700, MinimizeToTray = false,
                    SplitterPositionVersion = AppSettings.CurrentSplitterPositionVersion,
                    SplitterRatio = .5, ShowWindowVk = (int)Keys.F23,
                    ShowWindowModifiers = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
                };
                using var form = new MainForm(settings, startInSystemTray: false, startupFolder: null,
                    synchronizeStartupRegistration: static () => Task.CompletedTask, saveSettings: static _ => { });
                SetField(form, "_explorerPanelsLaunched", true);
                form.ShowInTaskbar = false;
                form.Load += (_, _) => form.Location = new Point(-32000, -32000);
                form.Shown += async (_, _) =>
                {
                    try
                    {
                        form.Opacity = 1;
                        GetField<System.Windows.Forms.Timer>(form, "_pathPollTimer").Stop();
                        await action(form, folder.FullName);
                        complete.TrySetResult();
                    }
                    catch (Exception ex) { complete.TrySetException(ex); }
                    finally { form.Close(); }
                };
                try { Application.Run(form); }
                finally
                {
                    GetField<System.Windows.Forms.Timer>(form, "_pathPollTimer").Dispose();
                    GetField<System.Windows.Forms.Timer>(form, "_statusClearTimer").Dispose();
                    GetField<NotifyIcon>(form, "_trayIcon").Dispose();
                    GetField<ContextMenuStrip>(form, "_trayMenu").Dispose();
                    AppLog.MessageLogged -= (Action<LogEntry>)Delegate.CreateDelegate(typeof(Action<LogEntry>), form,
                        typeof(MainForm).GetMethod("OnLogMessage", PrivateInstance)!);
                    Application.RemoveMessageFilter(form);
                }
            }
            catch (Exception ex) { complete.TrySetException(ex); }
            finally
            {
                DirectorySnapshotCache.Invalidate(folder.FullName);
                snapshots.TryRemove(folder.FullName, out _);
                folder.Delete();
                ThemeManager.SetCurrent(previousTheme);
                exited.TrySetResult();
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await complete.Task.WaitAsync(TimeSpan.FromSeconds(45)); }
        finally { await exited.Task.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    private static T GetField<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, PrivateInstance)!.GetValue(instance)!;
    private static void SetField(object instance, string name, object value) =>
        instance.GetType().GetField(name, PrivateInstance)!.SetValue(instance, value);
    private static void Invoke(object instance, string name, params object[] arguments) =>
        instance.GetType().GetMethod(name, PrivateInstance)!.Invoke(instance, arguments);
}
