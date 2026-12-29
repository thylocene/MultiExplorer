using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class ArchiveLoadingTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("MultiExplorer.ArchiveLoading.");

    [Theory]
    [InlineData((int)ArchiveCompressionMethod.BZip2)]
    [InlineData((int)ArchiveCompressionMethod.XZ)]
    public async Task NativeCompressedTarReportsProgressAndPreservesSelectedExtraction(int method)
    {
        string archive = await CreateTarAsync((ArchiveCompressionMethod)method);
        var updates = new List<ArchiveLoadingProgress>();
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(archive, CancellationToken.None,
            progress: new InlineProgress(updates.Add));
        Assert.Equal(["first.txt", "second.txt"], catalog.GetChildren("").Select(item => item.Name));
        Assert.Contains(updates, update => update.EntriesRead > 0 && update.CurrentItem is not null);
        Assert.Equal(100, updates[^1].Percentage);
        Assert.Equal(2, updates[^1].EntriesRead);
        string extracted = Path.Combine(_root.FullName, "extracted");
        await catalog.ExtractAsync(extracted, "", ["first.txt"], false, null, CancellationToken.None);
        Assert.Equal(new string('a', 256 * 1024), await File.ReadAllTextAsync(Path.Combine(extracted, "first.txt")));
        Assert.False(File.Exists(Path.Combine(extracted, "second.txt")));
        File.Move(archive, archive + ".moved");
    }

    [Fact]
    public async Task NativeDecoderRejectsADamagedBZip2Trailer()
    {
        string archive = await CreateTarAsync(ArchiveCompressionMethod.BZip2);
        byte[] bytes = await File.ReadAllBytesAsync(archive);
        bytes[^3] ^= 0x80;
        await File.WriteAllBytesAsync(archive, bytes);
        await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveCatalog.LoadAsync(archive, CancellationToken.None));
        File.Move(archive, archive + ".moved");
    }

    [Theory]
    [InlineData((int)ArchiveCompressionMethod.Gzip)]
    [InlineData((int)ArchiveCompressionMethod.BZip2)]
    [InlineData((int)ArchiveCompressionMethod.XZ)]
    [InlineData((int)ArchiveCompressionMethod.Zstandard)]
    public async Task OneByteEntriesDoNotMisalignListingOrLaterExtraction(int method)
    {
        string one = Path.Combine(_root.FullName, "one.txt");
        string after = Path.Combine(_root.FullName, "after.txt");
        await File.WriteAllTextAsync(one, "x");
        await File.WriteAllTextAsync(after, "after the one-byte entry");
        var options = new ArchiveCreationOptions(ArchiveCreationFormat.Tar, (ArchiveCompressionMethod)method, 1);
        string archive = Path.Combine(_root.FullName, "one-byte" + options.Extension);
        await new ArchiveCreationService().CreateAsync([one, after], archive, options, false, null, CancellationToken.None);
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(archive, CancellationToken.None);
        Assert.Equal(["after.txt", "one.txt"], catalog.GetChildren("").Select(item => item.Name));
        string extracted = Path.Combine(_root.FullName, "later");
        await catalog.ExtractAsync(extracted, "", ["after.txt"], false, null, CancellationToken.None);
        Assert.Equal("after the one-byte entry", await File.ReadAllTextAsync(Path.Combine(extracted, "after.txt")));
        string skipped = Path.Combine(_root.FullName, "skip-existing");
        Directory.CreateDirectory(skipped);
        await File.WriteAllTextAsync(Path.Combine(skipped, "one.txt"), "keep");
        await catalog.ExtractAsync(skipped, "", null, false, null, CancellationToken.None);
        Assert.Equal("keep", await File.ReadAllTextAsync(Path.Combine(skipped, "one.txt")));
        Assert.Equal("after the one-byte entry", await File.ReadAllTextAsync(Path.Combine(skipped, "after.txt")));
    }

    [Fact]
    public async Task CancellingNativeReadingStopsTheDecoderAndReleasesTheArchive()
    {
        string archive = await CreateTarAsync(ArchiveCompressionMethod.BZip2);
        using var cancellation = new CancellationTokenSource();
        await using var decoder = new NativeTarReadStream(archive, "bzip2", null, cancellation.Token);
        int processId = ((Process)typeof(NativeTarReadStream).GetField("_process",
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(decoder)!).Id;
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await decoder.ReadExactlyAsync(new byte[4096], cancellation.Token));
        await decoder.DisposeAsync();
        Assert.False(IsRunning(processId));
        File.Move(archive, archive + ".moved");
    }

    [Fact]
    public async Task CancelIsAvailableWhileTheArchiveIndexIsLoading()
    {
        string archive = Path.Combine(_root.FullName, "sample.zip");
        using (ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            zip.CreateEntry("file.txt");
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            using var view = new ArchiveBrowserControl(archive) { Dock = DockStyle.Fill };
            owner.Controls.Add(view);
            Task loading = view.LoadArchiveAsync();
            var cancel = (RoundedButton)view.Controls.Find("btnCancel", true).Single();
            var progress = (ProgressBar)view.Controls.Find("prgReading", true).Single();
            Assert.True(cancel.Visible);
            Assert.True(progress.Visible);
            cancel.PerformClick();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loading);
            Assert.False(progress.Visible);
            Assert.False(cancel.Visible);
        });
    }

    [OptionalFact("MULTIEXPLORER_ARCHIVE_LOAD_SAMPLE")]
    public async Task SuppliedArchiveBuildsAValidatedIndexWithoutChangingTheSource()
    {
        string path = OptionalTestEnvironment.Require("MULTIEXPLORER_ARCHIVE_LOAD_SAMPLE");
        var before = new FileInfo(path);
        long length = before.Length;
        DateTime modified = before.LastWriteTimeUtc;
        string hash = await GetHashAsync(path);
        var updates = new List<ArchiveLoadingProgress>();
        var timer = Stopwatch.StartNew();
        ArchiveCatalog catalog;
        try
        {
            catalog = await ArchiveCatalog.LoadAsync(path, CancellationToken.None,
                progress: new InlineProgress(updates.Add));
        }
        catch (Exception ex)
        {
            if (Environment.GetEnvironmentVariable("MULTIEXPLORER_ARCHIVE_LOAD_REPORT") is { Length: > 0 } failureReport)
                await File.WriteAllTextAsync(failureReport, JsonSerializer.Serialize(new
                { Seconds = timer.Elapsed.TotalSeconds, Error = ex.ToString(), Updates = updates },
                    new JsonSerializerOptions { WriteIndented = true }));
            throw;
        }
        timer.Stop();
        var after = new FileInfo(path);
        Assert.Equal(length, after.Length);
        Assert.Equal(modified, after.LastWriteTimeUtc);
        Assert.Equal(hash, await GetHashAsync(path));
        Assert.NotEmpty(catalog.GetChildren(""));
        Assert.Equal(100, updates[^1].Percentage);
        if (Environment.GetEnvironmentVariable("MULTIEXPLORER_ARCHIVE_LOAD_REPORT") is { Length: > 0 } report)
            await File.WriteAllTextAsync(report, JsonSerializer.Serialize(new
            {
                Seconds = timer.Elapsed.TotalSeconds, RootItems = catalog.GetChildren("").Count,
                EntriesRead = updates[^1].EntriesRead, Updates = updates,
            }, new JsonSerializerOptions { WriteIndented = true }));
    }

    private async Task<string> CreateTarAsync(ArchiveCompressionMethod method)
    {
        string first = Path.Combine(_root.FullName, "first.txt");
        string second = Path.Combine(_root.FullName, "second.txt");
        await File.WriteAllTextAsync(first, new string('a', 256 * 1024));
        await File.WriteAllTextAsync(second, "second file");
        var options = new ArchiveCreationOptions(ArchiveCreationFormat.Tar, method, 1);
        string archive = Path.Combine(_root.FullName, "sample" + options.Extension);
        await new ArchiveCreationService().CreateAsync([first, second], archive, options, false, null, CancellationToken.None);
        return archive;
    }

    private static async Task<string> GetHashAsync(string path)
    {
        await using var input = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(input));
    }

    private static bool IsRunning(int processId)
    {
        try { using var process = Process.GetProcessById(processId); return !process.HasExited; }
        catch (ArgumentException) { return false; }
    }

    private sealed class InlineProgress(Action<ArchiveLoadingProgress> report) : IProgress<ArchiveLoadingProgress>
    {
        public void Report(ArchiveLoadingProgress value) => report(value);
    }

    public void Dispose() => _root.Delete(recursive: true);
}
