namespace MultiExplorer;

internal sealed partial class FolderCompareDialog
{
    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        if (cmsDifferenceFilter is not null && !cmsDifferenceFilter.IsDisposed)
            cmsDifferenceFilter.Font = Font;
    }

}
