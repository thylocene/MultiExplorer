namespace MultiExplorer;

internal sealed partial class RenameConflictDialog : OperationDialogForm
{
    internal RenameConflictDialog(FolderRenameConflict conflict)
    {
        ArgumentNullException.ThrowIfNull(conflict);
        InitializeComponent();
        lblSummary.Text = $"This destination already contains a folder named '{conflict.Destination.Name}'.";
        lblExplanation.Text = "If files inside have the same names, you will be asked whether to replace them.";
        lblDestination.Text = Describe(conflict.Destination);
        lblSource.Text = Describe(conflict.Source);
    }

    internal RenameConflictDialog(RenameNotice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        InitializeComponent();
        Text = "Cannot rename";
        lblSummary.Text = notice.Message;
        lblExplanation.Text = $"From: {notice.Source}\r\nTo: {notice.Destination}";
        tlpFolders.Visible = false;
        lblQuestion.Visible = false;
        btnYes.Visible = false;
        btnNo.Text = "OK";
        btnNo.DialogResult = DialogResult.OK;
    }

    private static string Describe(RenameEntry entry) =>
        $"{entry.Name}\r\nDate created: {entry.Created:g}\r\n{entry.Path}";
}
