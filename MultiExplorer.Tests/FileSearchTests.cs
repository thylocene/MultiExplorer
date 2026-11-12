using System.Collections.Concurrent;
using System.Text;

namespace MultiExplorer.Tests;

public sealed class FileSearchTests
{
    [Theory]
    [InlineData("*.txt", "REPORT.TXT", true)]
    [InlineData("*.txt", "report.csv", false)]
    [InlineData("*.xls;*.doc", "budget.xls", true)]
    [InlineData("*.xls;*.doc", "letter.doc", true)]
    [InlineData("*.png;*.jpg:holiday", "summer holiday.PNG", true)]
    [InlineData("*.png;*.jpg:holiday", "holiday.jpg", true)]
    [InlineData("*.png;*.jpg:holiday", "portrait.jpg", false)]
    [InlineData("*.png;*.jpg:holiday", "holiday.txt", false)]
    [InlineData("NOT :*.doc;*.xls", "budget.xls", false)]
    [InlineData("NOT :*.doc;*.xls", "readme.txt", true)]
    [InlineData("holiday;NOT :*.exe;*.dll", "holiday.exe", false)]
    [InlineData("holiday;NOT :*.exe;*.dll", "holiday.txt", true)]
    [InlineData("holiday;NOT :*.exe;*.dll", "work.txt", false)]
    [InlineData("*.*", "README", true)]
    [InlineData("file?.txt", "file1.txt", true)]
    [InlineData("file?.txt", "file12.txt", false)]
    [InlineData("", "anything", true)]
    public void FileNameSyntax_MatchesExamples(string expression, string name, bool expected) =>
        Assert.Equal(expected, new FileNameSearchExpression(expression).Matches(name));

    [Theory]
    [InlineData("work AND document", "work\nelsewhere document", true)]
    [InlineData("work document", "work\nelsewhere document", true)]
    [InlineData("work OR document", "document", true)]
    [InlineData("work NOT document", "work", true)]
    [InlineData("work NOT document", "work and document", false)]
    [InlineData("\"work document\"", "work document", true)]
    [InlineData("\"work document\"", "work something document", false)]
    [InlineData("(work AND doc) OR (special AND case)", "special case", true)]
    [InlineData("(work AND doc) OR (special AND case)", "work case", false)]
    [InlineData("work OR document AND case", "work", true)]
    [InlineData("NOT (work OR document)", "holiday", true)]
    [InlineData("NOT NOT work", "WORK", true)]
    [InlineData("\"AND\"", "and", true)]
    public void BooleanSyntax_UsesWholeFileAndExpectedPrecedence(string query, string text, bool expected)
    {
        var expression = new TextSearchExpression(query, matchCase: false);
        long[] counts = expression.Terms.Select(term => text.Contains(term,
            StringComparison.OrdinalIgnoreCase) ? 1L : 0).ToArray();
        Assert.Equal(expected, expression.Matches(counts));
    }

    [Theory]
    [InlineData("work AND")]
    [InlineData("work OR")]
    [InlineData("NOT")]
    [InlineData("(work")]
    [InlineData("work)")]
    [InlineData("\"work")]
    [InlineData("\"\"")]
    [InlineData("()")]
    public void InvalidBooleanExpression_IsRejected(string expression) =>
        Assert.Throws<ArgumentException>(() => new TextSearchExpression(expression, false));

