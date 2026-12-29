using System.Reflection;
using System.Runtime.InteropServices;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class PaneColumnSizingTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task CollapsePane_FitsAllValuesAndRestoresResponsiveWidths(bool collapseLeft, bool filtered)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.PaneColumnSizing.");
        string longName = "zzz-match-" + new string('W', 130) + ".txt";
        try
        {
            for (int index = 0; index < ManagedDetailsListView.VirtualizationThreshold; index++)
                await File.WriteAllTextAsync(Path.Combine(folder.FullName, $"match-{index:D4}.txt"), "data");
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, longName), "long name");
            Directory.CreateDirectory(Path.Combine(folder.FullName, "match-folder"));

            await RunMainWindowAsync(folder.FullName, async form =>
            {
                PanelView left = GetField<PanelView>(form, "_leftPanel");
                PanelView right = GetField<PanelView>(form, "_rightPanel");
                PanelView visible = collapseLeft ? right : left;
                PanelView hidden = collapseLeft ? left : right;
                await WaitUntilAsync(() => !left.IsInitialLoading && !right.IsInitialLoading);
                left.ExecuteCommand(CommandBar.Cmd.ViewDetails);
                right.ExecuteCommand(CommandBar.Cmd.ViewDetails);
                var details = GetField<ManagedDetailsListView>(visible, "_managedDetailsListView");
                await WaitUntilAsync(() => details.Visible && details.HasCompletedLoad(folder.FullName));
                Assert.True(details.VirtualMode);
                visible.SetDetailsColumnOrder(["Name", "Size", "Type", "DateModified"]);
                ListView list = details;
                if (filtered)
                {
                    GetField<TextBox>(visible, "_filterTextBox").Text = "match-";
                    list = GetField<ListView>(visible, "_filterListView");
                    await WaitUntilAsync(() => list.Visible && list.Items.Count == details.Items.Count);
                }

                list.Items[10].Selected = true;
                list.TopItem = list.Items[5];
                string selected = list.Items[10].Text;
                string top = list.TopItem!.Text;
                string[] order = ListViewColumnOrder.Capture(list);
                int[] originalWidths = Widths(list);
                int originalPaneWidth = visible.Width;
                string toggle = collapseLeft ? "ToggleCollapseLeft" : "ToggleCollapseRight";
                Invoke(form, toggle);
                await WaitUntilAsync(() => !hidden.Visible && visible.Width > originalPaneWidth
                    && list.Columns[0].Width > 520);

                // Allow the native browser's asynchronous resize and the normal
                // overlay-positioning path to run after the collapse callback.
                await Task.Delay(400);
                Invoke(visible, "PositionManagedDetailsView");
                int[] fittedWidths = Widths(list);
                AssertAllValuesFit(list);
                Assert.Equal(order, ListViewColumnOrder.Capture(list));
                Assert.Single(list.SelectedIndices);
                Assert.Equal(selected, list.Items[list.SelectedIndices[0]].Text);
                Assert.Equal(top, list.TopItem!.Text);
                Assert.Equal(folder.FullName, visible.CurrentPath());

                // A later layout pass must not overwrite the fitted widths.
                form.Width += 40;
                await Task.Delay(150);
                Invoke(visible, "PositionManagedDetailsView");
                Assert.Equal(fittedWidths, Widths(list));
                form.Width -= 40;
                Invoke(form, toggle);
                await WaitUntilAsync(() => hidden.Visible && Widths(list).SequenceEqual(originalWidths));
                Assert.Equal(order, ListViewColumnOrder.Capture(list));
                Assert.Single(list.SelectedIndices);
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(folder.FullName);
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task CollapsePane_AutoSizesNativeDetailsColumns()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.NativeColumnSizing.");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder.FullName,
                "a long file name for testing native column auto sizing.txt"), "data");
            await RunMainWindowAsync(folder.FullName, async form =>
            {
                PanelView left = GetField<PanelView>(form, "_leftPanel");
                PanelView right = GetField<PanelView>(form, "_rightPanel");
                // Managed rows can finish the initial presentation before the
                // Shell has a current view. This test directly uses that view.
                await WaitUntilAsync(() => GetField<bool>(left, "_initialBrowserReadyRaised")
                    && GetField<bool>(right, "_initialBrowserReadyRaised"));
                left.ExecuteCommand(CommandBar.Cmd.ViewDetails);
                var details = GetField<ManagedDetailsListView>(left, "_managedDetailsListView");
                await WaitUntilAsync(() => details.Visible);
                // Exercise the real Shell view used when the managed overlay is
                // unavailable, without requiring a network share for this test.
                typeof(PanelView).GetField("_managedDetailsOverlaySuppressed", PrivateInstance)!
                    .SetValue(left, true);
                Invoke(left, "PositionManagedDetailsView");
                ExplorerHost host = GetField<List<ExplorerHost>>(left, "_hosts")[0];
                await GetField<BrowserThread>(host, "_browserThread").InvokeAsync(() =>
                {
                    var browser = GetField<NativeMethods.IExplorerBrowser>(host, "_browser");
                    Guid id = typeof(NativeMethods.IColumnManager).GUID;
                    Assert.Equal(0, browser.GetCurrentView(ref id, out IntPtr pointer));
                    try
                    {
                        var manager = (NativeMethods.IColumnManager)Marshal.GetObjectForIUnknown(pointer);
                        Assert.Equal(0, manager.GetColumnCount(NativeMethods.CM_ENUM_VISIBLE, out uint count));
                        var columns = new NativeMethods.PROPERTYKEY[count];
                        Assert.Equal(0, manager.GetColumns(NativeMethods.CM_ENUM_VISIBLE, columns, count));
                        foreach (NativeMethods.PROPERTYKEY column in columns)
                        {
                            var key = column;
                            var info = new NativeMethods.CM_COLUMNINFO
                            {
                                cbSize = (uint)Marshal.SizeOf<NativeMethods.CM_COLUMNINFO>(),
                                dwMask = NativeMethods.CM_MASK_WIDTH, uWidth = 40, wszName = string.Empty,
                            };
                            Assert.Equal(0, manager.SetColumnInfo(ref key, ref info));
                        }
                    }
                    finally { Marshal.Release(pointer); }
                });
                IReadOnlyList<ExplorerShellColumn> narrow = await host.GetVisibleShellColumnsAsync();
                Assert.NotEmpty(narrow);
                Invoke(form, "ToggleCollapseRight");
                // This query is queued after the collapse's native auto-size on
                // the same browser thread, so it observes the committed widths.
                IReadOnlyList<ExplorerShellColumn> fitted = await host.GetVisibleShellColumnsAsync();
                Assert.Equal(narrow.Count, fitted.Count);
                // Shell columns have a native minimum (80 px here). Size already
                // fits at that minimum, so only the longer values must grow.
                Assert.True(fitted.Select((column, index) => column.CanonicalName == "System.Size"
                    ? column.Width >= narrow[index].Width : column.Width > narrow[index].Width).All(x => x),
                    $"Managed visible={details.Visible}; mode={host.CurrentViewMode}; "
                    + string.Join(", ", fitted.Select((column, index) =>
                        $"{column.CanonicalName}: {narrow[index].Width} -> {column.Width}")));
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(folder.FullName);
            folder.Delete(recursive: true);
        }
    }

    private static void AssertAllValuesFit(ListView list)
    {
        using Graphics graphics = list.CreateGraphics();
        int inset = (int)Math.Round(6f * list.DeviceDpi / 96f);
        for (int row = 0; row < list.Items.Count; row++)
        {
            ListViewItem item = list.Items[row];
            for (int column = 0; column < list.Columns.Count; column++)
            {
                string value = item.SubItems[column].Text;
                int textWidth = TextRenderer.MeasureText(graphics, value, list.Font,
                    new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
                Assert.True(list.Columns[column].Width >= textWidth + inset * 2,
                    $"Row {row}, {list.Columns[column].Text}: '{value}' still exceeds its column.");
            }
        }
        foreach (ColumnHeader column in list.Columns)
            Assert.True(column.Width >= TextRenderer.MeasureText(column.Text, list.Font).Width + inset * 2);
    }

    private static int[] Widths(ListView list) => list.Columns.Cast<ColumnHeader>()
        .Select(column => column.Width).ToArray();

    private static async Task RunMainWindowAsync(string folder, Func<MainForm, Task> action)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var settings = new AppSettings
                {
                    LeftPanelPath = folder, RightPanelPath = folder,
                    LeftPanelTabs = [folder], RightPanelTabs = [folder],
                    WindowWidth = 1400, WindowHeight = 720, MinimizeToTray = false,
                    SplitterPositionVersion = AppSettings.CurrentSplitterPositionVersion,
                    SplitterRatio = 0.5,
                    ShowWindowModifiers = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
                    ShowWindowVk = (int)Keys.F23,
                };
                using var form = new MainForm(settings, startInSystemTray: false, startupFolder: null,
                    synchronizeStartupRegistration: static () => Task.CompletedTask,
                    saveSettings: static _ => { });
                form.Location = new(-32000, -32000);
                form.Shown += async (_, _) =>
                {
                    try { await action(form); completed.TrySetResult(); }
                    catch (Exception ex) { completed.TrySetException(ex); }
                    finally { form.Close(); }
                };
                Application.Run(form);
            }
            catch (Exception ex) { completed.TrySetException(ex); }
            finally { exited.TrySetResult(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await completed.Task.WaitAsync(TimeSpan.FromSeconds(50)); }
        finally { await exited.Task.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!condition()) await Task.Delay(25, timeout.Token);
    }

    private static T GetField<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, PrivateInstance)!.GetValue(instance)!;

    private static void Invoke(object instance, string name) =>
        instance.GetType().GetMethod(name, PrivateInstance)!.Invoke(instance, null);
}
