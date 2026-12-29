using System.Drawing;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class ButtonBorderThemeTests
{
    [Theory]
    [InlineData(ApplicationTheme.Light, 0)]
    [InlineData(ApplicationTheme.Light, 1)]
    [InlineData(ApplicationTheme.Light, 2)]
    [InlineData(ApplicationTheme.Light, 3)]
    [InlineData(ApplicationTheme.Light, 4)]
    [InlineData(ApplicationTheme.Dark, 0)]
    [InlineData(ApplicationTheme.Dark, 1)]
    [InlineData(ApplicationTheme.Dark, 2)]
    [InlineData(ApplicationTheme.Dark, 3)]
    [InlineData(ApplicationTheme.Dark, 4)]
    public Task RoundedButtonBordersUseSubtlePaletteColors(ApplicationTheme theme, int state) =>
        PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(theme);
                using var button = new RoundedButton
                {
                    Text = "Continue",
                    Size = new(140, 40),
                    UseLightPalette = state >= 3,
                };
                owner.Controls.Add(button);
                ThemeManager.ApplyTo(owner);
                if (state == 1) button.NotifyDefault(true);
                if (state is 2 or 4) button.Enabled = false;
                Color expected = state switch
                {
                    1 => ThemeManager.ButtonBorderDefault,
                    2 => ThemeManager.ButtonBorderDisabled,
                    3 => ThemeManager.LightButtonBorder,
                    4 => ThemeManager.LightButtonBorderDisabled,
                    _ => ThemeManager.ButtonBorder,
                };
                using var image = new Bitmap(button.Width, button.Height);
                button.DrawToBitmap(image, button.ClientRectangle);
                Assert.True(HasColorWithin(image, expected, 2),
                    $"Expected button border {expected} for {theme} state {state}.");
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });

    [Theory]
    [InlineData(ApplicationTheme.Light)]
    [InlineData(ApplicationTheme.Dark)]
    public Task HoveredToolbarButtonsUseTheSubtleButtonBorder(ApplicationTheme theme) =>
        PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(theme);
                var button = new ToolStripButton("Continue") { AutoSize = true };
                using var bar = new ToolStrip { Width = 300, Height = 40 };
                bar.Items.Add(button);
                owner.Controls.Add(bar);
                ThemeManager.ApplyTo(owner);
                bar.PerformLayout();
                button.Select();
                Assert.True(button.Selected);
                using var image = new Bitmap(button.Width, button.Height);
                using (Graphics graphics = Graphics.FromImage(image))
                {
                    graphics.Clear(bar.BackColor);
                    bar.Renderer.DrawButtonBackground(new ToolStripItemRenderEventArgs(graphics, button));
                }
                Assert.True(HasColorWithin(image, ThemeManager.ButtonBorder, 3),
                    $"Expected hovered toolbar border {ThemeManager.ButtonBorder} for {theme}.");
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });

    private static bool HasColorWithin(Bitmap image, Color expected, int tolerance)
    {
        for (int y = 0; y < image.Height; y++)
            for (int x = 0; x < image.Width; x++)
            {
                Color pixel = image.GetPixel(x, y);
                if (Math.Abs(pixel.R - expected.R) <= tolerance
                    && Math.Abs(pixel.G - expected.G) <= tolerance
                    && Math.Abs(pixel.B - expected.B) <= tolerance)
                    return true;
            }
        return false;
    }
}
