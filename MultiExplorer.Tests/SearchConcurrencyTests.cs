using System.Collections.Concurrent;

namespace MultiExplorer.Tests;

public sealed class SearchConcurrencyTests
{
    [Theory]
    [InlineData(@"C:\data", false, 16, 2)]
    [InlineData(@"C:\data", false, 1, 1)]
    [InlineData(@"C:\data", true, 16, 1)]
    [InlineData(@"\\192.0.2.1\share", false, 16, 1)]
    [InlineData(@"\\?\UNC\192.0.2.1\share", false, 16, 1)]
    [InlineData(@"N:\mapped", false, 16, 1)]
    public void ReaderPolicyBoundsLocalWorkAndKeepsRegexAndNetworkSerial(string folder, bool regex, int processors, int expected)
    {
        var options = new FileSearchOptions([folder], true, new("*"), new("needle", false, regex));
        Assert.Equal(expected, FileSearchService.GetContentReaderCount(options, 2,
            root => root.StartsWith("N:", StringComparison.OrdinalIgnoreCase) ? DriveType.Network : DriveType.Fixed, processors));
        Assert.Equal(1, FileSearchService.GetContentReaderCount(options, 1, _ => DriveType.Fixed, processors));
    }

    [Fact]
    public async Task SerialAndParallelSearchHaveIdenticalMatchesStatisticsAndHitOwnership()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.ParallelSearch.");
        try
        {
            for (int index = 0; index < 80; index++)
                await File.WriteAllTextAsync(Path.Combine(root.FullName, $"source-{index:D3}.txt"),
                    index % 3 == 0 ? "alpha needle\nBETA needle\n" : "alpha absent\n");
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "many-hits.txt"), string.Concat(Enumerable.Repeat("needle beta\n", 300)));
            var options = new FileSearchOptions([root.FullName], true, new("*.txt"), new("needle", false));
            List<FileSearchResult> serial = [], parallel = [];
            try
            {
                var first = new Collector();
                var second = new Collector();
                SearchStatistics a = await new FileSearchService(1).SearchAsync(options, new(), first, CancellationToken.None);
                SearchStatistics b = await new FileSearchService(2).SearchAsync(options, new(), second, CancellationToken.None);
                serial.AddRange(first.Updates.SelectMany(update => update.Results));
                parallel.AddRange(second.Updates.SelectMany(update => update.Results));
                Assert.Equal((a.Found, a.FoundBytes, a.TextHits, a.Searched, a.Checked, a.Pending, a.Errors, a.Status),
                    (b.Found, b.FoundBytes, b.TextHits, b.Searched, b.Checked, b.Pending, b.Errors, b.Status));
                Assert.Equal(serial.Count, parallel.Select(item => item.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count());
                foreach (FileSearchResult item in serial)
                {
                    FileSearchResult matching = Assert.Single(parallel, candidate => candidate.Path == item.Path);
                    Assert.Equal(item.HitCount, matching.HitCount);
                    Assert.Equal(item.Hits, matching.Hits);
                    if (item.HitArchive is { } archive)
                    {
                        var aHits = new List<SearchHit>();
                        var bHits = new List<SearchHit>();
                        await foreach (SearchHit hit in archive.ReadAsync(CancellationToken.None)) aHits.Add(hit);
                        Assert.NotNull(matching.HitArchive);
                        await foreach (SearchHit hit in matching.HitArchive!.ReadAsync(CancellationToken.None)) bHits.Add(hit);
                        Assert.Equal(aHits, bHits);
                    }
                }
            }
            finally
            {
                foreach (FileSearchResult item in serial.Concat(parallel)) item.HitArchive?.Dispose();
            }
        }
        finally
        {
            Assert.StartsWith(Path.GetTempPath(), root.FullName, StringComparison.OrdinalIgnoreCase);
            root.Delete(recursive: true);
        }
    }

    private sealed class Collector : IProgress<SearchUpdate>
    {
        internal ConcurrentQueue<SearchUpdate> Updates { get; } = new();
        public void Report(SearchUpdate value) => Updates.Enqueue(value);
    }
}
