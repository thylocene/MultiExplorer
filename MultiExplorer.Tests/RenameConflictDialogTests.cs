namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class RenameConflictDialogTests
{
    [Theory]
    [InlineData(false, false, 1F)]
    [InlineData(false, false, 1.5F)]
    [InlineData(false, false, 2F)]
    [InlineData(false, false, 2.5F)]
    [InlineData(true, true, 1F)]
    [InlineData(true, true, 1.5F)]
    [InlineData(true, true, 2F)]
    [InlineData(true, true, 2.5F)]
    public async Task Dialog_UsesReadableButtonsAndContainedText(bool information, bool dark, float scale)
    {
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var threadExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                using RenameConflictDialog dialog = information
                    ? new(new RenameNotice(@"C:\Temp\test2.txt", @"C:\Temp\test1.txt",
                        "A file named 'test1.txt' already exists in this folder. Choose a different name."))
                    : new(new FolderRenameConflict(
                        new(@"C:\Temp\test2", "test2", true, new DateTime(2026, 10, 28, 11, 41, 0), FileAttributes.Directory),
                        new(@"C:\Temp\test1", "test1", true, new DateTime(2026, 10, 28, 11, 41, 0), FileAttributes.Directory)));
                Assert.Equal(AutoScaleMode.Dpi, dialog.AutoScaleMode);
                dialog.Scale(new SizeF(scale, scale));
                dialog.Show();
                dialog.PerformLayout();
                Control[] controls = Descendants(dialog).Where(static control => control.Visible).ToArray();
                RoundedButton[] buttons = controls.OfType<RoundedButton>().ToArray();
                Assert.Equal(information ? 1 : 2, buttons.Length);
                Assert.All(controls.OfType<Button>(), button =>
                {
                    Assert.IsType<RoundedButton>(button);
                    Size required = TextRenderer.MeasureText(button.Text, button.Font);
                    Assert.True(button.Width >= required.Width + button.Padding.Horizontal);
                    Assert.True(button.Height >= required.Height + button.Padding.Vertical);
                });
                Assert.All(controls, control => Assert.True(control.Parent!.ClientRectangle.Contains(control.Bounds),
                    $"{control.Name} {control.Bounds} exceeds {control.Parent.Name} {control.Parent.ClientRectangle}."));
                Assert.Equal(information ? "OK" : "No", Assert.IsType<RoundedButton>(dialog.AcceptButton).Text);
                Assert.Same(dialog.AcceptButton, dialog.CancelButton);
                Assert.Equal(information ? DialogResult.OK : DialogResult.No,
                    Assert.IsType<RoundedButton>(dialog.CancelButton).DialogResult);
                Assert.Equal(ThemeManager.Text, dialog.ForeColor);
                finished.TrySetResult();
            }
            catch (Exception ex) { finished.TrySetException(ex); }
            finally
            {
                try
                {
                    ThemeManager.SetCurrent(previous);
                    threadExited.TrySetResult();
                }
                catch (Exception ex) { threadExited.TrySetException(ex); }
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await finished.Task.WaitAsync(TimeSpan.FromSeconds(20)); }
        finally { await threadExited.Task.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    private static IEnumerable<Control> Descendants(Control control) => control.Controls.Cast<Control>()
        .SelectMany(static child => new[] { child }.Concat(Descendants(child)));
}
