namespace MultiExplorer;

internal sealed partial class ManagedDetailsListView
{
    private FolderTransitionSurface pnlFolderTransition = null!;

    private void InitializeComponent()
    {
        pnlFolderTransition = new FolderTransitionSurface();
        pnlFolderTransition.Name = "pnlFolderTransition";
        pnlFolderTransition.Visible = false;
        pnlFolderTransition.TabStop = false;
        pnlFolderTransition.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        Controls.Add(pnlFolderTransition);
    }
}
