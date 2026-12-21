using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class FileViewerTests
{
    [Fact]
    public async Task Mp3Preview_UsesSinglePlaybackGraphAndKeepsAdvancing()
    {
        string root = NewRoot();
        try
        {
            string wave = Path.Combine(root, "tone.wav");
            const int sampleRate = 44100;
            const int samples = sampleRate * 5;
            using (var output = new BinaryWriter(File.Create(wave)))
            {
                output.Write("RIFF"u8); output.Write(36 + samples * 2); output.Write("WAVEfmt "u8);
                output.Write(16); output.Write((short)1); output.Write((short)1); output.Write(sampleRate);
                output.Write(sampleRate * 2); output.Write((short)2); output.Write((short)16);
                output.Write("data"u8); output.Write(samples * 2);
                for (int sample = 0; sample < samples; sample++)
                    output.Write((short)(Math.Sin(sample * 440d * 2 * Math.PI / sampleRate) * 4000));
            }
            Windows.Storage.StorageFile input = await Windows.Storage.StorageFile.GetFileFromPathAsync(wave);
            Windows.Storage.StorageFolder folder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(root);
            Windows.Storage.StorageFile mp3 = await folder.CreateFileAsync("tone.mp3", Windows.Storage.CreationCollisionOption.ReplaceExisting);
            var profile = Windows.Media.MediaProperties.MediaEncodingProfile.CreateMp3(Windows.Media.MediaProperties.AudioEncodingQuality.Medium);
            var encoder = new Windows.Media.Transcoding.MediaTranscoder();
            var preparation = await encoder.PrepareFileTranscodeAsync(input, mp3, profile);
            Assert.True(preparation.CanTranscode, preparation.FailureReason.ToString());
            await preparation.TranscodeAsync();
            await RunOnUiAsync(async () =>
            {
                using var owner = CreateOwner();
                owner.Show();
                await using var viewer = new BundledFileViewerSession(stateDirectory: Path.Combine(root, "state"), offscreen: true);
                await viewer.ToggleAsync(owner, mp3.Path);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                MultiExplorer.ViewerHost.ViewerHostMessage description;
                do
                {
                    await Task.Delay(50, timeout.Token);
                    description = await viewer.InspectAsync(cancellationToken: timeout.Token);
                } while (!description.MediaIsPlaying || description.MediaPositionTicks < TimeSpan.TicksPerMillisecond * 100);
                Assert.Contains("VideoViewer", description.Renderer);
                Assert.Equal("Manual", description.MediaLoadedBehavior);
                Assert.Equal("Manual", description.MediaUnloadedBehavior);
                Assert.Equal(1, description.MediaOpenedCount);
                long first = description.MediaPositionTicks;
                // Position is published by the media engine's graph polling timer.
                // Wait for an actual update rather than sampling the same tick twice.
                using var advancing = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                advancing.CancelAfter(TimeSpan.FromSeconds(3));
                do
                {
                    await Task.Delay(50, advancing.Token);
                    description = await viewer.InspectAsync(cancellationToken: advancing.Token);
                    Assert.Equal(1, description.MediaOpenedCount);
                } while (description.MediaPositionTicks <= first);
                int? process = viewer.ProcessId;
                await ClosePreviewWithEscapeAsync(viewer);
                Assert.Null(viewer.CurrentPreview);
                await viewer.ToggleAsync(owner, mp3.Path);
                do
                {
                    await Task.Delay(50, timeout.Token);
                    description = await viewer.InspectAsync(cancellationToken: timeout.Token);
                } while (!description.MediaIsPlaying || description.MediaPositionTicks < TimeSpan.TicksPerMillisecond * 100);
                Assert.Equal(process, viewer.ProcessId);
                Assert.Equal(1, description.MediaOpenedCount);
                Assert.Equal("Manual", description.MediaLoadedBehavior);
                Assert.Equal("Manual", description.MediaUnloadedBehavior);
            });
        }
        catch
        {
            string? captures = Environment.GetEnvironmentVariable("MULTIEXPLORER_VIEWER_CAPTURE");
            string state = Path.Combine(root, "state");
            if (!string.IsNullOrWhiteSpace(captures) && Directory.Exists(state))
            {
                Directory.CreateDirectory(captures);
                foreach (string log in Directory.EnumerateFiles(state, "*.log"))
                    File.Copy(log, Path.Combine(captures, Path.GetFileName(log)), overwrite: true);
            }
            throw;
        }
        finally { await DeleteRootAsync(root); }
    }

    [Theory]
    [InlineData(null, false, 0)]
    [InlineData(null, true, 2)]
    [InlineData("Disabled", true, 0)]
    [InlineData("BuiltIn", false, 1)]
    [InlineData("BuiltIn", true, 1)]
    [InlineData("QuickLook", false, 2)]
    [InlineData("future-provider", false, 0)]
    [InlineData("future-provider", true, 2)]
    public void Settings_PreserveLegacyValuesAndExplicitViewerChoice(string? viewer, bool quickLook, int expected)
    {
        var original = new AppSettings { FileViewer = viewer, QuickLookEnabled = quickLook };
        AppSettings restored = SettingsManager.Deserialize(JsonSerializer.Serialize(original));
        Assert.Equal((FileViewerMode)expected, restored.SelectedFileViewer);
        Assert.Equal(viewer, restored.FileViewer);
    }

    [Fact]
    public Task Integration_UsesExclusiveRadioButtonsInRequestedOrder() => RunOnUiAsync(() =>
    {
        using var form = new SettingsForm(new SettingsDialogState(ApplicationTheme.Light,
            0, 0, false, false, true, true, false, false, false, FileViewer: "BuiltIn"), () => { });
        var choices = Find<TableLayoutPanel>(form, "tlpIntegration").Controls.OfType<RadioButton>().ToArray();
        Assert.Equal(["QuickLook", "Built-in viewer", "Disabled"], choices.Select(choice => choice.Text));
        Assert.True(choices[1].Checked);
        choices[0].Checked = true;
        Assert.Equal(FileViewerMode.QuickLook, form.SelectedFileViewer);
        Assert.True(form.QuickLookEnabled);
        Assert.Single(choices.Where(choice => choice.Checked));
        choices[2].Checked = true;
        Assert.Equal(FileViewerMode.Disabled, form.SelectedFileViewer);
        Assert.Single(choices.Where(choice => choice.Checked));
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData("QuickLook")]
    [InlineData("QuickLook 4.5.0")]
    [InlineData("21039PaddyXu.QuickLook_4.5.0.0_x64")]
    public void StoppedQuickLook_RecognisesInstallationWithoutAnExecutablePath(string product)
    {
        var installation = new QuickLookInstallation(() => [], () => [product], _ => false);
        Assert.True(installation.IsInstalled());
        Assert.Equal(QuickLookFailure.NotRunning, installation.GetUnavailableReason(running: false));
        Assert.Null(installation.GetUnavailableReason(running: true));
    }

    [Fact]
    public void MissingQuickLook_IsNotDetectedByUnrelatedProductNames()
    {
        var installation = new QuickLookInstallation(() => [], () => ["Another QuickLook Extension"], _ => false);
        Assert.False(installation.IsInstalled());
        Assert.Equal(QuickLookFailure.NotInstalled, installation.GetUnavailableReason(running: false));
    }

    [Fact]
    public Task Controller_RoutesTheSelectedProvider() => RunOnUiAsync(async () =>
    {
        using var owner = CreateOwner();
        owner.Show();
        using var builtIn = new TestViewer();
        int external = 0;
        using var controller = new FilePreviewController((_, _) =>
        {
            external++;
            return Task.FromResult<QuickLookFailure?>(QuickLookFailure.NotRunning);
        }, builtIn);
        await controller.ToggleAsync(owner, FileViewerMode.Disabled, "a.md");
        Assert.Empty(builtIn.Paths);
        await controller.ToggleAsync(owner, FileViewerMode.BuiltIn, "a.md");
        Assert.Equal(["a.md"], builtIn.Paths);
        Assert.Equal(0, external);
        Assert.Equal(QuickLookFailure.NotRunning, await controller.ToggleAsync(owner, FileViewerMode.QuickLook, "a.md"));
        Assert.Equal(1, external);
        Assert.Equal(1, builtIn.Closes);
    });

    [Fact]
    public async Task NativeSpace_StartsTheBundledRendererFromTheActualPanel()
    {
        string root = NewRoot();
        try
        {
            string path = Path.Combine(root, "native-preview.md");
            await File.WriteAllTextAsync(path, "# Native Space preview\n\nRendered from the file list.");
            await RunOnUiAsync(async () =>
            {
                FileViewerMode previous = ExplorerHost.FileViewer;
                using var owner = CreateOwner();
                await using var viewer = new BundledFileViewerSession(stateDirectory: Path.Combine(root, "state"), offscreen: true);
                using var controller = new FilePreviewController(builtInViewer: viewer);
                using var panel = new PanelView(null, filePreviewController: controller) { Dock = DockStyle.Fill };
                owner.Controls.Add(panel);
                owner.Show();
                panel.Launch([root]);
                var hosts = (List<ExplorerHost>)typeof(PanelView).GetField("_hosts", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(panel)!;
                ExplorerHost host = Assert.Single(hosts);
                try
                {
                    ExplorerHost.FileViewer = FileViewerMode.BuiltIn;
                    var browser = (BrowserThread)typeof(ExplorerHost).GetField("_browserThread", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                    bool selected = false;
                    while (!selected)
                    {
                        await browser.InvokeAsync(() => { host.SelectItemPath(path); selected = host.GetSelectedItemPath() == path; });
                        if (!selected) await Task.Delay(30, timeout.Token);
                    }
                    await browser.InvokeAsync(() =>
                    {
                        byte[] original = new byte[256];
                        NativeMethods.GetKeyboardState(original);
                        try
                        {
                            NativeMethods.SetKeyboardState(new byte[256]);
                            Message space = Message.Create(host.Handle, 0x100, (IntPtr)Keys.Space, IntPtr.Zero);
                            Assert.True(host.PreFilterMessage(ref space));
                        }
                        finally { NativeMethods.SetKeyboardState(original); }
                    });
                    while (viewer.CurrentPreview is null) await Task.Delay(50, timeout.Token);
                    Assert.Contains("MarkdownViewer", viewer.CurrentPreview.Renderer);
                    await ClosePreviewWithEscapeAsync(viewer);
                    Assert.Null(viewer.CurrentPreview);
                    Assert.Null(viewer.PreviewWindow);
                    Assert.NotNull(viewer.ProcessId);
                }
                finally
                {
                    ExplorerHost.FileViewer = previous;
                    panel.Dispose();
                    await host.BrowserTeardown.WaitAsync(TimeSpan.FromSeconds(5));
                }
            });
        }
        finally { DirectorySnapshotCache.Invalidate(root); await DeleteRootAsync(root); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BundledRenderer_RendersMarkdownStructureAndUsesItsOwnProcess(bool dark)
    {
        string root = NewRoot();
        try
        {
            string path = Path.Combine(root, "sample.md");
            await File.WriteAllTextAsync(path, "# Rendered heading\n\n**Bold text** and *italic text*.\n\n| Name | Value |\n| --- | --- |\n| Markdown | Formatted table |\n");
            await RunOnUiAsync(async () =>
            {
                ApplicationTheme previous = ThemeManager.Current;
                try
                {
                    ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                    using var owner = CreateOwner();
                    owner.Show();
                    await using var viewer = new BundledFileViewerSession(stateDirectory: Path.Combine(root, "state"), offscreen: true);
                    await viewer.ToggleAsync(owner, path);
                    Assert.Equal(25, viewer.AvailablePlugins.Distinct().Count());
                    Assert.Contains("MarkdownViewer", viewer.CurrentPreview!.Renderer);
                    string startup = string.Join(Environment.NewLine,
                        Directory.GetFiles(viewer.StateDirectory, "renderer-*.log").Select(File.ReadAllText));
                    Assert.DoesNotContain("Loading plug-in QuickLook.Plugin.AppViewer.dll", startup);
                    Assert.DoesNotContain("Loading plug-in QuickLook.Plugin.ImageViewer.dll", startup);
                    Assert.Equal("MultiExplorer.ViewerHost.RendererApplication", viewer.CurrentPreview.ApplicationType);
                    Assert.NotNull(viewer.PreviewWindow);
                    Assert.Contains("MultiExplorer - Built-in viewer", viewer.PreviewWindow.Text);
                    Assert.Equal(viewer.PreviewWindow.PreviewHandle, NativeMethods.GetParent((nint)viewer.CurrentPreview.WindowHandle));
                    NativeMethods.GetWindowThreadProcessId(viewer.PreviewWindow.Handle, out uint ownerProcess);
                    Assert.Equal((uint)Environment.ProcessId, ownerProcess);
                    Assert.NotNull(viewer.ProcessId);
                    using (Process process = Process.GetProcessById(viewer.ProcessId!.Value))
                        Assert.Equal("MultiExplorer.ViewerHost", process.ProcessName);
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                    bool formatted = false;
                    while (!formatted)
                    {
                        var description = await viewer.InspectAsync(cancellationToken: timeout.Token);
                        string? json = description.DocumentText?.StartsWith('"') == true
                            ? JsonSerializer.Deserialize<string>(description.DocumentText) : null;
                        if (!string.IsNullOrEmpty(json) && json.StartsWith('{'))
                        {
                            using JsonDocument document = JsonDocument.Parse(json);
                            formatted = document.RootElement.GetProperty("headings").GetInt32() > 0
                                && document.RootElement.GetProperty("tables").GetInt32() > 0
                                && document.RootElement.GetProperty("background").GetString() == (dark ? "rgb(30, 35, 43)" : "rgb(250, 250, 250)");
                            Assert.Equal(dark ? "Dark" : "Light", description.BrowserTheme);
                            Assert.Equal(dark, document.RootElement.GetProperty("dark").GetBoolean());
                            if (formatted) Assert.Contains("Rendered heading", document.RootElement.GetProperty("text").GetString());
                        }
                        if (!formatted) await Task.Delay(100, timeout.Token);
                    }
                    await viewer.InspectAsync(Path.Combine(root, "markdown.png"));
                    string? captureRoot = Environment.GetEnvironmentVariable("MULTIEXPLORER_VIEWER_CAPTURE");
                    if (captureRoot is not null) File.Copy(Path.Combine(root, "markdown.png"), Path.Combine(captureRoot, $"rendered-markdown-{dark}.png"), true);
                    int? rendererProcess = viewer.ProcessId;
                    ThemeManager.SetCurrent(dark ? ApplicationTheme.Light : ApplicationTheme.Dark);
                    viewer.ApplyTheme();
                    bool changed = false;
                    while (!changed)
                    {
                        var description = await viewer.InspectAsync(cancellationToken: timeout.Token);
                        string? json = description.DocumentText?.StartsWith('"') == true
                            ? JsonSerializer.Deserialize<string>(description.DocumentText) : null;
                        if (!string.IsNullOrEmpty(json) && json.StartsWith('{'))
                        {
                            using JsonDocument document = JsonDocument.Parse(json);
                            changed = document.RootElement.GetProperty("background").GetString()
                                == (dark ? "rgb(250, 250, 250)" : "rgb(30, 35, 43)");
                            if (changed)
                            {
                                Assert.Equal(dark ? "Light" : "Dark", description.BrowserTheme);
                                Assert.Equal(!dark, document.RootElement.GetProperty("dark").GetBoolean());
                                Assert.Contains("Rendered heading", document.RootElement.GetProperty("text").GetString());
                                Assert.Equal(rendererProcess, viewer.ProcessId);
                            }
                        }
                        if (!changed) await Task.Delay(50, timeout.Token);
                    }
                    await ClosePreviewWithEscapeAsync(viewer);
                    Assert.Null(viewer.CurrentPreview);
                    Assert.Null(viewer.PreviewWindow);
                    Assert.NotNull(viewer.ProcessId);
                }
                finally { ThemeManager.SetCurrent(previous); }
            });
        }
        finally { await DeleteRootAsync(root); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MarkdownFileLinks_ResolveInBothPreviewRoutes(bool quickLook)
    {
        string root = NewRoot();
        try
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "Notes #1 & café")).FullName;
            string source = Path.Combine(folder, "PERFORMANCE_INDEX.md");
            const string content = """
                # Historical proposals

                | Document | Description |
                | --- | --- |
                | [Original **summary**](PERFORMANCE_REPORT.txt "Summary \| report") | Nine opportunities café |

                [Heading](#historical-proposals) and [Website](https://example.com).

                ![Chart](chart.png)

                ```text
                日本語 😀 café
                ```
                """;
            await File.WriteAllTextAsync(source, content);
            await File.WriteAllTextAsync(Path.Combine(folder, "PERFORMANCE_REPORT.txt"), "Original report");
            using (var bitmap = new Bitmap(4, 4)) bitmap.Save(Path.Combine(folder, "chart.png"));
            await RunOnUiAsync(async () =>
            {
                using var owner = CreateOwner();
                owner.Show();
                // An optional isolated engine copy exercises the installed Quick Look plug-ins
                // without changing its live preview, settings, files or public pipe.
                string? engine = quickLook ? Environment.GetEnvironmentVariable("MULTIEXPLORER_QUICKLOOK_TEST_ENGINE") : null;
                await using var viewer = new BundledFileViewerSession(directory: engine,
                    stateDirectory: Path.Combine(root, "state"), offscreen: true, prepareMarkdown: !quickLook);
                string? externalPath = null;
                int quickLookNavigations = 0;
                await using var controller = new FilePreviewController(async (preview, token) =>
                {
                    externalPath = preview;
                    await viewer.ToggleAsync(owner, preview, token);
                    return null;
                }, viewer, quickLookNavigate: async (preview, token) =>
                {
                    quickLookNavigations++;
                    await viewer.ToggleAsync(owner, preview, token);
                    return null;
                });
                await controller.ToggleAsync(owner, quickLook ? FileViewerMode.QuickLook : FileViewerMode.BuiltIn, source);
                Assert.Contains("MarkdownViewer", viewer.CurrentPreview!.Renderer);
                if (quickLook)
                {
                    Assert.NotEqual(source, externalPath);
                    Assert.Equal(Path.GetFileName(source), Path.GetFileName(externalPath));
                }
                else Assert.Equal(source, viewer.CurrentPreview.Path);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                string expected = new Uri(Path.Combine(folder, "PERFORMANCE_REPORT.txt")).AbsoluteUri;
                string? lastInspection = null;
                while (true)
                {
                    Assert.False(timeout.IsCancellationRequested, "Document did not finish rendering: " + lastInspection);
                    var description = await viewer.InspectAsync(cancellationToken: timeout.Token);
                    lastInspection = description.DocumentText;
                    string? json = description.DocumentText?.StartsWith('"') == true
                        ? JsonSerializer.Deserialize<string>(description.DocumentText) : null;
                    if (!string.IsNullOrEmpty(json) && json.StartsWith('{'))
                    {
                        using var document = JsonDocument.Parse(json);
                        JsonElement data = document.RootElement;
                        JsonElement[] links = data.GetProperty("links").EnumerateArray().ToArray();
                        JsonElement[] images = data.GetProperty("images").EnumerateArray().ToArray();
                        if (links.Length == 3 && images.Length == 1 && images[0].GetProperty("loaded").GetBoolean())
                        {
                            Assert.Equal(expected, links[0].GetProperty("href").GetString());
                            Assert.Equal("Original summary", links[0].GetProperty("text").GetString());
                            Assert.Equal("Summary | report", links[0].GetProperty("title").GetString());
                            Assert.EndsWith("#historical-proposals", links[1].GetProperty("href").GetString());
                            Assert.Equal("https://example.com/", links[2].GetProperty("href").GetString());
                            Assert.Equal(new Uri(Path.Combine(folder, "chart.png")).AbsoluteUri, images[0].GetProperty("src").GetString());
                            Assert.Equal(1, data.GetProperty("tables").GetInt32());
                            Assert.Equal(2, data.GetProperty("headings").GetInt32());
                            Assert.Contains("Nine opportunities café", data.GetProperty("text").GetString());
                            Assert.Contains("日本語 😀 café", data.GetProperty("text").GetString());
                            Assert.All(data.GetProperty("cells").EnumerateArray(), cell => Assert.Equal(2, cell.GetInt32()));
                            Assert.Equal(content, await File.ReadAllTextAsync(source));
                            break;
                        }
                    }
                    await Task.Delay(100);
                }
                BuiltInFileViewerForm originalWindow = viewer.PreviewWindow!;
                int? originalProcess = viewer.ProcessId;
                string report = Path.Combine(folder, "PERFORMANCE_REPORT.txt");
                await viewer.ActivateLinkAsync("Original summary", timeout.Token);
                while (viewer.CurrentPreview?.Path != report) await Task.Delay(30, timeout.Token);
                Assert.Contains("TextViewer", viewer.CurrentPreview.Renderer);
                Assert.Same(originalWindow, viewer.PreviewWindow);
                Assert.Equal(originalProcess, viewer.ProcessId);
                Assert.Contains("PERFORMANCE_REPORT.txt", viewer.PreviewWindow!.Text);
                MultiExplorer.ViewerHost.ViewerHostMessage reportContent;
                do
                {
                    reportContent = await viewer.InspectAsync(cancellationToken: timeout.Token);
                    if (reportContent.IsBusy) await Task.Delay(30, timeout.Token);
                } while (reportContent.IsBusy);
                Assert.Contains("Original report", reportContent.DocumentText);
                Assert.Equal(quickLook ? 1 : 0, quickLookNavigations);
                if (!quickLook)
                {
                    Assert.True(Find<RoundedButton>(originalWindow, "btnBack").Enabled);
                    await viewer.GoBackAsync();
                    Assert.Equal(source, viewer.CurrentPreview!.Path);
                    Assert.True(Find<RoundedButton>(originalWindow, "btnForward").Enabled);
                    await viewer.GoForwardAsync();
                    Assert.Equal(report, viewer.CurrentPreview!.Path);
                }
                await ClosePreviewWithEscapeAsync(viewer);
            });
        }
        finally { await DeleteRootAsync(root); }
    }

    [Fact]
    public async Task BuiltInLinks_KeepHistoryHandleMissingTargetsAndPreviewDifferentFileTypes()
    {
        string root = NewRoot();
        try
        {
            string sub = Directory.CreateDirectory(Path.Combine(root, "sub")).FullName;
            string index = Path.Combine(root, "index.md");
            string next = Path.Combine(sub, "next.md");
            string image = Path.Combine(sub, "chart.png");
            string pdf = Path.Combine(root, "report.pdf");
            await File.WriteAllTextAsync(index, "# Index\n\n[Next](sub/next.md) [Missing](missing.txt) [Heading](#index)");
            await File.WriteAllTextAsync(next, "# Next\n\n[Image](chart.png) [PDF](../report.pdf)");
            await File.WriteAllTextAsync(pdf, SamplePdf(), Encoding.ASCII);
            using (var bitmap = new Bitmap(4, 4)) bitmap.Save(image);
            await RunOnUiAsync(async () =>
            {
                using var owner = CreateOwner();
                owner.Show();
                await using var viewer = new BundledFileViewerSession(stateDirectory: Path.Combine(root, "state"), offscreen: true);
                await viewer.ToggleAsync(owner, index);
                BuiltInFileViewerForm window = viewer.PreviewWindow!;
                int? process = viewer.ProcessId;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await WaitForPreviewLinkAsync(viewer, "Missing", timeout.Token);
                await viewer.ActivateLinkAsync("Missing", timeout.Token);
                while (!Find<Label>(window, "lblStatus").Text.Contains("could not be found", StringComparison.Ordinal))
                    await Task.Delay(30, timeout.Token);
                Assert.Equal(index, viewer.CurrentPreview!.Path);
                Assert.False(Find<RoundedButton>(window, "btnBack").Enabled);
                await viewer.ActivateLinkAsync("Heading", timeout.Token);
                Assert.Equal(index, viewer.CurrentPreview.Path);
                await viewer.ActivateLinkAsync("Next", timeout.Token);
                while (viewer.CurrentPreview?.Path != next) await Task.Delay(30, timeout.Token);
                await WaitForPreviewLinkAsync(viewer, "Image", timeout.Token);
                await viewer.ActivateLinkAsync("Image", timeout.Token);
                while (viewer.CurrentPreview?.Path != image) await Task.Delay(30, timeout.Token);
                Assert.Contains("ImageViewer", viewer.CurrentPreview.Renderer);
                await viewer.GoBackAsync();
                Assert.Equal(next, viewer.CurrentPreview!.Path);
                Assert.True(Find<RoundedButton>(window, "btnForward").Enabled);
                await WaitForPreviewLinkAsync(viewer, "PDF", timeout.Token);
                await viewer.ActivateLinkAsync("PDF", timeout.Token);
                while (viewer.CurrentPreview?.Path != pdf) await Task.Delay(30, timeout.Token);
                Assert.Contains("PDFViewer", viewer.CurrentPreview.Renderer);
                Assert.False(Find<RoundedButton>(window, "btnForward").Enabled);
                await viewer.GoBackAsync();
                await viewer.GoBackAsync();
                Assert.Equal(index, viewer.CurrentPreview!.Path);
                await viewer.GoForwardAsync();
                Assert.Equal(next, viewer.CurrentPreview!.Path);
                Assert.Same(window, viewer.PreviewWindow);
                Assert.Equal(process, viewer.ProcessId);
            });
        }
        finally { await DeleteRootAsync(root); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task MarkdownHtmlCodeAndHeadingNavigation_WorkInBothProviders(bool quickLook, bool svgImage)
    {
        string root = NewRoot();
        try
        {
            string source = Path.Combine(root, "html-index.md");
            string target = Path.Combine(root, "target.md");
            string original = """
                # Index

                <div>
                <a title="x > y" href='target.md#details'>HTML details</a>
                <img src='chart.png' alt="Chart">
                </div>

                ```html
                </textarea>
                &lt;tag&gt; &#123; &amp;
                ```

                # After

                日本語 😀 café
                """;
            if (svgImage) original = original.Replace("chart.png", "chart.svg", StringComparison.Ordinal);
            await File.WriteAllTextAsync(source, original);
            string padding = string.Concat(Enumerable.Repeat("A paragraph of content.\n\n", 60));
            await File.WriteAllTextAsync(target, "# Start\n\n[Middle](target.md#middle)\n\n<a href='#details'>Local details</a>\n\n"
                + padding + "# Middle\n\n" + padding + "# Details\n\n" + padding);
            if (svgImage)
                await File.WriteAllTextAsync(Path.Combine(root, "chart.svg"),
                    "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"48\" height=\"48\"><rect width=\"48\" height=\"48\" fill=\"#2878d0\"/></svg>");
            else
                using (var bitmap = new Bitmap(4, 4)) bitmap.Save(Path.Combine(root, "chart.png"));
            await RunOnUiAsync(async () =>
            {
                using var owner = CreateOwner();
                owner.Show();
                string? engine = quickLook ? Environment.GetEnvironmentVariable("MULTIEXPLORER_QUICKLOOK_TEST_ENGINE") : null;
                await using var viewer = new BundledFileViewerSession(engine, Path.Combine(root, "state"), offscreen: true,
                    prepareMarkdown: !quickLook);
                await using var controller = new FilePreviewController(async (path, token) =>
                { await viewer.ToggleAsync(owner, path, token); return null; }, viewer,
                    quickLookNavigate: async (path, token) => { await viewer.ToggleAsync(owner, path, token); return null; });
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
                await controller.ToggleAsync(owner, quickLook ? FileViewerMode.QuickLook : FileViewerMode.BuiltIn, source, timeout.Token);
                JsonElement document = await WaitForDomAsync(viewer, data =>
                    data.GetProperty("images").EnumerateArray().Any(image => image.GetProperty("loaded").GetBoolean()), timeout.Token);
                string? imageSource = document.GetProperty("images")[0].GetProperty("src").GetString();
                if (svgImage) Assert.StartsWith("data:image/svg+xml;base64,", imageSource);
                else Assert.Equal(new Uri(Path.Combine(root, "chart.png")).AbsoluteUri, imageSource);
                Assert.Contains("</textarea>", document.GetProperty("text").GetString());
                Assert.Contains("&lt;tag&gt; &#123; &amp;", document.GetProperty("text").GetString());
                Assert.Contains("日本語 😀 café", document.GetProperty("text").GetString());
                Assert.Contains(document.GetProperty("headingPositions").EnumerateArray(), heading => heading.GetProperty("id").GetString() == "after");
                Assert.Equal(new Uri(target).AbsoluteUri + "#details", document.GetProperty("links")[0].GetProperty("href").GetString());
                await viewer.ActivateLinkAsync("HTML details", timeout.Token);
                await WaitForHeadingAsync(viewer, "details", timeout.Token);
                await viewer.ActivateLinkAsync("Middle", timeout.Token);
                await WaitForHeadingAsync(viewer, "middle", timeout.Token);
                await viewer.ActivateLinkAsync("Local details", timeout.Token);
                await WaitForHeadingAsync(viewer, "details", timeout.Token);
            });
            Assert.Equal(original, await File.ReadAllTextAsync(source));
        }
        finally { await DeleteRootAsync(root); }
    }

    private static Task<JsonElement> WaitForHeadingAsync(BundledFileViewerSession viewer, string id, CancellationToken token)
        => WaitForDomAsync(viewer, data => data.GetProperty("headingPositions").EnumerateArray().Any(heading =>
            heading.GetProperty("id").GetString() == id && Math.Abs(heading.GetProperty("top").GetDouble()) < 3), token);

    private static async Task<JsonElement> WaitForDomAsync(BundledFileViewerSession viewer, Func<JsonElement, bool> predicate, CancellationToken token)
    {
        string? last = null;
        while (true)
        {
            Assert.False(token.IsCancellationRequested, "Document state did not become ready: " + last);
            var inspection = await viewer.InspectAsync(cancellationToken: token);
            last = inspection.DocumentText;
            if (last?.StartsWith('"') == true && JsonSerializer.Deserialize<string>(last) is { } json && json.StartsWith('{'))
            {
                using var document = JsonDocument.Parse(json);
                if (predicate(document.RootElement)) return document.RootElement.Clone();
            }
            await Task.Delay(100, token);
        }
    }

    private static async Task WaitForPreviewLinkAsync(BundledFileViewerSession viewer, string text, CancellationToken cancellationToken)
    {
        while (true)
        {
            var inspection = await viewer.InspectAsync(cancellationToken: cancellationToken);
            string? json = inspection.DocumentText?.StartsWith('"') == true
                ? JsonSerializer.Deserialize<string>(inspection.DocumentText) : null;
            if (!string.IsNullOrEmpty(json) && json.StartsWith('{'))
            {
                using var document = JsonDocument.Parse(json);
                if (document.RootElement.GetProperty("links").EnumerateArray()
                    .Any(link => link.GetProperty("text").GetString() == text)) return;
            }
            await Task.Delay(30, cancellationToken);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManagedSpace_StartsRendererInsideTheCompleteMainWindow(bool direct3D)
    {
        string root = NewRoot();
        try
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "files")).FullName;
            await File.WriteAllTextAsync(Path.Combine(folder, "main-window-preview.md"), "# Main window preview\n\nStarted by Space in Details view.");
            var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "MultiExplorer.ViewerHost.exe"))
            { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            foreach (string argument in new[] { "--main-window-test", root, "--direct3d", direct3D.ToString() })
                start.ArgumentList.Add(argument);
            using Process child = Process.Start(start)!;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                try { await child.WaitForExitAsync(timeout.Token); }
                catch (OperationCanceledException)
                {
                    string progressPath = Path.Combine(root, "progress.log");
                    string detail = File.Exists(progressPath) ? await File.ReadAllTextAsync(progressPath) : "The child did not record startup progress.";
                    throw new TimeoutException("The main-window test process did not exit. " + detail);
                }
                string failurePath = Path.Combine(root, "failure.txt");
                Assert.True(child.ExitCode == 0, File.Exists(failurePath) ? await File.ReadAllTextAsync(failurePath) : $"Preview test process exited with {child.ExitCode}.");
                using var result = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(root, "completed.json")));
                Assert.True(result.RootElement.GetProperty("Opened").GetBoolean());
                Assert.True(result.RootElement.GetProperty("ViewerStopped").GetBoolean());
                Assert.True(result.RootElement.GetProperty("OfficeStopped").GetBoolean());
                Assert.InRange(result.RootElement.GetProperty("CloseSeconds").GetDouble(), 0, 10);
            }
            finally
            {
                if (!child.HasExited) { child.Kill(entireProcessTree: true); await child.WaitForExitAsync(); }
            }
        }
        finally { DirectorySnapshotCache.Invalidate(root); await DeleteRootAsync(root); }
    }

    [Fact]
    public async Task BundledRenderer_SelectsPdfEngineAndClosesCleanly()
    {
        string root = NewRoot();
        try
        {
            string path = Path.Combine(root, "sharp-text.pdf");
            await File.WriteAllTextAsync(path, SamplePdf(), Encoding.ASCII);
            await RunOnUiAsync(async () =>
            {
                using var owner = CreateOwner();
                owner.Show();
                await using var viewer = new BundledFileViewerSession(stateDirectory: Path.Combine(root, "state"), offscreen: true);
                await viewer.ToggleAsync(owner, path);
                Assert.Contains("PDFViewer", viewer.CurrentPreview!.Renderer);
                await Task.Delay(1500);
                string? captures = Environment.GetEnvironmentVariable("MULTIEXPLORER_VIEWER_CAPTURE");
                await viewer.InspectAsync(captures is null ? null : Path.Combine(captures, "rendered-pdf.png"));
                await ClosePreviewWithEscapeAsync(viewer);
                Assert.Null(viewer.CurrentPreview);
                Assert.Null(viewer.PreviewWindow);
                Assert.NotNull(viewer.ProcessId);
            });
        }
        finally { await DeleteRootAsync(root); }
    }

    [Fact]
    public async Task BundledRenderer_OpensAVisibleWindowOnTheDesktop()
    {
        string root = NewRoot();
        try
        {
            string path = Path.Combine(root, "visible-preview.md");
            await File.WriteAllTextAsync(path, "# Visible preview\n\nThis preview must have a visible native window.");
            await RunOnUiAsync(async () =>
            {
                using var owner = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.CenterScreen };
                owner.Show();
                owner.Activate();
                await using var viewer = new BundledFileViewerSession(stateDirectory: Path.Combine(root, "state"));
                await viewer.ToggleAsync(owner, path);
                nint window = (nint)viewer.CurrentPreview!.WindowHandle;
                Assert.NotEqual(nint.Zero, window);
                Assert.True(NativeMethods.IsWindowVisible(window));
                Assert.Equal(viewer.PreviewWindow!.PreviewHandle, NativeMethods.GetParent(window));
                Assert.True(NativeMethods.GetWindowRect(window, out var bounds));
                var rectangle = Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
                Assert.Contains(Screen.AllScreens, screen => screen.WorkingArea.IntersectsWith(rectangle));
                BuiltInFileViewerForm frame = viewer.PreviewWindow!;
                frame.ClientSize = new Size(frame.ClientSize.Width + 120, frame.ClientSize.Height + 80);
                using var resized = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                while (true)
                {
                    Assert.True(NativeMethods.GetClientRect(window, out var client));
                    if (client.Right - client.Left == frame.ViewportSize.Width
                        && client.Bottom - client.Top == frame.ViewportSize.Height) break;
                    await Task.Delay(25, resized.Token);
                }
                string? captures = Environment.GetEnvironmentVariable("MULTIEXPLORER_VIEWER_CAPTURE");
                if (captures is not null)
                {
                    await Task.Delay(350);
                    using var bitmap = new Bitmap(frame.Width, frame.Height);
                    frame.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                    bitmap.Save(Path.Combine(captures, "multiexplorer-built-in-window.png"));
                }
                await viewer.ToggleAsync(owner, path);
            });
        }
        finally { await DeleteRootAsync(root); }
    }

    [Fact]
    public async Task BundledRenderer_SwitchesBetweenImageTableWebTextAndArchiveInOneProcess()
    {
        string root = NewRoot();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "table.csv"), "Name,Value\nPreview,42\n");
            await File.WriteAllTextAsync(Path.Combine(root, "page.html"), "<!doctype html><h1>HTML preview</h1><p>Formatted content</p>");
            await File.WriteAllTextAsync(Path.Combine(root, "data.json"), "{\"preview\": true}");
            using (var bitmap = new Bitmap(64, 64))
            {
                using var graphics = Graphics.FromImage(bitmap);
                graphics.Clear(Color.CornflowerBlue);
                bitmap.Save(Path.Combine(root, "image.png"));
            }
            using (var archive = ZipFile.Open(Path.Combine(root, "files.zip"), ZipArchiveMode.Create))
            using (var writer = new StreamWriter(archive.CreateEntry("document.txt").Open()))
                await writer.WriteAsync("Preview archive entry");
            await RunOnUiAsync(async () =>
            {
                using var owner = CreateOwner();
                owner.Show();
                await using var viewer = new BundledFileViewerSession(stateDirectory: Path.Combine(root, "state"), offscreen: true);
                int? processId = null;
                foreach ((string file, string renderer) in new[]
                {
                    ("image.png", "ImageViewer"), ("table.csv", "CsvViewer"),
                    ("page.html", "HtmlViewer"), ("data.json", "TextViewer"), ("files.zip", "ArchiveViewer"),
                })
                {
                    await viewer.ToggleAsync(owner, Path.Combine(root, file));
                    processId ??= viewer.ProcessId;
                    Assert.Equal(processId, viewer.ProcessId);
                    Assert.Contains(renderer, viewer.CurrentPreview!.Renderer);
                    await Task.Delay(250);
                }
                await ClosePreviewWithEscapeAsync(viewer);
                Assert.Null(viewer.CurrentPreview);
                Assert.Null(viewer.PreviewWindow);
                Assert.NotNull(viewer.ProcessId);
            });
        }
        finally { await DeleteRootAsync(root); }
    }

    [Fact]
    public void BuiltInSessions_HaveSeparateLocalRendererState()
    {
        using var first = new BundledFileViewerSession();
        using var second = new BundledFileViewerSession();
        Assert.NotEqual(first.StateDirectory, second.StateDirectory);
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), first.StateDirectory, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), second.StateDirectory, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("docx", "Independent Word preview")]
    [InlineData("xlsx", "Independent Excel preview")]
    [InlineData("pptx", "Independent PowerPoint preview")]
    [InlineData("odt", "Independent OpenDocument text preview")]
    [InlineData("ods", "Independent OpenDocument spreadsheet preview")]
    [InlineData("odp", "Independent OpenDocument presentation preview")]
    [InlineData("odg", "Independent OpenDocument drawing preview")]
    public async Task OfficeDocuments_RenderToPdfWithoutOfficePreviewHandlers(string type, string expected)
    {
        string root = NewRoot();
        try
        {
            string path = Path.Combine(root, "Office sample." + type);
            await OfficePreviewFixtures.WriteAsync(path, type);
            byte[] original = await File.ReadAllBytesAsync(path);
            await RunOnUiAsync(async () =>
            {
                using var owner = CreateOwner();
                owner.Show();
                await using var viewer = new BundledFileViewerSession(stateDirectory: Path.Combine(root, "state"), offscreen: true);
                await viewer.ToggleAsync(owner, path);
                Assert.Contains("PDFViewer", viewer.CurrentPreview!.Renderer);
                Assert.Equal(path, viewer.CurrentPreview.Path);
                string rendered = viewer.CurrentPreview.SourcePath!;
                Assert.EndsWith(".pdf", rendered);
                Assert.NotEqual(path, rendered);
                var description = await viewer.InspectAsync();
                Assert.Contains(expected, description.DocumentText);
                string? captures = Environment.GetEnvironmentVariable("MULTIEXPLORER_VIEWER_CAPTURE");
                if (captures is not null) await viewer.InspectAsync(Path.Combine(captures, "office-" + type + ".png"));
                Assert.True(description.DocumentPageWidth >= description.DocumentViewportWidth * 0.9,
                    $"Office page width {description.DocumentPageWidth:F1}, viewport {description.DocumentViewportWidth:F1}.");
                Assert.True(description.DocumentPageWidth <= description.DocumentViewportWidth);
                Assert.True(description.DocumentPixelWidth >= description.DocumentPageWidth);
                Assert.Equal(original, await File.ReadAllBytesAsync(path));
                using (var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    Assert.True(exclusive.CanWrite);
                await ClosePreviewWithEscapeAsync(viewer);
                Assert.False(File.Exists(rendered));
            }, TimeSpan.FromMinutes(3));
        }
        finally { await DeleteRootAsync(root); }
    }

    [OptionalFact("MULTIEXPLORER_OFFICE_SAMPLE")]
    [Trait("Category", "Integration")]
    public async Task ExampleOfficeDocument_OpensAtPageWidthAndReusesTheConversion()
    {
        string path = OptionalTestEnvironment.Require("MULTIEXPLORER_OFFICE_SAMPLE");
        string root = NewRoot();
        try
        {
            byte[] original = await File.ReadAllBytesAsync(path);
            await using var renderer = new OfficeDocumentRenderer(Path.Combine(AppContext.BaseDirectory, "BuiltInViewer", "OfficeRenderer"));
            await renderer.WarmUpAsync();
            await RunOnUiAsync(async () =>
            {
                using var owner = CreateOwner();
                owner.Show();
                await using var viewer = new BundledFileViewerSession(stateDirectory: Path.Combine(root, "state"), offscreen: true,
                    officeRenderer: renderer);
                await viewer.PrepareAsync();
                int? rendererProcess = viewer.ProcessId;
                var timer = Stopwatch.StartNew();
                await viewer.ToggleAsync(owner, path);
                double firstSeconds = timer.Elapsed.TotalSeconds;
                var description = await viewer.InspectAsync();
                string? captures = Environment.GetEnvironmentVariable("MULTIEXPLORER_VIEWER_CAPTURE");
                if (captures is not null) await viewer.InspectAsync(Path.Combine(captures, "office-example-page-width.png"));
                Assert.True(description.DocumentPageWidth >= description.DocumentViewportWidth * 0.9,
                    $"Office page width {description.DocumentPageWidth:F1}, viewport {description.DocumentViewportWidth:F1}.");
                Assert.True(description.DocumentPageWidth <= description.DocumentViewportWidth);
                viewer.PreviewWindow!.Close();
                using var closed = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                while (viewer.PreviewWindow is not null || viewer.CurrentPreview is not null)
                    await Task.Delay(20, closed.Token);
                Assert.Equal(rendererProcess, viewer.ProcessId);
                timer.Restart();
                await viewer.ToggleAsync(owner, path);
                double repeatedSeconds = timer.Elapsed.TotalSeconds;
                Assert.Equal(rendererProcess, viewer.ProcessId);
                Assert.Equal(1, renderer.ConversionCount);
                Assert.Equal(1, renderer.CacheHitCount);
                Assert.Equal(original, await File.ReadAllBytesAsync(path));
                await viewer.ToggleAsync(owner, path);
                if (captures is not null)
                    await File.WriteAllTextAsync(Path.Combine(captures, "office-viewer-performance.json"),
                        JsonSerializer.Serialize(new { firstSeconds, repeatedSeconds, description.DocumentPageWidth, description.DocumentViewportWidth }));
                using Process process = Process.GetProcessById(rendererProcess!.Value);
                viewer.Dispose();
                using var stopped = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await process.WaitForExitAsync(stopped.Token);
                Assert.True(process.HasExited);
            }, TimeSpan.FromMinutes(3));
        }
        finally { await DeleteRootAsync(root); }
    }

    [Fact]
    public async Task FailedOfficePreview_SpaceRetriesTheSameFileWithoutClosingFirst()
    {
        string root = NewRoot();
        string previewRoot = Directory.CreateTempSubdirectory("MultiExplorer.OfficePreview.").FullName;
        string pdfPath = Path.Combine(previewRoot, "retry.pdf");
        await using var cleanup = new OfficeDocumentPreview(previewRoot, pdfPath);
        try
        {
            string path = Path.Combine(root, "retry.docx");
            await OfficePreviewFixtures.WriteAsync(path, "docx");
            await File.WriteAllTextAsync(pdfPath, SamplePdf(), Encoding.ASCII);
            await RunOnUiAsync(async () =>
            {
                using var owner = CreateOwner();
                owner.Show();
                var renderer = new FailingOnceOfficeRenderer(previewRoot, pdfPath);
                await using var viewer = new BundledFileViewerSession(stateDirectory: Path.Combine(root, "state"),
                    offscreen: true, officeRenderer: renderer);

                await Assert.ThrowsAsync<IOException>(() => viewer.ToggleAsync(owner, path));
                Assert.NotNull(viewer.PreviewWindow);
                Assert.Null(viewer.CurrentPreview);

                await viewer.ToggleAsync(owner, path);

                Assert.Equal(2, renderer.Attempts);
                Assert.NotNull(viewer.CurrentPreview);
                await ClosePreviewWithEscapeAsync(viewer);
                Assert.Null(viewer.CurrentPreview);
            });
        }
        finally { await DeleteRootAsync(root); }
    }

    [Fact]
    public async Task ClosingOfficePreview_CancelsConversion()
    {
        string root = NewRoot();
        try
        {
            string path = Path.Combine(root, "loading.docx");
            await File.WriteAllTextAsync(path, "Conversion cancellation fixture");
            await RunOnUiAsync(async () =>
            {
                using var owner = CreateOwner();
                owner.Show();
                var renderer = new PendingOfficeRenderer();
                await using var viewer = new BundledFileViewerSession(stateDirectory: Path.Combine(root, "state"), offscreen: true,
                    officeRenderer: renderer);
                Task opening = viewer.ToggleAsync(owner, path);
                await renderer.Started.Task.WaitAsync(TimeSpan.FromSeconds(25));
                viewer.PreviewWindow!.Close();
                await opening.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.True(renderer.Cancelled);
                Assert.Null(viewer.ProcessId);
            });
        }
        finally { await DeleteRootAsync(root); }
    }

    [Theory]
    [InlineData(".csv", ',', false)]
    [InlineData(".csv", ',', true)]
    [InlineData(".tsv", '\t', false)]
    [InlineData(".tsv", '\t', true)]
    [InlineData(".psv", '|', false)]
    [InlineData(".psv", '|', true)]
    public async Task DelimitedTablePreview_CellTextFollowsThemeAndLiveChanges(string extension, char delimiter, bool dark)
    {
        string root = NewRoot();
        try
        {
            string path = Path.Combine(root, "readable" + extension);
            string source = $"Name{delimiter}Value\n" + string.Concat(Enumerable.Range(1, 80)
                .Select(row => $"Readable row {row:D3}{delimiter}Synthetic value {row:D3}\n"));
            await File.WriteAllTextAsync(path, source);
            await RunOnUiAsync(async () =>
            {
                ApplicationTheme previous = ThemeManager.Current;
                try
                {
                    ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                    using var owner = CreateOwner();
                    owner.Show();
                    await using var viewer = new BundledFileViewerSession(stateDirectory: Path.Combine(root, "state"), offscreen: true);
                    await viewer.ToggleAsync(owner, path);
                    int? process = viewer.ProcessId;
                    int change = 0;
                    foreach (bool useDark in new[] { dark, !dark, dark })
                    {
                        ThemeManager.SetCurrent(useDark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                        viewer.ApplyTheme();
                        string background = useDark ? "#FF1E232B" : "#FFFAFAFA";
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                        MultiExplorer.ViewerHost.ViewerHostMessage description;
                        do
                        {
                            description = await viewer.InspectAsync(cancellationToken: timeout.Token);
                            if (description.IsBusy || description.ContentBackground != background
                                || description.DocumentText?.Contains("Readable row 002", StringComparison.Ordinal) != true)
                                await Task.Delay(40, timeout.Token);
                            else break;
                        } while (true);
                        Assert.Contains("CsvViewer", description.Renderer);
                        Assert.Equal(useDark ? "#FFE7ECF3" : "#FF191919", Assert.Single(description.TableCellForegrounds!));
                        Assert.Equal(process, viewer.ProcessId);
                        // Inspect rendered glyphs as well as dependency-property values.
                        await Task.Delay(80, timeout.Token);
                        string capture = Path.Combine(root, $"table-{extension[1..]}-{dark}-{change++}-{useDark}.png");
                        await viewer.InspectAsync(capture, timeout.Token);
                        using var image = new Bitmap(capture);
                        int readablePixels = 0;
                        for (int y = 0; y < Math.Min(300, image.Height - 20); y++)
                            for (int x = 12; x < Math.Min(400, image.Width - 20); x++)
                            {
                                Color pixel = image.GetPixel(x, y);
                                if (useDark ? pixel.R > 170 && pixel.G > 180 && pixel.B > 190
                                    : pixel.R < 90 && pixel.G < 90 && pixel.B < 90)
                                    readablePixels++;
                            }
                        Assert.True(readablePixels > 100, "The table must render readable text against its row backgrounds.");
                        if (Environment.GetEnvironmentVariable("MULTIEXPLORER_VIEWER_CAPTURE") is { } captures)
                        {
                            Directory.CreateDirectory(captures);
                            File.Copy(capture, Path.Combine(captures, Path.GetFileName(capture)), overwrite: true);
                        }
                    }
                }
                finally { ThemeManager.SetCurrent(previous); }
            });
        }
        finally { await DeleteRootAsync(root); }
    }

    [Theory]
    [InlineData(".ps1", false)]
    [InlineData(".ps1", true)]
    [InlineData(".cs", false)]
    [InlineData(".cs", true)]
    [InlineData(".txt", false)]
    [InlineData(".txt", true)]
    [InlineData(".jsonl", false)]
    [InlineData(".jsonl", true)]
    public async Task TextPreview_FollowsApplicationThemeAndLiveChanges(string extension, bool dark)
    {
        string root = NewRoot();
        try
        {
            string path = Path.Combine(root, "colors" + extension);
            string sample = extension switch
            {
                ".cs" => "// A readable source comment\npublic sealed class Example\n{\n    private readonly string _name = \"World\";\n    public int Count => 42;\n}\n",
                ".ps1" => "# A readable PowerShell comment\nparam([string]$Name = 'World')\nWrite-Host \"Hello $Name\"\n$Count = 42\n",
                ".jsonl" => "{\"name\":\"World\",\"count\":42,\"enabled\":true}\n",
                _ => "A readable plain text preview.\nThe text remains intact when the theme changes.\n",
            };
            string source = string.Concat(Enumerable.Repeat(sample, 25));
            await File.WriteAllTextAsync(path, source);
            await RunOnUiAsync(async () =>
            {
                ApplicationTheme previous = ThemeManager.Current;
                try
                {
                    ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                    using var owner = CreateOwner();
                    owner.Show();
                    await using var viewer = new BundledFileViewerSession(stateDirectory: Path.Combine(root, "state"), offscreen: true);
                    await viewer.ToggleAsync(owner, path);
                    int? process = viewer.ProcessId;
                    foreach (bool useDark in new[] { dark, !dark, dark })
                    {
                        ThemeManager.SetCurrent(useDark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                        viewer.ApplyTheme();
                        string background = useDark ? "#FF1E232B" : "#FFFAFAFA";
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                        MultiExplorer.ViewerHost.ViewerHostMessage description;
                        do
                        {
                            description = await viewer.InspectAsync(cancellationToken: timeout.Token);
                            if (description.IsBusy || description.ContentBackground != background) await Task.Delay(40, timeout.Token);
                        } while (description.IsBusy || description.ContentBackground != background);
                        Assert.Equal(background, description.Background);
                        Assert.Equal(useDark ? "#FFE7ECF3" : "#FF191919", description.Foreground);
                        Assert.Equal(useDark ? "Dark" : "Light", description.Theme);
                        Assert.Equal(source, description.DocumentText);
                        Assert.Equal(process, viewer.ProcessId);
                        Assert.Equal(ThemeManager.Background, viewer.PreviewWindow!.BackColor);
                        string capture = Path.Combine(root, $"code-{extension[1..]}-{useDark}.png");
                        await Task.Delay(80, timeout.Token);
                        await viewer.InspectAsync(capture, timeout.Token);
                        using var image = new Bitmap(capture);
                        int darkPixels = 0;
                        int gutterPixels = 0;
                        int gutterSamples = 0;
                        int syntaxPixels = 0;
                        for (int y = 0; y < image.Height; y += 3)
                            for (int x = 0; x < image.Width; x += 3)
                            {
                                Color pixel = image.GetPixel(x, y);
                                if (pixel.GetBrightness() < .3f) darkPixels++;
                                if (pixel.B > 120 && pixel.G > 90 && pixel.B - pixel.R > 40) syntaxPixels++;
                                if (x >= image.Width - 13)
                                {
                                    gutterSamples++;
                                    if (pixel.GetBrightness() < .6f) gutterPixels++;
                                }
                            }
                        int samples = ((image.Width + 2) / 3) * ((image.Height + 2) / 3);
                        if (useDark)
                        {
                            Assert.True(darkPixels > samples * .75, "The rendered text canvas must be dark.");
                            Assert.True(gutterPixels > gutterSamples * .9, "The rendered scrollbar gutter must be dark.");
                            if (extension != ".txt") Assert.True(syntaxPixels > 20, "Syntax keywords must use a readable dark palette.");
                        }
                        else Assert.True(darkPixels < samples * .2, "The rendered text canvas must be light.");
                        if (Environment.GetEnvironmentVariable("MULTIEXPLORER_VIEWER_CAPTURE") is { } captures)
                        {
                            Directory.CreateDirectory(captures);
                            File.Copy(capture, Path.Combine(captures, Path.GetFileName(capture)), true);
                        }
                    }
                    await viewer.ToggleAsync(owner, path);
                }
                finally { ThemeManager.SetCurrent(previous); }
            });
        }
        finally { await DeleteRootAsync(root); }
    }

    [Theory]
    [InlineData(".rtf")]
    [InlineData(".html")]
    [InlineData(".pdf")]
    public async Task AuthoredDocumentColors_ArePreservedInDarkMode(string extension)
    {
        string root = NewRoot();
        try
        {
            string path = Path.Combine(root, "authored" + extension);
            string source = extension switch
            {
                ".rtf" => "{\\rtf1\\ansi{\\colortbl;\\red220\\green30\\blue30;}\\fs32\\cf1 Authored red text\\par}",
                ".html" => "<!doctype html><html><head><style>body{background:#f5efe1;color:#3c1e0a}</style></head><body><h1>Authored page colors</h1></body></html>",
                _ => SamplePdf(),
            };
            await File.WriteAllTextAsync(path, source);
            await RunOnUiAsync(async () =>
            {
                ApplicationTheme previous = ThemeManager.Current;
                try
                {
                    ThemeManager.SetCurrent(ApplicationTheme.Dark);
                    using var owner = CreateOwner();
                    owner.Show();
                    await using var viewer = new BundledFileViewerSession(stateDirectory: Path.Combine(root, "state"), offscreen: true);
                    await viewer.ToggleAsync(owner, path);
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                    MultiExplorer.ViewerHost.ViewerHostMessage description;
                    bool ready;
                    do
                    {
                        description = await viewer.InspectAsync(cancellationToken: timeout.Token);
                        ready = !description.IsBusy && (extension switch
                        {
                            ".html" => description.DocumentText?.Contains("rgb(245, 239, 225)", StringComparison.Ordinal) == true,
                            ".pdf" => description.DocumentPageWidth > 0,
                            _ => description.ContentBackground == "#FFF5F5F5",
                        });
                        if (!ready) await Task.Delay(50, timeout.Token);
                    } while (!ready);
                    Assert.Equal("Dark", description.Theme);
                    Assert.Equal("#FF1E232B", description.Background);
                    string capture = Path.Combine(root, $"authored-{extension[1..]}-dark.png");
                    await viewer.InspectAsync(capture, timeout.Token);
                    if (extension != ".html")
                    {
                        using var image = new Bitmap(capture);
                        int lightPixels = 0;
                        int redPixels = 0;
                        for (int y = 0; y < image.Height; y += 2)
                            for (int x = 0; x < image.Width; x += 2)
                            {
                                Color pixel = image.GetPixel(x, y);
                                if (pixel.R > 230 && pixel.G > 230 && pixel.B > 230) lightPixels++;
                                if (pixel.R > 170 && pixel.G < 100 && pixel.B < 100) redPixels++;
                            }
                        Assert.True(lightPixels > image.Width * image.Height / 4 * .3, "The authored document page must retain its light canvas.");
                        if (extension == ".rtf") Assert.True(redPixels > 20, "The authored rich-text color must be preserved.");
                    }
                    if (Environment.GetEnvironmentVariable("MULTIEXPLORER_VIEWER_CAPTURE") is { } captures)
                    {
                        Directory.CreateDirectory(captures);
                        File.Copy(capture, Path.Combine(captures, Path.GetFileName(capture)), true);
                    }
                }
                finally { ThemeManager.SetCurrent(previous); }
            });
        }
        finally { await DeleteRootAsync(root); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Appearance_RemainsScopedToCurrentContentAcrossFormatAndThemeChanges(bool initiallyDark)
    {
        string root = NewRoot();
        try
        {
            string markdown = Path.Combine(root, "appearance.md");
            string html = Path.Combine(root, "authored.html");
            string code = Path.Combine(root, "appearance.cs");
            const string markdownSource = "# Generated appearance heading\n\nThe generated document follows the viewer theme.\n";
            const string htmlSource = "<!doctype html><html><head><style>body{background:#f5efe1;color:#3c1e0a}</style></head><body><h1>Authored appearance heading</h1></body></html>";
            const string codeSource = "// Appearance remains scoped to this file.\npublic sealed class AppearanceExample\n{\n    public int Count => 42;\n}\n";
            await File.WriteAllTextAsync(markdown, markdownSource);
            await File.WriteAllTextAsync(html, htmlSource);
            await File.WriteAllTextAsync(code, codeSource);
            await RunOnUiAsync(async () =>
            {
                ApplicationTheme previous = ThemeManager.Current;
                try
                {
                    ThemeManager.SetCurrent(initiallyDark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                    using var owner = CreateOwner();
                    owner.Show();
                    await using var viewer = new BundledFileViewerSession(stateDirectory: Path.Combine(root, "state"), offscreen: true);
                    int? process = null;
                    foreach (string path in new[] { markdown, html, code, markdown })
                    {
                        await viewer.ToggleAsync(owner, path);
                        Assert.NotNull(viewer.ProcessId);
                        process ??= viewer.ProcessId;
                        // Change theme before waiting for browser/content readiness,
                        // then change it again once the document is visible.
                        foreach (bool dark in new[] { !initiallyDark, initiallyDark })
                        {
                            ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                            viewer.ApplyTheme();
                            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                            MultiExplorer.ViewerHost.ViewerHostMessage description;
                            bool ready;
                            do
                            {
                                description = await viewer.InspectAsync(cancellationToken: timeout.Token);
                                ready = !description.IsBusy;
                                if (path == code)
                                {
                                    ready &= description.DocumentText == codeSource
                                        && description.ContentBackground == (dark ? "#FF1E232B" : "#FFFAFAFA");
                                }
                                else
                                {
                                    string? json = description.DocumentText?.StartsWith('"') == true
                                        ? JsonSerializer.Deserialize<string>(description.DocumentText) : null;
                                    ready &= json?.StartsWith('{') == true;
                                    if (ready)
                                    {
                                        using JsonDocument document = JsonDocument.Parse(json!);
                                        string background = path == html ? "rgb(245, 239, 225)"
                                            : dark ? "rgb(30, 35, 43)" : "rgb(250, 250, 250)";
                                        ready = document.RootElement.GetProperty("background").GetString() == background
                                            && document.RootElement.GetProperty("text").GetString()!.Contains(
                                                path == html ? "Authored appearance heading" : "Generated appearance heading", StringComparison.Ordinal)
                                            && description.BrowserTheme == (dark ? "Dark" : "Light");
                                    }
                                }
                                ready &= description.Theme == (dark ? "Dark" : "Light");
                                if (!ready) await Task.Delay(40, timeout.Token);
                            } while (!ready);
                            Assert.Equal(process, viewer.ProcessId);
                            Assert.Equal(path, description.Path);
                            Assert.Equal(dark ? "#FF1E232B" : "#FFFAFAFA", description.Background);
                        }
                    }
                }
                finally { ThemeManager.SetCurrent(previous); }
            });
            Assert.Equal(markdownSource, await File.ReadAllTextAsync(markdown));
            Assert.Equal(htmlSource, await File.ReadAllTextAsync(html));
            Assert.Equal(codeSource, await File.ReadAllTextAsync(code));
        }
        finally { await DeleteRootAsync(root); }
    }

    [Fact]
    public Task ViewerWindow_FollowsLiveThemeChangesWithoutChangingText() => RunOnUiAsync(() =>
    {
        ApplicationTheme previous = ThemeManager.Current;
        try
        {
            using var owner = CreateOwner();
            owner.Show();
            using var window = new BuiltInFileViewerForm(owner);
            window.SetFile("theme-preview.ps1");
            window.Show(owner);
            const string source = "# Preview text remains unchanged\nWrite-Output 'Theme preview'\n";
            window.ShowTextPreview(source);
            foreach (ApplicationTheme theme in new[] { ApplicationTheme.Dark, ApplicationTheme.Light, ApplicationTheme.Dark })
            {
                ThemeManager.SetCurrent(theme);
                window.ApplyTheme();
                Assert.Equal(ThemeManager.Background, window.BackColor);
                Assert.Equal(ThemeManager.Text, Find<Label>(window, "lblViewer").ForeColor);
                var content = Find<RichTextBox>(window, "rtbTextPreview");
                Assert.Equal(source, content.Text);
                Assert.True(content.ReadOnly);
                Assert.Equal(BuiltInFileViewerForm.ViewerBackground, content.BackColor);
                Assert.Equal(BuiltInFileViewerForm.ViewerForeground, content.ForeColor);
                if (Environment.GetEnvironmentVariable("MULTIEXPLORER_VIEWER_CAPTURE") is { Length: > 0 } directory)
                {
                    Directory.CreateDirectory(directory);
                    using var image = new Bitmap(window.Width, window.Height);
                    window.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                    image.Save(Path.Combine(directory, "viewer-controls-" + theme + ".png"));
                }
            }
        }
        finally { ThemeManager.SetCurrent(previous); }
        return Task.CompletedTask;
    });

    [Fact]
    public async Task StartupFailure_StaysVisibleInTheBuiltInWindow()
    {
        string root = NewRoot();
        try
        {
            await RunOnUiAsync(async () =>
            {
                using var owner = CreateOwner();
                owner.Show();
                await using var viewer = new BundledFileViewerSession(directory: root, stateDirectory: Path.Combine(root, "state"), offscreen: true);
                await Assert.ThrowsAsync<FileNotFoundException>(() => viewer.ToggleAsync(owner, "document.md"));
                Assert.True(viewer.PreviewWindow!.Visible);
                Assert.Contains("renderer is missing", Find<Label>(viewer.PreviewWindow, "lblStatus").Text);
                viewer.PreviewWindow.Close();
            });
        }
        finally { await DeleteRootAsync(root); }
    }

    [Fact]
    public Task BuiltInFailure_NeverFallsBackToExternalQuickLook() => RunOnUiAsync(async () =>
    {
        using var owner = CreateOwner();
        owner.Show();
        using var builtIn = new TestViewer { OnToggle = () => Task.FromException(new IOException("Renderer failure")) };
        int external = 0;
        using var controller = new FilePreviewController((_, _) =>
        {
            external++;
            return Task.FromResult<QuickLookFailure?>(null);
        }, builtIn);
        await Assert.ThrowsAsync<IOException>(() => controller.ToggleAsync(owner, FileViewerMode.BuiltIn, "document.md"));
        Assert.Equal(0, external);
    });

    [Fact]
    public Task SpaceWhileOpening_DoesNotQueueAnotherPreviewToggle() => RunOnUiAsync(async () =>
    {
        using var owner = CreateOwner();
        owner.Show();
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var builtIn = new TestViewer { OnToggle = () => opened.Task };
        using var controller = new FilePreviewController(builtInViewer: builtIn);
        Task opening = controller.ToggleAsync(owner, FileViewerMode.BuiltIn, "document.md");
        await controller.ToggleAsync(owner, FileViewerMode.BuiltIn, "document.md");
        Assert.Single(builtIn.Paths);
        opened.SetResult();
        await opening;
    });

    [Theory]
    [InlineData(1f, false)]
    [InlineData(1.5f, false)]
    [InlineData(2f, false)]
    [InlineData(2.5f, false)]
    [InlineData(1f, true)]
    [InlineData(1.5f, true)]
    [InlineData(2f, true)]
    [InlineData(2.5f, true)]
    public Task BuiltInWindow_LayoutAndKeyboardRemainUsable(float scale, bool dark) => RunOnUiAsync(() =>
    {
        ApplicationTheme previous = ThemeManager.Current;
        try
        {
            ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
            using var owner = CreateOwner();
            owner.Show();
            using var window = new BuiltInFileViewerForm(owner);
            using var font = new Font(window.Font.FontFamily, window.Font.Size * scale);
            window.Font = font;
            window.Scale(new SizeF(scale, scale));
            window.StartPosition = FormStartPosition.Manual;
            window.Location = new Point(-30000, -30000);
            window.SetFile("A document with a long filename.md");
            window.Show(owner);
            Assert.Equal(ThemeManager.Background, window.BackColor);
            Assert.Equal(ThemeManager.Text, Find<Label>(window, "lblViewer").ForeColor);
            Assert.False(Find<RoundedButton>(window, "btnOpen").UseLightPalette);
            Assert.Equal(BuiltInFileViewerForm.ViewerBackground, Find<Control>(window, "pnlPreview").BackColor);
            foreach (string name in new[] { "btnOpen", "btnClose", "btnBack", "btnForward", "lblViewer", "lblStatus", "pnlPreview" })
            {
                Control control = window.Controls.Find(name, true).Single();
                Rectangle bounds = window.RectangleToClient(control.RectangleToScreen(control.ClientRectangle));
                Assert.True(window.ClientRectangle.Contains(bounds), name + " is outside the viewer.");
                if (control is Button or Label)
                    Assert.True(control.Height >= control.GetPreferredSize(new Size(control.Width, 0)).Height, name + " clips its text.");
            }
            var close = Find<RoundedButton>(window, "btnClose");
            Message repeat = Message.Create(window.PreviewHandle, 0x100, (nint)Keys.Space, (nint)(1L << 30));
            Assert.False(window.PreFilterMessage(ref repeat));
            Assert.False(window.IsDisposed);
            Message escape = Message.Create(close.Handle, 0x100, (nint)Keys.Escape, 0);
            Assert.True(window.PreFilterMessage(ref escape));
            Assert.True(window.IsDisposed);
        }
        finally { ThemeManager.SetCurrent(previous); }
        return Task.CompletedTask;
    });

    private static async Task ClosePreviewWithEscapeAsync(BundledFileViewerSession viewer)
    {
        BuiltInFileViewerForm window = Assert.IsType<BuiltInFileViewerForm>(viewer.PreviewWindow);
        Message escape = Message.Create(window.PreviewHandle, 0x100, (nint)Keys.Escape, 0);
        // This is a synthetic unmodified Esc. Physical modifiers on the user's
        // desktop must not change the keyboard state of this test's UI thread.
        byte[] previous = new byte[256];
        Assert.True(NativeMethods.GetKeyboardState(previous));
        try
        {
            Assert.True(NativeMethods.SetKeyboardState(new byte[256]));
            Assert.True(window.PreFilterMessage(ref escape));
        }
        finally { NativeMethods.SetKeyboardState(previous); }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (viewer.PreviewWindow is not null || viewer.CurrentPreview is not null)
            await Task.Delay(10, timeout.Token);
        // Esc closes the form before queued PDF/file cleanup completes.
        // A subsequent command joins that cleanup through the session gate.
        await viewer.InspectAsync(cancellationToken: timeout.Token);
    }

    private sealed class FailingOnceOfficeRenderer(string directory, string path) : IOfficeDocumentRenderer
    {
        internal int Attempts { get; private set; }
        public bool CanRender(string path) => Path.GetExtension(path).Equals(".docx", StringComparison.OrdinalIgnoreCase);
        public Task<OfficeDocumentPreview> RenderAsync(string source, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Attempts++;
            return Attempts == 1
                ? Task.FromException<OfficeDocumentPreview>(new IOException("The document could not be loaded."))
                : Task.FromResult(new OfficeDocumentPreview(directory, path));
        }
    }

    private sealed class PendingOfficeRenderer : IOfficeDocumentRenderer
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Cancelled { get; private set; }
        public bool CanRender(string path) => Path.GetExtension(path).Equals(".docx", StringComparison.OrdinalIgnoreCase);
        public async Task<OfficeDocumentPreview> RenderAsync(string path, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, cancellationToken); }
            catch (OperationCanceledException) { Cancelled = true; throw; }
            throw new InvalidOperationException("The pending conversion should only finish through cancellation.");
        }
    }

    private sealed class TestViewer : IBuiltInFileViewer
    {
        internal readonly List<string> Paths = [];
        internal int Closes;
        internal Func<Task>? OnToggle;
        public Task ToggleAsync(Control owner, string path, CancellationToken cancellationToken = default)
        { Paths.Add(path); return OnToggle?.Invoke() ?? Task.CompletedTask; }
        public void ApplyTheme() { }
        public void Close() => Closes++;
        public void Dispose() { }
    }

    private static T Find<T>(Control parent, string name) where T : Control => (T)parent.Controls.Find(name, true).Single();
    private static Form CreateOwner() => new()
    { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-30000, -30000) };
    private static string NewRoot() => Directory.CreateTempSubdirectory("MultiExplorer.Viewer.Tests.").FullName;
    private static async Task DeleteRootAsync(string root)
    {
        string full = Path.GetFullPath(root);
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), full, StringComparison.OrdinalIgnoreCase);
        // Chromium can finish flushing its private profile after the host exits.
        for (int attempt = 0; attempt < 150; attempt++)
        {
            try { Directory.Delete(full, true); return; }
            catch (IOException) when (attempt < 149) { await Task.Delay(100); }
            catch (UnauthorizedAccessException) when (attempt < 149) { await Task.Delay(100); }
        }
    }

    internal static async Task RunOnUiAsync(Func<Task> action, TimeSpan? timeout = null)
    {
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException, true);
            Application.EnableVisualStyles();
            using var context = new ApplicationContext();
            using var dispatcher = new Control();
            _ = dispatcher.Handle;
            dispatcher.BeginInvoke(async () =>
            {
                try { await action(); complete.TrySetResult(); }
                catch (Exception ex) { complete.TrySetException(ex); }
                finally { context.ExitThread(); }
            });
            Application.Run(context);
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await complete.Task.WaitAsync(timeout ?? TimeSpan.FromSeconds(70));
    }

    internal static string SamplePdf()
    {
        const string content = "BT /F1 20 Tf 40 720 Td (Sharp PDF document text) Tj 0 -36 Td /F1 12 Tf (Rendered by the full PDF viewer, with zoom.) Tj ET\n";
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>", $"<< /Length {content.Length} >>\nstream\n{content}endstream",
        ];
        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (int index = 0; index < objects.Length; index++)
        { offsets.Add(pdf.Length); pdf.Append($"{index + 1} 0 obj\n{objects[index]}\nendobj\n"); }
        int xref = pdf.Length;
        pdf.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (int offset in offsets) pdf.Append($"{offset:D10} 00000 n \n");
        return pdf.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n").ToString();
    }
}
