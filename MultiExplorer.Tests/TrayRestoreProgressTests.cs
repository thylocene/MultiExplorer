namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class TrayRestoreProgressTests
{
    [Fact]
    public async Task ClosingTheIndicatorCancelsTheRestoreButProgrammaticDisposalDoesNot()
    {
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var progress = new TrayRestoreProgress(IntPtr.Zero, () => cancelled.TrySetResult()))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            while (progress.WindowHandle == IntPtr.Zero) await Task.Delay(10, timeout.Token);
            Assert.True(NativeMethods.PostMessage(progress.WindowHandle, 0x0010, IntPtr.Zero, IntPtr.Zero));
            await cancelled.Task.WaitAsync(timeout.Token);
            await progress.Completion.WaitAsync(timeout.Token);
        }
        int unwantedCancellation = 0;
        var disposed = new TrayRestoreProgress(IntPtr.Zero, () => Interlocked.Increment(ref unwantedCancellation));
        disposed.Dispose();
        disposed.Dispose();
        await disposed.Completion.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(0, unwantedCancellation);
    }

    [Theory]
    [InlineData(1F)]
    [InlineData(1.5F)]
    [InlineData(2F)]
    [InlineData(2.5F)]
    public async Task RecoveryControlsRemainVisibleWhenScaled(float scale)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            using var form = new TrayRestoreProgressForm(activate: false);
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-30000, -30000);
            form.Show(owner);
            form.Scale(new SizeF(scale, scale));
            form.PerformLayout();
            var label = Assert.IsType<Label>(form.Controls.Find("lblStatus", true).Single());
            var cancel = Assert.IsType<RoundedButton>(form.Controls.Find("btnCancel", true).Single());
            Assert.True(cancel.Parent!.ClientRectangle.Contains(cancel.Bounds));
            Assert.True(label.Parent!.ClientRectangle.Contains(label.Bounds));
            Assert.True(label.Bottom <= cancel.Top);
            Assert.True(cancel.Width >= TextRenderer.MeasureText(cancel.Text, cancel.Font).Width + cancel.Padding.Horizontal);
            Assert.True(label.Height >= label.GetPreferredSize(new Size(label.Width, 0)).Height);
            form.Close();
            return Task.CompletedTask;
        });
    }
}
