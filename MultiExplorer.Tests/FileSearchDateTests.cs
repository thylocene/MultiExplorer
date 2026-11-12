using System.Collections.Concurrent;
using System.Globalization;

namespace MultiExplorer.Tests;

public sealed class FileSearchDateTests
{
    [Theory]
    [InlineData("2026-04-30T23:59:59.9999999", false)]
    [InlineData("2026-05-01T00:00:00", true)]
    [InlineData("2026-05-01T10:00:00", true)]
    [InlineData("2026-05-01T23:59:59.9999999", true)]
    [InlineData("2026-05-02T00:00:00", false)]
    public void DateOnlyRange_IncludesTheEntireSelectedDay(string value, bool expected)
    {
        var day = new SearchDateLimit(new(2026, 5, 1, 12, 30, 0));
        var range = new SearchDateRange("Modified", day, day);
        Assert.Equal(expected, range.Matches(Parse(value)));
    }

    [Theory]
    [InlineData("2026-05-01T09:59:59.9999999", false)]
    [InlineData("2026-05-01T10:00:00", true)]
    [InlineData("2026-05-01T10:00:00.9999999", true)]
    [InlineData("2026-05-01T10:00:01", false)]
    public void TimedRange_IncludesTheSelectedSecond(string value, bool expected)
    {
        var second = new SearchDateLimit(new(2026, 5, 1, 10, 0, 0), IncludeTime: true);
        Assert.Equal(expected, new SearchDateRange("Created", second, second).Matches(Parse(value)));
    }

    [Fact]
    public void Ranges_AllowEitherBound_AndRejectReversedLimits()
    {
        var morning = new SearchDateLimit(new(2026, 5, 1, 10, 0, 0), true);
        var noon = new SearchDateLimit(new(2026, 5, 1, 12, 0, 0), true);
        Assert.True(new SearchDateRange("Created", morning, null).Matches(new(2027, 1, 1)));
        Assert.False(new SearchDateRange("Created", morning, null).Matches(new(2026, 5, 1, 9, 59, 59)));
        Assert.True(new SearchDateRange("Created", null, morning).Matches(new(2025, 1, 1)));
        Assert.False(new SearchDateRange("Created", null, morning).Matches(noon.Value));
        Assert.Contains("Modified", Assert.Throws<ArgumentException>(() =>
            new SearchDateRange("Modified", noon, morning)).Message);
        Assert.True(new SearchDateRange("Modified", noon, new(new(2026, 5, 1))).Matches(noon.Value));
        Assert.Throws<ArgumentException>(() => new SearchDateRange("Created",
            new(new(2026, 5, 2)), morning));
        Assert.True(new SearchDateRange("Created", null, null).Matches(DateTime.MinValue));
        Assert.Equal(DateTime.MaxValue, new SearchDateLimit(DateTime.MaxValue).Upper);
    }

    [Theory]
    [InlineData(null, false, 3, 0, 0)]
    [InlineData("work", false, 2, 3, 1)]
    [InlineData("^work", true, 2, 3, 1)]
    public async Task Search_AppliesAllDatesBeforeContent_AndReportsExclusions(
        string? content, bool regex, long found, long searched, long contentExcluded)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.SearchDates.");
        try
        {
            DateTime modified = new(2026, 5, 1, 18, 0, 0);
            DateTime created = new(2026, 4, 1, 8, 0, 0);
            DateTime accessed = new(2026, 6, 1, 11, 0, 0);
            await WriteAsync("a.txt", "work");
            await WriteAsync("modified.txt", "work", changeModified: modified.AddDays(1));
            await WriteAsync("created.txt", "work", changeCreated: created.AddDays(-1));
            await WriteAsync("accessed.txt", "work", changeAccessed: accessed.AddDays(1));
            await WriteAsync("ignored.csv", "work");
            await WriteAsync("other.txt", "other");
            await WriteAsync("child/g.txt", "work");
            Directory.SetLastWriteTime(Path.Combine(root.FullName, "child"), modified.AddYears(-1));
            var dates = new FileSearchDates(DayRange("Modified", modified),
                DayRange("Created", created), DayRange("Last Accessed", accessed));
            var progress = new Collector();
            SearchStatistics stats = await new FileSearchService().SearchAsync(new([root.FullName], true,
                new("*.txt"), content is null ? null : new(content, false, regex), dates),
                new(), progress, CancellationToken.None);
            Assert.Equal("Completed", stats.Status);
            Assert.Equal(7, stats.Checked);
            Assert.Equal(1, stats.NameExcluded);
            Assert.Equal(3, stats.DateExcluded);
            Assert.Equal(found, stats.Found);
            Assert.Equal(searched, stats.Searched);
            Assert.Equal(contentExcluded, stats.ContentExcluded);
            Assert.Equal(0, stats.Pending);
            Assert.Equal(0, stats.Errors);
            FileSearchResult[] results = progress.Updates.SelectMany(update => update.Results).ToArray();
            Assert.Contains(results, result => result.Name == "g.txt");
            Assert.Equal(results.Sum(result => result.Size), stats.FoundBytes);
            Assert.Contains(progress.Updates.SelectMany(update => update.Messages), message => message.Contains("3 excluded by date"));
            foreach (string field in new[] { "Modified:", "Created:", "Last Accessed:" })
                Assert.Contains(progress.Updates.SelectMany(update => update.Messages), message => message.Contains(field));

            async Task WriteAsync(string name, string text, DateTime? changeModified = null,
                DateTime? changeCreated = null, DateTime? changeAccessed = null)
            {
                string path = Path.Combine(root.FullName, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path, text);
                File.SetCreationTime(path, changeCreated ?? created);
                File.SetLastWriteTime(path, changeModified ?? modified);
                File.SetLastAccessTime(path, changeAccessed ?? accessed);
            }
        }
        finally { root.Delete(recursive: true); }
    }

    private static SearchDateRange DayRange(string field, DateTime date) => new(field, new(date), new(date));
    private static DateTime Parse(string value) => DateTime.Parse(value, CultureInfo.InvariantCulture);
    private sealed class Collector : IProgress<SearchUpdate>
    {
        internal ConcurrentQueue<SearchUpdate> Updates { get; } = new();
        public void Report(SearchUpdate value) => Updates.Enqueue(value);
    }
}
