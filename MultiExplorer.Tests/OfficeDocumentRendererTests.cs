using System.Diagnostics;
using System.IO.Compression;
using System.Text;

namespace MultiExplorer.Tests;

public sealed class OfficeDocumentRendererTests
{
    private static string EngineDirectory => Path.Combine(AppContext.BaseDirectory, "BuiltInViewer", "OfficeRenderer");

    [Fact]
    public async Task LostOfficeConnection_RestartsAndRendersWithinTheSameRequest()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.OfficeRecovery.Tests.").FullName;
        try
        {
            string path = Path.Combine(root, "Recovery sample.docx");
            string? sample = Environment.GetEnvironmentVariable("MULTIEXPLORER_OFFICE_SAMPLE");
            if (string.IsNullOrWhiteSpace(sample)) await OfficePreviewFixtures.WriteAsync(path, "docx");
            else await File.WriteAllBytesAsync(path, await File.ReadAllBytesAsync(sample));
            await using var renderer = new OfficeDocumentRenderer(EngineDirectory);
            await renderer.WarmUpAsync();
            using Process originalWorker = Process.GetProcessById(renderer.ProcessId!.Value);
            using Process originalEngine = Process.GetProcessById(renderer.EngineProcessId!.Value);
            originalEngine.Kill(entireProcessTree: true);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            await originalEngine.WaitForExitAsync(timeout.Token);

            await using OfficeDocumentPreview preview = await renderer.RenderAsync(path, timeout.Token);

            Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(await File.ReadAllBytesAsync(preview.Path)));
            Assert.NotEqual(originalWorker.Id, renderer.ProcessId);
            Assert.NotEqual(originalEngine.Id, renderer.EngineProcessId);
            Assert.True(originalWorker.HasExited);
            Assert.Equal(1, renderer.ConversionCount);
            Assert.Equal(1, renderer.RecoveryCount);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task UnreadableDocument_RetriesOnceAndDoesNotPoisonTheNextPreview()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.OfficeRecovery.Tests.").FullName;
        try
        {
            string invalid = Path.Combine(root, "invalid.docx");
            using (ZipArchive archive = ZipFile.Open(invalid, ZipArchiveMode.Create))
                archive.CreateEntry("not-an-office-document.txt");
            string valid = Path.Combine(root, "valid.docx");
            await OfficePreviewFixtures.WriteAsync(valid, "docx");
            await using var renderer = new OfficeDocumentRenderer(EngineDirectory);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(50));

            await Assert.ThrowsAsync<IOException>(() => renderer.RenderAsync(invalid, timeout.Token));

            Assert.Equal(1, renderer.RecoveryCount);
            Assert.Null(renderer.ProcessId);
            await using OfficeDocumentPreview preview = await renderer.RenderAsync(valid, timeout.Token);
            Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(await File.ReadAllBytesAsync(preview.Path)));
            Assert.Equal(1, renderer.ConversionCount);
            Assert.Equal(1, renderer.RecoveryCount);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task WarmEngine_ReusesItsProcessAndInvalidatesChangedDocumentCache()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.OfficeSpeed.Tests.").FullName;
        try
        {
            string path = Path.Combine(root, "Cache sample.docx");
            await OfficePreviewFixtures.WriteAsync(path, "docx");
            await using var renderer = new OfficeDocumentRenderer(EngineDirectory);
            await renderer.WarmUpAsync();
            int? worker = renderer.ProcessId;
            Assert.NotNull(worker);
            await using (OfficeDocumentPreview first = await renderer.RenderAsync(path))
            await using (OfficeDocumentPreview repeat = await renderer.RenderAsync(path))
            {
                Assert.Equal(await File.ReadAllBytesAsync(first.Path), await File.ReadAllBytesAsync(repeat.Path));
                Assert.Equal(1, renderer.ConversionCount);
                Assert.Equal(1, renderer.CacheHitCount);
                Assert.Equal(worker, renderer.ProcessId);
            }
            DateTime originalTimestamp = File.GetLastWriteTimeUtc(path);
            using (ZipArchive archive = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                ZipArchiveEntry entry = archive.GetEntry("word/document.xml")!;
                string xml;
                using (var reader = new StreamReader(entry.Open())) xml = await reader.ReadToEndAsync();
                entry.Delete();
                await using var writer = new StreamWriter(archive.CreateEntry("word/document.xml").Open(), new UTF8Encoding(false));
                await writer.WriteAsync(xml.Replace("Independent Word preview", "Changed Word document!!!", StringComparison.Ordinal));
            }
            File.SetLastWriteTimeUtc(path, originalTimestamp);
            await using OfficeDocumentPreview changed = await renderer.RenderAsync(path);
            Assert.Equal(2, renderer.ConversionCount);
            Assert.Equal(1, renderer.CacheHitCount);
            Assert.Equal(worker, renderer.ProcessId);
            int? engine = renderer.EngineProcessId;
            Assert.NotNull(engine);
            using Process workerProcess = Process.GetProcessById(worker!.Value);
            using Process engineProcess = Process.GetProcessById(engine!.Value);
            await renderer.DisposeAsync();
            Assert.True(workerProcess.HasExited);
            Assert.True(engineProcess.HasExited);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [OptionalFact("MULTIEXPLORER_OFFICE_SAMPLE")]
    [Trait("Category", "Performance")]
    public async Task ExampleDocument_ReportsColdWarmAndRepeatedPreviewTimes()
    {
        string sample = OptionalTestEnvironment.Require("MULTIEXPLORER_OFFICE_SAMPLE");
        byte[] original = await File.ReadAllBytesAsync(sample);
        await using var renderer = new OfficeDocumentRenderer(EngineDirectory);
        var timer = Stopwatch.StartNew();
        await renderer.WarmUpAsync();
        double prepare = timer.Elapsed.TotalSeconds;
        timer.Restart();
        await using OfficeDocumentPreview first = await renderer.RenderAsync(sample);
        double firstSeconds = timer.Elapsed.TotalSeconds;
        timer.Restart();
        await using OfficeDocumentPreview repeat = await renderer.RenderAsync(sample);
        double repeatSeconds = timer.Elapsed.TotalSeconds;
        Assert.Equal(original, await File.ReadAllBytesAsync(sample));
        Assert.Equal(await File.ReadAllBytesAsync(first.Path), await File.ReadAllBytesAsync(repeat.Path));
        Assert.Equal(1, renderer.ConversionCount);
        Assert.Equal(1, renderer.CacheHitCount);
        string? capture = Environment.GetEnvironmentVariable("MULTIEXPLORER_VIEWER_CAPTURE");
        if (capture is not null)
            await File.WriteAllTextAsync(Path.Combine(capture, "office-performance.json"),
                System.Text.Json.JsonSerializer.Serialize(new { prepare, firstSeconds, repeatSeconds, sourceBytes = original.Length }));
    }
}
