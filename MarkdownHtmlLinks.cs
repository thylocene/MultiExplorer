using System.Net;
using System.Text;

namespace MultiExplorer;

/// <summary>Rewrites actual HTML tags supplied by the Markdown parser, preserving other source text.</summary>
internal static class MarkdownHtmlLinks
{
    private readonly record struct Attribute(int Start, int End, string Name, string Value);

    internal static string? ResolveUrl(string? url, Uri source, bool image)
    {
        if (string.IsNullOrEmpty(url) || url.StartsWith("//", StringComparison.Ordinal)) return null;
        if (url.StartsWith('#')) return image ? null : url;
        if (!Uri.TryCreate(source, url.Replace('\\', '/'), out Uri? target) || !target.IsFile) return null;
        if (!image && target.Fragment.Length > 0 && string.Equals(source.LocalPath, target.LocalPath, StringComparison.OrdinalIgnoreCase))
            return target.Fragment;
        return target.AbsoluteUri;
    }

    internal static string ClickAction(string url, Func<string, string> previewLink) => url.StartsWith('#')
        ? "event.preventDefault();event.stopImmediatePropagation();document.getElementById(decodeURIComponent(this.hash.substring(1)))?.scrollIntoView();return false;"
        : $"event.preventDefault();event.stopImmediatePropagation();new Image().src='{previewLink(url)}';return false;";

    internal static string Rewrite(string html, Uri source, Func<string, string>? previewLink,
        ref string? rawTag, CancellationToken cancellationToken, Func<string, string>? imageSource = null)
    {
        var edits = new List<(int Start, int End, string Text)>();
        int position = 0;
        while (position < html.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int start = html.IndexOf('<', position);
            if (start < 0) break;
            if (rawTag is not null)
            {
                int close = html.IndexOf("</" + rawTag, start, StringComparison.OrdinalIgnoreCase);
                if (close < 0) break;
                start = close;
            }
            if (html.AsSpan(start).StartsWith("<!--", StringComparison.Ordinal))
            {
                int close = html.IndexOf("-->", start + 4, StringComparison.Ordinal);
                position = close < 0 ? html.Length : close + 3;
                continue;
            }
            int cursor = start + 1;
            bool closing = cursor < html.Length && html[cursor] == '/';
            if (closing) cursor++;
            int nameStart = cursor;
            while (cursor < html.Length && (char.IsAsciiLetterOrDigit(html[cursor]) || html[cursor] is '-' or ':')) cursor++;
            if (cursor == nameStart || !char.IsAsciiLetter(html[nameStart])) { position = cursor; continue; }
            string name = html[nameStart..cursor];
            if (rawTag is not null && !name.Equals(rawTag, StringComparison.OrdinalIgnoreCase)) { position = cursor; continue; }
            var attributes = new List<Attribute>();
            while (cursor < html.Length)
            {
                while (cursor < html.Length && char.IsWhiteSpace(html[cursor])) cursor++;
                if (cursor >= html.Length || html[cursor] == '>' || (html[cursor] == '/' && cursor + 1 < html.Length && html[cursor + 1] == '>')) break;
                int attributeStart = cursor;
                while (cursor < html.Length && !char.IsWhiteSpace(html[cursor]) && html[cursor] is not ('=' or '>' or '/')) cursor++;
                if (cursor == attributeStart) { cursor++; continue; }
                string attributeName = html[attributeStart..cursor];
                int attributeEnd = cursor;
                while (cursor < html.Length && char.IsWhiteSpace(html[cursor])) cursor++;
                string value = string.Empty;
                if (cursor < html.Length && html[cursor] == '=')
                {
                    cursor++;
                    while (cursor < html.Length && char.IsWhiteSpace(html[cursor])) cursor++;
                    char quote = cursor < html.Length && html[cursor] is '\'' or '"' ? html[cursor++] : '\0';
                    int valueStart = cursor;
                    if (quote != '\0')
                    {
                        while (cursor < html.Length && html[cursor] != quote) cursor++;
                        value = html[valueStart..cursor];
                        if (cursor < html.Length) cursor++;
                    }
                    else
                    {
                        while (cursor < html.Length && !char.IsWhiteSpace(html[cursor]) && html[cursor] != '>') cursor++;
                        value = html[valueStart..cursor];
                    }
                    attributeEnd = cursor;
                }
                attributes.Add(new(attributeStart, attributeEnd, attributeName, value));
            }
            int end = html.IndexOf('>', cursor);
            if (end < 0) break;
            position = end + 1;
            if (closing)
            {
                if (name.Equals(rawTag, StringComparison.OrdinalIgnoreCase)) rawTag = null;
                continue;
            }
            if (name.Equals("script", StringComparison.OrdinalIgnoreCase) || name.Equals("style", StringComparison.OrdinalIgnoreCase)
                || name.Equals("textarea", StringComparison.OrdinalIgnoreCase) || name.Equals("title", StringComparison.OrdinalIgnoreCase))
            {
                rawTag = name;
                continue;
            }
            bool anchor = name.Equals("a", StringComparison.OrdinalIgnoreCase);
            bool image = name.Equals("img", StringComparison.OrdinalIgnoreCase);
            if (!anchor && !image) continue;
            string attribute = anchor ? "href" : "src";
            int destination = attributes.FindIndex(item => item.Name.Equals(attribute, StringComparison.OrdinalIgnoreCase));
            if (destination < 0) continue;
            Attribute link = attributes[destination];
            string? resolved = ResolveUrl(WebUtility.HtmlDecode(link.Value), source, image);
            if (resolved is null) continue;
            if (image && imageSource is not null) resolved = imageSource(resolved);
            edits.Add((link.Start, link.End, attribute + "=\"" + WebUtility.HtmlEncode(resolved) + "\""));
            if (anchor && previewLink is not null)
            {
                string handler = "onclick=\"" + WebUtility.HtmlEncode(ClickAction(resolved, previewLink)) + "\"";
                int existing = attributes.FindIndex(item => item.Name.Equals("onclick", StringComparison.OrdinalIgnoreCase));
                if (existing >= 0)
                {
                    Attribute action = attributes[existing];
                    edits.Add((action.Start, action.End, handler));
                }
                else
                {
                    int insert = end > start && html[end - 1] == '/' ? end - 1 : end;
                    edits.Add((insert, insert, " " + handler));
                }
            }
        }
        if (edits.Count == 0) return html;
        var result = new StringBuilder(html.Length + edits.Count * 64);
        position = 0;
        foreach ((int start, int end, string text) in edits.OrderBy(edit => edit.Start))
        {
            result.Append(html.AsSpan(position, start - position));
            result.Append(text);
            position = end;
        }
        result.Append(html.AsSpan(position));
        return result.ToString();
    }
}
