namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class CommandBarOverflowThemeTests
{
    [Theory]
    [InlineData(ApplicationTheme.Light)]
    [InlineData(ApplicationTheme.Dark)]
    public Task ToolbarBackground_IsContinuousUntilAnIconIsHovered(ApplicationTheme theme) =>
        PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(theme);
                using var bar = new CommandBar { Width = 900 };
                owner.Controls.Add(bar);
                bar.ApplyTheme();
                bar.PerformLayout();
                using var background = new Bitmap(bar.Width, bar.Height);
                using (Graphics graphics = Graphics.FromImage(background))
                {
                    graphics.Clear(Color.Magenta);
                    bar.Renderer.DrawToolStripBackground(new ToolStripRenderEventArgs(
                        graphics, bar, new Rectangle(Point.Empty, bar.Size), bar.BackColor));
                }
                Assert.Equal(bar.BackColor.ToArgb(), background.GetPixel(0, bar.Height / 2).ToArgb());

                ToolStripButton button = bar.Items.OfType<ToolStripButton>().First();
                foreach (bool enabled in new[] { true, false })
                {
                    button.Enabled = enabled;
                    using var image = new Bitmap(button.Width, button.Height);
                    using Graphics graphics = Graphics.FromImage(image);
                    graphics.Clear(bar.BackColor);
                    bar.Renderer.DrawButtonBackground(new ToolStripItemRenderEventArgs(graphics, button));
                    Assert.Equal(bar.BackColor.ToArgb(), image.GetPixel(image.Width / 2, image.Height / 2).ToArgb());
                }
                button.Enabled = true;
                button.Select();
                Assert.True(button.Selected);
                using var rollover = new Bitmap(button.Width, button.Height);
                using (Graphics graphics = Graphics.FromImage(rollover))
                {
                    graphics.Clear(bar.BackColor);
                    bar.Renderer.DrawButtonBackground(new ToolStripItemRenderEventArgs(graphics, button));
                }
                Assert.Equal(ThemeManager.Hover.ToArgb(), rollover.GetPixel(rollover.Width / 2, rollover.Height / 2).ToArgb());
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });

    [Fact]
    public async Task HiddenCommands_UsePopupBackgroundAfterThemeChanges()
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                using var bar = new CommandBar();
                bar.CreateControl();
                bar.Width = 600 * bar.DeviceDpi / 96;
                ToolStripDropDown popup = bar.OverflowButton.DropDown;
                popup.CreateControl();

                foreach (ApplicationTheme theme in new[]
                    { ApplicationTheme.Dark, ApplicationTheme.Light, ApplicationTheme.Dark })
                {
                    ThemeManager.SetCurrent(theme);
                    bar.ApplyTheme();
                    bar.PerformLayout();
                    popup.PerformLayout();
                    Assert.True(bar.OverflowButton.Available);
                    ToolStripItem[] hidden = bar.Items.Cast<ToolStripItem>().Where(item =>
                        item.Placement == ToolStripItemPlacement.Overflow
                        && item is ToolStripButton or ToolStripDropDownButton).ToArray();
                    Assert.NotEmpty(hidden);

                    foreach (ToolStripItem item in hidden)
                    {
                        Assert.Same(popup, item.GetCurrentParent());
                        foreach (bool enabled in new[] { true, false })
                        {
                            item.Enabled = enabled;
                            using var bitmap = new Bitmap(item.Width, item.Height);
                            using Graphics graphics = Graphics.FromImage(bitmap);
                            graphics.Clear(Color.Magenta);
                            var args = new ToolStripItemRenderEventArgs(graphics, item);
                            if (item is ToolStripDropDownButton)
                                popup.Renderer.DrawDropDownButtonBackground(args);
                            else
                                popup.Renderer.DrawButtonBackground(args);
                            Assert.Equal(ThemeManager.Surface.ToArgb(),
                                bitmap.GetPixel(item.Width / 2, item.Height / 2).ToArgb());
                        }
                        item.Enabled = true;
                    }
                }
            }
            catch (Exception ex) { completed.TrySetException(ex); }
            finally { ThemeManager.SetCurrent(previous); }
            completed.TrySetResult();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }
}
