namespace MultiExplorer;

public sealed partial class CommandBar
{
    private void InitializeComponent()
    {
        _miNavPane.ShortcutKeyDisplayString = "Ctrl+B";
        _miNavPane.ToolTipText = "Show or hide this explorer's navigation pane. Ctrl+Shift+B toggles both sides.";
        Items.Add(new ToolStripSeparator());
    }
}
