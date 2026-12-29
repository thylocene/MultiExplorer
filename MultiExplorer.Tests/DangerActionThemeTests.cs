using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class DangerActionThemeTests
{
    private static readonly Color DangerFill = Color.FromArgb(226, 110, 128); // #e26e80

    [Fact]
    public void DangerPaletteUsesRequestedFillAndReadableStateColors()
    {
        ApplicationTheme previous = ThemeManager.Current;
        try
        {
            if (SystemInformation.HighContrast) return;
            foreach (ApplicationTheme theme in new[] { ApplicationTheme.Light, ApplicationTheme.Dark })
            {
                ThemeManager.SetCurrent(theme);
                Assert.Equal(DangerFill.ToArgb(), ThemeManager.DangerBackground.ToArgb());
                Assert.True(Contrast(ThemeManager.DangerBackground, ThemeManager.DangerForeground) >= 4.5);
                Assert.True(Contrast(ThemeManager.DangerBackgroundHover, ThemeManager.DangerForeground) >= 4.5);
                Assert.True(Contrast(ThemeManager.DangerBackgroundPressed, ThemeManager.DangerForeground) >= 4.5);
                Assert.True(Contrast(ThemeManager.DangerBackgroundDisabled,
                    ThemeManager.DangerForegroundDisabled) >= 4.5);
            }
        }
        finally { ThemeManager.SetCurrent(previous); }
    }

    [Fact]
    public void DangerPaletteDefersToSystemColorsInHighContrast()
    {
        FieldInfo field = typeof(ThemeManager).GetField("_highContrast",
            BindingFlags.Static | BindingFlags.NonPublic)!;
        bool previous = (bool)field.GetValue(null)!;
        try
        {
            field.SetValue(null, true);
            Assert.Equal(SystemColors.Highlight.ToArgb(), ThemeManager.DangerBackground.ToArgb());
            Assert.Equal(SystemColors.Highlight.ToArgb(), ThemeManager.DangerBackgroundHover.ToArgb());
            Assert.Equal(SystemColors.Highlight.ToArgb(), ThemeManager.DangerBackgroundPressed.ToArgb());
            Assert.Equal(SystemColors.Control.ToArgb(), ThemeManager.DangerBackgroundDisabled.ToArgb());
            Assert.Equal(SystemColors.HighlightText.ToArgb(), ThemeManager.DangerForeground.ToArgb());
            Assert.Equal(SystemColors.GrayText.ToArgb(), ThemeManager.DangerForegroundDisabled.ToArgb());
            Assert.Equal(SystemColors.WindowText.ToArgb(), ThemeManager.DangerBorder.ToArgb());
            Assert.Equal(SystemColors.GrayText.ToArgb(), ThemeManager.DangerBorderDisabled.ToArgb());
        }
        finally
        {
            field.SetValue(null, previous);
            ThemeManager.RefreshSystemPalette();
        }
    }

    [Theory]
    [InlineData(ApplicationTheme.Light, 0)]
    [InlineData(ApplicationTheme.Light, 1)]
    [InlineData(ApplicationTheme.Light, 2)]
    [InlineData(ApplicationTheme.Light, 3)]
    [InlineData(ApplicationTheme.Dark, 0)]
    [InlineData(ApplicationTheme.Dark, 1)]
    [InlineData(ApplicationTheme.Dark, 2)]
    [InlineData(ApplicationTheme.Dark, 3)]
    public Task DangerButtonPaintsTheConfiguredStateFill(ApplicationTheme theme, int state) =>
        PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                if (SystemInformation.HighContrast) return Task.CompletedTask;
                ThemeManager.SetCurrent(theme);
                using var button = new RoundedButton
                {
                    Text = "Delete",
                    Size = new(160, 40),
                    UseDangerBackground = true,
                };
                owner.Controls.Add(button);
                ThemeManager.ApplyTo(owner);
                button.NotifyDefault(true);
                if (state == 1) InvokeMouse(button, "OnMouseEnter", EventArgs.Empty);
                if (state == 2)
                {
                    InvokeMouse(button, "OnMouseEnter", EventArgs.Empty);
                    InvokeMouse(button, "OnMouseDown",
                        new MouseEventArgs(MouseButtons.Left, 1, 10, 10, 0));
                }
                if (state == 3) button.Enabled = false;
                Color expected = state switch
                {
                    1 => ThemeManager.DangerBackgroundHover,
                    2 => ThemeManager.DangerBackgroundPressed,
                    3 => ThemeManager.DangerBackgroundDisabled,
                    _ => DangerFill,
                };
                using var image = Render(button);
                Assert.True(CountColor(image, expected) > 100,
                    $"Expected danger fill {expected} for {theme} state {state}.");
                if (state != 3)
                    Assert.True(CountColor(image, ThemeManager.DangerBorder) > 0,
                        $"Expected danger border {ThemeManager.DangerBorder} for {theme} state {state}.");
                else
                    Assert.True(CountColor(image, ThemeManager.DangerBorderDisabled) > 0,
                        $"Expected disabled danger border {ThemeManager.DangerBorderDisabled} for {theme}.");
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });

    [Fact]
    public Task DangerousDialogActionsUseDangerFillAndArchiveExtractTracksOverwrite() =>
        PanelInitialLoadingTests.RunOnStaAsync(_ =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(ApplicationTheme.Light);
                using (var dialog = new DeleteConfirmationDialog(FileOperationKind.DeletePermanently,
                    [@"C:\Temp\example.txt"]))
                    AssertDangerButton(Find<RoundedButton>(dialog, "confirmDelete"));

                using (var dialog = new CopyConflictDialog(1))
                    AssertDangerButton(Find<RoundedButton>(dialog, "btnReplace"));

                using (var dialog = new CopyConflictReviewDialog(CopyConflictReviewTests.MakePlan(2)))
                    AssertDangerButton(Assert.IsType<RoundedButton>(dialog.AcceptButton));

                var destination = new RenameEntry(@"C:\Temp\one", "one", true,
                    new DateTime(2026, 10, 28, 11, 41, 0), FileAttributes.Directory);
                var source = new RenameEntry(@"C:\Temp\two", "two", true,
                    new DateTime(2026, 10, 28, 11, 41, 0), FileAttributes.Directory);
                using (var dialog = new RenameConflictDialog(new FolderRenameConflict(destination, source)))
                    AssertDangerButton(Find<RoundedButton>(dialog, "btnYes"));

                FolderSyncPlanItem[] plan =
                [
                    new(FolderSyncAction.DeleteLeft, @"C:\Temp\left.txt", null, @"C:\Temp\left.txt"),
                ];
                using (var dialog = new FolderSyncReviewDialog(plan))
                    AssertDangerButton(Find<RoundedButton>(dialog, "reviewStartOperations"));

                using (var dialog = new ArchiveExtractDialog(@"C:\Temp\output"))
                {
                    RoundedButton extract = Find<RoundedButton>(dialog, "btnExtract");
                    CheckBox overwrite = Find<CheckBox>(dialog, "chkOverwrite");
                    Assert.False(extract.UseDangerBackground);
                    overwrite.Checked = true;
                    Assert.True(extract.UseDangerBackground);
                    AssertDangerButton(extract);
                    overwrite.Checked = false;
                    Assert.False(extract.UseDangerBackground);
                }

                using (var dialog = new OperationExitDialog(1, "Deleting files"))
                {
                    AssertDangerButton(Find<RoundedButton>(dialog, "btnCancelAndExit"));
                    Assert.False(Find<RoundedButton>(dialog, "btnStayOpen").UseDangerBackground);
                    Assert.False(Find<RoundedButton>(dialog, "btnWait").UseDangerBackground);
                    Assert.False(Find<RoundedButton>(dialog, "btnContinue").UseDangerBackground);
                }

                using (var dialog = new SettingsForm(new SettingsDialogState(ApplicationTheme.Light,
                    0, 0, false, false, false, true, false, false, false), () => { },
                    clearLog: _ => Task.CompletedTask, openLog: () => { }))
                {
                    AssertDangerButton(Find<RoundedButton>(dialog, "btnClearLog"));
                    Assert.False(Find<RoundedButton>(dialog, "btnOpenLog").UseDangerBackground);
                }

                string backupRoot = Path.Combine(Path.GetTempPath(), "MultiExplorer.Tests.Danger",
                    Guid.NewGuid().ToString("N"));
                using (var dialog = new TextCompareDialog(
                    [new("file.cs", @"C:\Temp\left.cs", @"C:\Temp\right.cs")], 0,
                    new TextMergeFileService(backupRoot)))
                {
                    AssertDangerButton(Find<RoundedButton>(dialog, "btnSave"));
                    AssertDangerButton(Find<RoundedButton>(dialog, "btnRestoreBackup"));
                }

                using (var dialog = new ThemedMessageDialog("Replace the file?", "Confirm",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2,
                    dangerResult: DialogResult.Yes))
                {
                    AssertDangerButton(Find<RoundedButton>(dialog, "btnYes"));
                    Assert.False(Find<RoundedButton>(dialog, "btnNo").UseDangerBackground);
                }
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });

    [Fact]
    public Task LightThemeDangerPromptUsesThemedDialogAndDangerChoice() =>
        PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            if (SystemInformation.HighContrast) return Task.CompletedTask;
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(ApplicationTheme.Light);
                var inspected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using var timer = new System.Windows.Forms.Timer { Interval = 20 };
                timer.Tick += (_, _) =>
                {
                    if (Application.OpenForms.OfType<ThemedMessageDialog>().FirstOrDefault() is not { } dialog)
                        return;
                    timer.Stop();
                    try
                    {
                        RoundedButton yes = Find<RoundedButton>(dialog, "btnYes");
                        AssertDangerButton(yes);
                        Assert.False(Find<RoundedButton>(dialog, "btnNo").UseDangerBackground);
                        using Bitmap image = Render(yes);
                        Assert.True(CountColor(image, DangerFill) > 100);
                        inspected.TrySetResult(true);
                        yes.PerformClick();
                    }
                    catch (Exception ex)
                    {
                        inspected.TrySetException(ex);
                        dialog.Close();
                    }
                };
                timer.Start();
                DialogResult result = ThemedMessageBox.Show(owner, "Replace the file?", "Confirm",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2,
                    dangerResult: DialogResult.Yes);
                Assert.True(inspected.Task.IsCompletedSuccessfully);
                Assert.Equal(DialogResult.Yes, result);
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });

    private static void AssertDangerButton(RoundedButton button)
    {
        Assert.True(button.UseDangerBackground,
            $"{button.Name ?? button.Text} is not styled as a danger action.");
    }

    private static void InvokeMouse(RoundedButton button, string method, EventArgs args) =>
        typeof(RoundedButton).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(button, [args]);

    private static T Find<T>(Control parent, string name) where T : Control =>
        Assert.IsType<T>(parent.Controls.Find(name, true).Single());

    private static Bitmap Render(Control control)
    {
        var bitmap = new Bitmap(Math.Max(1, control.Width), Math.Max(1, control.Height));
        control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
        return bitmap;
    }

    private static int CountColor(Bitmap image, Color color)
    {
        int count = 0;
        for (int y = 0; y < image.Height; y++)
            for (int x = 0; x < image.Width; x++)
                if (image.GetPixel(x, y).ToArgb() == color.ToArgb()) count++;
        return count;
    }

    private static double Contrast(Color first, Color second)
    {
        static double Luminance(Color color)
        {
            static double Linear(byte value) => value / 255D <= .04045 ? value / 255D / 12.92
                : Math.Pow((value / 255D + .055) / 1.055, 2.4);
            return .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
        }
        double lighter = Math.Max(Luminance(first), Luminance(second));
        double darker = Math.Min(Luminance(first), Luminance(second));
        return (lighter + .05) / (darker + .05);
    }
}
