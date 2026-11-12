using System.Drawing;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class RoundedButtonStateTests
{
    [Theory]
    [InlineData(1F, false)]
    [InlineData(1.5F, false)]
    [InlineData(2F, false)]
    [InlineData(2.5F, false)]
    [InlineData(1F, true)]
    [InlineData(1.5F, true)]
    [InlineData(2F, true)]
    [InlineData(2.5F, true)]
    public async Task DarkButtons_DistinguishAvailabilityAndRepaintWhenReenabled(float scale, bool chevron)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(ApplicationTheme.Dark);
                using var font = new Font(owner.Font.FontFamily, owner.Font.Size * scale);
                using var button = new RoundedButton
                {
                    Text = "Save changes", Font = font,
                    Size = new Size((int)(200 * scale), (int)(44 * scale)),
                    ChevronDirection = chevron ? ArrowDirection.Right : null,
                };
                owner.Controls.Add(button);
                ThemeManager.ApplyTo(owner);
                int clicks = 0;
                button.Click += (_, _) => clicks++;
                using Bitmap enabled = Render(button);
                button.Enabled = false;
                using Bitmap disabled = Render(button);
                button.PerformClick();
                Assert.Equal(0, clicks);

                // Examine actual glyphs and outlines rather than the control's
                // ForeColor property, which WinForms retains while disabled.
                int edge = (int)Math.Ceiling(6 * button.DeviceDpi / 96F);
                var content = Rectangle.Inflate(button.ClientRectangle, -edge, -edge);
                float enabledGlyph = Brightest(enabled, content);
                float disabledGlyph = Brightest(disabled, content);
                if (!SystemInformation.HighContrast)
                {
                    Assert.True(enabledGlyph - disabledGlyph > .25F, "Disabled labels/glyphs must be visibly dimmer than enabled ones.");
                    Assert.True(disabledGlyph > .35F, "Disabled labels/glyphs must remain readable.");
                    var outline = new Rectangle(button.Width / 3, 0, button.Width / 3,
                        (int)Math.Ceiling(3 * button.DeviceDpi / 96F));
                    Assert.True(Brightest(enabled, outline) - Brightest(disabled, outline) > .2F,
                        "An enabled outline must be clearer than a disabled one.");
                }
                button.Enabled = true;
                using Bitmap restored = Render(button);
                Assert.Equal(enabledGlyph, Brightest(restored, content));
                button.PerformClick();
                Assert.Equal(1, clicks);
                string? captureRoot = Environment.GetEnvironmentVariable("MULTIEXPLORER_BUTTON_CAPTURE_DIR");
                if (!string.IsNullOrEmpty(captureRoot))
                {
                    Directory.CreateDirectory(captureRoot);
                    enabled.Save(Path.Combine(captureRoot, $"enabled-{(chevron ? "chevron" : "text")}-{scale * 100:0}.png"));
                    disabled.Save(Path.Combine(captureRoot, $"disabled-{(chevron ? "chevron" : "text")}-{scale * 100:0}.png"));
                }
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });
    }

    private static Bitmap Render(Control control)
    {
        var image = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(image, control.ClientRectangle);
        return image;
    }

    private static float Brightest(Bitmap image, Rectangle bounds)
    {
        float result = 0;
        for (int y = bounds.Top; y < bounds.Bottom; y++)
            for (int x = bounds.Left; x < bounds.Right; x++)
                result = Math.Max(result, image.GetPixel(x, y).GetBrightness());
        return result;
    }
}
