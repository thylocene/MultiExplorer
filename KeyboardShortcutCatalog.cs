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
        using Stream stream = typeof(KeyboardShortcutCatalog).Assembly
            .GetManifestResourceStream("MultiExplorer.EmbeddedHelp.html")
            ?? throw new InvalidOperationException("The embedded MultiExplorer Help page is missing.");
        using var reader = new StreamReader(stream);
        Match section = ShortcutSection().Match(reader.ReadToEnd());
        KeyboardShortcut[] entries = ShortcutRows().Matches(section.Groups[1].Value)
            .Select(row => new KeyboardShortcut(Normalize(row.Groups[1].Value), Normalize(row.Groups[2].Value)))
            .ToArray();
        if (entries.Length == 0)
            throw new InvalidOperationException("The Help page contains no keyboard shortcuts.");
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
