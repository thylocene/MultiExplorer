using System.Collections.Concurrent;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class ArchiveExtractCommandProgressTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task ExtractCommandsShowTheSharedProgressWindowAndPreserveSelectionScope(bool all, bool nested)
    {
        await ArchiveDragDropTests.WithArchiveAsync(async (root, archive) =>
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                var updates = new ConcurrentQueue<ArchiveDropUpdate>();
                using var view = new ArchiveBrowserControl(archive, createExtractionUpdates: () => new Observer(updates));
                owner.Controls.Add(view);
                await view.LoadArchiveAsync();
                if (nested) Assert.True(view.TryNavigateDisplayPath(archive + "\\nested"));
                ArchiveDragDropTests.Select(view, nested ? ["a.txt", "sub"] : ["one.txt"]);
                string destination = Path.Combine(root, "new-destination");
                Task extracting = view.ExtractFilesAsync(destination, all, overwrite: false);
                var progress = Assert.Single(Application.OpenForms.OfType<ArchiveExtractionProgressForm>()
                    .Where(form => ReferenceEquals(form.Owner, owner)));
                Assert.True(progress.Visible);
                Assert.True(owner.Enabled);
                Assert.Contains(destination, progress.Controls.Find("lblDestination", true).Single().Text);
                await extracting;
                Assert.False(view.IsBusy);
                Assert.True(updates.Last().Finished);
                if (all)
                {
                    Assert.Equal(4, Directory.GetFiles(destination, "*", SearchOption.AllDirectories).Length);
                    Assert.Equal("nested-b", await File.ReadAllTextAsync(Path.Combine(destination, "nested", "sub", "b.txt")));
                }
                else if (nested)
                {
                    Assert.Equal("nested-a", await File.ReadAllTextAsync(Path.Combine(destination, "a.txt")));
                    Assert.Equal("nested-b", await File.ReadAllTextAsync(Path.Combine(destination, "sub", "b.txt")));
                    Assert.False(Directory.Exists(Path.Combine(destination, "nested")));
                }
                else
                {
                    Assert.Equal("first", await File.ReadAllTextAsync(Path.Combine(destination, "one.txt")));
                    Assert.Single(Directory.GetFiles(destination));
                }
                progress.Complete("Extraction checked.", closeImmediately: true);
            }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExtractCommandsKeepTheDestinationDialogOverwriteChoice(bool overwrite)
    {
        await ArchiveDragDropTests.WithArchiveAsync(async (root, archive) =>
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                using var view = new ArchiveBrowserControl(archive,
                    confirmDropOverwrite: (_, _) => throw new InvalidOperationException("Do not ask for a second overwrite decision."));
                owner.Controls.Add(view);
                await view.LoadArchiveAsync();
                ArchiveDragDropTests.Select(view, "one.txt");
                string destination = Directory.CreateDirectory(Path.Combine(root, "destination")).FullName;
                await File.WriteAllTextAsync(Path.Combine(destination, "one.txt"), "keep existing");
                await view.ExtractFilesAsync(destination, all: false, overwrite);
                Assert.Equal(overwrite ? "first" : "keep existing", await File.ReadAllTextAsync(Path.Combine(destination, "one.txt")));
            }));
    }

    [Fact]
    public async Task ExtractAllCanBeCancelledFromTheSharedProgressWindow()
    {
        await ArchiveDragDropTests.WithArchiveAsync(async (root, archive) =>
        {
            using (var zip = System.IO.Compression.ZipFile.Open(archive, System.IO.Compression.ZipArchiveMode.Update))
            {
                await using Stream entry = zip.CreateEntry("large.bin", System.IO.Compression.CompressionLevel.NoCompression).Open();
                await entry.WriteAsync(new byte[16 * 1024 * 1024]);
            }
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                var updates = new ConcurrentQueue<ArchiveDropUpdate>();
                using var view = new ArchiveBrowserControl(archive, createExtractionUpdates: () => new Observer(updates));
                owner.Controls.Add(view);
                await view.LoadArchiveAsync();
                string destination = Path.Combine(root, "cancelled");
                Task extracting = view.ExtractFilesAsync(destination, all: true, overwrite: false);
                var progress = Assert.Single(Application.OpenForms.OfType<ArchiveExtractionProgressForm>()
                    .Where(form => ReferenceEquals(form.Owner, owner)));
                ((RoundedButton)progress.Controls.Find("btnCancel", true).Single()).PerformClick();
                await extracting;
                Assert.False(view.IsBusy);
                Assert.True(updates.Last().Finished);
                Assert.Contains("cancelled", view.Controls.Find("lblStatus", true).Single().Text, StringComparison.OrdinalIgnoreCase);
                progress.Complete("Cancellation checked.", closeImmediately: true);
            });
        });
    }

    private sealed class Observer(ConcurrentQueue<ArchiveDropUpdate> updates) : IProgress<ArchiveDropUpdate>
    {
        public void Report(ArchiveDropUpdate value) => updates.Enqueue(value);
    }
}