    [Fact]
    public void FolderNormalization_RemovesOnlyCoveredRoots()
    {
        Assert.Equal([@"C:\", @"D:\Data"], SearchFolders.Normalize(@"C:\scripts;C:\;c:\;D:\Data", true));
        Assert.Equal([@"C:\scripts", @"C:\", @"D:\Data"], SearchFolders.Normalize(@"C:\scripts;C:\;c:\;D:\Data", false));
        Assert.Equal([@"C:\Data", @"C:\Database"], SearchFolders.Normalize(@"C:\Data;C:\Data\child;C:\Database", true));
        Assert.Equal([@"\\server\share"], SearchFolders.Normalize(@"\\server\share\;\\server\share\child", true));
        Assert.Throws<ArgumentException>(() => SearchFolders.Normalize("relative", true));
    }

    [Fact]
    public void FolderNormalization_QuotedRootsPreserveSemicolonsAndRoundTrip()
    {
        string[] folders = [@"C:\Finance;Archive", @"D:\Logs", @"C:\Finance;Archive\child"];
        string formatted = SearchFolders.Format(folders);
        Assert.Equal("\"C:\\Finance;Archive\";D:\\Logs;\"C:\\Finance;Archive\\child\"", formatted);
        Assert.Equal(folders, SearchFolders.Normalize(" ; " + formatted + "; ;", recursive: false));
        Assert.Equal(folders[..2], SearchFolders.Normalize(formatted, recursive: true));
        Assert.Equal([folders[0]], SearchFolders.Normalize("\"C:\\Finance;Archive\";\"c:\\Finance;Archive\"", false));
    }

    [Theory]
    [InlineData("\"C:\\Finance;Archive")]
    [InlineData("\"C:\\Data\"tail")]
    [InlineData("C:\\Da\"ta")]
    public void FolderNormalization_RejectsMalformedQuoting(string expression) =>
        Assert.Throws<ArgumentException>(() => SearchFolders.Normalize(expression, false));

    [Fact]
    public async Task ContentSearch_CountsFilesBytesAndAllHitsAcrossLines()
    {
        using var tree = new SearchTree();
        await tree.WriteAsync("a.txt", "work\ndocument work");
        await tree.WriteAsync("b.txt", "work only");
        await tree.WriteAsync("ignored.csv", "work document");
        await tree.WriteAsync("child/c.txt", "document first\nWORK");
        var (stats, results, _) = await SearchAsync(tree.Path, "*.txt", "work document");
        Assert.Equal(4, stats.Checked);
        Assert.Equal(3, stats.Searched);
        Assert.Equal(2, stats.Found);
        Assert.Equal(5, stats.TextHits);
        Assert.Equal(1, stats.NameExcluded);
        Assert.Equal(1, stats.ContentExcluded);
        Assert.Equal(0, stats.Pending);
        Assert.NotNull(stats.Completed);
        Assert.Equal("Completed", stats.Status);
        Assert.Equal(results.Sum(result => result.Size), stats.FoundBytes);
        Assert.Equal(Directory.GetFiles(tree.Path, "*", SearchOption.AllDirectories)
            .Sum(path => new FileInfo(path).Length), stats.CheckedBytes);
        FileSearchResult a = Assert.Single(results, result => result.Name == "a.txt");
        Assert.Equal([1L, 2L, 2L], a.Hits.Select(hit => hit.Line));
    }

    [Fact]
    public async Task ContentSearch_CrossesBufferBoundariesAndReadsUnicodeAndWindowsEncoding()
    {
        using var tree = new SearchTree();
        string crossing = new('x', FileSearchService.ReadBufferSize - 3);
        await tree.WriteAsync("utf8.txt", crossing + "work document\nwork document");
        await File.WriteAllTextAsync(System.IO.Path.Combine(tree.Path, "unicode.txt"), "Café WORK document", Encoding.Unicode);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        await File.WriteAllTextAsync(System.IO.Path.Combine(tree.Path, "ansi.txt"), "Café work document", Encoding.GetEncoding(1252));
        var (stats, results, _) = await SearchAsync(tree.Path, "*", "\"work document\"");
        Assert.Equal(3, stats.Found);
        Assert.Equal(4, stats.TextHits);
        Assert.Equal(2, Assert.Single(results, result => result.Name == "utf8.txt").HitCount);
        Assert.All(results.SelectMany(result => result.Hits), hit =>
            Assert.Equal("work document", hit.Preview.Substring(hit.MatchStart, hit.MatchLength), ignoreCase: true));
        var (caseStats, _, _) = await SearchAsync(tree.Path, "*", "WORK", matchCase: true);
        Assert.Equal(1, caseStats.Found);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(8000)]
    public async Task ContentSearch_DirectWindowReadsKeepBoundaryMatchesAndTheirLineNumbers(int termLength)
    {
        using var tree = new SearchTree();
        string term = new('z', termLength);
        string prefix = new('x', FileSearchService.ReadBufferSize - Math.Min(termLength - 1, 3));
        await tree.WriteAsync("boundary.txt", prefix + term + "\r\n" + term);

        var (stats, results, _) = await SearchAsync(tree.Path, "*", term);
        Assert.Equal(2, stats.TextHits);
        FileSearchResult result = Assert.Single(results);
        Assert.Equal(new[] { 1L, 2L }, result.Hits.Select(hit => hit.Line));
        Assert.All(result.Hits, hit => Assert.Equal(new string('z', hit.MatchLength),
            hit.Preview.Substring(hit.MatchStart, hit.MatchLength)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ContentSearch_NormalizesSpilledUnicodePreviewsWithoutMovingHighlights(bool regex)
    {
        using var tree = new SearchTree();
        await tree.WriteAsync("unicode-hits.txt", string.Concat(Enumerable.Repeat(
            "\tCaf\u00e9 \u6771\u4eac \ud83d\ude00 needle\t\"quoted\" \\path\r\n", 1000)));
        var (stats, results, _) = await SearchAsync(tree.Path, "*", "needle", useRegex: regex);
        Assert.Equal(1000, stats.TextHits);
        using SearchHitArchive archive = Assert.IsType<SearchHitArchive>(Assert.Single(results).HitArchive);
        int count = 0;
        await foreach (SearchHit hit in archive.ReadAsync(default))
        {
            Assert.Equal(++count, hit.Line);
            Assert.DoesNotContain('\r', hit.Preview);
            Assert.DoesNotContain('\n', hit.Preview);
            Assert.DoesNotContain('\t', hit.Preview);
            Assert.Equal("needle", hit.Preview.Substring(hit.MatchStart, hit.MatchLength));
        }
        Assert.Equal(1000, count);
    }

    [Fact]
    public async Task BinaryAndUnreadableFiles_AreReportedWithoutAbortingOtherFiles()
    {
        using var tree = new SearchTree();
        await tree.WriteAsync("binary.txt", "work\0document");
        await tree.WriteAsync("ok.txt", "work");
        string lockedPath = System.IO.Path.Combine(tree.Path, "locked.txt");
        await tree.WriteAsync("locked.txt", "work");
        await using var locked = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var (stats, results, messages) = await SearchAsync(tree.Path, "*", "work");
        Assert.Equal(1, stats.Skipped);
        Assert.Equal(1, stats.Errors);
        Assert.Equal("ok.txt", Assert.Single(results).Name);
        Assert.Contains(messages, message => message.Contains("Binary file skipped"));
        Assert.Contains(messages, message => message.Contains("locked.txt") && message.StartsWith("Error:"));
    }

    [Theory]
    [InlineData("^class", false, 4)]
    [InlineData("^class", true, 3)]
    [InlineData(@"^\s*class\b", true, 3)]
    [InlineData(@"\bclass\b", false, 4)]
    [InlineData(@"^class\r?$", true, 1)]
    public async Task RegexSearch_UsesLineAnchorsAndMatchCase(string query, bool matchCase, long count)
    {
        using var tree = new SearchTree();
        await tree.WriteAsync("classes.cs", "class\r\n// a comment\r\nclass Beta\n  class Indented\nClass Upper\nclassification");
        var (stats, results, messages) = await SearchAsync(tree.Path, "*.cs", query,
            matchCase: matchCase, useRegex: true);
        // ^class also matches 'classification'; use a word boundary to exclude it.
        Assert.Equal(count, stats.TextHits);
        Assert.Equal(count, Assert.Single(results).HitCount);
        Assert.Equal(0, stats.Pending);
        Assert.Contains(messages, message => message.Contains("Regular expression search"));
        if (query == "^class" && matchCase)
            Assert.Equal([1L, 3L, 6L], results[0].Hits.Select(hit => hit.Line));
    }

    [Fact]
    public async Task RegexSearch_CrossesReadBuffersAndLines_AndDoesNotParseBooleanOperators()
    {
        using var tree = new SearchTree();
        await tree.WriteAsync("multiline.txt", new string('x', FileSearchService.ReadBufferSize - 2)
            + "begin\r\nwork AND document\r\nend");
        var (stats, results, _) = await SearchAsync(tree.Path, "*", @"(?s)begin.*end\z", useRegex: true);
        Assert.Equal(1, stats.TextHits);
        Assert.Contains("work AND document", Assert.Single(results).Hits[0].Term);
        var (literalStats, _, _) = await SearchAsync(tree.Path, "*", "work AND document", useRegex: true);
        Assert.Equal(1, literalStats.TextHits);
    }

    [Theory]
    [InlineData("[class")]
    [InlineData("(")]
    [InlineData("*")]
    public void InvalidRegex_IsRejected(string expression) =>
        Assert.ThrowsAny<ArgumentException>(() => new TextSearchExpression(expression, false, useRegex: true));

    [Theory]
    [InlineData("work", false, false, "Café 😀 WORK work", "WORK", "work")]
    [InlineData("work", false, true, "WORK work", "work")]
    [InlineData("\"work document\" NOT excluded", false, false, "Café 😀 WORK document", "WORK document")]
    [InlineData("^class", true, false, "// class\r\nClass real\r\nclass end", "Class", "class")]
    [InlineData(@"(?<=prefix )\w+", true, false, "other prefix WORK tail", "WORK")]
    [InlineData(@"(?s)work.*document", true, false, "work\r\n\tdocument", "work   document")]
    [InlineData("(?=work)", true, false, "work work", "", "")]
    public async Task HitHighlights_IdentifyTheActualMatchedCharacters(string query, bool regex,
        bool matchCase, string contents, params string[] expected)
    {
        using var tree = new SearchTree();
        await tree.WriteAsync("a.txt", contents);
        var (_, results, _) = await SearchAsync(tree.Path, "*", query, matchCase: matchCase, useRegex: regex);
        Assert.Equal(expected, Assert.Single(results).Hits.Select(hit =>
            hit.Preview.Substring(hit.MatchStart, hit.MatchLength)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HitHighlights_ClipLongMatchesToTheirVisibleExcerpt(bool regex)
    {
        using var tree = new SearchTree();
        await tree.WriteAsync("a.txt", "prefix " + new string('a', 300) + " suffix");
        var (_, results, _) = await SearchAsync(tree.Path, "*", regex ? "a+" : new string('a', 300), useRegex: regex);
        SearchHit hit = Assert.Single(Assert.Single(results).Hits);
        Assert.Equal(7, hit.MatchStart);
        Assert.Equal(new string('a', 175), hit.Preview.Substring(hit.MatchStart, hit.MatchLength));
    }

    [Fact]
    public async Task RegexSearch_PreservesEveryZeroWidthHitInTemporaryStorage()
    {
        using var tree = new SearchTree();
        await tree.WriteAsync("many.txt", string.Join('\n', Enumerable.Repeat("class", 250)));
        var (stats, results, _) = await SearchAsync(tree.Path, "*", "(?=^class)", useRegex: true);
        Assert.Equal(250, stats.TextHits);
        using SearchHitArchive archive = Assert.IsType<SearchHitArchive>(Assert.Single(results).HitArchive);
        var hits = new List<SearchHit>();
        await foreach (SearchHit hit in archive.ReadAsync(CancellationToken.None)) hits.Add(hit);
        Assert.Equal(Enumerable.Range(1, 250).Select(line => (long)line), hits.Select(hit => hit.Line));
        Assert.All(hits, hit => Assert.Equal("(zero-width match)", hit.Term));
    }

    [Fact]
    public async Task RegexSearch_ReadsUnicodeAndSkipsBinaryFiles()
    {
        using var tree = new SearchTree();
        await File.WriteAllTextAsync(System.IO.Path.Combine(tree.Path, "unicode.txt"), "Café\r\nclass", Encoding.Unicode);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        await File.WriteAllTextAsync(System.IO.Path.Combine(tree.Path, "ansi.txt"), "Café\r\nclass", Encoding.GetEncoding(1252));
        await tree.WriteAsync("binary.txt", "class\0");
        var (stats, results, _) = await SearchAsync(tree.Path, "*", "^class", useRegex: true);
        Assert.Equal(2, stats.Found);
        Assert.Equal(1, stats.Skipped);
        Assert.All(results, result => Assert.Equal(2, Assert.Single(result.Hits).Line));
    }

    [Fact]
    public async Task RegexTimeout_ReportsSkippedFileAndContinues()
    {
        using var tree = new SearchTree();
        await tree.WriteAsync("slow.txt", new string('a', 50000) + "!");
        await tree.WriteAsync("ok.txt", "a");
        var (stats, results, messages) = await SearchAsync(tree.Path, "*", "^(a+)+$", useRegex: true);
        Assert.Equal("Completed", stats.Status);
        Assert.Equal(0, stats.Pending);
        Assert.Equal(1, stats.Skipped);
        Assert.Equal("ok.txt", Assert.Single(results).Name);
        Assert.Contains(messages, message => message.Contains("Regex timed out") && message.Contains("slow.txt"));
    }

    [Fact]
    public async Task RegexInputLimit_ReportsSkippedFileAndContinues()
    {
        using var tree = new SearchTree();
        await using (var large = File.Create(System.IO.Path.Combine(tree.Path, "large.txt")))
        {
            byte[] block = Enumerable.Repeat((byte)'a', FileSearchService.ReadBufferSize).ToArray();
            for (int size = 0; size <= FileSearchService.MaximumRegexCharacters; size += block.Length)
                await large.WriteAsync(block);
        }
        await tree.WriteAsync("ok.txt", "class");
        var (stats, results, messages) = await SearchAsync(tree.Path, "*", "^class", useRegex: true);
        Assert.Equal("Completed", stats.Status);
        Assert.Equal(0, stats.Pending);
        Assert.Equal(1, stats.Skipped);
        Assert.Equal("ok.txt", Assert.Single(results).Name);
        Assert.Contains(messages, message => message.Contains("64 MiB") && message.Contains("large.txt"));
    }

    [Fact]
    public async Task NameOnlySearch_RespectsNonRecursiveOptionAndDoesNotReadContents()
    {
        using var tree = new SearchTree();
        await tree.WriteAsync("top.dat", "\0binary");
        await tree.WriteAsync("child/hidden.txt", "ignored");
        var (stats, results, _) = await SearchAsync(tree.Path, "*", null, recursive: false);
        Assert.Equal("top.dat", Assert.Single(results).Name);
        Assert.Equal(0, stats.Searched);
        Assert.Equal(0, stats.TextHits);
        Assert.Equal(1, stats.Checked);
    }

    [Fact]
    public async Task LargeHitSets_KeepEveryMatchInTemporaryStorage_AndExcludeNotTerms()
    {
        using var tree = new SearchTree();
        await tree.WriteAsync("many.txt", string.Join(' ', Enumerable.Repeat("work", 250)));
        var (stats, results, _) = await SearchAsync(tree.Path, "*", "work NOT document");
        Assert.Equal(250, stats.TextHits);
        FileSearchResult result = Assert.Single(results);
        Assert.Empty(result.Hits);
        using SearchHitArchive archive = Assert.IsType<SearchHitArchive>(result.HitArchive);
        var hits = new List<SearchHit>();
        await foreach (SearchHit hit in archive.ReadAsync(CancellationToken.None)) hits.Add(hit);
        Assert.Equal(250, hits.Count);
        Assert.All(hits, hit => Assert.Equal("work", hit.Term));
        Assert.All(hits, hit => Assert.Equal("work", hit.Preview.Substring(hit.MatchStart, hit.MatchLength)));
    }

    [Fact]
    public void TemporaryHitStorage_IsExcludedFromSearchesWithoutExcludingOtherFiles()
    {
        Assert.True(SearchHitArchive.IsTemporaryHitFile(System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "MultiExplorer.SearchHits.abc.tmp")));
        Assert.False(SearchHitArchive.IsTemporaryHitFile(System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "ordinary.tmp")));
        Assert.False(SearchHitArchive.IsTemporaryHitFile(@"C:\Documents\MultiExplorer.SearchHits.abc.tmp"));
    }

    [Fact]
    public async Task PauseGate_ResumesAndCancellationStopsAPausedSearch()
    {
        var gate = new SearchPauseGate();
        gate.Pause();
        Task waiting = gate.WaitAsync(CancellationToken.None);
        Assert.False(waiting.IsCompleted);
        gate.Resume();
        await waiting.WaitAsync(TimeSpan.FromSeconds(2));
        using var tree = new SearchTree();
        await tree.WriteAsync("a.txt", "work");
        gate.Pause();
        using var cancellation = new CancellationTokenSource();
        var progress = new Collector();
        Task<SearchStatistics> run = new FileSearchService().SearchAsync(
            new([tree.Path], true, new("*"), new("work", false)), gate, progress, cancellation.Token);
        await Task.Delay(100);
        Assert.False(run.IsCompleted);
        cancellation.Cancel();
        SearchStatistics stats = await run.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("Stopped", stats.Status);
        Assert.Equal(0, stats.Pending);
        Assert.Equal(0, stats.Found);
    }

    private static async Task<(SearchStatistics, FileSearchResult[], string[])> SearchAsync(
        string folder, string name, string? content, bool matchCase = false, bool recursive = true,
        bool useRegex = false)
    {
        var progress = new Collector();
        SearchStatistics stats = await new FileSearchService().SearchAsync(new([folder], recursive,
            new(name), content is null ? null : new(content, matchCase, useRegex)), new(), progress, CancellationToken.None);
        return (stats, progress.Updates.SelectMany(update => update.Results).ToArray(),
            progress.Updates.SelectMany(update => update.Messages).ToArray());
    }

    private sealed class Collector : IProgress<SearchUpdate>
    {
        internal ConcurrentQueue<SearchUpdate> Updates { get; } = new();
        public void Report(SearchUpdate value) => Updates.Enqueue(value);
    }
    private sealed class SearchTree : IDisposable
    {
        internal string Path { get; } = Directory.CreateTempSubdirectory("MultiExplorer.Search.").FullName;
        internal async Task WriteAsync(string relative, string content)
        {
            string file = System.IO.Path.Combine(Path, relative);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, content);
        }
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
