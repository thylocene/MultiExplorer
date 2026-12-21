namespace MultiExplorer;

internal static partial class ThemedMessageBox
{
    internal static DialogResult Show(string text, string caption = "",
        MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.None,
        MessageBoxDefaultButton defaultButton = MessageBoxDefaultButton.Button1) =>
        Show(null, text, caption, buttons, icon, defaultButton);

    internal static DialogResult Show(IWin32Window? owner, string text, string caption = "",
        MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.None,
        MessageBoxDefaultButton defaultButton = MessageBoxDefaultButton.Button1)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!ThemeManager.IsDark || SystemInformation.HighContrast)
            return System.Windows.Forms.MessageBox.Show(owner, text, caption, buttons, icon, defaultButton);
        if (owner is Control { InvokeRequired: true } control)
            return (DialogResult)control.Invoke(() => Show(owner, text, caption, buttons, icon, defaultButton));
        using var dialog = new ThemedMessageDialog(text, caption, buttons, icon, defaultButton);
        return owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
    }
}
