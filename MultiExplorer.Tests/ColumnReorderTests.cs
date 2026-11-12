using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.InteropServices;

namespace MultiExplorer.Tests;

public sealed class ColumnReorderTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeDrag_PreservesRowsSelectionViewportAndDoesNotReload(bool virtualRows)
    {
        using var folder = new TestFolder(virtualRows ? 520 : 120);
        await RunOnStaFormAsync(async form =>
        {
            using var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
            form.Controls.Add(list);
            list.ShowDirectory(folder.Path, showHiddenItems: true);
            await WaitUntilAsync(() => list.HasCompletedLoad(folder.Path));
            Assert.Equal(virtualRows, list.VirtualMode);
            Assert.True(list.AllowColumnReorder);
            Assert.Equal(["Name", "DateModified", "Type", "Size"],
                list.Columns.Cast<ColumnHeader>().Select(column => column.Name ?? string.Empty));

            int middle = list.Items.Count / 2;
            list.Items[middle + 2].Selected = true;
            list.Items[middle + 2].Focused = true;
            list.Focus();
            list.TopItem = list.Items[middle];
            string? selectedPath = list.SelectedPath;
            string? topPath = list.TopItem?.Tag as string;
            int topPixel = list.GetItemRect(middle).Top;
            object entries = GetPrivateField(list, "_entries");
            object displayedEntries = GetPrivateField(list, "_displayEntries");
            object loadCancellation = GetPrivateField(list, "_loadCancellation");
            ColumnHeader[] originalHeaders = list.Columns.Cast<ColumnHeader>().ToArray();
            IntPtr originalHandle = list.Handle;
            int completedLoads = 0;
            list.DirectoryLoadCompleted += (_, _) => completedLoads++;
            int orderChanges = 0;
            list.ColumnOrderChanged += (_, _) => orderChanges++;

            // An accidental reload cannot hide behind a cached folder snapshot.
            DirectorySnapshotCache.Invalidate(folder.Path);
            ColumnReorderNativeInput.DragHeader(list, logicalColumnIndex: 3, newDisplayIndex: 1);
            Assert.Equal(0, orderChanges);
            Assert.Equal(["Name", "Size", "DateModified", "Type"],
                ColumnReorderNativeInput.GetNativeOrder(list));
            await WaitUntilAsync(() => orderChanges == 1);

            ColumnReorderNativeInput.DragHeader(list, logicalColumnIndex: 2, newDisplayIndex: 1);
            Assert.Equal(1, orderChanges);
            Assert.Equal(["Name", "Type", "Size", "DateModified"],
                ColumnReorderNativeInput.GetNativeOrder(list));
            await WaitUntilAsync(() => orderChanges == 2);
            await DrainPostedMessagesAsync(list);

            ColumnReorderNativeInput.DragHeader(list, 0, 3, cancelled: true);
            ColumnReorderNativeInput.DragHeader(list, 3, 0, cancelled: true);
            await DrainPostedMessagesAsync(list);
            Assert.Equal(2, orderChanges);
            Assert.Equal(["Name", "Type", "Size", "DateModified"], list.ColumnDisplayOrder);
            Assert.Equal(originalHandle, list.Handle);
            Assert.Equal(originalHeaders, list.Columns.Cast<ColumnHeader>());
            Assert.Same(entries, GetPrivateField(list, "_entries"));
            Assert.Same(displayedEntries, GetPrivateField(list, "_displayEntries"));
            Assert.Same(loadCancellation, GetPrivateField(list, "_loadCancellation"));
            Assert.Equal(0, completedLoads);
            Assert.Equal(1, folder.ScanCount);
            Assert.Equal(selectedPath, list.SelectedPath);
            Assert.Equal(selectedPath, list.FocusedItem?.Tag);
            Assert.Equal(topPath, list.TopItem?.Tag);
            Assert.Equal(topPixel, list.GetItemRect(middle).Top);
            Assert.Equal(virtualRows, list.VirtualMode);

            // A header's logical index still identifies its row subitem and sort key.
            typeof(ListView).GetMethod("OnColumnClick", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(list, [new ColumnClickEventArgs(3)]);
            Assert.Equal(ManagedDetailsSortColumn.Size, list.SortColumn);
            Assert.True(list.IsSortAscending);
            Assert.Equal("file-0119.txt", list.Items[0].Text);
            Assert.Equal("Name", list.Columns[0].Name);
            Assert.Equal(4, list.Items[0].SubItems.Count);
            Assert.Equal(list.Items[0].Text, System.IO.Path.GetFileName((string)list.Items[0].Tag!));
            Assert.Equal(ColumnReorderNativeInput.GetNativeColumnBounds(list, 0, 0),
                ListViewColumnOrder.GetColumnBounds(list, 0, 0));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MetadataReorder_KeepsNameFixedAndNativeRenameEditorInsideItsColumn(bool virtualRows)
    {
        using var folder = new TestFolder(virtualRows ? 520 : 6);
        await RunOnStaFormAsync(async form =>
        {
            using var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
            form.Controls.Add(list);
            list.ShowDirectory(folder.Path, showHiddenItems: true);
            await WaitUntilAsync(() => list.HasCompletedLoad(folder.Path));
            Assert.Equal(virtualRows, list.VirtualMode);
            ColumnReorderNativeInput.DragHeader(list, 0, 3, cancelled: true);
            ColumnReorderNativeInput.DragHeader(list, 3, 1);
            await DrainPostedMessagesAsync(list);
            list.Items[0].Selected = true;
            list.Items[0].Focused = true;
            string? selectedPath = list.SelectedPath;
            list.BeginRename();
            await DrainPostedMessagesAsync(list);

            IntPtr editor = NativeMethods.SendMessageI(list.Handle,
                NativeMethods.LVM_GETEDITCONTROL, IntPtr.Zero, IntPtr.Zero);
            Assert.NotEqual(IntPtr.Zero, editor);
            Assert.True(NativeMethods.GetWindowRect(editor, out var editorScreen));
            Rectangle editorBounds = list.RectangleToClient(Rectangle.FromLTRB(
                editorScreen.Left, editorScreen.Top, editorScreen.Right, editorScreen.Bottom));
            Rectangle nameBounds = ColumnReorderNativeInput.GetNativeColumnBounds(list, 0, 0);
            Assert.Equal(0, nameBounds.Left);
            Assert.InRange(editorBounds.Left, nameBounds.Left, nameBounds.Right - 1);
            Assert.InRange(editorBounds.Right, editorBounds.Left + 1, nameBounds.Right + 1);
            Assert.True(editorBounds.Top < nameBounds.Bottom && editorBounds.Bottom > nameBounds.Top);
            Assert.Equal(selectedPath, list.SelectedPath);
            Assert.Equal(["Name", "Size", "DateModified", "Type"], list.ColumnDisplayOrder);

            NativeMethods.SendMessageI(list.Handle, 0x10B3 /* LVM_CANCELEDITLABEL */,
                IntPtr.Zero, IntPtr.Zero);
        });
    }

    [Fact]
    public async Task ColumnRebuild_PreservesDraggedOrderWhileAddingAndRemovingColumns()
    {
        await RunOnStaFormAsync(async form =>
        {
            using var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
            form.Controls.Add(list);
            list.CreateControl();
            ColumnReorderNativeInput.DragHeader(list, 3, 1);
            await DrainPostedMessagesAsync(list);
            Assert.Equal(["Name", "Size", "DateModified", "Type"], list.ColumnDisplayOrder);
            var originalDefinitions = list.VisibleColumnDefinitions;
            list.SetVisibleColumns([.. originalDefinitions,
                new ManagedDetailsListView.ColumnDefinition("DateCreated", "Date created", 120, 120)]);
            Assert.Equal(["Name", "Size", "DateModified", "Type", "DateCreated"],
                ColumnReorderNativeInput.GetNativeOrder(list));

            list.SetVisibleColumns(list.VisibleColumnDefinitions.Where(column => column.Id != "Type").ToArray());
            Assert.Equal(["Name", "Size", "DateModified", "DateCreated"],
                ColumnReorderNativeInput.GetNativeOrder(list));
            Assert.Equal("Name", list.Columns[0].Name);
            list.SetVisibleColumns([.. originalDefinitions,
                new ManagedDetailsListView.ColumnDefinition("DateCreated", "Date created", 120, 120)]);
            Assert.Equal(["Name", "Size", "DateModified", "Type", "DateCreated"],
                ColumnReorderNativeInput.GetNativeOrder(list));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeOwnerDrawing_AlignsNameIconAndMetadataWithReorderedHeaders(bool virtualRows)
    {
        using var folder = new TestFolder(virtualRows ? 520 : 6);
        await RunOnStaFormAsync(async form =>
        {
            using var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
            form.Controls.Add(list);
            list.ShowDirectory(folder.Path, showHiddenItems: true);
            await WaitUntilAsync(() => list.HasCompletedLoad(folder.Path));
            Assert.Equal(virtualRows, list.VirtualMode);
            string filename = list.Items[0].Text;
            int imageIndex = list.Items[0].ImageIndex;
            ColumnReorderNativeInput.DragHeader(list, 3, 1);
            ColumnReorderNativeInput.DragHeader(list, 2, 2);
            await DrainPostedMessagesAsync(list);

            Assert.Equal(["Name", "Size", "Type", "DateModified"],
                ColumnReorderNativeInput.GetNativeOrder(list));
            Assert.Equal(filename, list.Items[0].Text);
            Assert.Equal(imageIndex, list.Items[0].ImageIndex);
            Assert.True(imageIndex >= 0, "The Name cell must retain its file icon.");
            ColumnReorderNativeInput.AssertPaintedCellsAlignWithHeaders(list);
        });
    }

    [Fact]
    public async Task SavedNameLaterOrder_NormalizesBothLogicalAndVisibleNamePosition()
    {
        await RunOnStaFormAsync(async form =>
        {
            using var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
            form.Controls.Add(list);
            var definitions = list.VisibleColumnDefinitions;
            list.SetVisibleColumns([definitions[2], definitions[3], definitions[0], definitions[1]]);
            list.SetColumnDisplayOrder(["Type", "Size", "Name", "DateModified"]);
            await DrainPostedMessagesAsync(list);

            Assert.Equal("Name", list.Columns[0].Name);
            Assert.Equal(0, list.Columns[0].DisplayIndex);
            Assert.Equal("Name", list.VisibleColumnDefinitions[0].Id);
            Assert.Equal(["Name", "Type", "Size", "DateModified"], list.ColumnDisplayOrder);
            Assert.Equal(list.ColumnDisplayOrder, ColumnReorderNativeInput.GetNativeOrder(list));
        });
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    [InlineData(2.5f)]
    public async Task ColumnBounds_MatchNativeHeaderAtSupportedLayoutScalesAndAfterHorizontalScroll(float scale)
    {
        await RunOnStaFormAsync(async form =>
        {
            using var list = new ListView { Dock = DockStyle.Fill, View = View.Details };
            list.Columns.Add(new ColumnHeader { Name = "Name", Text = "Name", Width = 260 });
            list.Columns.Add(new ColumnHeader { Name = "Type", Text = "Type", Width = 140 });
            list.Columns.Add(new ColumnHeader { Name = "Size", Text = "Size", Width = 120 });
            list.Items.Add(new ListViewItem(["sample.txt", "Text document", "1 KB"]));
            form.Controls.Add(list);
            form.Scale(new SizeF(scale, scale));
            form.ClientSize = new Size((int)(400 * scale), (int)(250 * scale));
            list.Columns[0].Width = (int)(260 * scale);
            list.Columns[1].Width = (int)(140 * scale);
            list.Columns[2].Width = (int)(120 * scale);
            ListViewColumnOrder.Apply(list, ["Size", "Type", "Name"]);
            await DrainPostedMessagesAsync(list);
            Assert.Equal(["Name", "Size", "Type"], ListViewColumnOrder.Capture(list));
            for (int column = 0; column < list.Columns.Count; column++)
                Assert.Equal(ColumnReorderNativeInput.GetNativeColumnBounds(list, column, 0),
                    ListViewColumnOrder.GetColumnBounds(list, column, 0));

            NativeMethods.SendMessageI(list.Handle, 0x1014 /* LVM_SCROLL */,
                new IntPtr((int)(80 * scale)), IntPtr.Zero);
            await DrainPostedMessagesAsync(list);
            Assert.True(ColumnReorderNativeInput.GetNativeColumnBounds(list, 0, 0).Left < 0);
            for (int column = 0; column < list.Columns.Count; column++)
                Assert.Equal(ColumnReorderNativeInput.GetNativeColumnBounds(list, column, 0),
                    ListViewColumnOrder.GetColumnBounds(list, column, 0));
        });
    }

    private static object GetPrivateField(object instance, string name) =>
        instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;

    private static async Task DrainPostedMessagesAsync(Control control)
    {
        var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        control.BeginInvoke((System.Windows.Forms.MethodInvoker)(() => drained.TrySetResult()));
        await drained.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition())
            await Task.Delay(20, timeout.Token);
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
                    ClientSize = new Size(1100, 380),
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
        await complete.Task.WaitAsync(TimeSpan.FromSeconds(20));
        await exited.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private sealed class TestFolder : IDisposable
    {
        private int _scans;
        internal string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            $"MultiExplorer.ColumnReorder.{Guid.NewGuid():N}");
        internal int ScanCount => Volatile.Read(ref _scans);

        internal TestFolder(int count)
        {
            Directory.CreateDirectory(Path);
            for (int index = 0; index < count; index++)
                File.WriteAllText(System.IO.Path.Combine(Path, $"file-{index:D4}.txt"),
                    new string('x', index == 119 ? 1 : index + 2));
            var snapshots = (ConcurrentDictionary<string, DirectorySnapshotCache.SnapshotState>)
                typeof(DirectorySnapshotCache).GetField("Snapshots", BindingFlags.Static | BindingFlags.NonPublic)!
                    .GetValue(null)!;
            var state = new DirectorySnapshotCache.SnapshotState(Path, (path, token) =>
            {
                Interlocked.Increment(ref _scans);
                return Task.FromResult(DirectorySnapshotCache.LoadSnapshot(path, token));
            });
            Assert.True(snapshots.TryAdd(Path, state));
        }

        public void Dispose()
        {
            DirectorySnapshotCache.Invalidate(Path);
            Directory.Delete(Path, recursive: true);
        }
    }
}

/// <summary>Sends notifications only to a test-owned control; never sends mouse input.</summary>
internal static class ColumnReorderNativeInput
{
    internal static void AssertPaintedCellsAlignWithHeaders(ListView list)
    {
        Assert.True(list.OwnerDraw);
        Assert.True(list.Items.Count > 0);
        Assert.Equal("Name", list.Columns[0].Name);
        Assert.Equal(0, list.Columns[0].DisplayIndex);
        list.TopItem = list.Items[0];
        string[] expectedValues = list.Items[0].SubItems.Cast<ListViewItem.ListViewSubItem>()
            .Select(subItem => subItem.Text).ToArray();
        var cells = new Dictionary<int, (Rectangle Bounds, string Text, ColumnHeader? Header)>();
        void CaptureCell(object? sender, DrawListViewSubItemEventArgs e)
        {
            if (e.ItemIndex == 0)
                cells[e.ColumnIndex] = (e.Bounds, e.SubItem?.Text ?? string.Empty, e.Header);
        }

        list.DrawSubItem += CaptureCell;
        try
        {
            // These are real common-control custom-draw notifications. Invoking
            // the managed draw method with invented bounds would miss the bug.
            list.Refresh();
            using var image = new Bitmap(list.ClientSize.Width, list.ClientSize.Height);
            list.DrawToBitmap(image, list.ClientRectangle);
        }
        finally
        {
            list.DrawSubItem -= CaptureCell;
        }

        Assert.Equal(list.Columns.Count, cells.Count);
        for (int logicalIndex = 0; logicalIndex < list.Columns.Count; logicalIndex++)
        {
            Assert.True(cells.TryGetValue(logicalIndex, out var cell),
                $"No native drawing notification arrived for logical column {logicalIndex}.");
            Rectangle headerCell = GetNativeColumnBounds(list, logicalIndex, 0);
            Assert.Same(list.Columns[logicalIndex], cell.Header);
            Assert.Equal(expectedValues[logicalIndex], cell.Text);
            Assert.Equal(headerCell.Left, cell.Bounds.Left);
            Assert.Equal(headerCell.Top, cell.Bounds.Top);
            if (logicalIndex != 0)
                Assert.Equal(headerCell.Right, cell.Bounds.Right);
        }
    }

    internal static void DragHeader(ListView list, int logicalColumnIndex, int newDisplayIndex,
        bool cancelled = false)
    {
        IntPtr header = NativeMethods.SendMessageI(list.Handle, NativeMethods.LVM_GETHEADER,
            IntPtr.Zero, IntPtr.Zero);
        Assert.NotEqual(IntPtr.Zero, header);
        var item = new HeaderItem { Mask = 0x80 /* HDI_ORDER */, Order = newDisplayIndex };
        IntPtr itemMemory = Marshal.AllocHGlobal(Marshal.SizeOf<HeaderItem>());
        IntPtr notificationMemory = Marshal.AllocHGlobal(Marshal.SizeOf<HeaderNotification>());
        try
        {
            Marshal.StructureToPtr(item, itemMemory, false);
            var notification = new HeaderNotification
            {
                Header = new NotificationHeader { Window = header, Code = -311 /* HDN_ENDDRAG */ },
                Item = logicalColumnIndex,
                ItemData = itemMemory,
            };
            Marshal.StructureToPtr(notification, notificationMemory, false);
            IntPtr result = NativeMethods.SendMessageI(list.Handle, 0x004E /* WM_NOTIFY */,
                IntPtr.Zero, notificationMemory);
            if (cancelled)
                Assert.NotEqual(IntPtr.Zero, result);
            else
                Assert.Equal(IntPtr.Zero, result);
        }
        finally
        {
            Marshal.FreeHGlobal(notificationMemory);
            Marshal.FreeHGlobal(itemMemory);
        }
    }

    internal static string[] GetNativeOrder(ListView list)
    {
        IntPtr header = NativeMethods.SendMessageI(list.Handle, NativeMethods.LVM_GETHEADER,
            IntPtr.Zero, IntPtr.Zero);
        int[] order = new int[list.Columns.Count];
        IntPtr memory = Marshal.AllocHGlobal(sizeof(int) * order.Length);
        try
        {
            Assert.NotEqual(IntPtr.Zero, NativeMethods.SendMessageI(header, 0x1211 /* HDM_GETORDERARRAY */,
                new IntPtr(order.Length), memory));
            Marshal.Copy(memory, order, 0, order.Length);
            return order.Select(index => list.Columns[index].Name ?? string.Empty).ToArray();
        }
        finally { Marshal.FreeHGlobal(memory); }
    }

    internal static Rectangle GetNativeColumnBounds(ListView list, int logicalColumnIndex, int rowIndex)
    {
        IntPtr header = NativeMethods.SendMessageI(list.Handle, NativeMethods.LVM_GETHEADER,
            IntPtr.Zero, IntPtr.Zero);
        IntPtr memory = Marshal.AllocHGlobal(Marshal.SizeOf<NativeMethods.RECT>());
        try
        {
            Assert.NotEqual(IntPtr.Zero, NativeMethods.SendMessageI(header, 0x1207 /* HDM_GETITEMRECT */,
                new IntPtr(logicalColumnIndex), memory));
            var cell = Marshal.PtrToStructure<NativeMethods.RECT>(memory);
            Assert.True(NativeMethods.GetWindowRect(header, out var headerWindow));
            int left = list.PointToClient(new Point(headerWindow.Left + cell.Left, headerWindow.Top)).X;
            Rectangle row = list.GetItemRect(rowIndex);
            return new Rectangle(left, row.Top, cell.Right - cell.Left, row.Height);
        }
        finally { Marshal.FreeHGlobal(memory); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NotificationHeader
    {
        internal IntPtr Window;
        internal UIntPtr Id;
        internal int Code;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HeaderNotification
    {
        internal NotificationHeader Header;
        internal int Item;
        internal int Button;
        internal IntPtr ItemData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HeaderItem
    {
        internal uint Mask;
        internal int Width;
        internal IntPtr Text;
        internal IntPtr Bitmap;
        internal int TextLength;
        internal int Format;
        internal IntPtr Parameter;
        internal int Image;
        internal int Order;
        internal uint Type;
        internal IntPtr Filter;
        internal uint State;
    }
}
