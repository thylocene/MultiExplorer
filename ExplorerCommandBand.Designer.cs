namespace MultiExplorer;

internal sealed partial class ExplorerCommandBand
{
    private void InitializeComponent()
    {
        Items.Insert(Items.IndexOf(_previewPane), new ToolStripSeparator());
    }
}
