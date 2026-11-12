using System.Reflection;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class SortHeaderRenderingTests
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData("normal", false)]
    [InlineData("normal", true)]
    [InlineData("filtered", false)]
    [InlineData("filtered", true)]
    [InlineData("archive", false)]
    [InlineData("archive", true)]
    public async Task RepaintingAndChangingSortKeepsUnderlineAndCorrectArrow(string view, bool dark)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                GdiResourceCache.Clear();
                using Control root = view switch
                {
                    "normal" => new ManagedDetailsListView(),
                    "filtered" => new PanelView(),
                    _ => new ArchiveListView { View = View.Details, OwnerDraw = true },
                };
                ListView list = root is PanelView
                    ? (ListView)typeof(PanelView).GetField("_filterListView", Hidden)!.GetValue(root)!
                    : (ListView)root;
                if (list is ArchiveListView)
                {
                    list.Columns.Add("Name");
                    list.Columns.Add("Size");
                }
                list.Size = new Size(520, 180);
                for (int paint = 0; paint < 5; paint++)
                {
                    using Bitmap active = PaintColumn(list, 0);
                    AssertIndicator(active, ascending: true);
                }

                ClickColumn(list, 1);
                using (Bitmap active = PaintColumn(list, 1)) AssertIndicator(active, ascending: true);
                using (Bitmap inactive = PaintColumn(list, 0))
                    Assert.NotEqual(ThemeManager.Accent.ToArgb(), inactive.GetPixel(100, inactive.Height - 1).ToArgb());

                ClickColumn(list, 1);
                for (int paint = 0; paint < 5; paint++)
                {
                    using Bitmap active = PaintColumn(list, 1);
                    AssertIndicator(active, ascending: false);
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

    private static Bitmap PaintColumn(ListView list, int index)
    {
        var bitmap = new Bitmap(240, 30);
        try
        {
            using Graphics graphics = Graphics.FromImage(bitmap);
            var args = new DrawListViewColumnHeaderEventArgs(graphics,
                new Rectangle(Point.Empty, bitmap.Size), index, list.Columns[index],
                (ListViewItemStates)0, ThemeManager.Text, ThemeManager.Surface, list.Font);
            typeof(ListView).GetMethod("OnDrawColumnHeader", Hidden)!.Invoke(list, [args]);
            return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }

    private static void ClickColumn(ListView list, int index)
    {
        if (list is ArchiveListView archive)
            archive.SetSortState(index, archive.SortColumnIndex != index || !archive.SortAscending);
        else
            typeof(ListView).GetMethod("OnColumnClick", Hidden)!.Invoke(list, [new ColumnClickEventArgs(index)]);
    }

    private static void AssertIndicator(Bitmap bitmap, bool ascending)
    {
        Assert.Equal(ThemeManager.Accent.ToArgb(), bitmap.GetPixel(100, bitmap.Height - 1).ToArgb());
        int upper = 0, lower = 0;
        for (int y = 2; y < bitmap.Height - 4; y++)
            for (int x = bitmap.Width - 40; x < bitmap.Width - 2; x++)
                if (bitmap.GetPixel(x, y).ToArgb() == ThemeManager.MutedText.ToArgb())
                {
                    if (y < bitmap.Height / 2) upper++;
                    else lower++;
                }
        Assert.True(upper + lower > 0, "The sort-direction arrow must remain visible after repainting.");
        Assert.True(ascending ? lower > upper : upper > lower, "The arrow must match the sorting direction.");
    }
}
