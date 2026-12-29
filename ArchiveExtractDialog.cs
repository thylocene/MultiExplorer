namespace MultiExplorer;

internal sealed partial class ArchiveExtractDialog : Form
{
    internal string Destination => txtDestination.Text.Trim();
    internal bool Overwrite => chkOverwrite.Checked;
    internal bool ShowExtractedFolder => _showCompletionOption && chkShowExtracted.Checked;
    private readonly bool _showCompletionOption;

    internal ArchiveExtractDialog(string destination, bool showCompletionOption = false)
    {
        _showCompletionOption = showCompletionOption;
        InitializeComponent();
        txtDestination.Text = destination;
        ThemeManager.ApplyTo(this);
    }

    private void chkOverwrite_CheckedChanged(object? sender, EventArgs e) =>
        btnExtract.UseDangerBackground = chkOverwrite.Checked;

    private void btnBrowse_Click(object? sender, EventArgs e)
    {
        using var dialog = new FolderBrowserDialog { Description = "Choose an extraction folder",
            UseDescriptionForTitle = true, SelectedPath = Destination };
        if (dialog.ShowDialog(this) == DialogResult.OK) txtDestination.Text = dialog.SelectedPath;
    }

    private void btnExtract_Click(object? sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(Destination) || !Path.IsPathFullyQualified(Destination))
        {
            MessageBox.Show(this, "Enter a full destination folder path.", Text,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            txtDestination.Focus();
            return;
        }
        DialogResult = DialogResult.OK;
    }

    private void ArchiveExtractDialog_Shown(object? sender, EventArgs e) =>
        ThemeManager.ApplyNativeWindow(Handle);
}
