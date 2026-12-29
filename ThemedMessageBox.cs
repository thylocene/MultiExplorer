namespace MultiExplorer;

internal static partial class ThemedMessageBox
{
    internal static DialogResult Show(string text, string caption = "",
        MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.None,
        MessageBoxDefaultButton defaultButton = MessageBoxDefaultButton.Button1,
        DialogResult? dangerResult = null) =>
        Show(null, text, caption, buttons, icon, defaultButton, dangerResult);

    internal static DialogResult Show(IWin32Window? owner, string text, string caption = "",
        MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.None,
        MessageBoxDefaultButton defaultButton = MessageBoxDefaultButton.Button1,
        DialogResult? dangerResult = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (SystemInformation.HighContrast
            || !ThemeManager.IsDark && dangerResult is null)
            return System.Windows.Forms.MessageBox.Show(owner, text, caption, buttons, icon, defaultButton);
        if (owner is Control { InvokeRequired: true } control)
            return (DialogResult)control.Invoke(() =>
                Show(owner, text, caption, buttons, icon, defaultButton, dangerResult));
        using var dialog = new ThemedMessageDialog(text, caption, buttons, icon, defaultButton,
            dangerResult: dangerResult);
        return owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
    }
}
