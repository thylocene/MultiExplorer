using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Xunit.Abstractions;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class ViewerFormatStartupTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("pdf", "PDFViewer")]
    [InlineData("docx", "PDFViewer")]
    [InlineData("xlsx", "PDFViewer")]
    [InlineData("pptx", "PDFViewer")]
    [InlineData("md", "MarkdownViewer")]
    [InlineData("html", "HtmlViewer")]
    [InlineData("csv", "CsvViewer")]
    [InlineData("zip", "ArchiveViewer")]
    [InlineData("wav", "VideoViewer")]
    [InlineData("py", "TextViewer")]
    public async Task FirstAndReopenedPreview_RenderCorrectlyAcrossFormats(string extension, string renderer)
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.FormatStartup.Tests.").FullName;
        try
        {
            string path = Path.Combine(root, "sample." + extension);
            await WriteFixtureAsync(path, extension);
            await FileViewerTests.RunOnUiAsync(async () =>
            {
                using var owner = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
                    Location = new Point(-30000, -30000), AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi };
                owner.Show();
                await using var office = new OfficeDocumentRenderer(Path.Combine(AppContext.BaseDirectory, "BuiltInViewer", "OfficeRenderer"));
                await using var viewer = new BundledFileViewerSession(stateDirectory: Path.Combine(root, "state"), offscreen: true, officeRenderer: office);
                var preparing = Stopwatch.StartNew();
                await Task.WhenAll(viewer.PrepareAsync(), office.CanRender(path) ? office.WarmUpAsync() : Task.CompletedTask);
                output.WriteLine($"{extension}: background preparation {preparing.Elapsed.TotalMilliseconds:F0} ms.");
                Assert.Contains("Shared preview window resources prepared.",
                    string.Concat(await Task.WhenAll(Directory.EnumerateFiles(viewer.StateDirectory, "*.log").Select(ReadRendererLogAsync))));
                int? process = viewer.ProcessId;
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    var timer = Stopwatch.StartNew();
                    Task opening = viewer.ToggleAsync(owner, path);
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    while (!opening.IsCompleted && viewer.PreviewWindow is not { HasNativePreview: true })
                        await Task.Delay(5, timeout.Token);
                    double? firstDisplay = viewer.PreviewWindow is { HasNativePreview: true } ? timer.Elapsed.TotalMilliseconds : null;
                    await opening;
                    MultiExplorer.ViewerHost.ViewerHostMessage description;
                    bool waitingForContent;
                    do
                    {
                        description = await viewer.InspectAsync(cancellationToken: timeout.Token);
                        waitingForContent = description.IsBusy || extension == "wav" && !description.MediaIsPlaying
                            || extension is "md" or "html" && description.DocumentText?.Contains("Startup measurement", StringComparison.Ordinal) != true;
                        if (waitingForContent)
                            await Task.Delay(10, timeout.Token);
                    } while (waitingForContent);
                    double fullDisplay = timer.Elapsed.TotalMilliseconds;
                    output.WriteLine($"{extension}: {(attempt == 0 ? "first" : "reopened")}, visible {firstDisplay ?? fullDisplay:F0} ms, full controls {fullDisplay:F0} ms.");
                    Assert.Contains(renderer, description.Renderer);
                    Assert.Equal(process, viewer.ProcessId);
                    if (extension is "md" or "html") Assert.Contains("Startup measurement", description.DocumentText);
                    if (extension == "py") Assert.Equal(await File.ReadAllTextAsync(path), description.DocumentText);
                    if (office.CanRender(path)) Assert.True(description.DocumentPageWidth > 0);
                    string? captures = Environment.GetEnvironmentVariable("MULTIEXPLORER_FORMAT_CAPTURE");
                    if (captures is not null && attempt == 0)
                    {
                        await viewer.InspectAsync(Path.Combine(captures, extension + ".png"));
                    }
                    viewer.PreviewWindow!.Close();
                    while (viewer.PreviewWindow is not null || viewer.CurrentPreview is not null)
                        await Task.Delay(5, timeout.Token);
                }
                if (office.CanRender(path))
                {
                    Assert.Equal(1, office.ConversionCount);
                    Assert.Equal(1, office.CacheHitCount);
                }
            }, TimeSpan.FromSeconds(100));
        }
        finally
        {
            string? captures = Environment.GetEnvironmentVariable("MULTIEXPLORER_FORMAT_CAPTURE");
            string state = Path.Combine(root, "state");
            if (captures is not null && Directory.Exists(state))
                foreach (string log in Directory.EnumerateFiles(state, "*.log"))
                    File.Copy(log, Path.Combine(captures, extension + "-" + Path.GetFileName(log)), overwrite: true);
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<string> ReadRendererLogAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }

    private static async Task WriteFixtureAsync(string path, string extension)
    {
        switch (extension)
        {
            case "docx" or "xlsx" or "pptx": await OfficePreviewFixtures.WriteAsync(path, extension); break;
            case "pdf": await File.WriteAllTextAsync(path, FileViewerTests.SamplePdf(), Encoding.ASCII); break;
            case "md": await File.WriteAllTextAsync(path, "# Startup measurement\n\nRendered **Markdown**, café 日本語 😀.\n\n| Name | Value |\n|---|---|\n| Preview | 42 |\n"); break;
            case "html": await File.WriteAllTextAsync(path, "<!doctype html><meta charset=utf-8><h1>Startup measurement</h1><p>Rendered <b>HTML</b>, café 日本語 😀.</p>"); break;
            case "csv": await File.WriteAllTextAsync(path, "Name,Value\nPreview,42\n"); break;
            case "py": await File.WriteAllTextAsync(path, string.Concat(Enumerable.Repeat("print('Preview with syntax highlighting')\n", 6000))); break;
            case "zip":
                using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
                using (var writer = new StreamWriter(archive.CreateEntry("document.txt").Open()))
                    await writer.WriteAsync("Archive preview fixture");
                break;
            case "wav":
                await Task.Run(() =>
                {
                    const int sampleRate = 32000;
                    const int samples = sampleRate * 5;
                    using var writer = new BinaryWriter(File.Create(path));
                    writer.Write("RIFF"u8); writer.Write(36 + samples * 2); writer.Write("WAVEfmt "u8);
                    writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(sampleRate);
                    writer.Write(sampleRate * 2); writer.Write((short)2); writer.Write((short)16);
                    writer.Write("data"u8); writer.Write(samples * 2);
                    for (int index = 0; index < samples; index++)
                        writer.Write((short)(Math.Sin(index * 440d * 2 * Math.PI / sampleRate) * 4000));
                });
                break;
            default: throw new ArgumentOutOfRangeException(nameof(extension));
        }
    }
}
