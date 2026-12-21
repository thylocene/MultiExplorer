using System.Text;
using System.Text.Json;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class ArchiveCreateDialogTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdditionalOptionsLeavesMainWindowUsableUntilCompletionOrCancellation(bool cancel)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.ArchiveModeless.");
        string source = Path.Combine(folder.FullName, "input.txt");
        await File.WriteAllTextAsync(source, "input");
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                var writer = new RecordingWriter { WaitForCancellation = cancel };
                using var pane = new PanelView(null, writer);
                owner.Controls.Add(pane);
                _ = pane.Handle;
                Assert.True(pane.RequestCreateArchive([source], ArchiveCreationFormat.Zip, additionalOptions: true));
                ArchiveCreateDialog? dialog = null;
                try
                {
                    await UntilAsync(() => (dialog = Application.OpenForms.OfType<ArchiveCreateDialog>().SingleOrDefault()) is not null);
                    Assert.NotNull(dialog);
                    var create = Find<RoundedButton>(dialog, "btnCreate");
                    await UntilAsync(() => create.Enabled && Find<TextBox>(dialog, "txtDestination").TextLength > 0);
                    Assert.False(dialog.Modal);
                    Assert.Null(dialog.Owner);
                    Assert.True(dialog.ShowInTaskbar);
                    Assert.True(dialog.MinimizeBox);
                    Assert.True(owner.Enabled);
                    Assert.True(pane.Enabled);
                    Assert.False(writer.Started);
                    create.PerformClick();
                    await UntilAsync(() => writer.Started);
                    Assert.True(owner.Enabled);
                    if (cancel) Find<RoundedButton>(dialog, "btnCancel").PerformClick();
                    await UntilAsync(() => dialog.IsDisposed);
                    Assert.Equal(cancel ? DialogResult.Cancel : DialogResult.OK, dialog.DialogResult);
                    Assert.Equal(cancel, writer.Cancelled);
                    Assert.Equal(cancel, dialog.CreatedArchivePath is null);
                    Assert.True(owner.Enabled);
                }
                finally { dialog?.Dispose(); }
            });
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(1f, false)]
    [InlineData(1.5f, false)]
    [InlineData(2f, false)]
    [InlineData(2.5f, false)]
    [InlineData(1f, true)]
    [InlineData(1.5f, true)]
    [InlineData(2f, true)]
    [InlineData(2.5f, true)]
    public async Task CompressionShowsPercentageAndFillsTheBarAtSupportedScales(float scale, bool dark)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.CreateProgress.");
        string source = Path.Combine(folder.FullName, "report.txt");
        await File.WriteAllTextAsync(source, "report");
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                ApplicationTheme previous = ThemeManager.Current;
                try
                {
                    ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                    var writer = new RecordingWriter { WaitForCancellation = true };
                    using var dialog = new ArchiveCreateDialog([source], writer);
                    dialog.Show(owner);
                    var create = Find<RoundedButton>(dialog, "btnCreate");
                    await UntilAsync(() => create.Enabled && Find<TextBox>(dialog, "txtDestination").TextLength > 0);
                    dialog.Scale(new SizeF(scale, scale));
                    dialog.Size = dialog.MinimumSize;
                    create.PerformClick();
                    await UntilAsync(() => writer.Started);
                    var bar = Find<ProgressBar>(dialog, "prgCreation");
                    var percentage = Find<Label>(dialog, "lblProgress");
                    var status = Find<Label>(dialog, "lblStatus");
                    Assert.Equal(ProgressBarStyle.Marquee, bar.Style);
                    Assert.False(percentage.Visible);

                    IProgress<ArchiveCreationProgress> progress = Assert.IsAssignableFrom<IProgress<ArchiveCreationProgress>>(writer.Progress);
                    progress.Report(new("Compressing: report.txt", 42, "report.txt"));
                    await UntilAsync(() => bar.Value == 42 && percentage.Text == "42% complete");
                    Assert.Equal(ProgressBarStyle.Continuous, bar.Style);
                    Assert.True(percentage.Visible);
                    Assert.Equal("Compressing: report.txt", status.Text);
                    Assert.Equal(ThemeManager.Text, percentage.ForeColor);
                    Control[] footerControls = [percentage, bar, Find<RoundedButton>(dialog, "btnCancel")];
                    foreach (Control control in footerControls)
                        Assert.True(dialog.ClientRectangle.Contains(dialog.RectangleToClient(
                            control.RectangleToScreen(control.ClientRectangle))), $"Clipped progress footer: {control.Name}");
                    if (Environment.GetEnvironmentVariable("MULTIEXPLORER_UI_CAPTURE_DIR") is { Length: > 0 } captures)
                    {
                        Directory.CreateDirectory(captures);
                        await Task.Delay(250);
                        using var bitmap = new Bitmap(dialog.Width, dialog.Height);
                        dialog.DrawToBitmap(bitmap, new Rectangle(Point.Empty, dialog.Size));
                        bitmap.Save(Path.Combine(captures, $"archive-progress-{(dark ? "dark" : "light")}-{(int)(scale * 100)}.png"));
                    }

                    progress.Report(new("Compressing: report.txt", 87, "report.txt"));
                    await UntilAsync(() => bar.Value == 87 && percentage.Text == "87% complete");
                    progress.Report(new("Finishing archive…"));
                    await UntilAsync(() => status.Text == "Finishing archive…");
                    Assert.Equal(ProgressBarStyle.Marquee, bar.Style);
                    Assert.False(percentage.Visible);
                    Find<RoundedButton>(dialog, "btnCancel").PerformClick();
                    await UntilAsync(() => writer.Cancelled && dialog.IsDisposed);
                }
                finally { ThemeManager.SetCurrent(previous); }
            });
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public async Task BulkProgressCoalescesWithoutQueuingOneUiCallbackPerFile()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            int updates = 0;
            string? current = null;
            var progress = new ArchiveCreationUiProgress(owner, update =>
            {
                updates++;
                current = update.CurrentItem;
            });
            for (int index = 0; index < 10000; index++) progress.Report(new("Compressing…", CurrentItem: index.ToString()));
            await UntilAsync(() => current == "9999");
            Assert.Equal(1, updates);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AdditionalOptionsRestoresSuccessfulOutputFolderAfterRestartAndWaitsForCreate(bool appendDateTime)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.ArchivePreference.");
        string source = Path.Combine(folder.FullName, "report.txt");
        await File.WriteAllTextAsync(source, "report");
        string outputFolder = Path.Combine(folder.FullName, "chosen", "nested");
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                var settings = new AppSettings { ArchiveAppendDateTime = appendDateTime };
                string? saved = null;
                var preferences = new ArchiveCreationPreferences(settings, value => saved = JsonSerializer.Serialize(value));
                using (var dialog = new ArchiveCreateDialog([source], new RecordingWriter(), preferences: preferences))
                {
                    dialog.Show(owner);
                    var create = Find<RoundedButton>(dialog, "btnCreate");
                    var destination = Find<TextBox>(dialog, "txtDestination");
                    await UntilAsync(() => create.Enabled && destination.TextLength > 0);
                    destination.Text = Path.Combine(outputFolder, "custom-name.zip");
                    create.PerformClick();
                    await UntilAsync(() => dialog.CreatedArchivePath is not null);
                    Assert.Equal(outputFolder, preferences.OutputFolder);
                    Assert.NotNull(saved);
                }
                AppSettings reloaded = JsonSerializer.Deserialize<AppSettings>(saved!)!;
                Assert.Equal(appendDateTime, reloaded.ArchiveAppendDateTime);
                var restored = new ArchiveCreationPreferences(reloaded, _ => { });
                var writer = new RecordingWriter();
                using var next = new ArchiveCreateDialog([source], writer, ArchiveCreationFormat.SevenZip,
                    preferences: restored);
                next.Show(owner);
                var nextCreate = Find<RoundedButton>(next, "btnCreate");
                var nextDestination = Find<TextBox>(next, "txtDestination");
                await UntilAsync(() => nextCreate.Enabled && nextDestination.TextLength > 0);
                Assert.Equal(outputFolder, Path.GetDirectoryName(nextDestination.Text));
                Assert.Matches("^" + System.Text.RegularExpressions.Regex.Escape(folder.Name)
                    + (appendDateTime ? "-[0-9]{8}-[0-9]{6}" : string.Empty)
                    + "\\.7z$", Path.GetFileName(nextDestination.Text));
                string suggested = nextDestination.Text;
                Assert.False(writer.Started);
                nextCreate.PerformClick();
                await UntilAsync(() => next.CreatedArchivePath is not null);
                Assert.Equal(suggested, next.CreatedArchivePath);
                Assert.Equal(outputFolder, restored.OutputFolder);
            });
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public async Task CancellingCompressionDoesNotReplaceTheRememberedOutputFolder()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.ArchivePreferenceCancel.");
        string source = Path.Combine(folder.FullName, "report.txt");
        await File.WriteAllTextAsync(source, "report");
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                var settings = new AppSettings { ArchiveLastOutputFolder = folder.FullName };
                int saves = 0;
                var preferences = new ArchiveCreationPreferences(settings, _ => saves++);
                var writer = new RecordingWriter { WaitForCancellation = true };
                using var dialog = new ArchiveCreateDialog([source], writer, preferences: preferences);
                dialog.Show(owner);
                var create = Find<RoundedButton>(dialog, "btnCreate");
                var destination = Find<TextBox>(dialog, "txtDestination");
                await UntilAsync(() => create.Enabled && destination.TextLength > 0);
                destination.Text = Path.Combine(folder.FullName, "uncommitted", "report.zip");
                create.PerformClick();
                await UntilAsync(() => writer.Started);
                Find<RoundedButton>(dialog, "btnCancel").PerformClick();
                await UntilAsync(() => writer.Cancelled && dialog.IsDisposed);
                Assert.Equal(folder.FullName, preferences.OutputFolder);
                Assert.Equal(0, saves);
            });
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(1f, false)]
    [InlineData(1.5f, false)]
    [InlineData(2f, false)]
    [InlineData(2.5f, false)]
    [InlineData(1f, true)]
    [InlineData(1.5f, true)]
    [InlineData(2f, true)]
    [InlineData(2.5f, true)]
    public async Task OptionsDialogIsThemedFitsAndUsesTheSelectedFormat(float scale, bool dark)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.CreateDialog.");
        string source = Path.Combine(folder.FullName, "report.txt");
        await File.WriteAllTextAsync(source, "report");
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                ApplicationTheme previous = ThemeManager.Current;
                try
                {
                    ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                    var writer = new RecordingWriter();
                    using var dialog = new ArchiveCreateDialog([source], writer);
                    dialog.StartPosition = FormStartPosition.Manual;
                    dialog.Location = new Point(-30000, -30000);
                    dialog.Show(form);
                    var destination = Find<TextBox>(dialog, "txtDestination");
                    var create = Find<RoundedButton>(dialog, "btnCreate");
                    await UntilAsync(() => create.Enabled && destination.TextLength > 0);
                    Assert.Equal(0, destination.SelectionLength);
                    string suggestedName = destination.Text[..^dialog.Options.Extension.Length];
                    dialog.Scale(new SizeF(scale, scale));
                    dialog.PerformLayout();
                    var format = Find<ComboBox>(dialog, "cmbFormat");
                    var method = Find<ComboBox>(dialog, "cmbMethod");
                    var level = Find<TrackBar>(dialog, "trkLevel");
                    Assert.Equal(ThemeManager.Text, destination.ForeColor);
                    Assert.Equal(ThemeManager.Window, destination.BackColor);
                    foreach (ArchiveCreationFormat value in Enum.GetValues<ArchiveCreationFormat>())
                    {
                        format.SelectedIndex = (int)value;
                        Assert.Equal(ArchiveCreationOptions.Methods(value), method.Items.Cast<ArchiveCompressionMethod>());
                        foreach (ArchiveCompressionMethod codec in ArchiveCreationOptions.Methods(value))
                        {
                            method.SelectedItem = codec;
                            Assert.EndsWith(dialog.Options.Extension, destination.Text);
                            Assert.Equal(suggestedName + dialog.Options.Extension, destination.Text);
                            Assert.Equal(dialog.Options.UsesLevel, level.Enabled);
                        }
                    }
                    format.SelectedIndex = (int)ArchiveCreationFormat.SevenZip;
                    method.SelectedItem = ArchiveCompressionMethod.LZMA2;
                    level.Value = 8;
                    var scroll = Find<Panel>(dialog, "pnlScroll");
                    foreach (string name in new[] { "btnCreate", "btnCancel" })
                    {
                        Control button = dialog.Controls.Find(name, true).Single();
                        Assert.True(dialog.ClientRectangle.Contains(dialog.RectangleToClient(
                            button.RectangleToScreen(button.ClientRectangle))), $"The fixed footer clips {name}.");
                    }
                    foreach (Control control in Descendants(dialog).Where(control => control.Visible
                        && control is RoundedButton or TextBox or Label or ComboBox or TrackBar))
                    {
                        if (scroll.Contains(control)) scroll.ScrollControlIntoView(control);
                        Rectangle bounds = dialog.RectangleToClient(control.RectangleToScreen(control.ClientRectangle));
                        Assert.True(dialog.ClientRectangle.Contains(bounds), $"{control.Name}: {bounds}, client {dialog.ClientRectangle}");
                        if (control is RoundedButton)
                            Assert.True(control.Width >= TextRenderer.MeasureText(control.Text, control.Font).Width,
                                $"Clipped text: {control.Text}");
                        if (control is Label label)
                            Assert.True(label.Width >= label.GetPreferredSize(Size.Empty).Width,
                                $"Clipped label: {label.Text}, actual {label.Size}, preferred {label.GetPreferredSize(Size.Empty)}");
                    }
                    string? captures = Environment.GetEnvironmentVariable("MULTIEXPLORER_UI_CAPTURE_DIR");
                    if ((scale == 1 || scale == 2.5f) && !string.IsNullOrEmpty(captures))
                    {
                        Directory.CreateDirectory(captures);
                        using var bitmap = new Bitmap(dialog.Width, dialog.Height);
                        dialog.DrawToBitmap(bitmap, new Rectangle(Point.Empty, dialog.Size));
                        bitmap.Save(Path.Combine(captures, $"archive-create-{(dark ? "dark" : "light")}-{(int)(scale * 100)}.png"));
                    }
                    string expectedDestination = destination.Text;
                    create.PerformClick();
                    await UntilAsync(() => dialog.CreatedArchivePath is not null);
                    Assert.Equal(new ArchiveCreationOptions(ArchiveCreationFormat.SevenZip, ArchiveCompressionMethod.LZMA2, 8), writer.Options);
                    Assert.Equal([source], writer.Sources);
                    Assert.Equal(expectedDestination, dialog.CreatedArchivePath);
                }
                finally { ThemeManager.SetCurrent(previous); }
            });
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BusyDialogKeepsLabelsAndDestinationReadableWhileLockingInputs(bool dark)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.CreateBusy.");
        string source = Path.Combine(folder.FullName, "report.txt");
        await File.WriteAllTextAsync(source, "report");
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                ApplicationTheme previous = ThemeManager.Current;
                try
                {
                    ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                    var writer = new RecordingWriter { WaitForCancellation = true };
                    using var dialog = new ArchiveCreateDialog([source], writer);
                    dialog.Show(form);
                    var create = Find<RoundedButton>(dialog, "btnCreate");
                    var destination = Find<TextBox>(dialog, "txtDestination");
                    await UntilAsync(() => create.Enabled && destination.TextLength > 0);
                    create.PerformClick();
                    await UntilAsync(() => writer.Started);
                    Assert.True(destination.Enabled);
                    Assert.True(destination.ReadOnly);
                    Assert.Equal(ThemeManager.Text, destination.ForeColor);
                    Assert.Equal(ThemeManager.Window, destination.BackColor);
                    foreach (Label label in Descendants(dialog).OfType<Label>())
                    {
                        Assert.True(label.Enabled, $"Disabled label: {label.Text}");
                        Assert.Equal(ThemeManager.Text, label.ForeColor);
                    }
                    foreach (string name in new[] { "btnBrowse", "btnCreate", "cmbFormat", "cmbMethod", "trkLevel" })
                        Assert.False(dialog.Controls.Find(name, true).Single().Enabled, $"Input still editable: {name}");
                    var cancel = Find<RoundedButton>(dialog, "btnCancel");
                    Assert.True(cancel.Enabled);
                    string? captures = Environment.GetEnvironmentVariable("MULTIEXPLORER_UI_CAPTURE_DIR");
                    if (!string.IsNullOrEmpty(captures))
                    {
                        Directory.CreateDirectory(captures);
                        using var bitmap = new Bitmap(dialog.Width, dialog.Height);
                        dialog.DrawToBitmap(bitmap, new Rectangle(Point.Empty, dialog.Size));
                        bitmap.Save(Path.Combine(captures, dark ? "archive-busy-dark.png" : "archive-busy-light.png"));
                    }
                    cancel.PerformClick();
                    await UntilAsync(() => writer.Cancelled && dialog.IsDisposed);
                }
                finally { ThemeManager.SetCurrent(previous); }
            });
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdditionalOptionsCompressionCanCancelThroughButtonOrWindowClose(bool closeWindow)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.CreateCancel.");
        string source = Path.Combine(folder.FullName, "input.txt");
        await File.WriteAllTextAsync(source, "input");
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                var writer = new RecordingWriter { WaitForCancellation = true };
                using var dialog = new ArchiveCreateDialog([source], writer, ArchiveCreationFormat.Tar);
                dialog.Show(form);
                var create = Find<RoundedButton>(dialog, "btnCreate");
                await UntilAsync(() => create.Enabled && Find<TextBox>(dialog, "txtDestination").TextLength > 0);
                create.PerformClick();
                await UntilAsync(() => writer.Started);
                Assert.False(Find<RoundedButton>(dialog, "btnCreate").Enabled);
                Assert.Equal(ArchiveCreationOptions.Default(ArchiveCreationFormat.Tar), writer.Options);
                if (closeWindow) dialog.Close();
                else Find<RoundedButton>(dialog, "btnCancel").PerformClick();
                await UntilAsync(() => writer.Cancelled);
                Assert.Null(dialog.CreatedArchivePath);
            });
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void NativeMenuContainsOneCompressSubmenuWithAllFourActions()
    {
        IntPtr menu = NativeMethods.CreatePopupMenu();
        try
        {
            NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING, 1, "Open");
            NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING, 2, "Compress to...");
            ArchiveCompressionMenu.AddTo(menu);
            ArchiveCompressionMenu.AddTo(menu);
            ShellContextMenu.OrderCommonFileCommands(menu);
            Assert.Equal(2, NativeMethods.GetMenuItemCount(menu));
            IntPtr submenu = NativeMethods.GetSubMenu(menu, 1);
            Assert.NotEqual(IntPtr.Zero, submenu);
            string[] expected = ["ZIP File", "7z File", "TAR File", "Additional options…"];
            Assert.Equal(4, NativeMethods.GetMenuItemCount(submenu));
            for (int index = 0; index < expected.Length; index++)
            {
                var label = new StringBuilder(128);
                NativeMethods.GetMenuString(submenu, (uint)index, label, label.Capacity, NativeMethods.MF_BYPOSITION);
                Assert.Equal(expected[index], label.ToString());
                Assert.True(ArchiveCompressionMenu.TryResolve(ArchiveCompressionMenu.ZipCommand + (uint)index, out var format, out bool options));
                Assert.Equal(index == 3, options);
                Assert.Equal(index == 3 ? ArchiveCreationFormat.Zip : (ArchiveCreationFormat)index, format);
            }
        }
        finally { NativeMethods.DestroyMenu(menu); }
    }

    private static T Find<T>(Control parent, string name) where T : Control => (T)parent.Controls.Find(name, true).Single();
    private static IEnumerable<Control> Descendants(Control root) => root.Controls.Cast<Control>()
        .SelectMany(child => new[] { child }.Concat(Descendants(child)));
    private static async Task UntilAsync(Func<bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!predicate()) await Task.Delay(20, timeout.Token);
    }

    private sealed class RecordingWriter : IArchiveCreationService
    {
        internal bool WaitForCancellation { get; init; }
        internal bool Started { get; private set; }
        internal bool Cancelled { get; private set; }
        internal ArchiveCreationOptions? Options { get; private set; }
        internal IReadOnlyList<string>? Sources { get; private set; }
        internal IProgress<ArchiveCreationProgress>? Progress { get; private set; }
        public async Task<OperationErrorAggregator?> CreateAsync(IReadOnlyList<string> sources, string destination, ArchiveCreationOptions options,
            bool overwrite, IProgress<ArchiveCreationProgress>? progress, CancellationToken cancellationToken)
        {
            Options = options;
            Sources = sources;
            Progress = progress;
            Started = true;
            if (!WaitForCancellation) return null;
            try { await Task.Delay(Timeout.Infinite, cancellationToken); }
            catch (OperationCanceledException) { Cancelled = true; throw; }
            return null;
        }
    }
}
