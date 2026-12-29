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
                using var list = CreateList();
                using var bars = new ListViewScrollBar(list);
                form.Controls.Add(list);
                await SettleAsync(form);
                Control[] surfaces = form.Controls.Cast<Control>()
                    .Where(control => control.Name == "listViewScrollBarTheme" && control.Visible)
                    .ToArray();
                Assert.Equal(2, surfaces.Length);
                Control horizontal = Assert.Single(surfaces.Where(surface => surface.Width > surface.Height));
                Control vertical = Assert.Single(surfaces.Where(surface => surface.Height > surface.Width));
                Assert.Equal(ThemeManager.Surface.ToArgb(), Background(horizontal));
                Assert.Equal(ThemeManager.Surface.ToArgb(), Background(vertical));
                Control corner = Corner(form);
                Assert.Equal(ThemeManager.Surface.ToArgb(), Background(corner));
                Assert.Equal((IntPtr)(-1), NativeMethods.SendMessageI(corner.Handle,
                    0x0084 /* WM_NCHITTEST */, IntPtr.Zero, IntPtr.Zero));
            }
            finally { ThemeManager.SetCurrent(previous); }
        });
    }

    [Theory]
    [InlineData(ApplicationTheme.Light)]
    [InlineData(ApplicationTheme.Dark)]
    public void ScrollBarTrack_UsesThemePalette(ApplicationTheme theme)
    {
        ApplicationTheme previous = ThemeManager.Current;
        try
        {
            ThemeManager.SetCurrent(theme);
            Color expected = SystemInformation.HighContrast ? SystemColors.Control
                : theme == ApplicationTheme.Dark ? ThemeManager.Surface
                : Color.FromArgb(240, 240, 240);
            Assert.Equal(expected.ToArgb(), ThemeManager.ScrollBarTrack.ToArgb());
        }
        finally { ThemeManager.SetCurrent(previous); }
    }

    [Fact]
    public async Task CornerAndTracksFollowLiveThemeChanges()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            ThemeManager.SetCurrent(ApplicationTheme.Light);
            try
            {
                using var list = CreateList();
                using var bars = new ListViewScrollBar(list);
                form.Controls.Add(list);
                await SettleAsync(form);
                AssertTracksAndCorner(form, ThemeManager.ScrollBarTrack);

                ThemeManager.SetCurrent(ApplicationTheme.Dark);
                list.Invalidate();
                await SettleAsync(form);
                AssertTracksAndCorner(form, ThemeManager.Surface);

                ThemeManager.SetCurrent(ApplicationTheme.Light);
                list.Invalidate();
                await SettleAsync(form);
                AssertTracksAndCorner(form, Color.FromArgb(240, 240, 240));
            }
            finally { ThemeManager.SetCurrent(previous); }
        });
    }

    private static void AssertTracksAndCorner(Form form, Color expected)
    {
        Control[] surfaces = form.Controls.Cast<Control>()
            .Where(control => control.Name == "listViewScrollBarTheme" && control.Visible)
            .ToArray();
        Assert.Equal(2, surfaces.Length);
        Assert.All(surfaces, surface => Assert.Equal(expected.ToArgb(), Background(surface)));
        Assert.Equal(expected.ToArgb(), Background(Corner(form)));
    }

    private static Control Corner(Form form) => Assert.Single(form.Controls.Cast<Control>()
        .Where(control => control.Name == "listViewScrollCornerTheme" && control.Visible));

    private static ListView CreateList()
    {
        var list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            BorderStyle = BorderStyle.None,
        };
        list.Columns.Add("Name", 1200);
        list.Items.AddRange(Enumerable.Range(0, 100)
            .Select(index => new ListViewItem($"file-{index:000}.txt")).ToArray());
        return list;
    }

    private static async Task SettleAsync(Form form)
    {
        form.Update();
        await Task.Delay(80);
        form.Update();
    }

    private static int Background(Control surface)
    {
        using var image = new Bitmap(surface.Width, surface.Height);
        surface.DrawToBitmap(image, surface.ClientRectangle);
        return image.GetPixel(0, image.Height / 2).ToArgb();
    }
}
