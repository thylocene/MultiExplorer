using System.Net;

namespace MultiExplorer.Tests;

public sealed class PreviewLinkServerTests
{
    [Fact]
    public async Task RetiringAnUnusedLinkPreservesOtherPagesAndRejectsTheOldCapability()
    {
        await using var server = new PreviewLinkServer(_ => { });
        const string activeTarget = "file:///C:/Documents/active.txt";
        const string oldTarget = "file:///C:/Documents/old.txt";
        string active = server.Register(activeTarget);
        string old = server.Register(oldTarget);
        server.Retain(new HashSet<string>(StringComparer.Ordinal) { activeTarget });
        using var handler = new HttpClientHandler { UseProxy = false };
        using var client = new HttpClient(handler);
        using HttpResponseMessage retained = await client.GetAsync(active);
        using HttpResponseMessage expired = await client.GetAsync(old);
        Assert.Equal(HttpStatusCode.OK, retained.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, expired.StatusCode);
        Assert.Equal(active, server.Register(activeTarget));
        string replacement = server.Register(oldTarget);
        Assert.NotEqual(old, replacement);
        using HttpResponseMessage recreated = await client.GetAsync(replacement);
        Assert.Equal(HttpStatusCode.OK, recreated.StatusCode);
    }

    [Fact]
    public async Task RegisteredClick_RoutesTheOriginalFileUriAndReturnsAnUncachedImage()
    {
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new PreviewLinkServer(target => received.TrySetResult(target));
        const string target = "file:///C:/Documents/Notes%20%231/report.txt#details";
        string callback = server.Register(target);
        Assert.Equal(callback, server.Register(target));
        Assert.NotEqual(callback, server.Register("file:///C:/Documents/another.txt"));
        using var handler = new HttpClientHandler { UseProxy = false };
        using var client = new HttpClient(handler);
        using HttpResponseMessage response = await client.GetAsync(callback);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/gif", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.True((await response.Content.ReadAsByteArrayAsync()).Length > 0);
        Assert.Equal(target, await received.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task UnknownPathsWrongMethodsAndWrongHosts_DoNotNavigate()
    {
        int navigations = 0;
        await using var server = new PreviewLinkServer(_ => Interlocked.Increment(ref navigations));
        var callback = new Uri(server.Register("file:///C:/Documents/report.txt"));
        using var handler = new HttpClientHandler { UseProxy = false };
        using var client = new HttpClient(handler);
        using HttpResponseMessage missing = await client.GetAsync(new Uri(callback, "/unknown"));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using var post = new HttpRequestMessage(HttpMethod.Post, callback);
        using HttpResponseMessage posted = await client.SendAsync(post);
        Assert.Equal(HttpStatusCode.NotFound, posted.StatusCode);
        using var wrongHost = new HttpRequestMessage(HttpMethod.Get, callback);
        wrongHost.Headers.Host = "example.com";
        using HttpResponseMessage rebound = await client.SendAsync(wrongHost);
        Assert.Equal(HttpStatusCode.NotFound, rebound.StatusCode);
        using var options = new HttpRequestMessage(HttpMethod.Options, callback);
        using HttpResponseMessage preflight = await client.SendAsync(options);
        Assert.Equal(HttpStatusCode.NoContent, preflight.StatusCode);
        Assert.Equal(0, navigations);
        Assert.Throws<ArgumentException>(() => server.Register("https://example.com/"));
    }

    [Fact]
    public async Task Disposal_ClosesTheListenerAndRejectsNewRegistrations()
    {
        var server = new PreviewLinkServer(_ => { });
        string callback = server.Register("file:///C:/Documents/report.txt");
        await server.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => server.Register("file:///C:/Documents/another.txt"));
        using var handler = new HttpClientHandler { UseProxy = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(callback));
    }
}
