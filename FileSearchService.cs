using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace MultiExplorer;

internal sealed record FileSearchOptions(string[] Folders, bool Recursive,
    FileNameSearchExpression FileName, TextSearchExpression? Content, FileSearchDates? Dates = null);
internal sealed record SearchHit(long Line, string Term, string Preview,
    int MatchStart = -1, int MatchLength = 0);
internal sealed record FileSearchResult(string Path, long Size, long HitCount,
    IReadOnlyList<SearchHit> Hits, SearchHitArchive? HitArchive = null)
{
    internal string Name => System.IO.Path.GetFileName(Path);
    internal string Folder => System.IO.Path.GetDirectoryName(Path) ?? Path;
}
internal sealed record SearchStatistics(long Found, long FoundBytes, long TextHits,
    long Searched, long SearchedBytes, long Pending, long Checked, long CheckedBytes,
    long NameExcluded, long ContentExcluded, long Skipped, long Errors,
    string Status, TimeSpan Elapsed, DateTimeOffset? Completed, long DateExcluded = 0);
internal sealed record SearchUpdate(SearchStatistics Statistics,
    FileSearchResult[] Results, string[] Messages);

internal sealed class SearchPauseGate
{
    private readonly object _sync = new();
    private TaskCompletionSource? _resume;
    internal bool IsPaused { get { lock (_sync) return _resume is not null; } }
    internal void Pause()
    {
        lock (_sync) _resume ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    internal void Resume()
    {
        TaskCompletionSource? source;
        lock (_sync) { source = _resume; _resume = null; }
        source?.TrySetResult();
    }
    internal async Task WaitAsync(CancellationToken cancellationToken)
    {
        Task? task;
        lock (_sync) task = _resume?.Task;
        cancellationToken.ThrowIfCancellationRequested();
        if (task is not null) await task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }
}

internal interface IFileSearchService
{
    Task<SearchStatistics> SearchAsync(FileSearchOptions options, SearchPauseGate pause,
        IProgress<SearchUpdate> progress, CancellationToken cancellationToken);
}

internal sealed class FileSearchService : IFileSearchService
{
    internal const int MaximumHitPreviews = 100;
    internal const int ReadBufferSize = 32 * 1024;
    internal const int MaximumRegexCharacters = 32 * 1024 * 1024;
    private sealed record Candidate(string Path, long Size);

    static FileSearchService()
    {
        // Legacy code pages (the ANSI fallback for non-UTF-8 files) only need
        // registering once; doing it per fallback decode paid the provider's
        // lookup cost on every file that needed it.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public Task<SearchStatistics> SearchAsync(FileSearchOptions options,
        SearchPauseGate pause, IProgress<SearchUpdate> progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(pause);
        ArgumentNullException.ThrowIfNull(progress);
        return Task.Run(() => RunAsync(options, pause, progress, cancellationToken),
            CancellationToken.None);
    }

