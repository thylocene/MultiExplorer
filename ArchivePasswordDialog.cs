namespace MultiExplorer;

internal sealed partial class ArchivePasswordDialog : Form
{
    internal string Password => txtPassword.Text;

    internal ArchivePasswordDialog(string archivePath, bool passwordRejected)
    {
        ArgumentNullException.ThrowIfNull(archivePath);
        InitializeComponent();
        txtArchive.Text = archivePath;
        lblMessage.Text = passwordRejected
            ? "The password could not unlock this archive. Try again, or cancel if the archive may be damaged."
            : "Enter the password to unlock this archive.";
        ThemeManager.ApplyTo(this);
    }

    private void chkShowPassword_CheckedChanged(object? sender, EventArgs e) =>
        txtPassword.UseSystemPasswordChar = !chkShowPassword.Checked;

    private void ArchivePasswordDialog_Shown(object? sender, EventArgs e)
    {
        ThemeManager.ApplyNativeWindow(Handle);
        txtPassword.Focus();
    }

    private void ArchivePasswordDialog_FormClosed(object? sender, FormClosedEventArgs e)
    {
        // The owner reads an accepted password immediately after ShowDialog returns.
        if (DialogResult != DialogResult.OK) txtPassword.Clear();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed) txtPassword.Clear();
        base.Dispose(disposing);
    }
}
