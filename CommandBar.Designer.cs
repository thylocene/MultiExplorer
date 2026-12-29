namespace MultiExplorer;

public sealed partial class CommandBar
{
    private ToolStripSeparator sepMoreMenu = null!;

    private void InitializeComponent()
    {
        _more.Name = "btnApplicationMenu";
        _more.Text = "…  ▾";
        _more.Width = Math.Max(LogicalToDeviceUnits(66),
            TextRenderer.MeasureText(_more.Text, _more.Font).Width + LogicalToDeviceUnits(24));
        _more.Padding = new Padding(10, 0, 10, 0);
        _miNavPane.ShortcutKeyDisplayString = "Ctrl+B";
        _miNavPane.ToolTipText = "Show or hide this explorer's navigation pane. Ctrl+Shift+B toggles both sides.";
        sepMoreMenu = new ToolStripSeparator();
        sepMoreMenu.Name = "sepMoreMenu";
        Items.Add(sepMoreMenu);
    }
}
