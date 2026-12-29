using System.Reflection;

namespace MultiExplorer.Tests;

public sealed class ColumnReorderIntegrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FilteredHeaderDrag_UpdatesDetailsOrderWithoutChangingLogicalData(
        bool virtualDetails)
    {
        string folder = CreateTestFolder();
        string large = Path.Combine(folder, "match-a-large.txt");
        string small = Path.Combine(folder, "match-z-small.txt");
        await File.WriteAllTextAsync(large, new string('a', 500));
        await File.WriteAllTextAsync(small, "z");
        if (virtualDetails)
            for (int index = 0; index < ManagedDetailsListView.VirtualizationThreshold; index++)
                await File.WriteAllTextAsync(Path.Combine(folder, $"other-{index:D4}.txt"), "");

        try
        {
            await RunOnStaFormAsync(async form =>
            {
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                ManagedDetailsListView details = await LaunchPanelAsync(panel, folder);
                ListView filtered = GetField<ListView>(panel, "_filterListView");
                TextBox filterText = GetField<TextBox>(panel, "_filterTextBox");
                Assert.Equal(virtualDetails, details.VirtualMode);
                Assert.True(details.AllowColumnReorder);
                Assert.True(filtered.AllowColumnReorder);
                string[] logicalOrder = details.Columns.Cast<ColumnHeader>()
                    .Select(static column => column.Name ?? string.Empty).ToArray();
                int orderChanges = 0;
                int directoryLoads = 0;
                panel.DetailsColumnOrderChanged += (_, _) => orderChanges++;
                details.DirectoryLoadCompleted += (_, _) => directoryLoads++;

                ColumnReorderNativeInput.DragHeader(details, 2, 1);
                await WaitUntilAsync(() => panel.DetailsColumnOrder.Count >= 3
                    && panel.DetailsColumnOrder[1] == "Type");
                Assert.Equal(1, orderChanges);
                Assert.Equal(0, directoryLoads);
                Assert.Equal(logicalOrder, details.Columns.Cast<ColumnHeader>()
                    .Select(static column => column.Name));
                Assert.Equal("match-a-large.txt", details.Items[0].Text);

                filterText.Text = "match-";
                await WaitUntilAsync(() => filtered.Visible && filtered.VirtualListSize == 2);
                Assert.Equal(ColumnReorderNativeInput.GetNativeOrder(details),
                    ColumnReorderNativeInput.GetNativeOrder(filtered));
                Assert.Equal("Name", filtered.Columns[0].Name);
                Assert.Equal("match-a-large.txt", filtered.Items[0].SubItems[0].Text);
                object filterRows = GetField<object>(panel, "_filterItems");
                object selectedRow = filtered.Items[0];
                filtered.Items[0].Selected = true;
                filtered.Items[0].Focused = true;

                int sizeIndex = FindColumn(filtered, "Size");
                ColumnReorderNativeInput.DragHeader(filtered, sizeIndex, 1);
                await WaitUntilAsync(() => panel.DetailsColumnOrder[1] == "Size");
                Assert.Equal(2, orderChanges);
                Assert.Same(filterRows, GetField<object>(panel, "_filterItems"));
                Assert.Same(selectedRow, filtered.Items[0]);
                Assert.Equal(large, filtered.Items[filtered.SelectedIndices[0]].Tag);
                Assert.Equal(large, filtered.FocusedItem?.Tag);
                Assert.Equal(0, directoryLoads);
                Assert.Equal(ColumnReorderNativeInput.GetNativeOrder(filtered),
                    ColumnReorderNativeInput.GetNativeOrder(details));
                Assert.Equal(logicalOrder, filtered.Columns.Cast<ColumnHeader>()
                    .Select(static column => column.Name));
                Assert.Equal(0, filtered.Columns[0].DisplayIndex);
                ColumnReorderNativeInput.AssertPaintedCellsAlignWithHeaders(filtered);

                string[] pinnedOrder = ColumnReorderNativeInput.GetNativeOrder(filtered);
                ColumnReorderNativeInput.DragHeader(filtered, 0, 3, cancelled: true);
                ColumnReorderNativeInput.DragHeader(filtered, sizeIndex, 0, cancelled: true);
                Assert.Equal(pinnedOrder, ColumnReorderNativeInput.GetNativeOrder(filtered));
                Assert.Equal(2, orderChanges);
                Assert.Same(filterRows, GetField<object>(panel, "_filterItems"));

                // Sorting still uses the logical column behind the dragged header.
                typeof(ListView).GetMethod("OnColumnClick", BindingFlags.Instance
                    | BindingFlags.NonPublic)!.Invoke(filtered,
                        [new ColumnClickEventArgs(sizeIndex)]);
                Assert.Equal(small, filtered.Items[0].Tag);
                Assert.Equal("match-z-small.txt", filtered.Items[0].Text);
                Assert.Equal(large, filtered.Items[1].Tag);

                string[] visualOrder = ColumnReorderNativeInput.GetNativeOrder(filtered);
                InvokePrivate(panel, "ClearFilter", false);
                Assert.Equal(visualOrder, ColumnReorderNativeInput.GetNativeOrder(details));
                int loadsBeforeRefresh = directoryLoads;
                panel.RefreshCurrentFolder();
                await WaitUntilAsync(() => directoryLoads > loadsBeforeRefresh);
                Assert.Equal(visualOrder, ColumnReorderNativeInput.GetNativeOrder(details));

                // The column chooser rebuilds the header collection. Existing
                // visual positions must survive while newly enabled fields append.
                InvokePrivate(details, "ApplyColumnSelection",
                    new HashSet<string>(["Name", "DateModified", "Type", "Size", "DateCreated"]));
                await WaitUntilAsync(() => details.Columns.Count == 5
                    && details.HasCompletedLoad(folder));
                Assert.Equal(visualOrder.Append("DateCreated"),
                    ColumnReorderNativeInput.GetNativeOrder(details));
                filterText.Text = "match-";
                await WaitUntilAsync(() => filtered.Visible && filtered.VirtualListSize == 2);
                Assert.Equal(ColumnReorderNativeInput.GetNativeOrder(details),
                    ColumnReorderNativeInput.GetNativeOrder(filtered));
                Assert.Equal("Name", filtered.Columns[0].Name);
                Assert.Equal("match-z-small.txt", filtered.Items[0].Text);
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(folder);
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task FilteredRename_KeepsNamePinnedAndVisibleAfterHorizontalScrolling()
    {
        string folder = CreateTestFolder();
        string original = Path.Combine(folder, "match-original.txt");
        string renamed = Path.Combine(folder, "match-renamed.txt");
        await File.WriteAllTextAsync(original, "rename this file");
        try
        {
            await RunOnStaFormAsync(async form =>
            {
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                ManagedDetailsListView details = await LaunchPanelAsync(panel, folder);
                // Repair a preference written by a version that allowed Name to move.
                panel.SetDetailsColumnOrder(["Size", "Type", "DateModified", "Name"]);
                Assert.Equal(["Name", "Size", "Type", "DateModified"], panel.DetailsColumnOrder);
                ListView filtered = GetField<ListView>(panel, "_filterListView");
                GetField<TextBox>(panel, "_filterTextBox").Text = "match-";
                await WaitUntilAsync(() => filtered.Visible && filtered.VirtualListSize == 1);
                foreach (ColumnHeader column in filtered.Columns)
                    column.Width = 400;
                NativeMethods.SendMessageI(filtered.Handle, NativeMethods.LVM_SCROLL,
                    new IntPtr(300), IntPtr.Zero);
                Assert.True(NativeMethods.GetScrollPos(filtered.Handle, NativeMethods.SB_HORZ) > 0);
                filtered.Items[0].Selected = true;
                filtered.Items[0].Focused = true;

                panel.ExecuteCommand(CommandBar.Cmd.Rename);
                TextBox editor = GetField<TextBox>(panel, "_filterRenameEditor");
                Rectangle nameCell = ColumnReorderNativeInput.GetNativeColumnBounds(
                    filtered, FindColumn(filtered, "Name"), 0);
                Assert.Equal("match-original.txt", editor.Text);
                Assert.True(editor.Left > nameCell.Left);
                Assert.True(editor.Right <= nameCell.Right);
                Assert.True(editor.Left >= 0 && editor.Right <= filtered.ClientSize.Width);
                Assert.True(editor.Top >= nameCell.Top && editor.Top < nameCell.Bottom);
                Assert.Equal(0, filtered.Columns[0].DisplayIndex);

                // Rejected moves cannot cancel a live editor or alter its data.
                ColumnReorderNativeInput.DragHeader(filtered, 0, 3, cancelled: true);
                ColumnReorderNativeInput.DragHeader(filtered, FindColumn(filtered, "Size"),
                    0, cancelled: true);
                Assert.Same(editor, GetField<TextBox>(panel, "_filterRenameEditor"));
                Assert.False(editor.IsDisposed);

                // Dragging a header while the editor is open cancels that editor,
                // keeping it from editing a different cell after the move.
                ColumnReorderNativeInput.DragHeader(filtered, FindColumn(filtered, "Type"), 1);
                await WaitUntilAsync(() => panel.DetailsColumnOrder[1] == "Type");
                Assert.Null(typeof(PanelView).GetField("_filterRenameEditor",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(panel));
                Assert.False(editor.IsDisposed);
                Assert.False(editor.Visible);

                panel.ExecuteCommand(CommandBar.Cmd.Rename);
                editor = GetField<TextBox>(panel, "_filterRenameEditor");
                nameCell = ColumnReorderNativeInput.GetNativeColumnBounds(
                    filtered, FindColumn(filtered, "Name"), 0);
                Assert.True(editor.Left > nameCell.Left && editor.Right <= nameCell.Right);
                editor.Text = Path.GetFileName(renamed);
                InvokePrivate(panel, "OnFilterRenameEditorKeyDown", editor,
                    new KeyEventArgs(Keys.Enter));
                await WaitUntilAsync(() => File.Exists(renamed)
                    && typeof(PanelView).GetField("_filterRenameEditor",
                        BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(panel) is null);
                Assert.True(filtered.Visible);
                Assert.Equal("match-", GetField<TextBox>(panel, "_filterTextBox").Text);
                Assert.False(File.Exists(original));
                Assert.Equal("rename this file", await File.ReadAllTextAsync(renamed));
                Assert.Equal("Name", details.Columns[0].Name);
                Assert.Equal(0, details.Columns[0].DisplayIndex);
                Assert.Equal(panel.DetailsColumnOrder,
                    ColumnReorderNativeInput.GetNativeOrder(details));
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(folder);
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task NetworkColumnReplacement_DoesNotOverwriteLocalOrder()
    {
        string folder = CreateTestFolder();
        await File.WriteAllTextAsync(Path.Combine(folder, "local.txt"), "local");
        try
        {
            await RunOnStaFormAsync(async form =>
            {
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                ManagedDetailsListView details = await LaunchPanelAsync(panel, folder);
                panel.SetDetailsColumnOrder(["Size", "Name", "DateModified", "Type"]);
                Assert.Equal(["Name", "Size", "DateModified", "Type"], panel.DetailsColumnOrder);
                string[] localOrder = panel.DetailsColumnOrder.ToArray();
                string[] localColumns = details.Columns.Cast<ColumnHeader>()
                    .Select(static column => column.Name ?? string.Empty).ToArray();
                int changes = 0;
                panel.DetailsColumnOrderChanged += (_, _) => changes++;
                panel.SetDetailsColumnOrder(localOrder);
                Assert.Equal(0, changes);

                // Simulate columns returned by a network view without accessing
                // a network location; restoration uses the real local refresh.
                typeof(PanelView).GetField("_usingNetworkManagedColumns",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(panel, true);
                ExplorerShellColumn[] nativeColumns =
                [
                    new(default, "System.Size", "Size", 80),
                    new(default, "System.ItemTypeText", "Type", 100),
                    new(default, "System.ItemNameDisplay", "Name", 180),
                ];
                var mappedColumns = (IReadOnlyList<ManagedDetailsListView.ColumnDefinition>)
                    typeof(PanelView).GetMethod("MapNativeFilterColumns", BindingFlags.Static
                        | BindingFlags.NonPublic)!.Invoke(null, [nativeColumns, 96])!;
                Assert.Equal(["Name", "Size", "Type"],
                    mappedColumns.Select(static column => column.Id));
                details.SetVisibleColumns(mappedColumns);
                details.SetColumnDisplayOrder(["Type", "Size", "Name"]);
                Assert.Equal("Name", details.Columns[0].Name);
                Assert.Equal(0, details.Columns[0].DisplayIndex);
                Assert.Equal(localOrder, panel.DetailsColumnOrder);
                Assert.Equal(0, changes);
                InvokePrivate(panel, "RefreshManagedDetailsView", true);
                await WaitUntilAsync(() => details.HasCompletedLoad(folder));
                Assert.Equal(localColumns, details.Columns.Cast<ColumnHeader>()
                    .Select(static column => column.Name));
                Assert.Equal(localOrder, ColumnReorderNativeInput.GetNativeOrder(details));
                Assert.Equal(localOrder, panel.DetailsColumnOrder);
                Assert.Equal(0, changes);

                using var restoredPanel = new PanelView();
                restoredPanel.SetDetailsColumnOrder(panel.DetailsColumnOrder);
                ManagedDetailsListView restoredDetails = GetField<ManagedDetailsListView>(
                    restoredPanel, "_managedDetailsListView");
                Assert.Equal(localOrder,
                    ColumnReorderNativeInput.GetNativeOrder(restoredDetails));
                Assert.Equal(localOrder, restoredPanel.DetailsColumnOrder);
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(folder);
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task NativeBackedFilterOrder_RemainsIndependentOfLocalDetailsPreference()
    {
        string folder = CreateTestFolder();
        string path = Path.Combine(folder, "native-match.txt");
        await File.WriteAllTextAsync(path, "native row data");
        try
        {
            await RunOnStaFormAsync(async form =>
            {
                using var panel = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                panel.SetDetailsColumnOrder(["Size", "Name", "DateModified", "Type"]);
                string[] localOrder = panel.DetailsColumnOrder.ToArray();
                ListView filtered = GetField<ListView>(panel, "_filterListView");
                typeof(PanelView).GetField("_filterUsesNativeColumns",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(panel, true);

                ExplorerShellColumn[] nativeColumns =
                [
                    new(default, "System.Size", "Size", 100),
                    new(default, "System.ItemNameDisplay", "Name", 260),
                    new(default, "System.ItemTypeText", "Type", 160),
                ];
                var columns = (IReadOnlyList<ManagedDetailsListView.ColumnDefinition>)
                    typeof(PanelView).GetMethod("MapNativeFilterColumns", BindingFlags.Static
                        | BindingFlags.NonPublic)!.Invoke(null, [nativeColumns, 96])!;
                InvokePrivate(panel, "ApplyFilterColumns", columns, false);
                DirectorySnapshot snapshot = DirectorySnapshotCache.LoadSnapshot(folder, CancellationToken.None);
                object rows = typeof(PanelView).GetMethod("BuildFilterItems", BindingFlags.Static
                    | BindingFlags.NonPublic)!.Invoke(null,
                        [snapshot, "native-", columns, CancellationToken.None, false])!;
                InvokePrivate(panel, "SetFilterItems", rows);
                filtered.Visible = true;
                filtered.CreateControl();
                Assert.Equal(["Name", "Size", "Type"],
                    filtered.Columns.Cast<ColumnHeader>().Select(static column => column.Name));
                Assert.Equal("native-match.txt", filtered.Items[0].Text);
                Assert.Equal(path, filtered.Items[0].Tag);
                Assert.NotEqual(filtered.Items[0].Text, filtered.Items[0].SubItems[1].Text);

                int changes = 0;
                panel.DetailsColumnOrderChanged += (_, _) => changes++;
                ColumnReorderNativeInput.DragHeader(filtered, FindColumn(filtered, "Type"), 1);
                await WaitUntilAsync(() => GetField<IReadOnlyList<string>>(panel,
                    "_nativeFilterColumnOrder").Count == 3);
                Assert.Equal(0, filtered.Columns[0].DisplayIndex);
                Assert.Equal("Type", ColumnReorderNativeInput.GetNativeOrder(filtered)[1]);
                Assert.Equal(localOrder, panel.DetailsColumnOrder);
                Assert.Equal(0, changes);
                InvokePrivate(panel, "SyncFilterColumnOrder");
                Assert.Equal(0, filtered.Columns[0].DisplayIndex);
                Assert.Equal("Type", ColumnReorderNativeInput.GetNativeOrder(filtered)[1]);
                ColumnReorderNativeInput.AssertPaintedCellsAlignWithHeaders(filtered);
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(folder);
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task<ManagedDetailsListView> LaunchPanelAsync(PanelView panel, string folder)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
        panel.Launch([folder]);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
        ManagedDetailsListView details = GetField<ManagedDetailsListView>(panel,
            "_managedDetailsListView");
        await WaitUntilAsync(() => details.Visible && details.HasCompletedLoad(folder));
        details.ApplyShellDisplaySettings(false, false, true, true);
        details.SetSortState("Name", true);
        await WaitUntilAsync(() => details.HasCompletedLoad(folder));
        return details;
    }

    private static int FindColumn(ListView list, string id) =>
        list.Columns.Cast<ColumnHeader>().Single(column => column.Name == id).Index;

    private static string CreateTestFolder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "MultiExplorer.ColumnReorder.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static void InvokePrivate(object instance, string method, params object[] arguments) =>
        instance.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(instance, arguments);

    private static T GetField<T>(object instance, string name) where T : class =>
        (T)(instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(instance) ?? throw new InvalidOperationException($"Field '{name}' was null."));

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        while (!condition())
        {
            timeout.Token.ThrowIfCancellationRequested();
            await Task.Delay(30, timeout.Token);
        }
    }

    private static async Task RunOnStaFormAsync(Func<Form, Task> action)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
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
                    Size = new Size(900, 600),
                    AutoScaleDimensions = new SizeF(96, 96),
                    AutoScaleMode = AutoScaleMode.Dpi,
                };
                form.Shown += async (_, _) =>
                {
                    try
                    {
                        await action(form);
                        completed.TrySetResult();
                    }
                    catch (Exception ex)
                    {
                        completed.TrySetException(ex);
                    }
                    finally
                    {
                        form.Close();
                    }
                };
                Application.Run(form);
            }
            catch (Exception ex)
            {
                completed.TrySetException(ex);
            }
            finally
            {
                exited.TrySetResult();
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await exited.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