    private static async Task<SearchStatistics> RunAsync(FileSearchOptions options,
        SearchPauseGate pause, IProgress<SearchUpdate> progress, CancellationToken cancellationToken)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken token = cancellation.Token;
        var state = new SearchState(progress);
        var pending = Channel.CreateBounded<Candidate>(new BoundedChannelOptions(256)
        {
            SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait,
        });
        state.Message("Information: Junctions and symbolic links are not followed.");
        if (options.Dates is { IsEnabled: true } dates)
        {
            state.Message("Information: All enabled date restrictions apply together, using local time. Date-only limits include the whole day; timed limits include the selected second.");
            foreach (string description in dates.Descriptions()) state.Message("Information: " + description);
        }
        if (options.Content is not null)
        {
            state.Message(options.Content.MatchCase
                ? "Warning: Content matching is case sensitive."
                : "Information: Content matching ignores letter case.");
            state.Message("Information: Text files only; binary files are skipped. UTF-8 and BOM-marked Unicode are supported, with Windows text encoding as a fallback.");
            state.Message(options.Content.RegularExpression is not null
                ? "Information: Regular expression search; ^ and $ use line anchors. Text counts regex matches, including zero-width matches. Files above 64 MiB of decoded text and regex timeouts are skipped with a warning."
                : "Information: Boolean content search; Text counts positive-term occurrences.");
            state.Message("Information: Hits are paged; every hit in matching files remains available.");
        }
        try
        {
            await Task.WhenAll(GuardAsync(ProduceAsync), GuardAsync(ConsumeAsync)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return state.Finish("Completed");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return state.Finish("Stopped");
        }
        catch
        {
            // Transfer any completed results (and their temporary hit storage)
            // to the UI before its error boundary reports the failure.
            state.Finish("Failed");
            throw;
        }

        async Task GuardAsync(Func<Task> work)
        {
            try { await work().ConfigureAwait(false); }
            catch { cancellation.Cancel(); throw; }
        }

        async Task ProduceAsync()
        {
            try
            {
                var folders = new Stack<string>(options.Folders.Reverse());
                var enumeration = new EnumerationOptions
                {
                    RecurseSubdirectories = false, IgnoreInaccessible = false,
                    AttributesToSkip = 0, ReturnSpecialDirectories = false,
                };
                while (folders.TryPop(out string? folder))
                {
                    await pause.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        foreach (FileSystemInfo item in new DirectoryInfo(folder)
                                     .EnumerateFileSystemInfos("*", enumeration))
                        {
                            await pause.WaitAsync(token).ConfigureAwait(false);
                            try
                            {
                                if ((item.Attributes & FileAttributes.ReparsePoint) != 0
                                    && item.LinkTarget is not null)
                                {
                                    state.Skip($"Link skipped: {item.FullName}");
                                    continue;
                                }
                                if (item is DirectoryInfo)
                                {
                                    if (options.Recursive) folders.Push(item.FullName);
                                    continue;
                                }
                                if (item is not FileInfo file) continue;
                                // A drive-wide search can reach our own spill files.
                                // Never feed generated hit excerpts back into the search.
                                if (SearchHitArchive.IsTemporaryHitFile(file.FullName)) continue;
                                long size = file.Length;
                                bool matches = options.FileName.Matches(file.Name);
                                state.Check(size, matches);
                                if (!matches) continue;
                                if (options.Dates is { } restrictions && !restrictions.Matches(file))
                                {
                                    state.ExcludeByDate();
                                    continue;
                                }
                                if (options.Content is null)
                                    state.Found(new(file.FullName, size, 0, []));
                                else
                                {
                                    state.ChangePending(1);
                                    await pending.Writer.WriteAsync(new(file.FullName, size), token)
                                        .ConfigureAwait(false);
                                }
                            }
                            catch (Exception ex) when (IsFileError(ex))
                            {
                                state.Error(item.FullName, ex);
                            }
                        }
                    }
                    catch (Exception ex) when (IsFileError(ex)) { state.Error(folder, ex); }
                }
            }
            finally { pending.Writer.TryComplete(); }
        }

        async Task ConsumeAsync()
        {
            await foreach (Candidate file in pending.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                try
                {
                    await pause.WaitAsync(token).ConfigureAwait(false);
                    ContentResult result = await SearchContentsAsync(file.Path, options.Content!, pause, token)
                        .ConfigureAwait(false);
                    if (result.SkippedReason is not null) state.Skip($"{result.SkippedReason}: {file.Path}");
                    else if (result.Binary) state.Skip($"Binary file skipped: {file.Path}");
                    else
                    {
                        state.Searched(file.Size, result.Matched);
                        if (result.Matched)
                            state.Found(new(file.Path, file.Size, result.Count, result.Hits, result.HitArchive));
                        if (result.UsedFallbackEncoding)
                            state.Message($"Information: Windows text encoding used: {file.Path}");
                    }
                }
                catch (RegexMatchTimeoutException)
                {
                    state.Skip($"Regex timed out; file skipped. Try a more specific expression: {file.Path}");
                }
                catch (Exception ex) when (IsFileError(ex)) { state.Error(file.Path, ex); }
                finally { state.ChangePending(-1); }
            }
        }
    }

    private static bool IsFileError(Exception ex) => ex is IOException
        or UnauthorizedAccessException or System.Security.SecurityException;

