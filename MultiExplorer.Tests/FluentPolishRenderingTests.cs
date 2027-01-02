using System.Reflection;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class FluentPolishRenderingTests
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public Task DisposedBrowser_IgnoresLateNavigationRestoration() =>
        PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            var browser = new ExplorerHost(@"C:\");
            browser.Dispose();
            browser.RestoreNavigationPane(@"C:\");
            return Task.CompletedTask;
        });

    [Theory]
    [InlineData(false, 1F)]
    [InlineData(false, 1.5F)]
    [InlineData(false, 2F)]
    [InlineData(false, 2.5F)]
    [InlineData(true, 1F)]
    [InlineData(true, 1.5F)]
    [InlineData(true, 2F)]
    [InlineData(true, 2.5F)]
    public Task PaneFocus_LeavesTabsAndAddressWithoutAccentsAtEveryScale(bool dark, float scale) =>
        PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                using var pane = new PanelView { Size = new Size(700, 460) };
                owner.Controls.Add(pane);
                TabBar tabs = Field<TabBar>(pane, "_tabBar");
                PathBar path = Field<PathBar>(pane, "_pathBar");
                CommandBar commands = Field<CommandBar>(pane, "_commandBar");
                tabs.SetTabs(["Projects", "Downloads"], [@"C:\Documents\Projects", @"C:\Downloads"], 0);
                path.SetPath(@"C:\Documents\Projects");
                pane.Scale(new SizeF(scale, scale));
                pane.ApplyTheme();
                pane.PerformLayout();
                Assert.True(tabs.Bottom <= commands.Top, "Commands must follow the folder tabs.");
                Assert.True(commands.Bottom <= path.Top, "The address bar must follow the commands.");
                Assert.Equal(ThemeManager.Window, commands.BackColor);
                Assert.Equal(ThemeManager.Window, path.BackColor);
                Assert.IsType<RoundedButton>(path.Controls.Find("btnClearAddress", false).Single());

                pane.SetFocusIndicator(true);
                using (Bitmap active = Capture(tabs))
                {
                    var hits = Field<List<(Rectangle Tab, Rectangle Close)>>(tabs, "_hits");
                    Rectangle selected = hits[0].Tab;
                    // The pane outline replaces the old active-tab underline.
                    Assert.NotEqual(ThemeManager.ActivePaneIndicator.ToArgb(),
                        active.GetPixel(selected.Left + selected.Width / 2, selected.Bottom - 1).ToArgb());
                    Assert.True(TextRenderer.MeasureText("Projects", tabs.Font).Width < selected.Width);
                }
                using (Bitmap active = Capture(path))
                    Assert.NotEqual(ThemeManager.ActivePaneIndicator.ToArgb(),
                        active.GetPixel(active.Width / 2, active.Height - 2).ToArgb());

                pane.SetFocusIndicator(false);
                using (Bitmap inactive = Capture(tabs))
                {
                    Rectangle selected = Field<List<(Rectangle Tab, Rectangle Close)>>(tabs, "_hits")[0].Tab;
                    Assert.NotEqual(ThemeManager.ActivePaneIndicator.ToArgb(),
                        inactive.GetPixel(selected.Left + selected.Width / 2, selected.Bottom - 1).ToArgb());
                }
                using (Bitmap inactive = Capture(path))
                    Assert.NotEqual(ThemeManager.ActivePaneIndicator.ToArgb(),
                        inactive.GetPixel(inactive.Width / 2, inactive.Height - 2).ToArgb());

                pane.SetFocusIndicator(true);
                string? captureRoot = Environment.GetEnvironmentVariable("MULTIEXPLORER_FLUENT_CAPTURE_DIR");
                if (!string.IsNullOrWhiteSpace(captureRoot))
                {
                    Directory.CreateDirectory(captureRoot);
                    using Bitmap image = Capture(pane);
                    image.Save(Path.Combine(captureRoot, $"fluent-{(dark ? "dark" : "light")}-{scale * 100:0}.png"));
                }
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });

    private static T Field<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, Hidden)!.GetValue(instance)!;

    private static Bitmap Capture(Control control)
    {
        var image = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
        return image;
    }
}
