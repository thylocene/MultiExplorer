using System.Text;

namespace MultiExplorer.Tests;

public sealed class ArchiveCreationProgressTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("MultiExplorer.CompressionProgress.").FullName;

    [Theory]
    [InlineData((int)ArchiveCreationFormat.Zip)]
    [InlineData((int)ArchiveCreationFormat.SevenZip)]
    [InlineData((int)ArchiveCreationFormat.Tar)]
    public async Task RealCompressionReportsCurrentItemsAndProgressWithoutChangingContents(int formatValue)
    {
        var options = ArchiveCreationOptions.Default((ArchiveCreationFormat)formatValue);
        string source = Path.Combine(_root, "文書 café.txt");
        byte[] content = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Archive progress — 文書\n", 10000)));
        await File.WriteAllBytesAsync(source, content);
        string archive = Path.Combine(_root, "output" + options.Extension);
        var updates = new List<ArchiveCreationProgress>();
        await new ArchiveCreationService().CreateAsync([source], archive, options, false,
            new InlineProgress(updates.Add), CancellationToken.None);
        Assert.Contains(updates, update => update.CurrentItem?.Contains("文書 café.txt", StringComparison.Ordinal) == true);
        Assert.Contains(updates, update => update.Percentage is >= 0 and <= 100);
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(archive, CancellationToken.None);
        string destination = Path.Combine(_root, "extracted");
        await catalog.ExtractAsync(destination, "", null, false, null, CancellationToken.None);
        Assert.Equal(content, await File.ReadAllBytesAsync(Path.Combine(destination, Path.GetFileName(source))));
        Assert.Equal(content, await File.ReadAllBytesAsync(source));
    }

    [Fact]
    public async Task TarReportsEveryCurrentItemEvenWhenThePreviousFileWasSmall()
    {
        string first = Path.Combine(_root, "small-first.txt");
        string second = Path.Combine(_root, "large-second.bin");
        await File.WriteAllTextAsync(first, "small");
        await File.WriteAllBytesAsync(second, new byte[256 * 1024]);
        var starts = new List<string>();
        await new ArchiveCreationService().CreateAsync([first, second], Path.Combine(_root, "output.tar"),
            ArchiveCreationOptions.Default(ArchiveCreationFormat.Tar), false, new InlineProgress(update =>
            {
                if (update.CurrentItem is { } item) starts.Add(item);
            }), CancellationToken.None);
        Assert.Equal(["small-first.txt", "large-second.bin"], starts);
    }

    [Fact]
    public async Task ProgressReaderHandlesCarriageReturnsUnicodeAndAnUnterminatedFinalUpdate()
    {
        using var reader = new StringReader("7-Zip writer banner\r\n  0%\r+ 文書 café.txt\n 42% 1 + folder/large.bin\r 99%");
        var updates = new List<ArchiveCreationProgress>();
        await ArchiveCreationProgressReader.ReadAsync(reader, new InlineProgress(updates.Add), CancellationToken.None);
        Assert.Contains(updates, update => update.Percentage == 0);
        Assert.Equal(99, updates[^1].Percentage);
        Assert.Equal("folder/large.bin", updates[^1].CurrentItem);
        Assert.DoesNotContain(updates, update => update.Message.Contains("banner", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData((int)ArchiveCreationFormat.Zip)]
    [InlineData((int)ArchiveCreationFormat.SevenZip)]
    [InlineData((int)ArchiveCreationFormat.Tar)]
    public async Task CancellingFromRealWriterProgressKeepsSourcesAndRemovesIncompleteOutput(int formatValue)
    {
        string source = Path.Combine(_root, "source.txt");
        await File.WriteAllTextAsync(source, new string('x', 1024 * 1024));
        var options = ArchiveCreationOptions.Default((ArchiveCreationFormat)formatValue);
        string archive = Path.Combine(_root, "cancelled" + options.Extension);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var progress = new InlineProgress(update =>
        {
            if (update.Percentage.HasValue) cancellation.Cancel();
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ArchiveCreationService().CreateAsync(
            [source], archive, options, false, progress, cancellation.Token));
        Assert.True(File.Exists(source));
        Assert.False(File.Exists(archive));
        Assert.Empty(Directory.GetFiles(_root, ".MultiExplorer-*.tmp"));
    }

    private sealed class InlineProgress(Action<ArchiveCreationProgress> report) : IProgress<ArchiveCreationProgress>
    {
        public void Report(ArchiveCreationProgress value) => report(value);
    }

    public void Dispose()
    {
        Assert.StartsWith(Path.GetTempPath(), Path.GetFullPath(_root), StringComparison.OrdinalIgnoreCase);
        Directory.Delete(_root, recursive: true);
    }
}