    private sealed record ContentResult(bool Matched, bool Binary, long Count,
        SearchHit[] Hits, bool UsedFallbackEncoding = false, SearchHitArchive? HitArchive = null,
        string? SkippedReason = null);

    private static async Task<ContentResult> SearchContentsAsync(string path,
        TextSearchExpression expression, SearchPauseGate pause, CancellationToken cancellationToken)
    {
        try
        {
            return await ReadContentsAsync(path, new UTF8Encoding(false, true), expression,
                pause, cancellationToken).ConfigureAwait(false);
        }
        catch (DecoderFallbackException)
        {
            Encoding fallback = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage);
            return (await ReadContentsAsync(path, fallback, expression, pause, cancellationToken)
                .ConfigureAwait(false)) with { UsedFallbackEncoding = true };
        }
    }

    private static async Task<ContentResult> ReadContentsAsync(string path, Encoding encoding,
        TextSearchExpression expression, SearchPauseGate pause, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, ReadBufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: true,
            bufferSize: ReadBufferSize, leaveOpen: true);
        if (expression.RegularExpression is { } regex)
            return await ReadRegexContentsAsync(reader, regex, pause, cancellationToken).ConfigureAwait(false);
        var buffer = new char[ReadBufferSize];
        var counts = new long[expression.Terms.Count];
        var nextMatch = new long[expression.Terms.Count];
        var hits = new List<SearchHit>();
        SearchHitArchive? archive = null;
        bool keepArchive = false;
        int overlap = expression.Terms.Max(term => term.Length) - 1;
        // Reused scan window: the retained tail stays at the front and each read
        // is appended behind it, so scanning no longer allocates a combined
        // string per 32 KiB of file content.
        var window = new char[ReadBufferSize + Math.Max(overlap, 0)];
        int tailLength = 0;
        long consumed = 0;
        long lineAtBufferStart = 1;
        StringComparison comparison = expression.MatchCase
            ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        try
        {
            while (true)
            {
                await pause.WaitAsync(cancellationToken).ConfigureAwait(false);
                int read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                // NUL and non-text control characters distinguish binary data even
                // when a file has a text extension. BOMs are handled by StreamReader.
                if (IsBinary(buffer.AsSpan(0, read))) return new(false, true, 0, []);
                buffer.AsSpan(0, read).CopyTo(window.AsSpan(tailLength));
                int textLength = tailLength + read;
                long bufferStart = consumed - tailLength;
                for (int termIndex = 0; termIndex < expression.Terms.Count; termIndex++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string term = expression.Terms[termIndex];
                    int start = (int)Math.Clamp(nextMatch[termIndex] - bufferStart, 0, textLength);
                    long line = lineAtBufferStart;
                    int lineCursor = 0;
                    while (start <= textLength - term.Length)
                    {
                        int relative = ((ReadOnlySpan<char>)window)
                            .Slice(start, textLength - start)
                            .IndexOf(term.AsSpan(), comparison);
                        if (relative < 0) break;
                        int found = start + relative;
                        counts[termIndex]++;
                        if (expression.PositiveTerms.Contains(termIndex))
                        {
                            line += CountLines(window.AsSpan(lineCursor, found - lineCursor));
                            lineCursor = found;
                            int excerptStart = Math.Max(0, found - 55);
                            int excerptEnd = Math.Min(textLength, found + Math.Min(term.Length, 100) + 75);
                            var hit = new SearchHit(line, term,
                                ReadExcerpt(window, excerptStart, excerptEnd - excerptStart),
                                found - excerptStart, Math.Min(term.Length, excerptEnd - found));
                            if (hits.Count < MaximumHitPreviews) hits.Add(hit);
                            else
                            {
                                if (archive is null)
                                {
                                    archive = new SearchHitArchive();
                                    foreach (SearchHit previous in hits)
                                        await archive.AppendAsync(previous, cancellationToken).ConfigureAwait(false);
                                }
                                await archive.AppendAsync(hit, cancellationToken).ConfigureAwait(false);
                            }
                        }
                        start = found + term.Length;
                        nextMatch[termIndex] = bufferStart + start;
                    }
                    // Keep only enough overlap for a term spanning the next read.
                    nextMatch[termIndex] = Math.Max(nextMatch[termIndex],
                        bufferStart + textLength - term.Length + 1);
                }
                consumed += read;
                int retained = Math.Min(overlap, textLength);
                lineAtBufferStart += CountLines(window.AsSpan(0, textLength - retained));
                // Overlapping copy: the retained tail moves to the window front
                // for the next read.
                window.AsSpan(textLength - retained, retained).CopyTo(window);
                tailLength = retained;
            }
            bool matched = expression.Matches(counts);
            if (matched && archive is not null)
                await archive.CompleteAsync(cancellationToken).ConfigureAwait(false);
            keepArchive = matched;
            return new(matched, false, matched ? expression.PositiveTerms.Sum(index => counts[index]) : 0,
                matched && archive is null ? hits.OrderBy(hit => hit.Line).ToArray() : [], HitArchive: matched ? archive : null);
        }
        finally { if (!keepArchive) archive?.Dispose(); }
    }

    /// <summary>
    /// Copies a match excerpt out of the scan window with CR/LF/tab flattened to
    /// spaces. Excerpts span at most 55 characters before and 175 after the
    /// match, so the normalization buffer stays on the stack.
    /// </summary>
    private static string ReadExcerpt(char[] window, int start, int length)
    {
        ReadOnlySpan<char> source = window.AsSpan(start, length);
        Span<char> normalized = length <= 256 ? stackalloc char[length] : new char[length];
        for (int index = 0; index < length; index++)
            normalized[index] = source[index] is '\r' or '\n' or '\t' ? ' ' : source[index];
        return new string(normalized);
    }

    private static async Task<ContentResult> ReadRegexContentsAsync(StreamReader reader, Regex regex,
        SearchPauseGate pause, CancellationToken cancellationToken)
    {
        // Arbitrary regex patterns can span any number of lines or read buffers.
        // Bound the decoded input rather than silently missing boundary matches.
        var content = new StringBuilder();
        var buffer = new char[ReadBufferSize];
        while (true)
        {
            await pause.WaitAsync(cancellationToken).ConfigureAwait(false);
            int read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            if (IsBinary(buffer.AsSpan(0, read))) return new(false, true, 0, []);
            if (read > MaximumRegexCharacters - content.Length)
                return new(false, false, 0, [],
                    SkippedReason: "Regex file skipped: exceeds 64 MiB of decoded text");
            content.Append(buffer, 0, read);
        }

        string text = content.ToString();
        var hits = new List<SearchHit>();
        SearchHitArchive? archive = null;
        bool keepArchive = false;
        long count = 0;
        long line = 1;
        int lineCursor = 0;
        Match? match = null;
        try
        {
            while (true)
            {
                await pause.WaitAsync(cancellationToken).ConfigureAwait(false);
                // NextMatch advances correctly after zero-width matches. The
                // regex timeout bounds individual operations between Stop checks.
                match = match is null ? regex.Match(text) : match.NextMatch();
                if (!match.Success) break;
                count++;
                line += CountLines(text.AsSpan(lineCursor, match.Index - lineCursor));
                lineCursor = match.Index;
                int excerptStart = Math.Max(0, match.Index - 55);
                int excerptEnd = Math.Min(text.Length, match.Index + Math.Min(match.Length, 100) + 75);
                string value = match.Length == 0 ? "(zero-width match)"
                    : text.Substring(match.Index, Math.Min(match.Length, 100))
                        .Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
                var hit = new SearchHit(line, value, text[excerptStart..excerptEnd]
                    .Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' '),
                    match.Index - excerptStart, Math.Min(match.Length, excerptEnd - match.Index));
                if (hits.Count < MaximumHitPreviews) hits.Add(hit);
                else
                {
                    if (archive is null)
                    {
                        archive = new SearchHitArchive();
                        foreach (SearchHit previous in hits)
                            await archive.AppendAsync(previous, cancellationToken).ConfigureAwait(false);
                    }
                    await archive.AppendAsync(hit, cancellationToken).ConfigureAwait(false);
                }
            }
            if (archive is not null) await archive.CompleteAsync(cancellationToken).ConfigureAwait(false);
            keepArchive = true;
            return new(count > 0, false, count, archive is null ? hits.ToArray() : [], HitArchive: archive);
        }
        finally { if (!keepArchive) archive?.Dispose(); }
    }

    private static bool IsBinary(ReadOnlySpan<char> text)
    {
        int controls = 0;
        foreach (char c in text)
        {
            if (c == '\0') return true;
            if (c < ' ' && c is not ('\r' or '\n' or '\t' or '\f' or '\b')) controls++;
        }
        return controls > Math.Max(2, text.Length / 100);
    }

    private static int CountLines(ReadOnlySpan<char> text)
    {
        int lines = 0;
        foreach (char c in text) if (c == '\n') lines++;
        return lines;
    }

    private sealed class SearchState(IProgress<SearchUpdate> progress)
    {
        private readonly object _sync = new();
        private readonly Stopwatch _elapsed = Stopwatch.StartNew();
        private readonly List<FileSearchResult> _results = [];
        private readonly List<string> _messages = [];
        private SearchStatistics _statistics = new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            "Searching", TimeSpan.Zero, null);
        private long _lastReport;
        private int _messageCount;

        private void Update(Func<SearchStatistics, SearchStatistics> update)
        {
            lock (_sync) { _statistics = update(_statistics); Report(); }
        }
        internal void Check(long size, bool matches) => Update(s => s with
        {
            Checked = s.Checked + 1, CheckedBytes = s.CheckedBytes + size,
            NameExcluded = s.NameExcluded + (matches ? 0 : 1),
        });
        internal void Searched(long size, bool matches) => Update(s => s with
        {
            Searched = s.Searched + 1, SearchedBytes = s.SearchedBytes + size,
            ContentExcluded = s.ContentExcluded + (matches ? 0 : 1),
        });
        internal void ChangePending(int amount) => Update(s => s with { Pending = s.Pending + amount });
        internal void ExcludeByDate() => Update(s => s with { DateExcluded = s.DateExcluded + 1 });
        internal void Found(FileSearchResult result)
        {
            lock (_sync)
            {
                _results.Add(result);
                Update(s => s with { Found = s.Found + 1, FoundBytes = s.FoundBytes + result.Size,
                    TextHits = s.TextHits + result.HitCount });
            }
        }
        internal void Message(string message)
        {
            lock (_sync)
            {
                if (_messageCount++ < 2000) _messages.Add(message);
                else if (_messageCount == 2001)
                    _messages.Add("Information: Further individual messages omitted; summary totals continue to update.");
                Report();
            }
        }
        internal void Skip(string reason)
        {
            Update(s => s with { Skipped = s.Skipped + 1 });
            Message("Warning: " + reason);
        }
        internal void Error(string path, Exception ex)
        {
            Update(s => s with { Errors = s.Errors + 1 });
            Message($"Error: {path} — {ex.Message}");
        }
        internal SearchStatistics Finish(string status)
        {
            lock (_sync)
            {
                _elapsed.Stop();
                _statistics = _statistics with { Status = status, Pending = 0,
                    Completed = DateTimeOffset.Now, Elapsed = _elapsed.Elapsed };
                _messages.Add($"Information: {_statistics.NameExcluded:N0} files excluded by name; {_statistics.DateExcluded:N0} excluded by date; {_statistics.ContentExcluded:N0} excluded by content; {_statistics.Skipped:N0} skipped; {_statistics.Errors:N0} errors.");
                if (status == "Stopped") _messages.Add("Information: Search cancelled; results are incomplete.");
                Report(force: true);
                return _statistics;
            }
        }
        private void Report(bool force = false)
        {
            long now = _elapsed.ElapsedMilliseconds;
            if (!force && now - _lastReport < 100 && _results.Count < 1000) return;
            _lastReport = now;
            _statistics = _statistics with { Elapsed = _elapsed.Elapsed };
            progress.Report(new(_statistics, _results.ToArray(), _messages.ToArray()));
            _results.Clear();
            _messages.Clear();
        }
    }
}
