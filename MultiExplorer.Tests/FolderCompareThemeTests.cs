using System.Drawing;
using System.Windows.Forms;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class FolderCompareThemeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Grid_ThemesScrollbarsAndActionButtonsWithoutChangingEditing(bool dark)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                Application.EnableVisualStyles();
                ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                using var dialog = new FolderCompareDialog(@"C:\left", @"C:\right",
                    (_, _, _) => Task.FromResult<Guid?>(null));
                var grid = (DataGridView)dialog.Controls.Find("comparisonGrid", true).Single();
                using var host = new Form
                {
                    ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
                    Location = new(-30000, -30000), ClientSize = new(700, 350),
                    AutoScaleDimensions = new(96, 96), AutoScaleMode = AutoScaleMode.Dpi,
                };
                // Host only the populated grid to avoid starting a folder scan.
                host.Controls.Add(grid);
                var items = Enumerable.Range(0, 80).Select(index => new FolderItemSnapshot(
                    $"file-{index:D3}.txt", false, false, 10, DateTime.UtcNow))
                    .ToDictionary(item => item.RelativePath);
                dialog.ShowComparisonResult(new FolderComparisonResult(@"C:\left", @"C:\right", [], items, items));
                Exception? failure = null;
                host.Shown += (_, _) =>
                {
                    try
                    {
                        grid.HorizontalScrollingOffset = grid.Columns.GetColumnsWidth(DataGridViewElementStates.Visible);
                        grid.Update();
                        ScrollBar[] bars = grid.Controls.OfType<ScrollBar>().Where(bar => bar.Visible).ToArray();
                        Assert.Equal(2, bars.Length);
                        Control[] surfaces = grid.Controls.Cast<Control>()
                            .Where(control => control.Name == "comparisonScrollBarTheme" && control.Visible).ToArray();
                        Assert.Equal(dark ? 2 : 0, surfaces.Length);
                        foreach (Control surface in surfaces)
                        {
                            Assert.Equal((IntPtr)(-1), NativeMethods.SendMessageI(surface.Handle, 0x0084, IntPtr.Zero, IntPtr.Zero));
                            Assert.Equal(AccessibleStates.Invisible, surface.AccessibilityObject.State);
                            using Bitmap image = Render(surface);
                            Assert.Equal(Color.FromArgb(40, 40, 40).ToArgb(), image.GetPixel(0, 0).ToArgb());
                            int thinPixels = CountColor(image, Color.FromArgb(160, 160, 160));
                            Assert.True(thinPixels > 0);
                            ScrollBar bar = bars.Single(bar => bar.Bounds == surface.Bounds);
                            NativeMethods.SendMessageI(bar.Handle, 0x0200, IntPtr.Zero, (IntPtr)(5 | (5 << 16)));
                            using Bitmap expanded = Render(surface);
                            Assert.True(CountColor(expanded, Color.FromArgb(160, 160, 160)) > thinPixels);
                            NativeMethods.SendMessageI(bar.Handle, 0x02A3, IntPtr.Zero, IntPtr.Zero);
                            using Bitmap collapsed = Render(surface);
                            Assert.Equal(thinPixels, CountColor(collapsed, Color.FromArgb(160, 160, 160)));
                        }

                        using (Bitmap image = Render(grid))
                        {
                            Rectangle bounds = grid.GetCellDisplayRectangle(4, 1, true);
                            using Bitmap cell = image.Clone(bounds, image.PixelFormat);
                            if (dark)
                            {
                                Assert.True(CountColor(cell, Color.FromArgb(40, 40, 40)) > 20);
                                Assert.True(CountColor(cell, Color.White) > 3);
                                Assert.Equal(Color.FromArgb(40, 40, 40).ToArgb(), image.GetPixel(image.Width - 5, image.Height - 5).ToArgb());
                            }
                        }

                        grid.CurrentCell = grid.Rows[0].Cells[4];
                        Assert.True(grid.BeginEdit(false));
                        var combo = Assert.IsAssignableFrom<ComboBox>(grid.EditingControl);
                        combo.Update();
                        using (Bitmap image = Render(combo))
                        {
                            if (dark)
                            {
                                Assert.True(CountColor(image, Color.FromArgb(40, 40, 40)) > 20);
                                Assert.True(CountColor(image, Color.White) > 3);
                            }
                        }
                        combo.DroppedDown = true;
                        Assert.True(combo.DroppedDown);
                        combo.SelectedItem = "Copy left → right";
                        combo.DroppedDown = false;
                        Assert.True(grid.EndEdit());
                        Assert.Equal("Copy left → right", grid.Rows[0].Cells[4].Value);

                        grid.FirstDisplayedScrollingRowIndex = 40;
                        grid.Update();
                        Assert.Equal(40, grid.FirstDisplayedScrollingRowIndex);
                        dialog.ShowComparisonResult(new FolderComparisonResult(@"C:\left", @"C:\right", [],
                            new Dictionary<string, FolderItemSnapshot>(), new Dictionary<string, FolderItemSnapshot>()));
                        grid.Update();
                        Assert.DoesNotContain(grid.Controls.Cast<Control>(), control =>
                            control.Name == "comparisonScrollBarTheme" && control.Visible && control.Height > control.Width);
                    }
                    catch (Exception ex) { failure = ex; }
                    finally { host.Close(); }
                };
                Application.Run(host);
                if (failure is not null) throw failure;
            }
            catch (Exception ex) { completed.TrySetException(ex); }
            finally
            {
                ThemeManager.SetCurrent(previous);
                completed.TrySetResult();
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static Bitmap Render(Control control)
    {
        var bitmap = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(bitmap, control.ClientRectangle);
        return bitmap;
    }

    private static int CountColor(Bitmap image, Color color)
    {
        int count = 0;
        for (int y = 0; y < image.Height; y++)
        for (int x = 0; x < image.Width; x++)
            if (image.GetPixel(x, y).ToArgb() == color.ToArgb()) count++;
        return count;
    }
}
