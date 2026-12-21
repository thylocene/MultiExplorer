namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class ListViewScrollBarThemeTests
{
    [Fact]
    public async Task HorizontalBarAndCornerFollowDarkTheme()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            ThemeManager.SetCurrent(ApplicationTheme.Dark);
            try
            {
                using var list = new ListView
                {
                    Dock = DockStyle.Fill,
                    View = View.Details,
                    FullRowSelect = true,
                    BorderStyle = BorderStyle.None,
                };
                list.Columns.Add("Name", 1200);
                list.Items.AddRange(Enumerable.Range(0, 100)
                    .Select(index => new ListViewItem($"file-{index:000}.txt")).ToArray());
                using var bars = new ListViewScrollBar(list);
                form.Controls.Add(list);
                form.Update();

                await Task.Delay(80);
                form.Update();

                Control[] surfaces = form.Controls.Cast<Control>()
                    .Where(control => control.Name == "listViewScrollBarTheme" && control.Visible)
                    .ToArray();
                Assert.Equal(2, surfaces.Length);
                Control horizontal = Assert.Single(surfaces.Where(surface => surface.Width > surface.Height));
                Control vertical = Assert.Single(surfaces.Where(surface => surface.Height > surface.Width));
                Assert.Equal(ThemeManager.Surface.ToArgb(), Background(horizontal));
                Assert.Equal(ThemeManager.Surface.ToArgb(), Background(vertical));

                Control corner = Assert.Single(form.Controls.Cast<Control>()
                    .Where(control => control.Name == "listViewScrollCornerTheme" && control.Visible));
                Assert.Equal(ThemeManager.Surface.ToArgb(), Background(corner));
                Assert.Equal((IntPtr)(-1), NativeMethods.SendMessageI(corner.Handle,
                    0x0084 /* WM_NCHITTEST */, IntPtr.Zero, IntPtr.Zero));
            }
            finally { ThemeManager.SetCurrent(previous); }
        });
    }

    private static int Background(Control surface)
    {
        using var image = new Bitmap(surface.Width, surface.Height);
        surface.DrawToBitmap(image, surface.ClientRectangle);
        return image.GetPixel(0, image.Height / 2).ToArgb();
    }
}
