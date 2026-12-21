using System.IO.Compression;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class ArchiveContextExtractionTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("MultiExplorer.ContextExtraction.").FullName;

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ExtractAllPreservesSourceAndHonoursReplacementAndCompletionChoices(bool overwrite, bool showFolder)
    {
        string archive = CreateZip();
        byte[] original = await File.ReadAllBytesAsync(archive);
        string destination = Path.Combine(_root, "output");
        Directory.CreateDirectory(destination);
        await File.WriteAllTextAsync(Path.Combine(destination, "existing.txt"), "keep me");
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            string? opened = null;
            var command = new ArchiveExtractionCommand(owner, folder => opened = folder,
                chooseDestination: dialog =>
                {
                    Assert.Equal(Path.Combine(_root, "sample"), dialog.Destination);
                    Assert.True(dialog.ShowExtractedFolder);
                    ((TextBox)dialog.Controls.Find("txtDestination", true).Single()).Text = destination;
                    ((CheckBox)dialog.Controls.Find("chkOverwrite", true).Single()).Checked = overwrite;
                    ((CheckBox)dialog.Controls.Find("chkShowExtracted", true).Single()).Checked = showFolder;
                    return DialogResult.OK;
                });
            await command.ExecuteAsync(archive);
            Assert.Equal(showFolder ? destination : null, opened);
            Assert.Equal(overwrite ? "archive version" : "keep me",
                await File.ReadAllTextAsync(Path.Combine(destination, "existing.txt")));
            Assert.Equal("new file", await File.ReadAllTextAsync(Path.Combine(destination, "nested", "new.txt")));
            Assert.Empty(Directory.GetFiles(destination, ".multiexplorer-*.tmp", SearchOption.AllDirectories));
            CloseProgressWindows();
        });
        Assert.Equal(original, await File.ReadAllBytesAsync(archive));
    }

    [Fact]
    public async Task CancellingTheDestinationDialogDoesNotStartExtraction()
    {
        string archive = CreateZip();
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            var command = new ArchiveExtractionCommand(owner, _ => Assert.Fail("No folder should be opened."),
                chooseDestination: _ => DialogResult.Cancel);
            await command.ExecuteAsync(archive);
            Assert.False(Directory.Exists(Path.Combine(_root, "sample")));
            Assert.Empty(Application.OpenForms.OfType<ArchiveExtractionProgressForm>());
        });
    }

    [Theory]
    [InlineData("extract", "sample.zip", 1, true)]
    [InlineData("EXTRACT", "sample.ZIP", 1, true)]
    [InlineData("open", "sample.zip", 1, false)]
    [InlineData("7zip.extract", "sample.zip", 1, false)]
    [InlineData("extract", "sample.tar", 1, false)]
    [InlineData("extract", "sample.zip", 2, false)]
    [InlineData("extract", "sample.zip", 0, false)]
    public void ShellRoutingOnlyHandlesTheSingleZipExtractionVerb(string verb, string file, int count, bool expected)
    {
        string[] paths = Enumerable.Range(0, count).Select(_ => Path.Combine(_root, file)).ToArray();
        Assert.Equal(expected, ArchiveExtractionCommand.CanHandle(verb, paths));
    }

    [Fact]
    public async Task PaneCanonicalCommandShowsTheSharedThemedDialogAndExtractsWithoutOpeningTheArchiveView()
    {
        string archive = CreateZip();
        string destination = Path.Combine(_root, "from-menu");
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(ApplicationTheme.Dark);
                using var pane = new PanelView();
                owner.Controls.Add(pane);
                var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                pane.ArchiveExtractionObserverFactory = () => new Observer(update =>
                {
                    if (update.Finished) completed.TrySetResult();
                });
                ArchiveExtractDialog? shown = null;
                using var choose = new System.Windows.Forms.Timer { Interval = 20 };
                choose.Tick += (_, _) =>
                {
                    if (Application.OpenForms.OfType<ArchiveExtractDialog>().FirstOrDefault() is not { } dialog) return;
                    shown = dialog;
                    choose.Stop();
                    ((TextBox)dialog.Controls.Find("txtDestination", true).Single()).Text = destination;
                    ((CheckBox)dialog.Controls.Find("chkShowExtracted", true).Single()).Checked = false;
                    ((RoundedButton)dialog.Controls.Find("btnExtract", true).Single()).PerformClick();
                };
                choose.Start();
                Assert.True(pane.TryRequestArchiveExtraction("extract", [archive]));
                await completed.Task.WaitAsync(TimeSpan.FromSeconds(15));
                Assert.NotNull(shown);
                Assert.True(shown.BackColor.GetBrightness() < .4F);
                Assert.False(pane.IsBrowsingArchive);
                Assert.Equal("new file", await File.ReadAllTextAsync(Path.Combine(destination, "nested", "new.txt")));
                CloseProgressWindows();
            }
            finally { ThemeManager.SetCurrent(previous); }
        });
    }

    [Theory]
    [InlineData(1F, false)]
    [InlineData(1.5F, false)]
    [InlineData(2F, false)]
    [InlineData(2.5F, false)]
    [InlineData(1F, true)]
    [InlineData(1.5F, true)]
    [InlineData(2F, true)]
    [InlineData(2.5F, true)]
    public Task DestinationAndCompletionControlsRemainVisibleAcrossDpiScales(float scale, bool dark) =>
        PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
            ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
            using var dialog = new ArchiveExtractDialog(Path.Combine(_root, "output"), showCompletionOption: true);
            dialog.Show(owner);
            dialog.Scale(new SizeF(scale, scale));
            dialog.PerformLayout();
            Rectangle client = dialog.RectangleToScreen(dialog.ClientRectangle);
            foreach (string name in new[] { "txtDestination", "chkOverwrite", "chkShowExtracted", "btnBrowse", "btnExtract", "btnCancel" })
            {
                Control control = dialog.Controls.Find(name, true).Single();
                Assert.True(control.Visible, name);
                Assert.True(client.Contains(control.RectangleToScreen(control.ClientRectangle)), name);
            }
            if (Environment.GetEnvironmentVariable("MULTIEXPLORER_CONTEXT_EXTRACT_CAPTURE") is { Length: > 0 } capture)
            {
                Directory.CreateDirectory(capture);
                using var bitmap = new Bitmap(dialog.Width, dialog.Height);
                dialog.DrawToBitmap(bitmap, new(Point.Empty, bitmap.Size));
                bitmap.Save(Path.Combine(capture, $"extract-{(dark ? "dark" : "light")}-{scale}.png"));
            }
            }
            finally { ThemeManager.SetCurrent(previous); }
            return Task.CompletedTask;
        });

    private string CreateZip()
    {
        string path = Path.Combine(_root, "sample.zip");
        using ZipArchive archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(archive.CreateEntry("existing.txt").Open())) writer.Write("archive version");
        using (var writer = new StreamWriter(archive.CreateEntry("nested/new.txt").Open())) writer.Write("new file");
        return path;
    }

    private static void CloseProgressWindows()
    {
        foreach (ArchiveExtractionProgressForm progress in Application.OpenForms.OfType<ArchiveExtractionProgressForm>().ToArray())
            progress.Complete("Extraction checked.", closeImmediately: true);
    }

    private sealed class Observer(Action<ArchiveDropUpdate> report) : IProgress<ArchiveDropUpdate>
    {
        public void Report(ArchiveDropUpdate value) => report(value);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
