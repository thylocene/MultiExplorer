using System.Drawing;
using System.Windows.Forms;

namespace MultiExplorer.Tests;

public sealed class CopyConflictDialogTests
{
    [Theory]
    [InlineData(1f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    [InlineData(2.5f)]
    public async Task Dialog_KeepsTextAndButtonsVisibleAtSupportedScalesAsync(float scale)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var dialog = new CopyConflictDialog(1234567);
                Assert.Equal(AutoScaleMode.Dpi, dialog.AutoScaleMode);
                // WinForms updates the design baseline to the monitor DPI during construction.
            Assert.Equal(new SizeF(dialog.DeviceDpi, dialog.DeviceDpi), dialog.AutoScaleDimensions);
                dialog.Scale(new SizeF(scale, scale));
                dialog.Show();
                dialog.PerformLayout();
                Control[] controls = Descendants(dialog).ToArray();
                Assert.Equal(4, controls.OfType<Button>().Count());
                Assert.All(controls.OfType<Button>(), button =>
                {
                    Assert.IsType<RoundedButton>(button);
                    Size textSize = TextRenderer.MeasureText(button.Text, button.Font);
                    Assert.True(button.Width >= textSize.Width + button.Padding.Horizontal);
                    Assert.True(button.Height >= textSize.Height + button.Padding.Vertical);
                });
                Assert.All(controls, control => Assert.True(
                    control.Parent!.ClientRectangle.Contains(control.Bounds),
                    $"{control.GetType().Name} {control.Bounds} exceeds {control.Parent.ClientRectangle}"));
                Assert.Equal("Skip existing files", Assert.IsType<RoundedButton>(dialog.AcceptButton).Text);
                Assert.Equal("Cancel copy", Assert.IsType<RoundedButton>(dialog.CancelButton).Text);
                completion.SetResult();
            }
            catch (Exception ex) { completion.SetException(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task;
    }

    private static IEnumerable<Control> Descendants(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(child => new[] { child }.Concat(Descendants(child)));
}
