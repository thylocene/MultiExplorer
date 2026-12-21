namespace MultiExplorer;

internal enum OperationExitChoice
{
    StayOpen,
    ExitAndContinue,
    WaitInTray,
    CancelAndExit,
}

internal sealed partial class OperationExitDialog : Form
{
    internal OperationExitChoice Choice { get; private set; } = OperationExitChoice.StayOpen;

    internal OperationExitDialog(int operationCount, string description, int compressionCount = 0)
    {
        InitializeComponent();
        Text = compressionCount == 0 ? "File operations in progress"
            : compressionCount == operationCount ? "Compression in progress" : "Operations in progress";
        string kind = compressionCount == 0 ? "file operation(s)"
            : compressionCount == operationCount ? "compression task(s)" : "operation(s)";
        lblMessage.Text = $"{operationCount} {kind} are still running. Choose how MultiExplorer should close.";
        txtOperationDetails.Text = description;
        ThemeManager.ApplyTo(this);
    }

    private void Complete(OperationExitChoice choice)
    {
        Choice = choice;
        DialogResult = choice == OperationExitChoice.StayOpen ? DialogResult.Cancel : DialogResult.OK;
        Close();
    }

    private void btnStayOpen_Click(object? sender, EventArgs e) => Complete(OperationExitChoice.StayOpen);
    private void btnCancelAndExit_Click(object? sender, EventArgs e) => Complete(OperationExitChoice.CancelAndExit);
    private void btnWait_Click(object? sender, EventArgs e) => Complete(OperationExitChoice.WaitInTray);
    private void btnContinue_Click(object? sender, EventArgs e) => Complete(OperationExitChoice.ExitAndContinue);
    private void OperationExitDialog_Shown(object? sender, EventArgs e) => ThemeManager.ApplyNativeWindow(Handle);
}