using System.Reflection;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class FilteredSelectionRenderingTests
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public Task PartialCellRepaint_ClearsAndRestoresTrailingSelection(bool dark, bool active, bool reordered) =>
        OnStaAsync(() =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                using var panel = new PanelView();
                ListView list = PrepareList(panel);
                panel.SetFocusIndicator(active);
                if (reordered) list.Columns[2].DisplayIndex = 3;
                int last = list.Columns.Cast<ColumnHeader>().Single(header => header.DisplayIndex == 3).Index;
                ListViewItem item = list.Items[0];
                foreach (float scale in new[] { 1F, 1.5F, 2F, 2.5F })
                {
                    list.Size = new Size((int)(600 * scale), (int)(150 * scale));
                    foreach (ColumnHeader column in list.Columns) column.Width = (int)(90 * scale);
                    int height = (int)(30 * scale);
                    using var bitmap = new Bitmap(list.ClientSize.Width, height);
                    using Graphics graphics = Graphics.FromImage(bitmap);
                    graphics.Clear(ThemeManager.Window);
                    item.Selected = true;
                    Invoke(panel, "OnFilterListDrawItem", list, new DrawListViewItemEventArgs(graphics,
                        item, new Rectangle(Point.Empty, bitmap.Size), 0, ListViewItemStates.Selected));
                    Color selected = active ? ThemeManager.ActiveSelection : ThemeManager.InactiveSelection;
                    Assert.Equal(selected.ToArgb(), bitmap.GetPixel(bitmap.Width - 10, height / 2).ToArgb());

                    // Retain the old pixels. Refresh/DrawToBitmap would conceal stale highlights
                    // when Windows only requests a subitem repaint after a selection change.
                    for (int change = 0; change < 6; change++)
                    {
                        bool isSelected = change % 2 != 0;
                        item.Selected = isSelected;
                        var cell = new Rectangle((int)(270 * scale), 0, (int)(90 * scale), height);
                        Invoke(panel, "OnFilterListDrawSubItem", list, new DrawListViewSubItemEventArgs(
                            graphics, cell, item, item.SubItems[last], 0, last, list.Columns[last],
                            isSelected ? ListViewItemStates.Selected : ListViewItemStates.Default));
                        Color expected = isSelected ? selected : ThemeManager.Window;
                        Assert.Equal(expected.ToArgb(), bitmap.GetPixel(bitmap.Width - 10, height / 2).ToArgb());
                        Assert.Equal(expected.ToArgb(), bitmap.GetPixel(cell.Left + 10, height - 2).ToArgb());
                    }
                }
            }
            finally
            {
                GdiResourceCache.Clear();
                ThemeManager.SetCurrent(previous);
            }
        });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task SelectionChange_InvalidatesTheFullVisibleRowWidth(bool range, bool scrolled) =>
        OnStaAsync(() =>
        {
            using var panel = new PanelView();
            ListView list = PrepareList(panel);
            if (scrolled)
            {
                foreach (ColumnHeader column in list.Columns) column.Width = 250;
                NativeMethods.SendMessageI(list.Handle, NativeMethods.LVM_SCROLL, (IntPtr)180, IntPtr.Zero);
            }
            Rectangle invalidated = Rectangle.Empty;
            list.Invalidated += (_, e) => invalidated = Rectangle.Union(invalidated, e.InvalidRect);
            if (range)
                list.GetType().GetMethod("OnVirtualItemsSelectionRangeChanged", Hidden)!.Invoke(list,
                    [new ListViewVirtualItemsSelectionRangeChangedEventArgs(0, 1, false)]);
            else
                Invoke(panel, "OnFilterListItemSelectionChanged", list,
                    new ListViewItemSelectionChangedEventArgs(list.Items[0], 0, false));

            Assert.True(invalidated.Width >= list.ClientSize.Width,
                $"Selection repaint covers {invalidated.Width}px of the {list.ClientSize.Width}px row.");
            Rectangle row = list.GetItemRect(0);
            Assert.True(invalidated.Top <= row.Top && invalidated.Bottom >= row.Bottom);
        });

    private static ListView PrepareList(PanelView panel)
    {
        var list = (ListView)typeof(PanelView).GetField("_filterListView", Hidden)!.GetValue(panel)!;
        list.Size = new Size(600, 150);
        list.Columns.Clear();
        foreach (string name in new[] { "Name", "Size", "Type", "DateModified" }) list.Columns.Add(name, 90);
        ListViewItem[] items = [new(["Example.txt", "13 B", "TXT file", "28/10/2026"]),
            new(["Other.txt", "24 B", "TXT file", "28/10/2026"])];
        list.RetrieveVirtualItem += (_, e) => e.Item = items[e.ItemIndex];
        list.VirtualListSize = items.Length;
        _ = list.Handle;
        return list;
    }

    private static void Invoke(PanelView panel, string method, params object[] arguments) =>
        typeof(PanelView).GetMethod(method, Hidden)!.Invoke(panel, arguments);

    private static Task OnStaAsync(Action action)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completed.TrySetResult(); }
            catch (Exception ex) { completed.TrySetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completed.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }
}
