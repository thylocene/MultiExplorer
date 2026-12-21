using System.Reflection;
using System.Runtime.InteropServices;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class HeaderDragFeedbackTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task ScrollBar_RowHoverDoesNotRepaintAndOnlyGutterHoverExpandsAsync(bool filtered, bool dark) =>
        RunWithListAsync(filtered, async context =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                ListView list = context.List;
                ThemeManager.ApplyTo(context.Root);
                list.Update();
                await DrainMessagesAsync(list);
                Control surface = GetScrollBarSurface(list);
                Assert.True(surface.Visible);
                Assert.True((NativeMethods.GetWindowLong(list.Handle, NativeMethods.GWL_STYLE)
                    & 0x04000000 /* WS_CLIPSIBLINGS */) != 0);
                Assert.True(surface.Parent!.Controls.GetChildIndex(surface)
                    < surface.Parent.Controls.GetChildIndex(list));
                Assert.Equal((IntPtr)(-1), NativeMethods.SendMessageI(surface.Handle,
                    0x0084 /* WM_NCHITTEST */, IntPtr.Zero, IntPtr.Zero));
                Assert.Equal(AccessibleStates.Invisible, surface.AccessibilityObject.State);

                surface.Update();
                int paints = 0;
                surface.Paint += (_, _) => paints++;
                for (int row = 1; row < 8; row++)
                {
                    Rectangle bounds = list.GetItemRect(row);
                    SendMouse(list.Handle, 0x0200, Center(bounds), leftDown: false);
                    list.Update();
                    surface.Update();
                }
                Assert.Equal(0, paints);

                using Bitmap thin = RenderControl(surface);
                NativeMethods.SendMessageI(list.Handle, 0x00A0 /* WM_NCMOUSEMOVE */,
                    (IntPtr)7 /* HTVSCROLL */, IntPtr.Zero);
                using Bitmap expanded = RenderControl(surface);
                int background = thin.GetPixel(0, thin.Height / 2).ToArgb();
                Assert.Equal(0, CountInk(thin, new Rectangle(0, 0, thin.Width, thin.Width), background));
                Assert.True(CountInk(expanded, new Rectangle(0, 0, thin.Width, thin.Width), background) > 0);
                Assert.True(CountInk(expanded, new Rectangle(0, thin.Width, thin.Width,
                    thin.Height - 2 * thin.Width), background)
                    > CountInk(thin, new Rectangle(0, thin.Width, thin.Width,
                        thin.Height - 2 * thin.Width), background));

                NativeMethods.SendMessageI(list.Handle, 0x02A2 /* WM_NCMOUSELEAVE */,
                    IntPtr.Zero, IntPtr.Zero);
                using Bitmap collapsed = RenderControl(surface);
                Assert.Equal(CountInk(thin, new Rectangle(Point.Empty, thin.Size), background),
                    CountInk(collapsed, new Rectangle(Point.Empty, collapsed.Size), background));

                int initialThumbTop = FirstInkRow(thin, background);
                list.EnsureVisible(250);
                list.Update();
                using Bitmap scrolled = RenderControl(surface);
                Assert.True(FirstInkRow(scrolled, background) > initialThumbTop);
                list.BringToFront();
                Assert.True(surface.Parent.Controls.GetChildIndex(surface)
                    < surface.Parent.Controls.GetChildIndex(list));
                list.Visible = false;
                Assert.False(surface.Visible);
                list.Visible = true;
                list.Update();
                Assert.True(surface.Visible);
            }
            finally { ThemeManager.SetCurrent(previous); }
        }, virtualRows: true);

    private static Control GetScrollBarSurface(ListView list) =>
        (Control)GetField(GetField(list, "_verticalScrollBar")!, "_verticalSurface")!;

    private static Bitmap RenderControl(Control control)
    {
        var bitmap = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(bitmap, control.ClientRectangle);
        return bitmap;
    }

    private static int CountInk(Bitmap bitmap, Rectangle area, int background) =>
        Enumerable.Range(area.Top, area.Height).Sum(y => Enumerable.Range(area.Left, area.Width)
            .Count(x => bitmap.GetPixel(x, y).ToArgb() != background));

    private static int FirstInkRow(Bitmap bitmap, int background) =>
        Enumerable.Range(0, bitmap.Height).First(y => Enumerable.Range(0, bitmap.Width)
            .Any(x => bitmap.GetPixel(x, y).ToArgb() != background));

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ConsecutiveHeaderGestures_WithSmallMovesRemainDraggable(bool filtered,
        bool onScreen)
    {
        await RunWithListAsync(filtered, async context =>
        {
            ListView list = context.List;
            int commits = 0;
            int savedChanges = 0;
            int sorts = 0;
            context.Feedback.OrderCommitted += (_, _) => commits++;
            context.SubscribePreferenceChanges(() => savedChanges++);
            list.ColumnClick += (_, _) => sorts++;
            using var notifications = new HeaderDragNotificationProbe(list);
            (int LogicalColumn, int DisplayIndex)[] gestures = [(2, 1), (2, 3), (1, 3), (3, 2)];

            for (int gesture = 0; gesture < gestures.Length; gesture++)
            {
                (int logicalColumn, int displayIndex) = gestures[gesture];
                ColumnHeader column = list.Columns[logicalColumn];
                ColumnHeader destination = list.Columns.Cast<ColumnHeader>()
                    .Single(header => header.DisplayIndex == displayIndex);
                Rectangle destinationBounds = GetHeaderColumnBounds(list, destination.Index);
                Point source = Center(GetHeaderColumnBounds(list, logicalColumn));
                Point target = new(displayIndex < column.DisplayIndex
                    ? destinationBounds.Left + 6 : destinationBounds.Right - 6, source.Y);
                string[] previousPreference = context.Preference.ToArray();
                var expected = ColumnReorderNativeInput.GetNativeOrder(list).ToList();
                string movedId = expected[column.DisplayIndex];
                expected.RemoveAt(column.DisplayIndex);
                expected.Insert(displayIndex, movedId);

                IntPtr headerWindow = GetHeader(list);
                SendMouse(headerWindow, 0x0200 /* WM_MOUSEMOVE */, source, leftDown: false);
                await DrainMessagesAsync(list);
                Assert.Equal(-1, context.Feedback.DraggedColumnIndex);
                SendMouse(headerWindow, 0x0201 /* WM_LBUTTONDOWN */, source, leftDown: true);
                await DrainMessagesAsync(list);

                int direction = Math.Sign(target.X - source.X);
                int threshold = Math.Max((int)Math.Round(4 * list.DeviceDpi / 96f),
                    (SystemInformation.DragSize.Width + 1) / 2);
                for (int x = source.X + direction; x != target.X + direction; x += direction)
                {
                    SendMouse(headerWindow, 0x0200, new Point(x, source.Y), leftDown: true);
                    await DrainMessagesAsync(list);
                    if (Math.Abs(x - source.X) >= threshold)
                        Assert.True(context.Feedback.DraggedColumnIndex == logicalColumn,
                            $"Gesture {gesture + 1} lost its drag after {Math.Abs(x - source.X)} pixels; "
                            + $"native HDN_BEGINDRAG count: {notifications.BeginDragCount}.");
                    else if (context.Feedback.DraggedColumnIndex < 0)
                        Assert.True(ReferenceEquals(column, GetField(context.Feedback, "_candidate")),
                            $"Gesture {gesture + 1} lost its candidate before the owned drag threshold; "
                            + $"native HDN_BEGINDRAG count: {notifications.BeginDragCount}.");
                }

                Assert.Equal(expected, ColumnReorderNativeInput.GetNativeOrder(list));
                Assert.Equal(previousPreference, context.Preference);
                Assert.Equal(gesture, commits);
                Assert.Equal(gesture, savedChanges);
                if (onScreen)
                    Assert.True((GetField(context.Feedback, "_dragWindow") as Form)?.Visible ?? false,
                        $"Gesture {gesture + 1} must exercise the visible floating header.");

                SendMouse(headerWindow, 0x0202 /* WM_LBUTTONUP */, target, leftDown: false);
                await DrainMessagesAsync(list);
                Assert.Equal(-1, context.Feedback.DraggedColumnIndex);
                Assert.Equal(gesture + 1, commits);
                Assert.Equal(gesture + 1, savedChanges);
                Assert.Equal(expected, context.Preference);
                Assert.Equal(0, sorts);
                Assert.False((GetField(context.Feedback, "_dragWindow") as Form)?.Visible ?? false);
                SendMouse(headerWindow, 0x0200, target, leftDown: false);
                await DrainMessagesAsync(list);
                Assert.Equal(expected, ColumnReorderNativeInput.GetNativeOrder(list));
                ColumnReorderNativeInput.AssertPaintedCellsAlignWithHeaders(list);
            }
        }, onScreen);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ImmediateSecondHeaderPress_CanDragTheSameColumnAgain(bool filtered)
    {
        await RunWithListAsync(filtered, async context =>
        {
            ListView list = context.List;
            int commits = 0;
            int savedChanges = 0;
            int sorts = 0;
            context.Feedback.OrderCommitted += (_, _) => commits++;
            context.SubscribePreferenceChanges(() => savedChanges++);
            list.ColumnClick += (_, _) => sorts++;

            Point firstTarget = StartMetadataDragToFirstPosition(context);
            SendMouse(GetHeader(list), 0x0202, firstTarget, leftDown: false);
            await DrainMessagesAsync(list);
            Assert.Equal(1, commits);
            Assert.Equal(1, savedChanges);
            Assert.Equal(["Name", "Type", "DateModified", "Size"], context.Preference);

            Point source = Center(GetHeaderColumnBounds(list, 2));
            Rectangle finalHeader = GetHeaderColumnBounds(list, 3);
            Point target = new(finalHeader.Right - 6, source.Y);
            IntPtr headerWindow = GetHeader(list);
            SendMouse(headerWindow, 0x0200, source, leftDown: false);
            await DrainMessagesAsync(list);
            // A rapid second press can arrive as WM_LBUTTONDBLCLK rather than WM_LBUTTONDOWN.
            SendMouse(headerWindow, 0x0203 /* WM_LBUTTONDBLCLK */, source, leftDown: true);
            await DrainMessagesAsync(list);
            Assert.True(ReferenceEquals(list.Columns[2], GetField(context.Feedback, "_candidate")),
                "The second press must prepare a new drag even when Windows reports a double-click.");
            for (int x = source.X + 1; x <= target.X; x++)
            {
                SendMouse(headerWindow, 0x0200, new Point(x, source.Y), leftDown: true);
                await DrainMessagesAsync(list);
            }
            Assert.Equal(2, context.Feedback.DraggedColumnIndex);
            Assert.Equal(["Name", "DateModified", "Size", "Type"],
                ColumnReorderNativeInput.GetNativeOrder(list));
            Assert.Equal(1, commits);
            Assert.Equal(1, savedChanges);

            SendMouse(headerWindow, 0x0202, target, leftDown: false);
            await DrainMessagesAsync(list);
            Assert.Equal(-1, context.Feedback.DraggedColumnIndex);
            Assert.Equal(2, commits);
            Assert.Equal(2, savedChanges);
            Assert.Equal(0, sorts);
            Assert.Equal(["Name", "DateModified", "Size", "Type"], context.Preference);
            ColumnReorderNativeInput.AssertPaintedCellsAlignWithHeaders(list);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HeaderGesture_MovesColumnsLiveAndCommitsOnceOnMouseUp(bool filtered)
    {
        await RunWithListAsync(filtered, async context =>
        {
            ListView list = context.List;
            int commits = 0;
            int savedChanges = 0;
            int sorts = 0;
            context.Feedback.OrderCommitted += (_, _) => commits++;
            context.SubscribePreferenceChanges(() => savedChanges++);
            list.ColumnClick += (_, _) => sorts++;
            string[] originalPreference = context.Preference.ToArray();
            string originalText = list.Items[0].Text;
            int itemCount = list.Items.Count;
            list.Items[0].Selected = true;
            list.Items[0].Focused = true;

            Point target = StartMetadataDragToFirstPosition(context);
            Assert.Equal(2, context.Feedback.DraggedColumnIndex);
            Assert.True(context.Feedback.IsDraggingColumn(2));
            Assert.Equal(["Name", "Type", "DateModified", "Size"],
                ColumnReorderNativeInput.GetNativeOrder(list));
            Assert.Equal(originalPreference, context.Preference);
            Assert.Equal(0, commits);
            Assert.Equal(0, savedChanges);
            Assert.Equal(0, sorts);
            Assert.Equal(itemCount, list.Items.Count);
            Assert.Equal(originalText, list.Items[0].Text);
            Assert.True(list.Items[0].Selected);
            ColumnReorderNativeInput.AssertPaintedCellsAlignWithHeaders(list);
            using (Bitmap sourceHeader = RenderHeader(list, 2))
                Assert.Equal(0, CountNonBackgroundPixels(sourceHeader,
                    Rectangle.Inflate(new Rectangle(Point.Empty, sourceHeader.Size), -3, -3)));

            SendMouse(GetHeader(list), 0x0202 /* WM_LBUTTONUP */, target, leftDown: false);
            Assert.Equal(-1, context.Feedback.DraggedColumnIndex);
            Assert.False(context.Feedback.IsDraggingColumn(2));
            Assert.Equal(1, commits);
            await DrainMessagesAsync(list);
            Assert.Equal(1, savedChanges);
            Assert.Equal(0, sorts);
            Assert.Equal(["Name", "Type", "DateModified", "Size"], context.Preference);
            Assert.Equal(originalText, list.Items[0].Text);
            Assert.True(list.Items[0].Selected);
            ColumnReorderNativeInput.AssertPaintedCellsAlignWithHeaders(list);
            using Bitmap completedHeader = RenderHeader(list, 2);
            Assert.True(CountNonBackgroundPixels(completedHeader,
                Rectangle.Inflate(new Rectangle(Point.Empty, completedHeader.Size), -3, -3)) > 0,
                "The source header text must return after the drop.");
            Assert.False((GetField(context.Feedback, "_dragWindow") as Form)?.Visible ?? false);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationWhileShowingHeader_HidesCopyAndAllowsAnotherDrag(bool filtered)
    {
        await RunWithListAsync(filtered, async context =>
        {
            var popup = new ColumnHeaderDragWindow();
            typeof(ListViewHeaderDragFeedback).GetField("_dragWindow", BindingFlags.Instance
                | BindingFlags.NonPublic)!.SetValue(context.Feedback, popup);
            popup.HandleCreated += (_, _) => context.Feedback.CancelDrag();
            string[] original = ColumnReorderNativeInput.GetNativeOrder(context.List);
            int commits = 0;
            context.Feedback.OrderCommitted += (_, _) => commits++;

            Point target = StartMetadataDragToFirstPosition(context);
            await DrainMessagesAsync(context.List);
            Assert.Equal(-1, context.Feedback.DraggedColumnIndex);
            Assert.False(popup.Visible);
            Assert.Equal(original, ColumnReorderNativeInput.GetNativeOrder(context.List));
            Assert.Equal(0, commits);
            SendMouse(GetHeader(context.List), 0x0202, target, leftDown: false);

            // Reuse the same floating window after the interrupted first Show().
            target = StartMetadataDragToFirstPosition(context);
            Assert.Equal(2, context.Feedback.DraggedColumnIndex);
            Assert.True(popup.Visible);
            SendMouse(GetHeader(context.List), 0x0202, target, leftDown: false);
            await DrainMessagesAsync(context.List);
            Assert.Equal(1, commits);
            Assert.False(popup.Visible);
            Assert.Equal(["Name", "Type", "DateModified", "Size"], context.Preference);
        }, onScreen: true);
    }

    [Theory]
    [InlineData(false, 0x0100)] // Escape
    [InlineData(true, 0x0100)]
    [InlineData(false, 0x001F)] // WM_CANCELMODE
    [InlineData(true, 0x001F)]
    [InlineData(false, 0x0215)] // WM_CAPTURECHANGED
    [InlineData(true, 0x0215)]
    [InlineData(false, -1)]     // Handle recreation, including DPI transitions
    [InlineData(true, -1)]
    public async Task CancelledHeaderGesture_RestoresOriginalOrderWithoutSaving(bool filtered,
        int cancelMessage)
    {
        await RunWithListAsync(filtered, async context =>
        {
            ListView list = context.List;
            string[] originalOrder = ColumnReorderNativeInput.GetNativeOrder(list);
            string[] originalPreference = context.Preference.ToArray();
            int commits = 0;
            int savedChanges = 0;
            int sorts = 0;
            context.Feedback.OrderCommitted += (_, _) => commits++;
            context.SubscribePreferenceChanges(() => savedChanges++);
            list.ColumnClick += (_, _) => sorts++;
            StartMetadataDragToFirstPosition(context);
            Assert.Equal(["Name", "Type", "DateModified", "Size"],
                ColumnReorderNativeInput.GetNativeOrder(list));
            Assert.Equal(0, savedChanges);

            if (cancelMessage < 0)
                typeof(Control).GetMethod("RecreateHandle", BindingFlags.Instance
                    | BindingFlags.NonPublic)!.Invoke(list, null);
            else
                NativeMethods.SendMessageI(GetHeader(list), (uint)cancelMessage,
                    cancelMessage == 0x0100 ? (IntPtr)Keys.Escape : IntPtr.Zero, IntPtr.Zero);

            Assert.Equal(-1, context.Feedback.DraggedColumnIndex);
            Assert.Equal(originalOrder, ColumnReorderNativeInput.GetNativeOrder(list));
            Assert.False((GetField(context.Feedback, "_dragWindow") as Form)?.Visible ?? false);
            await DrainMessagesAsync(list);
            Assert.Equal(originalPreference, context.Preference);
            Assert.Equal(0, commits);
            Assert.Equal(0, savedChanges);
            Assert.Equal(0, sorts);
            ColumnReorderNativeInput.AssertPaintedCellsAlignWithHeaders(list);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NameCannotBeDraggedAndMetadataCannotDisplaceIt(bool filtered)
    {
        await RunWithListAsync(filtered, async context =>
        {
            ListView list = context.List;
            string[] original = ColumnReorderNativeInput.GetNativeOrder(list);
            Point name = Center(GetHeaderColumnBounds(list, 0));
            Point farRight = Center(GetHeaderColumnBounds(list, 3));
            SendMouse(GetHeader(list), 0x0201, name, leftDown: true);
            SendMouse(GetHeader(list), 0x0200, farRight, leftDown: true);
            Assert.Equal(-1, context.Feedback.DraggedColumnIndex);
            SendMouse(GetHeader(list), 0x0202, farRight, leftDown: false);
            Assert.Equal(original, ColumnReorderNativeInput.GetNativeOrder(list));

            StartMetadataDragToFirstPosition(context);
            SendMouse(GetHeader(list), 0x0200, name, leftDown: true);
            Assert.Equal("Name", ColumnReorderNativeInput.GetNativeOrder(list)[0]);
            Assert.Equal(0, list.Columns[0].DisplayIndex);
            SendMouse(GetHeader(list), 0x0202, name, leftDown: false);
            await DrainMessagesAsync(list);
            Assert.Equal("Name", context.Preference[0]);
            Assert.Equal(0, list.Columns[0].DisplayIndex);
            ColumnReorderNativeInput.AssertPaintedCellsAlignWithHeaders(list);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HeaderClickAndDividerResize_KeepNativeBehavior(bool filtered)
    {
        await RunWithListAsync(filtered, async context =>
        {
            ListView list = context.List;
            string[] original = ColumnReorderNativeInput.GetNativeOrder(list);
            int commits = 0;
            int sorts = 0;
            int widthChanges = 0;
            context.Feedback.OrderCommitted += (_, _) => commits++;
            list.ColumnClick += (_, _) => sorts++;
            list.ColumnWidthChanged += (_, _) => widthChanges++;

            Point headerCenter = Center(GetHeaderColumnBounds(list, 2));
            SendMouse(GetHeader(list), 0x0201, headerCenter, leftDown: true);
            Assert.Equal(-1, context.Feedback.DraggedColumnIndex);
            SendMouse(GetHeader(list), 0x0202, headerCenter, leftDown: false);
            Assert.Equal(1, sorts);
            Assert.Equal(0, commits);
            Assert.Equal(original, ColumnReorderNativeInput.GetNativeOrder(list));

            Rectangle sizeHeader = GetHeaderColumnBounds(list, 3);
            int originalWidth = list.Columns[3].Width;
            Point divider = new(sizeHeader.Right - 1, sizeHeader.Top + sizeHeader.Height / 2);
            Point wider = new(divider.X + 30, divider.Y);
            SendMouse(GetHeader(list), 0x0201, divider, leftDown: true);
            SendMouse(GetHeader(list), 0x0200, wider, leftDown: true);
            Assert.Equal(-1, context.Feedback.DraggedColumnIndex);
            SendMouse(GetHeader(list), 0x0202, wider, leftDown: false);
            await DrainMessagesAsync(list);
            Assert.True(list.Columns[3].Width > originalWidth,
                "The native divider drag must still resize the column.");
            Assert.True(widthChanges > 0);
            Assert.Equal(1, sorts);
            Assert.Equal(0, commits);
            Assert.Equal(original, ColumnReorderNativeInput.GetNativeOrder(list));

            sizeHeader = GetHeaderColumnBounds(list, 3);
            int resizedWidth = list.Columns[3].Width;
            divider = new Point(sizeHeader.Right - 1, sizeHeader.Top + sizeHeader.Height / 2);
            SendMouse(GetHeader(list), 0x0203 /* WM_LBUTTONDBLCLK */, divider, leftDown: true);
            Assert.Equal(-1, context.Feedback.DraggedColumnIndex);
            SendMouse(GetHeader(list), 0x0202, divider, leftDown: false);
            await DrainMessagesAsync(list);
            Assert.NotEqual(resizedWidth, list.Columns[3].Width);
            Assert.Equal(1, sorts);
            Assert.Equal(0, commits);
            Assert.Equal(original, ColumnReorderNativeInput.GetNativeOrder(list));
        });
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    public async Task DividerAutoSize_KeepsEveryCellPaintedWithoutMouseMovement(
        bool filtered, bool dark, bool virtualRows)
    {
        await RunWithListAsync(filtered, async context =>
        {
            ListView list = context.List;
            ApplicationTheme previousTheme = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                if (context.Root is PanelView panel) panel.ApplyTheme();
                else ((ManagedDetailsListView)list).ApplyTheme();
                Assert.Equal(filtered || virtualRows, list.VirtualMode);
                list.Items[0].Selected = true;
                await Task.Delay(100);
                foreach (bool reordered in new[] { false, true })
                {
                    if (reordered)
                        ListViewColumnOrder.Apply(list, ["Name", "Size", "Type", "DateModified"]);
                    foreach (int columnIndex in new[] { 3, 2, 1, 0, 1, 2, 3 })
                    {
                        list.Columns[columnIndex].Width += 35;
                        list.Refresh();
                        await AutoSizeAndCheckRowsAsync(list, columnIndex);
                    }
                }

                // The trailing row highlight must also use scrolled coordinates.
                // Keep the Details view's responsive OnResize from undoing the
                // test layout when the horizontal scrollbar first appears.
                if (list is ManagedDetailsListView)
                    typeof(ManagedDetailsListView).GetField("_applyingWidths", BindingFlags.Instance
                        | BindingFlags.NonPublic)!.SetValue(list, true);
                try
                {
                    foreach (ColumnHeader column in list.Columns) column.Width = 320;
                }
                finally
                {
                    if (list is ManagedDetailsListView)
                        typeof(ManagedDetailsListView).GetField("_applyingWidths", BindingFlags.Instance
                            | BindingFlags.NonPublic)!.SetValue(list, false);
                }
                NativeMethods.SendMessageI(list.Handle, NativeMethods.LVM_SCROLL,
                    (IntPtr)280, IntPtr.Zero);
                Assert.True(NativeMethods.GetScrollPos(list.Handle, NativeMethods.SB_HORZ) > 0);
                list.Refresh();
                await AutoSizeAndCheckRowsAsync(list, 2);
            }
            finally { ThemeManager.SetCurrent(previousTheme); }
        }, onScreen: true, virtualRows: virtualRows);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AutoSizedHeader_EmptyAreaMatchesTheme(bool filtered, bool reordered)
    {
        await RunWithListAsync(filtered, async context =>
        {
            ListView list = context.List;
            ApplicationTheme previousTheme = ThemeManager.Current;
            try
            {
                if (reordered)
                    ListViewColumnOrder.Apply(list, ["Name", "Size", "Type", "DateModified"]);
                ApplicationTheme[] themes = [ApplicationTheme.Dark, ApplicationTheme.Light,
                    ApplicationTheme.Dark];
                foreach (ApplicationTheme theme in themes)
                {
                    ThemeManager.SetCurrent(theme);
                    if (context.Root is PanelView panel) panel.ApplyTheme();
                    else ((ManagedDetailsListView)list).ApplyTheme();
                    list.Invalidate(true);
                    await DrainMessagesAsync(list);
                    for (int column = 0; column < list.Columns.Count; column++)
                    {
                        Rectangle bounds = GetHeaderColumnBounds(list, column);
                        Point divider = new(bounds.Right - 1, bounds.Height / 2);
                        SendMouse(GetHeader(list), 0x0203, divider, leftDown: true);
                        SendMouse(GetHeader(list), 0x0202, divider, leftDown: false);
                        await DrainMessagesAsync(list);
                        // Finish pending header painting without forcing a fresh repaint.
                        NativeMethods.RedrawWindow(GetHeader(list), IntPtr.Zero, IntPtr.Zero,
                            0x0100 /* RDW_UPDATENOW */);
                        AssertHeaderEmptyAreaMatchesTheme(list, printClient: false);
                        AssertHeaderEmptyAreaMatchesTheme(list, printClient: true);
                    }
                }
            }
            finally { ThemeManager.SetCurrent(previousTheme); }
        }, onScreen: true);
    }

    private static void AssertHeaderEmptyAreaMatchesTheme(ListView list, bool printClient)
    {
        IntPtr header = GetHeader(list);
        Assert.True(NativeMethods.GetClientRect(header, out var client));
        int left = list.Columns.Cast<ColumnHeader>()
            .Max(column => GetHeaderColumnBounds(list, column.Index).Right);
        Assert.True(client.Right - left > 10, "The test must expose unused header space.");
        using var bitmap = new Bitmap(client.Right, client.Bottom);
        using Graphics graphics = Graphics.FromImage(bitmap);
        IntPtr destination = graphics.GetHdc();
        try
        {
            if (printClient)
                NativeMethods.SendMessageI(header, 0x0318 /* WM_PRINTCLIENT */, destination,
                    (IntPtr)0x0004 /* PRF_CLIENT */);
            else
            {
                IntPtr source = GetDC(header);
                try
                {
                    Assert.True(BitBlt(destination, 0, 0, bitmap.Width, bitmap.Height,
                        source, 0, 0, 0x00CC0020));
                }
                finally { NativeMethods.ReleaseDC(header, source); }
            }
        }
        finally { graphics.ReleaseHdc(destination); }

        for (int y = 0; y < bitmap.Height; y++)
            for (int x = left + 1; x < bitmap.Width; x++)
            {
                Color expected = y == bitmap.Height - 1 ? ThemeManager.Border : ThemeManager.Surface;
                Assert.True(bitmap.GetPixel(x, y).ToArgb() == expected.ToArgb(),
                    $"{ThemeManager.Current} header background at ({x}, {y}) was "
                    + $"{bitmap.GetPixel(x, y)} instead of {expected}; printClient={printClient}.");
            }
    }

    private static async Task AutoSizeAndCheckRowsAsync(ListView list, int columnIndex)
    {
        Rectangle header = GetHeaderColumnBounds(list, columnIndex);
        Point divider = new(header.Right - 1, header.Top + header.Height / 2);
        SendMouse(GetHeader(list), 0x0203 /* WM_LBUTTONDBLCLK */, divider, leftDown: true);
        SendMouse(GetHeader(list), 0x0202, divider, leftDown: false);
        await DrainMessagesAsync(list);
        list.Update(); // Paint only the invalid region left by native auto-size.

        using Bitmap actual = CaptureVisibleRows(list);
        list.Refresh();
        using Bitmap expected = CaptureVisibleRows(list);
        int differences = 0;
        var changedBounds = Rectangle.Empty;
        for (int y = 0; y < actual.Height; y++)
            for (int x = 0; x < actual.Width; x++)
                if (actual.GetPixel(x, y) != expected.GetPixel(x, y))
                {
                    differences++;
                    var pixel = new Rectangle(x, y, 1, 1);
                    changedBounds = changedBounds.IsEmpty ? pixel : Rectangle.Union(changedBounds, pixel);
                }
        if (differences > 0)
        {
            string directory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "..", "..", "..", "..", "tmp", "ColumnAutoSize"));
            Directory.CreateDirectory(directory);
            string name = $"{list.GetType().Name}-{ThemeManager.Current}-{list.Items.Count}";
            actual.Save(Path.Combine(directory, $"{name}-actual.png"));
            expected.Save(Path.Combine(directory, $"{name}-expected.png"));
        }
        Assert.True(differences == 0,
            $"Auto-sizing column {columnIndex} left {differences} stale row pixels in {changedBounds}; "
            + "all cells should already match a complete repaint without hovering.");
    }

    private static Bitmap CaptureVisibleRows(ListView list)
    {
        Rectangle first = list.GetItemRect(0);
        Rectangle last = list.GetItemRect(list.Items.Count - 1);
        var bitmap = new Bitmap(list.ClientSize.Width,
            Math.Min(list.ClientSize.Height, last.Bottom) - first.Top);
        using Graphics graphics = Graphics.FromImage(bitmap);
        IntPtr source = GetDC(list.Handle);
        IntPtr destination = graphics.GetHdc();
        try
        {
            Assert.True(BitBlt(destination, 0, 0, bitmap.Width, bitmap.Height,
                source, 0, first.Top, 0x00CC0020 /* SRCCOPY */));
        }
        finally
        {
            graphics.ReleaseHdc(destination);
            NativeMethods.ReleaseDC(list.Handle, source);
        }
        return bitmap;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(IntPtr destination, int x, int y, int width, int height,
        IntPtr source, int sourceX, int sourceY, uint operation);

    [Theory]
    [InlineData(96)]
    [InlineData(144)]
    [InlineData(192)]
    [InlineData(240)]
    public async Task FloatingHeader_IsBorderlessBlueAtSupportedRenderScales(int dpi)
    {
        await RunWithListAsync(false, _ =>
        {
            float scale = dpi / 96f;
            using var font = new Font("Segoe UI", 9f * scale, FontStyle.Regular, GraphicsUnit.Point);
            using var header = new ColumnHeaderDragWindow();
            var bounds = new Rectangle(-30000, -30000,
                (int)Math.Round(220 * scale), (int)Math.Round(28 * scale));
            header.ShowHeader(bounds, "Date modified", font, HorizontalAlignment.Left,
                sortAscending: true, ownerDpi: dpi);
            Assert.Equal(bounds, header.Bounds);
            Assert.Equal(FormBorderStyle.None, header.FormBorderStyle);
            Assert.False(header.TopMost);
            Assert.NotEqual(0, NativeMethods.GetWindowLong(header.Handle, -20 /* GWL_EXSTYLE */)
                & 0x00000008 /* WS_EX_TOPMOST */);
            Assert.Equal(Color.FromArgb(188, 220, 244), ColumnHeaderDragWindow.HeaderBackground);
            Assert.Equal((IntPtr)(-1), NativeMethods.SendMessageI(header.Handle,
                0x0084 /* WM_NCHITTEST */, IntPtr.Zero, IntPtr.Zero));
            Assert.Equal((IntPtr)3, NativeMethods.SendMessageI(header.Handle,
                0x0021 /* WM_MOUSEACTIVATE */, IntPtr.Zero, IntPtr.Zero));

            using var bitmap = new Bitmap(header.ClientSize.Width, header.ClientSize.Height);
            header.DrawToBitmap(bitmap, header.ClientRectangle);
            int blue = ColumnHeaderDragWindow.HeaderBackground.ToArgb();
            for (int x = 0; x < bitmap.Width; x++)
            {
                Assert.Equal(blue, bitmap.GetPixel(x, 0).ToArgb());
                Assert.Equal(blue, bitmap.GetPixel(x, bitmap.Height - 1).ToArgb());
            }
            for (int y = 0; y < bitmap.Height; y++)
            {
                Assert.Equal(blue, bitmap.GetPixel(0, y).ToArgb());
                Assert.Equal(blue, bitmap.GetPixel(bitmap.Width - 1, y).ToArgb());
            }
            Assert.True(Enumerable.Range(1, bitmap.Height - 2).Any(y =>
                Enumerable.Range(1, bitmap.Width - 2).Any(x => bitmap.GetPixel(x, y).ToArgb() != blue)),
                "The floating header must render its caption and sort direction.");
            if (dpi == 240)
                SaveRendererPreview(bitmap);
            header.Hide();
            return Task.CompletedTask;
        });
    }

    private static void SaveRendererPreview(Bitmap bitmap)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MultiExplorer.csproj")))
            directory = directory.Parent;
        if (directory is null) return;
        string outputDirectory = Path.Combine(directory.FullName, "tmp");
        Directory.CreateDirectory(outputDirectory);
        bitmap.Save(Path.Combine(outputDirectory, "column-header-drag-renderer.png"),
            System.Drawing.Imaging.ImageFormat.Png);
    }

    private static Point StartMetadataDragToFirstPosition(TestContext context)
    {
        Point source = Center(GetHeaderColumnBounds(context.List, 2));
        Rectangle firstMetadata = GetHeaderColumnBounds(context.List, 1);
        Point target = new(firstMetadata.Left + 6, firstMetadata.Top + firstMetadata.Height / 2);
        SendMouse(GetHeader(context.List), 0x0201, source, leftDown: true);
        Assert.Equal(-1, context.Feedback.DraggedColumnIndex);
        SendMouse(GetHeader(context.List), 0x0200, target, leftDown: true);
        return target;
    }

    private static Point Center(Rectangle bounds) =>
        new(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);

    private static void SendMouse(IntPtr window, uint message, Point point, bool leftDown)
    {
        int packed = (ushort)point.X | ((int)(ushort)point.Y << 16);
        NativeMethods.SendMessageI(window, message, leftDown ? (IntPtr)1 : IntPtr.Zero,
            (IntPtr)packed);
    }

    private static unsafe Rectangle GetHeaderColumnBounds(ListView list, int logicalColumn)
    {
        NativeMethods.RECT bounds = default;
        Assert.NotEqual(IntPtr.Zero, NativeMethods.SendMessageI(GetHeader(list), 0x1207,
            (IntPtr)logicalColumn, (IntPtr)(&bounds)));
        return Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
    }

    private static IntPtr GetHeader(ListView list) => NativeMethods.SendMessageI(
        list.Handle, NativeMethods.LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);

    private static Bitmap RenderHeader(ListView list, int logicalColumn)
    {
        var bitmap = new Bitmap(240, 36);
        using Graphics graphics = Graphics.FromImage(bitmap);
        var args = new DrawListViewColumnHeaderEventArgs(graphics,
            new Rectangle(Point.Empty, bitmap.Size), logicalColumn, list.Columns[logicalColumn],
            ListViewItemStates.Default, ThemeManager.Text, ThemeManager.Surface, list.Font);
        typeof(ListView).GetMethod("OnDrawColumnHeader", BindingFlags.Instance
            | BindingFlags.NonPublic)!.Invoke(list, [args]);
        return bitmap;
    }

    private static int CountNonBackgroundPixels(Bitmap bitmap, Rectangle bounds)
    {
        int count = 0;
        for (int y = bounds.Top; y < bounds.Bottom; y++)
        for (int x = bounds.Left; x < bounds.Right; x++)
            if (bitmap.GetPixel(x, y).ToArgb() != ThemeManager.Surface.ToArgb()) count++;
        return count;
    }

    private static object? GetField(object instance, string name) => instance.GetType()
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance);

    private static async Task DrainMessagesAsync(Control control)
    {
        var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        control.BeginInvoke((System.Windows.Forms.MethodInvoker)(() => drained.TrySetResult()));
        await drained.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static void SeedRows(TestContext context, bool virtualRows)
    {
        var timestamp = new DateTime(2026, 10, 2, 12, 0, 0);
        List<DirectorySnapshotItem> entriesToSeed =
        [
            new("alpha.txt", @"C:\HeaderDragTests\alpha.txt", timestamp, timestamp,
                FileAttributes.Normal, 24),
            new("bravo.txt", @"C:\HeaderDragTests\bravo.txt", timestamp, timestamp,
                FileAttributes.Normal, 120),
        ];
        if (virtualRows)
            for (int index = 0; index < ManagedDetailsListView.VirtualizationThreshold; index++)
                entriesToSeed.Add(new($"folder-{index:D4}", $@"C:\HeaderDragTests\folder-{index:D4}",
                    timestamp, timestamp, FileAttributes.Directory, 0));
        var snapshot = new DirectorySnapshot(@"C:\HeaderDragTests", timestamp, entriesToSeed);
        if (context.Root is PanelView panel)
        {
            object columns = GetField(panel, "_filterColumns")!;
            object rows = typeof(PanelView).GetMethod("BuildFilterItems", BindingFlags.Static
                | BindingFlags.NonPublic)!.Invoke(null,
                    [snapshot, string.Empty, columns, CancellationToken.None, false])!;
            typeof(PanelView).GetMethod("SetFilterItems", BindingFlags.Instance
                | BindingFlags.NonPublic)!.Invoke(panel, [rows]);
        }
        else
        {
            var details = (ManagedDetailsListView)context.List;
            object entries = typeof(ManagedDetailsListView).GetMethod("BuildEntries",
                BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null,
                    [snapshot, true, true, details.VisibleColumnDefinitions, CancellationToken.None])!;
            typeof(ManagedDetailsListView).GetField("_entries", BindingFlags.Instance
                | BindingFlags.NonPublic)!.SetValue(details, entries);
            typeof(ManagedDetailsListView).GetMethod("PopulateItems", BindingFlags.Instance
                | BindingFlags.NonPublic)!.Invoke(details, [new HashSet<string>()]);
        }
    }

    private static async Task RunWithListAsync(bool filtered, Func<TestContext, Task> action,
        bool onScreen = false, bool virtualRows = false)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                Application.EnableVisualStyles();
                Rectangle workingArea = Screen.PrimaryScreen?.WorkingArea ?? Screen.AllScreens[0].WorkingArea;
                using var form = new HeaderGestureTestForm(onScreen)
                {
                    ShowInTaskbar = false,
                    StartPosition = FormStartPosition.Manual,
                    Location = onScreen ? new Point(workingArea.Left + 16, workingArea.Top + 16)
                        : new Point(-30000, -30000),
                    ClientSize = new Size(1000, 400),
                    AutoScaleDimensions = new SizeF(96, 96),
                    AutoScaleMode = AutoScaleMode.Dpi,
                };
                Control root = filtered ? new PanelView() : new ManagedDetailsListView();
                root.Dock = DockStyle.Fill;
                form.Controls.Add(root);
                ListView list = filtered ? (ListView)GetField(root, "_filterListView")! : (ListView)root;
                list.Visible = true;
                list.BringToFront();
                var feedback = (ListViewHeaderDragFeedback)(filtered
                    ? list.GetType().GetProperty("DragFeedback", BindingFlags.Instance
                        | BindingFlags.NonPublic)!.GetValue(list)!
                    : GetField(list, "_columnDragFeedback")!);
                var context = new TestContext(root, list, feedback);
                form.Shown += async (_, _) =>
                {
                    try
                    {
                        SeedRows(context, virtualRows);
                        await action(context);
                        completed.TrySetResult();
                    }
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
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await exited.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private sealed class HeaderGestureTestForm(bool onScreen) : Form
    {
        protected override bool ShowWithoutActivation => onScreen || base.ShowWithoutActivation;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams parameters = base.CreateParams;
                if (onScreen) parameters.ExStyle |= 0x08000000 /* WS_EX_NOACTIVATE */;
                return parameters;
            }
        }
    }

    private sealed class HeaderDragNotificationProbe : NativeWindow, IDisposable
    {
        private readonly IntPtr _header;

        internal HeaderDragNotificationProbe(ListView list)
        {
            _header = GetHeader(list);
            AssignHandle(list.Handle);
        }

        internal int BeginDragCount { get; private set; }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x004E /* WM_NOTIFY */ && message.LParam != IntPtr.Zero
                && Marshal.ReadIntPtr(message.LParam) == _header
                && Marshal.ReadInt32(message.LParam, IntPtr.Size * 2) == -310 /* HDN_BEGINDRAG */)
                BeginDragCount++;
            base.WndProc(ref message);
        }

        public void Dispose() => ReleaseHandle();
    }

    private sealed record TestContext(Control Root, ListView List, ListViewHeaderDragFeedback Feedback)
    {
        internal IReadOnlyList<string> Preference => Root is PanelView panel
            ? panel.DetailsColumnOrder
            : ((ManagedDetailsListView)List).ColumnDisplayOrder;

        internal void SubscribePreferenceChanges(Action action)
        {
            if (Root is PanelView panel)
                panel.DetailsColumnOrderChanged += (_, _) => action();
            else
                ((ManagedDetailsListView)List).ColumnOrderChanged += (_, _) => action();
        }
    }
}
