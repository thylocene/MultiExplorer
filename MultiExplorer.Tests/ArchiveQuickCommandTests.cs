using System.Reflection;
using System.Text.RegularExpressions;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class ArchiveQuickCommandTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("MultiExplorer.QuickArchive.").FullName;
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData((int)ArchiveCreationFormat.Zip, true)]
    [InlineData((int)ArchiveCreationFormat.Zip, false)]
    [InlineData((int)ArchiveCreationFormat.SevenZip, true)]
    [InlineData((int)ArchiveCreationFormat.SevenZip, false)]
    [InlineData((int)ArchiveCreationFormat.Tar, true)]
    [InlineData((int)ArchiveCreationFormat.Tar, false)]
    public async Task QuickCommandShowsModelessProgressAndKeepsCapturedFolderAndPreferences(int value, bool appendDateTime)
    {
        var format = (ArchiveCreationFormat)value;
        string sourceFolder = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        string currentFolder = Directory.CreateDirectory(Path.Combine(_root, "current")).FullName;
        string rememberedFolder = Path.Combine(_root, "remembered");
        string source = Path.Combine(sourceFolder, "report.txt");
        await File.WriteAllTextAsync(source, "archive contents");
        string extension = ArchiveCreationOptions.Default(format).Extension;
        string existing = Path.Combine(currentFolder, "source" + extension);
        await File.WriteAllTextAsync(existing, "keep existing");
        Directory.CreateDirectory(Path.Combine(currentFolder, "source (2)" + extension));
        string? expected = null;
        var settings = new AppSettings
        {
            ArchiveLastOutputFolder = rememberedFolder, ArchiveAppendDateTime = appendDateTime,
        };
        int saves = 0;
        var preferences = new ArchiveCreationPreferences(settings, _ => saves++);
        var writer = new ControlledWriter();
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            using var pane = new PanelView(preferences, writer) { Dock = DockStyle.Fill };
            owner.Controls.Add(pane);
            // Keep this focused on command handling, without starting Shell browsers.
            typeof(PanelView).GetMethod("AddHostInternal", PrivateInstance)!.Invoke(pane, [currentFolder]);
            typeof(PanelView).GetField("_active", PrivateInstance)!.SetValue(pane, 0);
            var status = (ToolStripStatusLabel)typeof(PanelView).GetField("_itemCountLabel", PrivateInstance)!.GetValue(pane)!;
            Assert.True(pane.RequestCreateArchive([source], format, additionalOptions: false, currentFolder));
            await UntilAsync(() => writer.Started);
            try
            {
                Assert.DoesNotContain(Application.OpenForms.Cast<Form>(), form => form is ArchiveCreateDialog);
                var window = Assert.Single(Application.OpenForms.OfType<ArchiveExtractionProgressForm>()
                    .Where(form => form.Owner is null));
                Assert.True(window.ShowInTaskbar);
                Assert.True(window.MinimizeBox);
                Assert.True(window.Visible);
                Assert.Equal("Creating archive", window.Text);
                Assert.Contains(writer.Destination!, window.Controls.Find("lblDestination", true).Single().Text);
                await UntilAsync(() => window.Controls.Find("lblCounts", true).Single().Text == "42% complete");
                Assert.Contains("report.txt", window.Controls.Find("lblCurrent", true).Single().Text);
                Assert.True(owner.Enabled);
                Assert.True(status.IsLink);
                Assert.Contains("Click to cancel", status.Text);
                Assert.NotNull(writer.Destination);
                Assert.Equal(currentFolder, Path.GetDirectoryName(writer.Destination));
                string namePattern = appendDateTime ? "source-[0-9]{8}-[0-9]{6}" : @"source \(3\)";
                Assert.Matches("^" + namePattern + Regex.Escape(extension) + "$", Path.GetFileName(writer.Destination));
                expected = writer.Destination;
                Assert.Equal(ArchiveCreationOptions.Default(format), writer.Options);
                Assert.False(writer.Overwrite);
                Assert.Equal(rememberedFolder, settings.ArchiveLastOutputFolder);
                Assert.Equal(0, saves);
            }
            finally { writer.Continue(); }
            await UntilAsync(() => writer.Completed && !status.IsLink);
            Assert.Null(writer.Failure);
            Assert.DoesNotContain(Application.OpenForms.Cast<Form>(), form => form is ArchiveCreateDialog);
        });
        Assert.Equal(rememberedFolder, settings.ArchiveLastOutputFolder);
        Assert.Equal(0, saves);
        Assert.False(Directory.Exists(rememberedFolder));
        Assert.Equal("keep existing", await File.ReadAllTextAsync(existing));
        Assert.NotNull(expected);
        ArchiveCatalog archive = await ArchiveCatalog.LoadAsync(expected, CancellationToken.None);
        Assert.Equal(["report.txt"], archive.GetChildren("").Select(entry => entry.Name));
        string extracted = Path.Combine(_root, "extracted");
        await archive.ExtractAsync(extracted, "", null, false, null, CancellationToken.None);
        Assert.Equal("archive contents", await File.ReadAllTextAsync(Path.Combine(extracted, "report.txt")));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task QuickCommandCanCancelFromStatusPaneDisposalProgressButtonOrClose(int cancelAction)
    {
        string source = Path.Combine(_root, "source.txt");
        await File.WriteAllTextAsync(source, "keep");
        var settings = new AppSettings { ArchiveLastOutputFolder = Path.Combine(_root, "remembered") };
        int saves = 0;
        var writer = new ControlledWriter();
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            using var pane = new PanelView(new(settings, _ => saves++), writer);
            owner.Controls.Add(pane);
            var status = (ToolStripStatusLabel)typeof(PanelView).GetField("_itemCountLabel", PrivateInstance)!.GetValue(pane)!;
            pane.RequestCreateArchive([source], ArchiveCreationFormat.Zip, additionalOptions: false);
            await UntilAsync(() => writer.Started);
            Assert.NotNull(writer.Destination);
            Assert.Equal(_root, Path.GetDirectoryName(writer.Destination));
            Assert.Matches("^" + Regex.Escape(Path.GetFileName(_root)) + "-[0-9]{8}-[0-9]{6}\\.zip$",
                Path.GetFileName(writer.Destination));
            var window = Assert.Single(Application.OpenForms.OfType<ArchiveExtractionProgressForm>()
                .Where(form => form.Owner is null));
            switch (cancelAction)
            {
                case 0: status.PerformClick(); break;
                case 1: pane.Dispose(); break;
                case 2: ((RoundedButton)window.Controls.Find("btnCancel", true).Single()).PerformClick(); break;
                case 3: window.Close(); break;
            }
            await UntilAsync(() => writer.Completed && (cancelAction == 1 || !status.IsLink));
            Assert.IsAssignableFrom<OperationCanceledException>(writer.Failure);
            Assert.False(File.Exists(writer.Destination));
            Assert.Equal(0, saves);
        });
    }

    private sealed class ControlledWriter : IArchiveCreationService
    {
        private readonly TaskCompletionSource _continue = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Started { get; private set; }
        internal bool Completed { get; private set; }
        internal string? Destination { get; private set; }
        internal ArchiveCreationOptions? Options { get; private set; }
        internal bool Overwrite { get; private set; }
        internal Exception? Failure { get; private set; }
        internal void Continue() => _continue.TrySetResult();

        public async Task<OperationErrorAggregator?> CreateAsync(IReadOnlyList<string> sources, string destination, ArchiveCreationOptions options,
            bool overwrite, IProgress<ArchiveCreationProgress>? progress, CancellationToken cancellationToken)
        {
            Destination = destination;
            Options = options;
            Overwrite = overwrite;
            progress?.Report(new("Compressing: report.txt", 42, "report.txt"));
            Started = true;
            try
            {
                await _continue.Task.WaitAsync(cancellationToken);
                return await new ArchiveCreationService().CreateAsync(sources, destination, options, overwrite, progress, cancellationToken);
            }
            catch (Exception ex) { Failure = ex; throw; }
            finally { Completed = true; }
        }
    }

    private static async Task UntilAsync(Func<bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!predicate()) await Task.Delay(20, timeout.Token);
    }

    public void Dispose()
    {
        Assert.StartsWith(Path.GetTempPath(), Path.GetFullPath(_root), StringComparison.OrdinalIgnoreCase);
        Directory.Delete(_root, recursive: true);
    }
}
