using System.Net;
using System.Text.RegularExpressions;

namespace MultiExplorer.Tests;

public sealed class MarkdownCacheLifetimeTests
{
    [Fact]
    public async Task DocumentChurnBoundsResourcesAndKeepsTheDisplayedPageAvailable()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.MarkdownLifetime.").FullName;
        try
        {
            await using var server = new PreviewLinkServer(_ => { });
            int retainedTargets = 0;
            string cacheRoot, activeCallback;
            using var handler = new HttpClientHandler { UseProxy = false };
            using var client = new HttpClient(handler);
            await using (var cache = new MarkdownPreviewCache(server.Register, targets =>
            {
                retainedTargets = targets.Count;
                server.Retain(targets);
            }))
            {
                string first = await WriteDocumentAsync(root, 0);
                string active = await cache.PrepareAsync(first);
                activeCallback = await CallbackAsync(active);
                cacheRoot = CacheRoot(active);
                await cache.SetActivePreviewAsync(active);
                string? expiredCallback = null;
                string prepared = active;
                for (int index = 1; index <= 40; index++)
                {
                    prepared = await cache.PrepareAsync(await WriteDocumentAsync(root, index));
                    if (index == 1) expiredCallback = await CallbackAsync(prepared);
                    Assert.True(File.Exists(active));
                    Assert.InRange(Directory.GetFiles(cacheRoot, "*", SearchOption.AllDirectories).Length, 1, 8);
                    Assert.InRange(Directory.GetDirectories(cacheRoot).Length, 1, 8);
                    Assert.InRange(retainedTargets, 1, 17); // Cached documents, snapshots and displayed version.
                }
                Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, activeCallback));
                Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(client, expiredCallback!));
                await cache.SetActivePreviewAsync(prepared);
                prepared = await cache.PrepareAsync(await WriteDocumentAsync(root, 41));
                await cache.SetActivePreviewAsync(prepared);
                Assert.False(File.Exists(active));
                Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(client, activeCallback));
                string revisited = await cache.PrepareAsync(first);
                Assert.True(File.Exists(revisited));
                Assert.NotEqual(active, revisited);
                Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, await CallbackAsync(revisited)));
            }
            Assert.False(Directory.Exists(cacheRoot));
            Assert.Equal(0, retainedTargets);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task RewritingAStablePathKeepsDisplayedLinksUntilTheNewPageIsAccepted()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.MarkdownActivation.").FullName;
        try
        {
            await using var server = new PreviewLinkServer(_ => { });
            await using var cache = new MarkdownPreviewCache(server.Register, server.Retain);
            using var handler = new HttpClientHandler { UseProxy = false };
            using var client = new HttpClient(handler);
            string source = Path.Combine(root, "document.md");
            await File.WriteAllTextAsync(source, "[Old](old.txt)");
            string prepared = await cache.PrepareAsync(source);
            string oldCallback = await CallbackAsync(prepared);
            await cache.SetActivePreviewAsync(prepared);
            await File.WriteAllTextAsync(source, "[New](new.txt)");
            Assert.Equal(prepared, await cache.PrepareAsync(source));
            string newCallback = await CallbackAsync(prepared);
            Assert.NotEqual(oldCallback, newCallback);
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, oldCallback));
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, newCallback));
            await cache.SetActivePreviewAsync(prepared);
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(client, oldCallback));
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, newCallback));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task HeadingChurnEvictsOldFragmentsAndCanRecreateThemForBackNavigation()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.MarkdownFragments.").FullName;
        try
        {
            await using var cache = new MarkdownPreviewCache();
            string source = await WriteDocumentAsync(root, 0);
            string active = await cache.PrepareAsync(source, fragment: "section-0");
            await cache.SetActivePreviewAsync(active);
            string? evicted = null;
            for (int index = 1; index <= 40; index++)
            {
                string prepared = await cache.PrepareAsync(source, fragment: "section-" + index);
                if (index == 1) evicted = prepared;
            }
            Assert.True(File.Exists(active));
            Assert.False(File.Exists(evicted));
            Assert.Equal(8, Directory.GetFiles(CacheRoot(active), "*", SearchOption.AllDirectories).Length);
            string recreated = await cache.PrepareAsync(source, fragment: "section-1");
            Assert.NotEqual(evicted, recreated);
            Assert.Contains("section-1", WebUtility.HtmlDecode(await File.ReadAllTextAsync(recreated)));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task SnapshotByteBudgetEvictsInactiveLargePages()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.MarkdownBytes.").FullName;
        try
        {
            await using var cache = new MarkdownPreviewCache();
            string active = await cache.PrepareAsync(await WriteDocumentAsync(root, 0, 2 * 1024 * 1024));
            await cache.SetActivePreviewAsync(active);
            for (int index = 1; index <= 5; index++)
                await cache.PrepareAsync(await WriteDocumentAsync(root, index, 2 * 1024 * 1024));
            Assert.True(File.Exists(active));
            long bytes = Directory.GetFiles(CacheRoot(active), "*", SearchOption.AllDirectories)
                .Sum(path => new FileInfo(path).Length);
            Assert.InRange(bytes, 1L, 8L * 1024 * 1024);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static async Task<string> WriteDocumentAsync(string root, int index, int characters = 256 * 1024)
    {
        string path = Path.Combine(root, $"document-{index}.md");
        await File.WriteAllTextAsync(path, $"# Document {index}\n\n[File](target-{index}.txt)\n\n" + new string('x', characters));
        return path;
    }

    private static string CacheRoot(string prepared) => Directory.GetParent(Path.GetDirectoryName(prepared)!)!.FullName;

    private static async Task<string> CallbackAsync(string prepared)
    {
        string content = WebUtility.HtmlDecode(await File.ReadAllTextAsync(prepared));
        string callback = Regex.Match(content, @"http://127\.0\.0\.1:\d+/[a-f0-9]{64}").Value;
        Assert.NotEmpty(callback);
        return callback;
    }

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, string callback)
    {
        using HttpResponseMessage response = await client.GetAsync(callback);
        return response.StatusCode;
    }
}
