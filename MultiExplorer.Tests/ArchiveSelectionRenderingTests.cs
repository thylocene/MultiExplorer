using System.Reflection;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class ArchiveSelectionRenderingTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PartialCellRepaintClearsAndRestoresTrailingSelection(bool dark, bool active)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                using var list = new ArchiveListView
                {
                    View = View.Details, OwnerDraw = true, FullRowSelect = true,
                    VirtualMode = true, Size = new Size(600, 150),
                };
                foreach (string name in new[] { "Name", "Size", "Type", "Modified" })
                    list.Columns.Add(name, 90);
                list.RetrieveVirtualItem += (_, e) => e.Item = new ListViewItem(
                    ["Example.txt", "13 B", "TXT file", "19/10/2026"]);
                list.VirtualListSize = 2;
                _ = list.Handle;
                list.SetInputFocus(active);

                using var bitmap = new Bitmap(list.ClientSize.Width, 30);
                using Graphics graphics = Graphics.FromImage(bitmap);
                graphics.Clear(ThemeManager.Window);
                ListViewItem item = list.Items[0];
                item.Selected = true;
                const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
                var row = new DrawListViewItemEventArgs(graphics, item,
                    new Rectangle(Point.Empty, bitmap.Size), 0, ListViewItemStates.Selected);
                typeof(ArchiveListView).GetMethod("OnDrawItem", hidden)!.Invoke(list, [row]);
                Color selected = active ? ThemeManager.ActiveSelection : ThemeManager.InactiveSelection;
                Assert.Equal(selected.ToArgb(), bitmap.GetPixel(bitmap.Width - 10, 15).ToArgb());

                // Keep the previous pixels: a full DrawToBitmap/Refresh would
                // conceal a stale trailing highlight. Windows can repaint the
                // last subitem without sending another DrawItem callback.
                for (int change = 0; change < 6; change++)
                {
                    bool isSelected = change % 2 != 0;
                    item.Selected = isSelected;
                    var cell = new DrawListViewSubItemEventArgs(graphics,
                        new Rectangle(270, 0, 90, bitmap.Height), item,
                        item.SubItems[3], 0, 3, list.Columns[3],
                        isSelected ? ListViewItemStates.Selected : ListViewItemStates.Default);
                    typeof(ArchiveListView).GetMethod("OnDrawSubItem", hidden)!.Invoke(list, [cell]);
                    Color expected = isSelected ? selected : ThemeManager.Window;
                    Assert.Equal(expected.ToArgb(), bitmap.GetPixel(bitmap.Width - 10, 15).ToArgb());
                    Assert.Equal(expected.ToArgb(), bitmap.GetPixel(280, 28).ToArgb());
                }
            }
            catch (Exception ex) { completed.TrySetException(ex); }
            finally
            {
                GdiResourceCache.Clear();
                ThemeManager.SetCurrent(previous);
            }
            completed.TrySetResult();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }
}
