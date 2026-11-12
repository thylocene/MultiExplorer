using System.Reflection;

namespace MultiExplorer.Tests;

public sealed class SearchHitArchiveTests
{
    [Fact]
    public async Task BufferedRecords_RoundTripUnicodeEscapesAndRecordsLargerThanTheBuffer()
    {
        string special = "Caf\u00e9 \u6771\u4eac \ud83d\ude00 \"quoted\" \\ path\r\n\t\0";
        SearchHit[] expected = Enumerable.Range(0, 1200)
            .Select(index => new SearchHit(long.MaxValue - index, special,
                index == 650 ? new string('\u6771', 70_000) + special : special + index, index, index % 13))
            .ToArray();
        var archive = new SearchHitArchive();
        string path = GetPath(archive);
        try
        {
            foreach (SearchHit hit in expected) await archive.AppendAsync(hit, default);
            await archive.CompleteAsync(default);
            Assert.True(File.Exists(path));
            for (int pass = 0; pass < 2; pass++)
            {
                int count = 0;
                await foreach (SearchHit hit in archive.ReadAsync(default)) Assert.Equal(expected[count++], hit);
                Assert.Equal(expected.Length, count);
            }
        }
        finally { archive.Dispose(); }
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Complete_PublishesShortTailAndCanBeRepeatedAfterMoreAppends()
    {
        using var archive = new SearchHitArchive();
        await archive.CompleteAsync(default);
        await AssertHitsAsync(archive, []);
        var first = new SearchHit(1, "first", "short tail");
        var second = new SearchHit(2, "second", "another short tail");
        await archive.AppendAsync(first, default);
        await archive.CompleteAsync(default);
        await archive.CompleteAsync(default);
        await AssertHitsAsync(archive, [first]);
        await archive.AppendAsync(second, default);
        await archive.CompleteAsync(default);
        await AssertHitsAsync(archive, [first, second]);
    }

    [Fact]
    public async Task Cancellation_DoesNotAppendOrPublishAnAdditionalRecord()
    {
        using var archive = new SearchHitArchive();
        var hit = new SearchHit(1, "kept", "one record");
        await archive.AppendAsync(hit, default);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => archive.AppendAsync(
            new(2, "cancelled", "must not be appended"), cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => archive.CompleteAsync(cancellation.Token));
        await archive.CompleteAsync(default);
        await AssertHitsAsync(archive, [hit]);
        await using IAsyncEnumerator<SearchHit> cancelledRead = archive.ReadAsync(cancellation.Token).GetAsyncEnumerator();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await cancelledRead.MoveNextAsync());
    }

    [Fact]
    public async Task Dispose_DeletesUnfinishedStorageAndRejectsFurtherWrites()
    {
        var archive = new SearchHitArchive();
        string path = GetPath(archive);
        await archive.AppendAsync(new(1, "unfinished", "discarded tail"), default);
        archive.Dispose();
        archive.Dispose();
        Assert.False(File.Exists(path));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => archive.AppendAsync(new(2, "later", "later"), default));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => archive.CompleteAsync(default));
    }

    private static async Task AssertHitsAsync(SearchHitArchive archive, SearchHit[] expected)
    {
        var actual = new List<SearchHit>();
        await foreach (SearchHit hit in archive.ReadAsync(default)) actual.Add(hit);
        Assert.Equal(expected, actual);
    }

    private static string GetPath(SearchHitArchive archive) => (string)typeof(SearchHitArchive)
        .GetField("_path", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(archive)!;
}
