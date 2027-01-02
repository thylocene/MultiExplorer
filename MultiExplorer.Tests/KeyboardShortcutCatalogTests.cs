namespace MultiExplorer.Tests;

public sealed class KeyboardShortcutCatalogTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("<html><body><p>No shortcut section here.</p></body></html>")]
    [InlineData("<section id=\"shortcuts\"><p>No table rows.</p></section>")]
    public void Parse_ReturnsNoRowsInsteadOfFailingForMissingOrDamagedHelp(string? html) =>
        Assert.Empty(KeyboardShortcutCatalog.Parse(html));

    [Fact]
    public void Parse_ReadsShortcutRows()
    {
        const string html = "<section id=\"shortcuts\"><table>"
            + "<tr><td><kbd>Ctrl</kbd> + <kbd>B</kbd></td><td>Show or hide the navigation pane</td></tr>"
            + "</table></section>";
        KeyboardShortcut entry = Assert.Single(KeyboardShortcutCatalog.Parse(html));
        Assert.Equal("Ctrl + B", entry.Shortcut);
        Assert.Equal("Show or hide the navigation pane", entry.Action);
    }
}
