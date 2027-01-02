using System.Diagnostics;
using System.Reflection;
using Xunit.Abstractions;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class NativePaneResizeTests(ITestOutputHelper output)
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Divider_KeepsManagedRowsAtCurrentSizeWhileNativeBrowserResizes(bool direct3D)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.NativeDividerRows.");
        try
        {
            for (int index = 0; index < 150; index++)
                await File.WriteAllTextAsync(Path.Combine(folder.FullName, $"file-{index:D4}.txt"), "test");
            await OnStaFormAsync(folder.FullName, direct3D, async form =>
            {
                PanelView[] panes = [Field<PanelView>(form, "_leftPanel"), Field<PanelView>(form, "_rightPanel")];
                await WaitUntilAsync(() => panes.All(pane =>
                    Field<List<ExplorerHost>>(pane, "_hosts").Count > 0 && !pane.IsInitialLoading));
                foreach (PanelView pane in panes) pane.ExecuteCommand(CommandBar.Cmd.ViewDetails);
                ExplorerHost[] hosts = panes.Select(pane => Field<List<ExplorerHost>>(pane, "_hosts")[0]).ToArray();
                ManagedDetailsListView[] lists = panes.Select(pane => Field<ManagedDetailsListView>(pane, "_managedDetailsListView")).ToArray();
                await WaitUntilAsync(() => Enumerable.Range(0, 2).All(index =>
                    lists[index].Visible && lists[index].HasCompletedLoad(folder.FullName)
                    && (!direct3D || lists[index].Direct3DRenderingActive)
                    && hosts[index].TryGetFileViewBounds(out _)));
                // A watchdog must not be required to finish resizing the rows.
                Field<System.Windows.Forms.Timer>(form, "_pathPollTimer").Stop();
                await Task.Delay(100);
                foreach (PanelView pane in panes) Invoke(pane, "PositionManagedDetailsView");
                foreach (ManagedDetailsListView list in lists)
                {
                    list.Items[60].Selected = true;
                    list.Items[60].Focused = true;
                    list.EnsureVisible(75);
                }
                await Task.Delay(50);
                int[] top = lists.Select(list => list.TopItem!.Index).ToArray();
                int[] trailingInsets = hosts.Select(host =>
                {
                    Assert.True(host.TryGetFileViewBounds(out Rectangle bounds));
                    return host.ClientSize.Width - bounds.Right;
                }).ToArray();
                var layout = Field<Panel>(form, "_layoutPanel");
                var splitter = Field<SplitterBar>(form, "_splitterBar");
                var probes = panes.SelectMany((pane, index) => new Control[] {
                    pane, Field<TabBar>(pane, "_tabBar"), Field<PathBar>(pane, "_pathBar"),
                    Field<CommandBar>(pane, "_commandBar"), Field<ManagedDetailsListView>(pane, "_managedDetailsListView"),
                    Field<Panel>(pane, "_content"), Field<Panel>(pane, "_hostContainer"), hosts[index],
                }).Select(control => new PaintTiming(control)).ToArray();
                foreach (ManagedDetailsListView list in lists)
                {
                    Invoke(list, "ApplyResponsiveColumnWidths");
                    using var columns = new PaintTiming(list);
                    Invoke(list, "ApplyResponsiveColumnWidths");
                    Assert.Equal(0, columns.ColumnWidthMessages);
                }
                int mismatches = 0;
                int maximumError = 0;
                var dispatchTimes = new List<double>();
                var sampleTimes = new List<double>();
                long previous = Stopwatch.GetTimestamp();
                try
                {
                    for (int step = 0; step < 40; step++)
                    {
                        double ratio = .43 + .14 * (step < 20 ? step : 39 - step) / 19;
                        int position = MainForm.SplitterLeftFromRatio(ratio, layout.Width);
                        long start = Stopwatch.GetTimestamp();
                        sampleTimes.Add(Stopwatch.GetElapsedTime(previous, start).TotalMilliseconds);
                        previous = start;
                        Invoke(form, "OnSplitterDragMoved", splitter, position);
                        dispatchTimes.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                        Assert.Equal(position, splitter.Left);
                        for (int index = 0; index < 2; index++)
                        {
                            Point origin = lists[index].Parent!.PointToClient(hosts[index].PointToScreen(Point.Empty));
                            int expectedRight = origin.X + hosts[index].ClientSize.Width - trailingInsets[index];
                            int error = Math.Abs(expectedRight - lists[index].Right);
                            if (error != 0) mismatches++;
                            maximumError = Math.Max(maximumError, error);
                        }
                        await Task.Delay(16);
                    }
                    // No additional mouse message or manual pane layout.
                    string lastSizes = string.Empty;
                    try
                    {
                        await WaitUntilAsync(() =>
                        {
                            lastSizes = string.Join("; ", Enumerable.Range(0, 2).Select(index =>
                                $"pane {index}: native={(hosts[index].TryGetFileViewBounds(out Rectangle n) ? n.ToString() : "none")} "
                                + $"list={lists[index].Bounds} host={hosts[index].ClientSize}"));
                            return Enumerable.Range(0, 2).All(index =>
                                hosts[index].TryGetFileViewBounds(out Rectangle native)
                                && native.Size == lists[index].Size
                                && (!direct3D || Field<Control>(lists[index], "_direct3DOverlay").Width
                                    == lists[index].ClientSize.Width));
                        });
                    }
                    catch (OperationCanceledException)
                    {
                        throw new Xunit.Sdk.XunitException($"Rows did not settle to the native size: {lastSizes}");
                    }
                    output.WriteLine($"Direct3D={direct3D}; lagged bounds={mismatches}/80; maximum edge error={maximumError}px; "
                        + $"input mean={dispatchTimes.Average():F2}ms p95={Percentile(dispatchTimes, .95):F2}ms; "
                        + $"sample interval p95={Percentile(sampleTimes.Skip(1), .95):F2}ms.");
                    foreach (PaintTiming probe in probes)
                        output.WriteLine($"{probe.Name}: {probe.Count} paints, {probe.Milliseconds:F2}ms painting; {probe.LayoutMilliseconds:F2}ms window-position handling.");
                    for (int index = 0; index < 2; index++)
                    {
                        Assert.Equal(new[] { 60 }, lists[index].SelectedIndices.Cast<int>());
                        Assert.Equal(top[index], lists[index].TopItem!.Index);
                        Assert.True(hosts[index].TryGetFileViewBounds(out Rectangle native));
                        Assert.Equal(native.Size, lists[index].Size);
                        if (direct3D)
                        {
                            var surface = Field<Control>(lists[index], "_direct3DOverlay");
                            Assert.Equal(lists[index].ClientSize.Width, surface.Width);
                            Assert.Equal(lists[index].ClientSize.Height, surface.Bottom);
                        }
                    }
                    Assert.Equal(0, mismatches);
                }
                finally { foreach (PaintTiming probe in probes) probe.Dispose(); }
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(folder.FullName);
            // Only the exact files created above; no recursive cleanup.
            for (int index = 0; index < 150; index++)
                File.Delete(Path.Combine(folder.FullName, $"file-{index:D4}.txt"));
            folder.Delete();
        }
    }

    private static double Percentile(IEnumerable<double> values, double percentile)
    {
        double[] sorted = values.Order().ToArray();
        return sorted[(int)Math.Ceiling((sorted.Length - 1) * percentile)];
    }

    private sealed class PaintTiming : NativeWindow, IDisposable
    {
        internal string Name { get; }
        internal int Count { get; private set; }
        internal int ColumnWidthMessages { get; private set; }
        internal double Milliseconds { get; private set; }
        internal double LayoutMilliseconds { get; private set; }
        internal PaintTiming(Control control) { Name = control.GetType().Name; AssignHandle(control.Handle); }
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x101E /* LVM_SETCOLUMNWIDTH */) ColumnWidthMessages++;
            bool paint = message.Msg == 0x000F;
            bool layout = message.Msg == 0x0047;
            long start = paint || layout ? Stopwatch.GetTimestamp() : 0;
            base.WndProc(ref message);
            if (paint) { Count++; Milliseconds += Stopwatch.GetElapsedTime(start).TotalMilliseconds; }
            if (layout) LayoutMilliseconds += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        public void Dispose() => ReleaseHandle();
    }

    private static async Task OnStaFormAsync(string folder, bool direct3D, Func<MainForm, Task> action)
    {
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var settings = new AppSettings
                {
                    LeftPanelPath = folder, RightPanelPath = folder,
                    LeftPanelTabs = [folder], RightPanelTabs = [folder],
                    WindowWidth = 1973, WindowHeight = 900, MinimizeToTray = false,
                    UseDirect3DRendering = direct3D,
                    SplitterPositionVersion = AppSettings.CurrentSplitterPositionVersion,
                    SplitterRatio = .5, ShowWindowVk = (int)Keys.F23,
                    ShowWindowModifiers = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
                };
                using var form = new MainForm(settings, startInSystemTray: false, startupFolder: null,
                    synchronizeStartupRegistration: static () => Task.CompletedTask, saveSettings: static _ => { });
                form.Load += (_, _) => form.Location = new Point(-32000, -32000);
                form.Shown += async (_, _) =>
                {
                    try { await action(form); complete.TrySetResult(); }
                    catch (Exception ex) { complete.TrySetException(ex); }
                    finally { form.Close(); }
                };
                try { Application.Run(form); }
                finally
                {
                    Field<System.Windows.Forms.Timer>(form, "_pathPollTimer").Dispose();
                    Field<System.Windows.Forms.Timer>(form, "_statusClearTimer").Dispose();
                    Field<NotifyIcon>(form, "_trayIcon").Dispose();
                    Field<ContextMenuStrip>(form, "_trayMenu").Dispose();
                    AppLog.MessageLogged -= (Action<LogEntry>)Delegate.CreateDelegate(typeof(Action<LogEntry>), form,
                        typeof(MainForm).GetMethod("OnLogMessage", PrivateInstance)!);
                    Application.RemoveMessageFilter(form);
                }
            }
            catch (Exception ex) { complete.TrySetException(ex); }
            finally { exited.TrySetResult(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await complete.Task.WaitAsync(TimeSpan.FromSeconds(70)); }
        finally { await exited.Task.WaitAsync(TimeSpan.FromSeconds(7)); }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }
    private static T Field<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, PrivateInstance)!.GetValue(instance)!;
    private static void Invoke(object instance, string name, params object[] arguments) =>
        instance.GetType().GetMethod(name, PrivateInstance)!.Invoke(instance, arguments);
}
