extern alias OperationHost;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Host = OperationHost::MultiExplorer;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class OperationDialogThemeTests
{
    [Theory]
    [InlineData(false, 1F, false)]
    [InlineData(false, 1.5F, false)]
    [InlineData(false, 2F, false)]
    [InlineData(false, 2.5F, false)]
    [InlineData(true, 1F, false)]
    [InlineData(true, 1.5F, false)]
    [InlineData(true, 2F, false)]
    [InlineData(true, 2.5F, false)]
    [InlineData(false, 1F, true)]
    [InlineData(false, 1.5F, true)]
    [InlineData(false, 2F, true)]
    [InlineData(false, 2.5F, true)]
    [InlineData(true, 1F, true)]
    [InlineData(true, 1.5F, true)]
    [InlineData(true, 2F, true)]
    [InlineData(true, 2.5F, true)]
    public Task HostDialogs_ThemeAllControlsAndNativeFramesAtSupportedScalesAsync(bool dark, float scale, bool moving) => OnStaAsync(() =>
    {
        Host.ApplicationTheme previous = Host.ThemeManager.Current;
        try
        {
            Host.ThemeManager.SetCurrent(dark ? Host.ApplicationTheme.Dark : Host.ApplicationTheme.Light);
            using var choice = new Host.CopyConflictDialog(4, moving ? Host.FileOperationKind.Move : Host.FileOperationKind.Copy);
            using var review = new Host.CopyConflictReviewDialog(MakePlan(), moving ? Host.FileOperationKind.Move : Host.FileOperationKind.Copy);
            using var progress = new Host.OperationProgressForm();
            var state = new Host.FileOperationState
            {
                Id = Guid.NewGuid(), Status = Host.FileOperationStatus.Running,
                Phase = Host.FileOperationPhase.Scanning, CreatedUtc = DateTime.UtcNow,
                TotalItems = 4, ScannedFiles = 4, Conflicts = 4,
                SourceDisplayName = "Source", DestinationDisplayName = "Destination",
            };
            progress.UpdateOperations([state], null);
            Host.OperationDialogForm[] forms = [choice, review, progress];
            foreach (Host.OperationDialogForm form in forms)
            {
                form.Scale(new SizeF(scale, scale));
                form.Show();
                form.PerformLayout();
                string? captureRoot = Environment.GetEnvironmentVariable("MULTIEXPLORER_MOVE_THEME_CAPTURE_DIR");
                if (!string.IsNullOrWhiteSpace(captureRoot) && form is not Host.OperationProgressForm)
                {
                    Directory.CreateDirectory(captureRoot);
                    using var capture = new Bitmap(form.Width, form.Height);
                    form.DrawToBitmap(capture, new Rectangle(Point.Empty, capture.Size));
                    capture.Save(Path.Combine(captureRoot, $"{(moving ? "move" : "copy")}-{(dark ? "dark" : "light")}-{scale}-{form.GetType().Name}.png"));
                }
                AssertPalette(form, dark);
                Assert.All(Descendants(form).OfType<Host.RoundedButton>(), button =>
                {
                    Assert.True(button.Parent!.ClientRectangle.Contains(button.Bounds));
                    Size text = TextRenderer.MeasureText(button.Text, button.Font);
                    Assert.True(button.Width >= text.Width);
                    Assert.True(button.Height >= text.Height);
                });
            }
            DataGridView grid = Descendants(review).OfType<DataGridView>().Single();
            Assert.Equal(Host.ThemeManager.Surface, grid.DefaultCellStyle.BackColor);
            Assert.Equal(Host.ThemeManager.Text, grid.DefaultCellStyle.ForeColor);
            if (dark)
            {
                using var bitmap = new Bitmap(grid.Width, grid.Height);
                grid.DrawToBitmap(bitmap, grid.ClientRectangle);
                Rectangle cell = grid.GetCellDisplayRectangle(0, 0, false);
                Assert.Equal(Host.ThemeManager.Surface.ToArgb(),
                    bitmap.GetPixel(cell.Left + cell.Width / 2, cell.Top + cell.Height / 2).ToArgb());
            }
            foreach (Host.FileOperationPhase phase in new[] { Host.FileOperationPhase.AwaitingDecision,
                Host.FileOperationPhase.Transferring, Host.FileOperationPhase.Finalizing })
            {
                state.Phase = phase;
                state.TotalBytes = 100;
                state.BytesCompleted = 50;
                progress.UpdateOperations([state], null);
                AssertPalette(progress, dark);
            }
            state.Status = Host.FileOperationStatus.Paused;
            progress.UpdateOperations([state], null);
            Host.OperationPerformanceGraph graph = Descendants(progress).OfType<Host.OperationPerformanceGraph>().Single();
            using (var bitmap = new Bitmap(graph.Width, graph.Height))
            {
                graph.DrawToBitmap(bitmap, graph.ClientRectangle);
                if (dark) Assert.True(bitmap.GetPixel(3, 3).GetBrightness() < .4F);
            }

            // Retained progress windows and their owned prompts must also change
            // when a subsequent request reaches the already running broker.
            review.Owner = progress;
            choice.Owner = progress;
            Host.ThemeManager.SetCurrent(dark ? Host.ApplicationTheme.Light : Host.ApplicationTheme.Dark);
            progress.ApplyTheme();
            foreach (Host.OperationDialogForm form in forms) AssertPalette(form, !dark);
            Assert.Equal(Host.ThemeManager.Surface, grid.DefaultCellStyle.BackColor);
        }
        finally { Host.ThemeManager.SetCurrent(previous); }
    });

    private static void AssertPalette(Form form, bool dark)
    {
        Assert.Equal(Host.ThemeManager.Background, form.BackColor);
        Assert.Equal(Host.ThemeManager.Text, form.ForeColor);
        Assert.Equal(0, DwmGetWindowAttribute(form.Handle, 20, out int nativeDark, sizeof(int)));
        Assert.Equal(dark ? 1 : 0, nativeDark);
        foreach (Control control in Descendants(form))
        {
            Assert.Equal(Host.ThemeManager.Text, control.ForeColor);
            if (control is Host.RoundedButton) Assert.Equal(Host.ThemeManager.Surface, control.BackColor);
            else Assert.Equal(Host.ThemeManager.Background, control.BackColor);
            if (control is LinkLabel link) Assert.Equal(Host.ThemeManager.AccentText, link.LinkColor);
        }
    }

    private static Host.CopyPlan MakePlan()
    {
        DateTime time = DateTime.UtcNow;
        return new(new(4, 40, true), 4, [])
        {
            ConflictItems = Enumerable.Range(0, 4).Select(index => new Host.CopyConflict(
                new Host.CopyCandidate($@"C:\Source\{index}.txt", @"C:\Destination") { ItemCount = 1, Bytes = 10 },
                new($@"C:\Source\{index}.txt", FileAttributes.Normal, 10, time),
                new($@"C:\Destination\{index}.txt", FileAttributes.Normal, 10, time))).ToArray(),
        };
    }

    private static IEnumerable<Control> Descendants(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(child => new[] { child }.Concat(Descendants(child)));

    private static Task OnStaAsync(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completion.SetResult(); }
            catch (Exception ex) { completion.SetException(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
}
