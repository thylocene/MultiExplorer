using System.Net;
using System.Text.RegularExpressions;

namespace MultiExplorer;

internal sealed record KeyboardShortcut(string Shortcut, string Action);

/// <summary>Uses the packaged Help table as the shortcut popup's source of truth.</summary>
internal static partial class KeyboardShortcutCatalog
{
    internal static IReadOnlyList<KeyboardShortcut> Entries { get; } = LoadEntries();

    private static IReadOnlyList<KeyboardShortcut> LoadEntries()
    {
        // The popup is a convenience: a damaged or missing Help page must not
        // stop the application, so report the problem and show no rows.
        try
        {
            using Stream? stream = typeof(KeyboardShortcutCatalog).Assembly
                .GetManifestResourceStream("MultiExplorer.EmbeddedHelp.html");
            if (stream is null)
            {
                AppLog.Warn(null, nameof(KeyboardShortcutCatalog),
                    "The embedded Help page is missing; the keyboard shortcut list is empty.");
                return [];
            }
            using var reader = new StreamReader(stream);
            IReadOnlyList<KeyboardShortcut> entries = Parse(reader.ReadToEnd());
            if (entries.Count == 0)
                AppLog.Warn(null, nameof(KeyboardShortcutCatalog),
                    "The Help page contains no keyboard shortcuts; the keyboard shortcut list is empty.");
            return entries;
        }
        catch (Exception ex) when (ex is IOException or RegexMatchTimeoutException)
        {
            AppLog.Warn(ex, nameof(KeyboardShortcutCatalog), "Could not read the keyboard shortcuts from the Help page.");
            return [];
        }
    }

    /// <summary>Reads the shortcut table from Help page markup; empty when there is none.</summary>
    internal static IReadOnlyList<KeyboardShortcut> Parse(string? html)
    {
        if (string.IsNullOrEmpty(html)) return [];
        Match section = ShortcutSection().Match(html);
        if (!section.Success) return [];
        KeyboardShortcut[] entries = ShortcutRows().Matches(section.Groups[1].Value)
            .Select(row => new KeyboardShortcut(Normalize(row.Groups[1].Value), Normalize(row.Groups[2].Value)))
            .ToArray();
        return Array.AsReadOnly(entries);
    }

    private static string Normalize(string markup) =>
        Whitespace().Replace(WebUtility.HtmlDecode(Tags().Replace(markup, " ")), " ").Trim();

    [GeneratedRegex("<section\\s+id=\"shortcuts\"[^>]*>(.*?)</section>", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex ShortcutSection();

    [GeneratedRegex("<tr>\\s*<td>(.*?)</td>\\s*<td>(.*?)</td>\\s*</tr>", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex ShortcutRows();

    [GeneratedRegex("<[^>]+>", RegexOptions.CultureInvariant)]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();
}
