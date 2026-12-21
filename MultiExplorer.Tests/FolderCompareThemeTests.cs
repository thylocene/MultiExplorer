using System.Drawing;
using System.Windows.Forms;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class FolderCompareThemeTests
{
    [Theory]
    [InlineData(false, 1F)]
    [InlineData(false, 1.5F)]
    [InlineData(false, 2F)]
    [InlineData(false, 2.5F)]
    [InlineData(true, 1F)]
    [InlineData(true, 1.5F)]
    [InlineData(true, 2F)]
    [InlineData(true, 2.5F)]
    public async Task CompactToolbar_EnablesPairedFilesAndFitsAtEveryScale(bool dark, float scale)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                using var dialog = CreateDialog(@"C:\left", @"C:\right", (_, _, _) => throw new InvalidOperationException("Toolbar choices must not start operations."));
                var match = new FolderItemSnapshot("Program.cs", false, false, 42, DateTime.UtcNow);
                var folder = new FolderItemSnapshot("new-folder", true, false, 0, DateTime.MinValue);
                dialog.ShowComparisonResult(new FolderComparisonResult(@"C:\left", @"C:\right",
                    [new(folder.RelativePath, FolderDifferenceKind.OnlyLeft, folder, null)],
                    new Dictionary<string, FolderItemSnapshot> { [match.RelativePath] = match, [folder.RelativePath] = folder },
                    new Dictionary<string, FolderItemSnapshot> { [match.RelativePath] = match }));
                using var font = new Font(dialog.Font.FontFamily, dialog.Font.Size * scale);
                dialog.Font = font;
                dialog.Scale(new SizeF(scale, scale));
                dialog.PerformLayout();
                Control layout = dialog.Controls[0];
                owner.ClientSize = dialog.ClientSize;
                owner.Controls.Add(layout);
                layout.PerformLayout();
                var grid = (DataGridView)layout.Controls.Find("comparisonGrid", true).Single();
                var compare = (RoundedButton)layout.Controls.Find("btnTextCompare", true).Single();
                var actions = (RoundedButton)layout.Controls.Find("btnBulkActions", true).Single();
                var commands = (FlowLayoutPanel)layout.Controls.Find("pnlCommands", true).Single();
                Assert.Equal(4, commands.Controls.OfType<RoundedButton>().Count());
                Assert.Empty(layout.Controls.Find("chkTextMerge", true));
                DataGridViewRow paired = grid.Rows.Cast<DataGridViewRow>().Single(row => ((FolderDifference)row.Tag!).RelativePath == match.RelativePath);
                DataGridViewRow missing = grid.Rows.Cast<DataGridViewRow>().Single(row => ((FolderDifference)row.Tag!).RelativePath == folder.RelativePath);
                grid.CurrentCell = paired.Cells[0];
                Assert.True(compare.Enabled);
                ContextMenuStrip menu = actions.ContextMenuStrip!;
                menu.Show(actions, new Point(0, actions.Height));
                Assert.True(menu.Visible);
                ((ToolStripMenuItem)menu.Items["miCopyLeftToRight"]!).PerformClick();
                menu.Close();
                Assert.All(grid.Rows.Cast<DataGridViewRow>(), row => Assert.Equal("Copy left → right", row.Cells[4].Value));
                ((ToolStripMenuItem)menu.Items["miCopyRightToLeft"]!).PerformClick();
                Assert.Equal("Copy right → left", paired.Cells[4].Value);
                Assert.Equal("Skip", missing.Cells[4].Value);
                ((ToolStripMenuItem)menu.Items["miSkipAll"]!).PerformClick();
                Assert.All(grid.Rows.Cast<DataGridViewRow>(), row => Assert.Equal("Skip", row.Cells[4].Value));
                grid.CurrentCell = missing.Cells[0];
                Assert.False(compare.Enabled);
                grid.CurrentCell = paired.Cells[0];
                Assert.True(compare.Enabled);
                foreach (RoundedButton button in commands.Controls.OfType<RoundedButton>())
                {
                    Assert.True(commands.ClientRectangle.Contains(button.Bounds), $"{button.Name} clipped at {scale * 100}%.");
                    Assert.True(button.Width >= TextRenderer.MeasureText(button.Text, button.Font).Width, $"{button.Name} text clipped at {scale * 100}%.");
                }
                Assert.True(grid.Height >= grid.ColumnHeadersHeight + grid.RowTemplate.Height * 6,
                    $"The file list must show at least six rows at {scale * 100}%: grid {grid.Height}, row {grid.RowTemplate.Height}.");
                string? captures = Environment.GetEnvironmentVariable("MULTIEXPLORER_SYNC_CAPTURE_DIR");
                if (!string.IsNullOrWhiteSpace(captures))
                {
                    Directory.CreateDirectory(captures);
                    using var image = new Bitmap(layout.Width, layout.Height);
                    layout.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                    image.Save(Path.Combine(captures, $"sync-compact-{(dark ? "dark" : "light")}-{scale * 100:0}.png"));
                }
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    [InlineData(2.5f)]
    public async Task DisabledChecksumOption_UsesReadableDarkTextWithoutEnablingInput(float scale)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(_ =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                Application.EnableVisualStyles();
                ThemeManager.SetCurrent(ApplicationTheme.Dark);
                using var dialog = CreateDialog(@"C:\left", @"C:\right", (_, _, _) => Task.FromResult<Guid?>(null));
                using var font = new Font(dialog.Font.FontFamily, dialog.Font.Size * scale);
                dialog.Font = font;
                dialog.Scale(new SizeF(scale, scale));
                dialog.PerformLayout();
                var checkbox = (CheckBox)dialog.Controls.Find("compareChecksums", true).Single();
                Assert.False(checkbox.Enabled);
                using Bitmap image = Render(checkbox);
                Assert.True(CountColor(image, ThemeManager.DisabledText) > 20,
                    $"Disabled text must use the readable dark palette at {scale * 100}%.");
                Assert.True(checkbox.AccessibilityObject.State.HasFlag(AccessibleStates.Unavailable));
                string? captures = Environment.GetEnvironmentVariable("MULTIEXPLORER_SYNC_CAPTURE_DIR");
                if (!string.IsNullOrWhiteSpace(captures))
                {
                    Directory.CreateDirectory(captures);
                    image.Save(Path.Combine(captures, $"disabled-checksum-{scale * 100:0}.png"));
                    using Bitmap fullDialog = Render(dialog);
                    fullDialog.Save(Path.Combine(captures, $"sync-disabled-{scale * 100:0}.png"));
                }
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });
    }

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
                using var dialog = CreateDialog(@"C:\left", @"C:\right",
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
                            Assert.Equal(ThemeManager.Surface.ToArgb(), image.GetPixel(0, 0).ToArgb());
                            int thinPixels = CountColor(image, Color.FromArgb(160, 160, 160));
                            Assert.True(thinPixels > 0);
                            ScrollBar bar = bars.Single(bar => bar.Bounds == surface.Bounds);
                            NativeMethods.SendMessageI(bar.Handle, 0x0200, IntPtr.Zero, (IntPtr)(5 | (5 << 16)));
                            using Bitmap expanded = Render(surface);
                            Assert.True(CountColor(expanded, Color.FromArgb(160, 160, 160)) > thinPixels,
                                "The scrollbar thumb did not expand on hover.");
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
                                Assert.True(CountColor(cell, ThemeManager.Surface) > 20, "Action cell background is not themed.");
                                Assert.True(CountColor(cell, Color.White) > 3, "Action arrow is not visible.");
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
                                Assert.True(CountColor(image, ThemeManager.Surface) > 20, "Action editor background is not themed.");
                                int width = Math.Min(image.Width, combo.LogicalToDeviceUnits(18));
                                using Bitmap arrow = image.Clone(new Rectangle(image.Width - width, 0, width, image.Height), image.PixelFormat);
                                Assert.True(CountColor(arrow, ThemeManager.Text) > 3, "Action editor arrow is not visible in the shared theme color.");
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
                if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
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

    private static FolderCompareDialog CreateDialog(string left, string right,
        Func<FileOperationKind, IEnumerable<string>, string?, Task<Guid?>> startOperation) =>
        new(left, right, startOperation, _ => Task.FromResult<Guid?>(null));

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
