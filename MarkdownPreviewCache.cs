using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Markdig;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace MultiExplorer;

/// <summary>Prepares Markdown for either renderer without changing the source document.</summary>
internal sealed class MarkdownPreviewCache(Func<string, string>? previewLink = null,
    Action<IReadOnlySet<string>>? retainPreviewLinks = null) : IAsyncDisposable
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables().UseEmphasisExtras().UseYamlFrontMatter().Build();
    private const long MaximumCachedBytes = 8 * 1024 * 1024;
    private const int MaximumCachedDocuments = 8;
    private const int MaximumSnapshots = 8;
    private readonly object _sync = new();
    private readonly Dictionary<string, Dictionary<string, Snapshot>> _paths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PreparedDocument> _documents = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "MultiExplorer.Markdown." + Guid.NewGuid().ToString("N"));
    private long _cachedBytes;
    private long _access;
    private long _version;
    private int _nextPath;
    private string? _preparedPath;
    private string? _activePath;
    private IReadOnlyList<string> _activeTargets = [];
    private bool _disposed;

    private sealed record PreparedDocument(string Source, string Encoded, long Access, long Version,
        IReadOnlyList<MarkdownImageResources.Dependency> Images, IReadOnlyList<string> Targets)
    {
        internal long Bytes => ((long)Source.Length + Encoded.Length + Targets.Sum(target => (long)target.Length))
            * sizeof(char) + Images.Sum(image => image.Bytes);
    }

    private sealed class Snapshot(string path)
    {
        internal string Path { get; } = path;
        internal long Version { get; set; }
        internal long Length { get; set; }
        internal DateTime ModifiedUtc { get; set; }
        internal long Access { get; set; }
        internal IReadOnlyList<string> Targets { get; set; } = [];
    }

    internal async Task<string> PrepareAsync(string path, CancellationToken cancellationToken = default,
        string? fragment = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsMarkdown(path)) return path;
        return await Task.Run(() =>
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (!File.Exists(path)) return path;
                    string fullPath = Path.GetFullPath(path);
                    // Read the source on cache hits too: edits with restored timestamps
                    // and unchanged lengths must be visible on the next preview request.
                    string content = ReadDocument(fullPath);
                    var images = new MarkdownImageResources(cancellationToken);
                    PreparedDocument document;
                    if (_documents.TryGetValue(fullPath, out PreparedDocument? cached) && cached.Source == content && images.Matches(cached.Images))
                    {
                        document = cached with { Access = ++_access };
                        _documents[fullPath] = document;
                    }
                    else
                    {
                        var targets = new HashSet<string>(StringComparer.Ordinal);
                        string RegisterLink(string target)
                        {
                            targets.Add(target);
                            return previewLink!(target);
                        }
                        string encoded = EncodeForTemplate(ResolveFileLinks(content, fullPath, cancellationToken,
                            previewLink is null ? null : RegisterLink, images.Resolve), cancellationToken);
                        document = new(content, encoded, ++_access, ++_version, images.Dependencies, targets.ToArray());
                        Remember(fullPath, document);
                    }

                    string heading = fragment?.TrimStart('#') ?? string.Empty;
                    if (!_paths.TryGetValue(fullPath, out Dictionary<string, Snapshot>? fragments))
                        _paths.Add(fullPath, fragments = new(StringComparer.Ordinal));
                    if (!fragments.TryGetValue(heading, out Snapshot? snapshot))
                    {
                        // QuickLook ignores Invoke for the path already being shown. Give
                        // different heading destinations distinct, stable preview paths.
                        string destination = Path.Combine(_directory, (_nextPath++).ToString(CultureInfo.InvariantCulture), Path.GetFileName(fullPath));
                        fragments.Add(heading, snapshot = new(destination));
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    var existing = new FileInfo(snapshot.Path);
                    snapshot.Access = ++_access;
                    _preparedPath = snapshot.Path;
                    if (snapshot.Version == document.Version && existing.Exists
                        && existing.Length == snapshot.Length && existing.LastWriteTimeUtc == snapshot.ModifiedUtc)
                        return snapshot.Path;
                    string prepared = heading.Length == 0 ? document.Encoded
                        : document.Encoded + EncodeForTemplate(FragmentMarker(heading), cancellationToken);
                    Directory.CreateDirectory(Path.GetDirectoryName(snapshot.Path)!);
                    File.WriteAllText(snapshot.Path, prepared, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                    existing.Refresh();
                    snapshot.Version = document.Version;
                    snapshot.Length = existing.Length;
                    snapshot.ModifiedUtc = existing.LastWriteTimeUtc;
                    snapshot.Targets = document.Targets;
                    return snapshot.Path;
                }
                finally
                {
                    TrimSnapshots();
                    RetainLinks();
                }
            }
        }, cancellationToken);
    }

    /// <summary>Pin only the successfully displayed page while another preview is being prepared.</summary>
    internal Task SetActivePreviewAsync(string? path, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Snapshot? active = _paths.Values.SelectMany(fragments => fragments.Values)
                .FirstOrDefault(snapshot => string.Equals(snapshot.Path, path, StringComparison.OrdinalIgnoreCase));
            _activePath = active?.Path;
            // A stable snapshot path may be rewritten before the provider accepts it.
            // Keep the displayed version's links separately until activation succeeds.
            _activeTargets = active?.Targets ?? [];
            _preparedPath = null;
            TrimSnapshots();
            RetainLinks();
        }
    }, cancellationToken);

    private void TrimSnapshots()
    {
        var snapshots = _paths.SelectMany(source => source.Value.Select(fragment =>
            (Source: source.Key, Fragment: fragment.Key, Snapshot: fragment.Value)))
            .OrderBy(entry => entry.Snapshot.Access).ToArray();
        int count = snapshots.Length;
        long bytes = snapshots.Sum(entry => entry.Snapshot.Length);
        foreach (var entry in snapshots)
        {
            if (count <= MaximumSnapshots && bytes <= MaximumCachedBytes) break;
            Snapshot snapshot = entry.Snapshot;
            if (snapshot.Path == _activePath || snapshot.Path == _preparedPath) continue;
            try
            {
                File.Delete(snapshot.Path);
                string directory = Path.GetDirectoryName(snapshot.Path)!;
                if (Directory.Exists(directory)) Directory.Delete(directory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Keep ownership and retry on the next preparation if an external viewer holds the file.
                AppLog.Debug(ex, nameof(MarkdownPreviewCache), "A temporary Markdown snapshot is still in use.");
                continue;
            }
            Dictionary<string, Snapshot> fragments = _paths[entry.Source];
            fragments.Remove(entry.Fragment);
            if (fragments.Count == 0) _paths.Remove(entry.Source);
            count--;
            bytes -= snapshot.Length;
        }
    }

    private void RetainLinks()
    {
        if (retainPreviewLinks is null) return;
        HashSet<string> targets = _documents.Values.SelectMany(document => document.Targets)
            .Concat(_paths.Values.SelectMany(fragments => fragments.Values).SelectMany(snapshot => snapshot.Targets))
            .Concat(_activeTargets).ToHashSet(StringComparer.Ordinal);
        retainPreviewLinks(targets);
    }

    private void Remember(string path, PreparedDocument document)
    {
        if (_documents.Remove(path, out PreparedDocument? old)) _cachedBytes -= old.Bytes;
        if (document.Bytes > MaximumCachedBytes) return;
        while (_documents.Count >= MaximumCachedDocuments || _cachedBytes + document.Bytes > MaximumCachedBytes)
        {
            KeyValuePair<string, PreparedDocument> oldest = _documents.MinBy(pair => pair.Value.Access);
            _documents.Remove(oldest.Key);
            _cachedBytes -= oldest.Value.Bytes;
        }
        _documents.Add(path, document);
        _cachedBytes += document.Bytes;
    }

    private static bool IsMarkdown(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".md" or ".markdown" or ".mdx" or ".mmd" or ".mkd" or ".mdwn" or ".mdown" or
        ".mdc" or ".qmd" or ".rmd" or ".rmarkdown" or ".apib" or ".mdtxt" or ".mdtext";

    private static string ReadDocument(string path)
    {
        try { return File.ReadAllText(path, new UTF8Encoding(false, throwOnInvalidBytes: true)); }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return File.ReadAllText(path, Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage));
        }
    }

    private static string FragmentMarker(string fragment)
    {
        string heading = JsonSerializer.Serialize(Uri.UnescapeDataString(fragment));
        string action = "this.remove();requestAnimationFrame(()=>document.getElementById(" + heading + ")?.scrollIntoView());";
        return "\n\n<img hidden alt=\"\" data-multiexplorer-navigation src=\"data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7\" onload=\""
            + WebUtility.HtmlEncode(action) + "\">\n";
    }

    private static string EncodeForTemplate(string content, CancellationToken cancellationToken)
    {
        if (!content.Any(character => character > 0x7f || character is '&' or '<' or '>')) return content;
        var result = new StringBuilder(content.Length);
        int count = 0;
        // Encode all source text once for the hidden textarea. Its decoder restores
        // the exact Markdown, including entities and closing tags inside code.
        // Numeric Unicode entities also avoid QuickLook's legacy encoding guesses.
        foreach (Rune rune in content.EnumerateRunes())
        {
            if ((count++ & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            switch (rune.Value)
            {
                case '&': result.Append("&amp;"); break;
                case '<': result.Append("&lt;"); break;
                case '>': result.Append("&gt;"); break;
                default:
                    if (rune.IsAscii) result.Append((char)rune.Value);
                    else result.Append("&#").Append(rune.Value).Append(';');
                    break;
            }
        }
        return result.ToString();
    }

    internal static string ResolveFileLinks(string content, string sourcePath, CancellationToken cancellationToken = default,
        Func<string, string>? previewLink = null, Func<string, string>? imageSource = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        cancellationToken.ThrowIfCancellationRequested();
        // An implicit Windows file URI treats '#' in a relative reference as a
        // filename character. Reparse its escaped URI so heading fragments work.
        var source = new Uri(new Uri(Path.GetFullPath(sourcePath)).AbsoluteUri);
        MarkdownDocument document = Markdown.Parse(content, Pipeline);
        cancellationToken.ThrowIfCancellationRequested();
        var htmlChanges = new List<(MarkdownObject Node, string Html)>();
        string? rawTag = null;
        foreach (MarkdownObject node in document.Descendants().Where(node => node is HtmlInline or HtmlBlock).OrderBy(node => node.Span.Start))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (node is HtmlInline inline && HasImageParent(inline.Parent)) continue;
            string html = node is HtmlInline tag ? tag.Tag : content.Substring(node.Span.Start, node.Span.Length);
            string rewritten = MarkdownHtmlLinks.Rewrite(html, source, previewLink, ref rawTag, cancellationToken, imageSource);
            if (ReferenceEquals(html, rewritten)) continue;
            if (node is HtmlInline changedTag) changedTag.Tag = rewritten;
            htmlChanges.Add((node, rewritten));
        }
        var changed = new HashSet<LinkInline>();
        foreach (LinkInline link in document.Descendants<LinkInline>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (HasImageParent(link.Parent)) continue;
            string? url = MarkdownHtmlLinks.ResolveUrl(link.Url, source, link.IsImage);
            if (url is null || (url.StartsWith('#') && (previewLink is null || link.IsImage))) continue;
            link.Url = link.IsImage && imageSource is not null ? imageSource(url) : url;
            if (previewLink is not null && !link.IsImage)
                link.GetAttributes().AddProperty("onclick", MarkdownHtmlLinks.ClickAction(url, previewLink));
            changed.Add(link);
        }
        if (changed.Count == 0 && htmlChanges.Count == 0) return content;

        var replacements = new List<(int Start, int Length, string Text)>();
        foreach (LinkInline link in changed)
        {
            if (link.Parent is { } parent && HasRenderedParent(parent, changed)) continue;
            using var writer = new StringWriter(CultureInfo.InvariantCulture);
            var renderer = new HtmlRenderer(writer);
            Pipeline.Setup(renderer);
            renderer.Render(link);
            replacements.Add((link.Span.Start, link.Span.Length, ProtectInlineMarkdown(writer.ToString())));
        }
        foreach ((MarkdownObject node, string html) in htmlChanges)
        {
            if (node is HtmlInline inline && inline.Parent is { } parent && HasRenderedParent(parent, changed)) continue;
            replacements.Add((node.Span.Start, node.Span.Length, html));
        }
        var result = new StringBuilder(content.Length + changed.Count * 64);
        int position = 0;
        foreach ((int start, int length, string text) in replacements.OrderBy(item => item.Start))
        {
            cancellationToken.ThrowIfCancellationRequested();
            result.Append(content.AsSpan(position, start - position));
            result.Append(text);
            position = start + length;
        }
        result.Append(content.AsSpan(position));
        return result.ToString();
    }

    private static bool HasRenderedParent(ContainerInline parent, HashSet<LinkInline> changed)
    {
        for (ContainerInline? current = parent; current is not null; current = current.Parent)
            if (current is LinkInline link && (link.IsImage || changed.Contains(link))) return true;
        return false;
    }

    private static bool HasImageParent(ContainerInline? parent)
    {
        for (ContainerInline? current = parent; current is not null; current = current.Parent)
            if (current is LinkInline { IsImage: true }) return true;
        return false;
    }

    private static string ProtectInlineMarkdown(string html)
    {
        var result = new StringBuilder(html.Length);
        bool inTag = false;
        foreach (char character in html)
        {
            if (character == '<') inTag = true;
            if (character == '|' || (!inTag && character is '*' or '_' or '`' or '[' or ']' or '\\' or '~' or '^'))
                result.Append("&#").Append((int)character).Append(';');
            else result.Append(character);
            if (character == '>') inTag = false;
        }
        return result.ToString();
    }

    public async ValueTask DisposeAsync()
    {
        await Task.Run(() =>
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                _documents.Clear();
                _paths.Clear();
                _activePath = null;
                _preparedPath = null;
                _activeTargets = [];
                _cachedBytes = 0;
                RetainLinks();
                string full = Path.GetFullPath(_directory);
                string prefix = Path.Combine(Path.GetFullPath(Path.GetTempPath()), "MultiExplorer.Markdown.");
                if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return;
                try { if (Directory.Exists(full)) Directory.Delete(full, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { AppLog.Debug(ex, nameof(MarkdownPreviewCache), "Could not remove a temporary Markdown preview."); }
            }
        });
    }
}
