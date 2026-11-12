namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class CommandBarOverflowThemeTests
{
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
