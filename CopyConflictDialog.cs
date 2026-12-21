namespace MultiExplorer;

internal sealed partial class CopyConflictDialog : OperationDialogForm
{
    internal CopyConflictChoice Choice { get; private set; } = CopyConflictChoice.Ask;

    internal CopyConflictDialog(long conflicts, FileOperationKind kind = FileOperationKind.Copy)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(conflicts);
        InitializeComponent();
        lblPrompt.Text = $"{conflicts:N0} existing files or folders were found.\n\nChoose how to handle existing items:";
        if (kind == FileOperationKind.Move)
        {
            Text = "MultiExplorer — Move and replace";
            btnCancel.Text = "Cancel move";
        }
    }

    private void btnReplace_Click(object? sender, EventArgs e) => Choice = CopyConflictChoice.Replace;
    private void btnSkip_Click(object? sender, EventArgs e) => Choice = CopyConflictChoice.Skip;
    private void btnReview_Click(object? sender, EventArgs e) => Choice = CopyConflictChoice.ChoosePerFile;

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) _dialogFont?.Dispose();
    }
}