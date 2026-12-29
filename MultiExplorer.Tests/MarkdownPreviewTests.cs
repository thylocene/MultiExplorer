using System.Net;
using System.Text;

namespace MultiExplorer.Tests;

public sealed class MarkdownPreviewTests
{
    private const string Source = @"C:\Documents\Notes #1 & café\PERFORMANCE_INDEX.md";

    [Theory]
    [InlineData("PERFORMANCE_REPORT.txt", "PERFORMANCE_REPORT.txt")]
    [InlineData("./reports/summary.txt", "reports/summary.txt")]
    [InlineData("../summary.txt", "../summary.txt")]
    [InlineData("reports/summary%20one.txt", "reports/summary%20one.txt")]
    [InlineData("reports/summary(1).txt", "reports/summary(1).txt")]
    [InlineData("reports/caf%C3%A9.txt#details", "reports/caf%C3%A9.txt#details")]
    [InlineData("summary.txt?download=1&format=text#details", "summary.txt?download=1&format=text#details")]
    [InlineData("<summary one.txt>", "summary one.txt")]
    [InlineData(@"reports/summary\(1\).txt", "reports/summary(1).txt")]
    public void RelativeLink_ResolvesFromOriginalDirectory(string destination, string url)
    {
        string result = MarkdownPreviewCache.ResolveFileLinks($"[Original **summary**]({destination} \"Report\")", Source);
        string expected = new Uri(new Uri(new Uri(Source).AbsoluteUri), url).AbsoluteUri.Replace("&", "&amp;", StringComparison.Ordinal);
        Assert.Equal($"<a href=\"{expected}\" title=\"Report\">Original <strong>summary</strong></a>", result);
        Assert.DoesNotContain("quicklook", result, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("#historical-proposals")]
    [InlineData("https://example.com/report?q=one#section")]
    [InlineData("http://example.com")]
    [InlineData("mailto:reader@example.com")]
    [InlineData("//example.com/report")]
    [InlineData("data:image/png;base64,AAAA")]
    [InlineData("custom:report")]
    [InlineData("")]
    public void OtherLinks_StayUnchanged(string destination)
    {
        string content = $"[Link]({destination})";
        Assert.Same(content, MarkdownPreviewCache.ResolveFileLinks(content, Source));
    }

    [Fact]
    public void ExplicitFileLink_RemainsAUsableHtmlLink()
    {
        const string url = "file:///C:/Reports/summary%20one.txt";
        Assert.Equal($"<a href=\"{url}\">Report</a>",
            MarkdownPreviewCache.ResolveFileLinks($"[Report]({url})", Source));
    }

    [Fact]
    public void TablesAndReferences_KeepTheirFormattingAndResolveEveryUse()
    {
        const string content = """
            ---
            title: [Not a link](metadata.txt)
            ---
            # Historical proposals

            | Document | Description |
            | --- | --- |
            | [Original summary][report] | Nine opportunities |

            [report]: <PERFORMANCE_REPORT.txt> "Original report"

            Also [report][] and [report].
            """;
        string url = new Uri(new Uri(Source), "PERFORMANCE_REPORT.txt").AbsoluteUri.Replace("&", "&amp;", StringComparison.Ordinal);
        string html = $"<a href=\"{url}\" title=\"Original report\">";
        string expected = content.Replace("[Original summary][report]", html + "Original summary</a>", StringComparison.Ordinal)
            .Replace("[report][]", html + "report</a>", StringComparison.Ordinal)
            .Replace("Also " + html + "report</a> and [report].", "Also " + html + "report</a> and " + html + "report</a>.", StringComparison.Ordinal);
        Assert.Equal(expected, MarkdownPreviewCache.ResolveFileLinks(content, Source));
    }

    [Fact]
    public void CodeAndEscapedExamples_AreNotTreatedAsLinks()
    {
        const string content = """
            `[Example](relative.txt)`

            ```markdown
            [Example](relative.txt)
            ```

                [Example](relative.txt)

            \[Example](relative.txt)
            """;
        Assert.Same(content, MarkdownPreviewCache.ResolveFileLinks(content, Source));
    }

    [Fact]
    public void NestedImage_ResolvesWithItsEnclosingLink()
    {
        string result = MarkdownPreviewCache.ResolveFileLinks("[![Chart](images/chart.png \"A chart\")](reports/chart.txt)", Source);
        string image = new Uri(new Uri(Source), "images/chart.png").AbsoluteUri.Replace("&", "&amp;", StringComparison.Ordinal);
        string report = new Uri(new Uri(Source), "reports/chart.txt").AbsoluteUri.Replace("&", "&amp;", StringComparison.Ordinal);
        Assert.Equal($"<a href=\"{report}\"><img src=\"{image}\" alt=\"Chart\" title=\"A chart\" /></a>", result);
    }

    [Fact]
    public void InlineHtml_PreservesEscapedPunctuationAndTableDelimiters()
    {
        const string content = """
            | Report | Value |
            | --- | --- |
            | [A \| \*literal\* \[x\] `*code*`](report.txt "A \| B") | Nine |
            """;
        string result = MarkdownPreviewCache.ResolveFileLinks(content, Source);
        Assert.Contains("title=\"A &#124; B\"", result);
        Assert.Contains(">A &#124; &#42;literal&#42; &#91;x&#93; <code>&#42;code&#42;</code></a>", result);
        Assert.Equal(9, result.Count(character => character == '|'));
    }

    [Fact]
    public void ImageAltText_DoesNotCreateAFileLink()
    {
        const string content = "![An [example](report.txt)](https://example.com/image.png)";
        Assert.Same(content, MarkdownPreviewCache.ResolveFileLinks(content, Source));
    }

    [Fact]
    public async Task Cache_PreservesSourcesReusesPathsRefreshesContentAndCleansUp()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.Markdown.Tests.").FullName;
        string? cacheRoot = null;
        try
        {
            string first = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "one")).FullName, "same.md");
            string second = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "two")).FullName, "same.md");
            const string content = "# Original\n\n[Summary](report.txt)\n";
            await File.WriteAllTextAsync(first, content, Encoding.Unicode);
            await File.WriteAllTextAsync(second, content);
            byte[] original = await File.ReadAllBytesAsync(first);
            await using (var cache = new MarkdownPreviewCache())
            {
                string firstPreview = await cache.PrepareAsync(first);
                cacheRoot = Directory.GetParent(Path.GetDirectoryName(firstPreview)!)!.FullName;
                Assert.StartsWith(Path.GetTempPath(), firstPreview, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(Path.GetFileName(first), Path.GetFileName(firstPreview));
                Assert.Equal(firstPreview, await cache.PrepareAsync(first));
                string secondPreview = await cache.PrepareAsync(second);
                Assert.NotEqual(firstPreview, secondPreview);
                Assert.Contains(new Uri(Path.Combine(root, "one", "report.txt")).AbsoluteUri, await File.ReadAllTextAsync(firstPreview));
                Assert.Contains(new Uri(Path.Combine(root, "two", "report.txt")).AbsoluteUri, await File.ReadAllTextAsync(secondPreview));
                Assert.Equal(original, await File.ReadAllBytesAsync(first));
                await File.WriteAllTextAsync(first, content.Replace("Original", "Updated", StringComparison.Ordinal));
                Assert.Equal(firstPreview, await cache.PrepareAsync(first));
                Assert.Contains("# Updated", await File.ReadAllTextAsync(firstPreview));
            }
            Assert.False(Directory.Exists(cacheRoot));
        }
        finally { DeleteTestRoot(root); }
    }

    [Fact]
    public async Task Cache_ProtectsAllMarkdownAndLeavesOtherFilesAtTheirOriginalPaths()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.Markdown.Tests.").FullName;
        try
        {
            await using var cache = new MarkdownPreviewCache();
            foreach (string filename in new[] { "code.txt", "only-web.md", "diagram.mmd" })
            {
                string path = Path.Combine(root, filename);
                await File.WriteAllTextAsync(path, "# Document\n\n[Web](https://example.com)\n\n[Heading](#document)");
                string prepared = await cache.PrepareAsync(path);
                if (filename == "code.txt") Assert.Equal(path, prepared);
                else
                {
                    Assert.NotEqual(path, prepared);
                    Assert.Equal(await File.ReadAllTextAsync(path), WebUtility.HtmlDecode(await File.ReadAllTextAsync(prepared)));
                }
            }
            string missing = Path.Combine(root, "missing.md");
            Assert.Equal(missing, await cache.PrepareAsync(missing));
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.PrepareAsync(missing, cancelled.Token));
        }
        finally { DeleteTestRoot(root); }
    }

    [Theory]
    [InlineData("<a href=\"report.txt\">Report</a>")]
    [InlineData("<A title='x > y' HREF = 'report.txt'>Report</A>")]
    [InlineData("<div>\n<a href=report.txt onclick='old()'>Report</a>\n</div>")]
    [InlineData("[<img src='chart.png' alt='Chart'>](report.txt)")]
    public void HtmlLinks_ResolveAndUseThePreviewCallback(string content)
    {
        var targets = new List<string>();
        string result = MarkdownPreviewCache.ResolveFileLinks(content, Source, previewLink: target =>
        { targets.Add(target); return "http://127.0.0.1:1234/callback"; });
        Assert.Contains(new Uri(new Uri(Source), "report.txt").AbsoluteUri, targets);
        Assert.Contains("127.0.0.1:1234/callback", result);
        Assert.DoesNotContain("old()", result);
        if (content.Contains("<img", StringComparison.Ordinal))
            Assert.Contains(new Uri(new Uri(Source), "chart.png").AbsoluteUri, WebUtility.HtmlDecode(result));
    }

    [Fact]
    public void HtmlExamplesCommentsAndRawText_ArePreserved()
    {
        const string content = """
            `<a href="report.txt">Example</a>`

            ```html
            <img src="chart.png">
            </textarea>
            ```

            <!-- <a href="report.txt">Comment</a> -->

            <script>const example = '<a href="report.txt">Example</a>';</script>

            <style>p:before { content: '<img src="chart.png">'; }</style>
            """;
        Assert.Same(content, MarkdownPreviewCache.ResolveFileLinks(content, Source, previewLink: _ => throw new InvalidOperationException()));
    }

    [Theory]
    [InlineData("# Title\n\n```html\n</textarea>\n&lt;tag&gt; &#123; &amp;\n```\n\n# After")]
    [InlineData("# 日本語 😀 café\n\n`&lt;` and <strong>HTML &amp; entities</strong>")]
    public async Task TemplateEncoding_RoundTripsOriginalCodeEntitiesAndUnicode(string content)
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.Markdown.Tests.").FullName;
        try
        {
            string path = Path.Combine(root, "code.md");
            await File.WriteAllTextAsync(path, content);
            await using var cache = new MarkdownPreviewCache();
            string prepared = await File.ReadAllTextAsync(await cache.PrepareAsync(path));
            Assert.DoesNotContain("</textarea>", prepared, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(content, WebUtility.HtmlDecode(prepared));
            Assert.Equal(content, await File.ReadAllTextAsync(path));
        }
        finally { DeleteTestRoot(root); }
    }

    [Fact]
    public async Task Cache_ReusesParsingButDetectsEditsWithIdenticalMetadataAndRecreatesSnapshots()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.Markdown.Tests.").FullName;
        try
        {
            string path = Path.Combine(root, "cache.md");
            await File.WriteAllTextAsync(path, "[One](one.txt)");
            DateTime timestamp = File.GetLastWriteTimeUtc(path);
            int registrations = 0;
            await using var cache = new MarkdownPreviewCache(_ => "http://127.0.0.1/" + ++registrations);
            string prepared = await cache.PrepareAsync(path);
            DateTime snapshotTimestamp = File.GetLastWriteTimeUtc(prepared);
            Assert.Equal(prepared, await cache.PrepareAsync(path));
            Assert.Equal(1, registrations);
            Assert.Equal(snapshotTimestamp, File.GetLastWriteTimeUtc(prepared));
            await File.WriteAllTextAsync(path, "[Two](two.txt)");
            File.SetLastWriteTimeUtc(path, timestamp);
            Assert.Equal(prepared, await cache.PrepareAsync(path));
            Assert.Equal(2, registrations);
            Assert.Contains("two.txt", await File.ReadAllTextAsync(prepared));
            File.Delete(prepared);
            Assert.Equal(prepared, await cache.PrepareAsync(path));
            Assert.Equal(2, registrations);
            Assert.True(File.Exists(prepared));
        }
        finally { DeleteTestRoot(root); }
    }

    [Fact]
    public void FileLinksToTheSameDocument_ScrollLocallyWithoutReloadingQuickLook()
    {
        string result = MarkdownPreviewCache.ResolveFileLinks("[Details](PERFORMANCE_INDEX.md#details)", Source,
            previewLink: _ => throw new InvalidOperationException("A same-document link needs no provider navigation."));
        Assert.Contains("href=\"#details\"", result);
        Assert.Contains("scrollIntoView", result);
    }

    [Theory]
    [InlineData("![Square](chart.svg)")]
    [InlineData("![Square](chart.svg#square)")]
    [InlineData("<img src='chart.svg' width='48' height='48'>")]
    [InlineData("<img src='chart%20%231%20%26%20caf%C3%A9.SVG#square'>")]
    [InlineData("[![Square](chart.svg)](report.txt)")]
    public async Task SvgImages_UseAnExplicitMimeTypeAndPreserveTheOriginal(string markup)
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.Markdown.Tests.").FullName;
        try
        {
            const string svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"48\" height=\"48\"><rect width=\"48\" height=\"48\" fill=\"#2878d0\"/></svg>";
            string image = Path.Combine(root, markup.Contains("chart%20", StringComparison.Ordinal) ? "chart #1 & café.SVG" : "chart.svg");
            string source = Path.Combine(root, "index.md");
            await File.WriteAllTextAsync(image, svg);
            await File.WriteAllTextAsync(source, markup);
            await using var cache = new MarkdownPreviewCache();
            string prepared = WebUtility.HtmlDecode(await File.ReadAllTextAsync(await cache.PrepareAsync(source)));
            Assert.Contains("data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(svg)), prepared);
            if (markup.Contains("#square", StringComparison.Ordinal))
                Assert.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes(svg)) + "#square", prepared);
            Assert.Equal(markup, await File.ReadAllTextAsync(source));
            Assert.Equal(svg, await File.ReadAllTextAsync(image));
        }
        finally { DeleteTestRoot(root); }
    }

    [Fact]
    public async Task SvgImageChanges_RefreshCachedPreviewsEvenWhenMetadataIsUnchanged()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.Markdown.Tests.").FullName;
        try
        {
            string image = Path.Combine(root, "chart.svg");
            string source = Path.Combine(root, "index.md");
            const string blue = "<svg xmlns=\"http://www.w3.org/2000/svg\"><rect fill=\"#2878d0\"/></svg>";
            string red = blue.Replace("#2878d0", "#d02878", StringComparison.Ordinal);
            await File.WriteAllTextAsync(source, "<img src='chart.svg'>");
            await File.WriteAllTextAsync(image, blue);
            DateTime timestamp = File.GetLastWriteTimeUtc(image);
            await using var cache = new MarkdownPreviewCache();
            string prepared = await cache.PrepareAsync(source);
            Assert.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes(blue)), await File.ReadAllTextAsync(prepared));
            await File.WriteAllTextAsync(image, red);
            File.SetLastWriteTimeUtc(image, timestamp);
            Assert.Equal(prepared, await cache.PrepareAsync(source));
            Assert.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes(red)), await File.ReadAllTextAsync(prepared));
            File.Delete(image);
            await cache.PrepareAsync(source);
            Assert.DoesNotContain("data:image/svg+xml", await File.ReadAllTextAsync(prepared));
            await File.WriteAllTextAsync(image, blue);
            await cache.PrepareAsync(source);
            Assert.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes(blue)), await File.ReadAllTextAsync(prepared));
        }
        finally { DeleteTestRoot(root); }
    }

    private static void DeleteTestRoot(string root)
    {
        string full = Path.GetFullPath(root);
        Assert.StartsWith(Path.Combine(Path.GetTempPath(), "MultiExplorer.Markdown.Tests."), full, StringComparison.OrdinalIgnoreCase);
        Directory.Delete(full, recursive: true);
    }
}
