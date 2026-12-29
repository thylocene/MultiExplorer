namespace MultiExplorer;

internal sealed partial class ThemedMessageDialog : OperationDialogForm
{
    private readonly string _message;
    private readonly string _caption;
    private readonly MessageBoxIcon _icon;
    private readonly (string Text, DialogResult Result)[] _choices;
    private readonly int _defaultIndex;
    private readonly DialogResult _cancelResult;
    private readonly Action<string> _copyText;
    private readonly DialogResult? _dangerResult;

    internal ThemedMessageDialog(string message, string caption, MessageBoxButtons buttons,
        MessageBoxIcon icon, MessageBoxDefaultButton defaultButton, Action<string>? copyText = null,
        DialogResult? dangerResult = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(caption);
        _message = message;
        _caption = caption;
        _icon = icon;
        _copyText = copyText ?? Clipboard.SetText;
        _dangerResult = dangerResult;
        _choices = buttons switch
        {
            MessageBoxButtons.OK => [("OK", DialogResult.OK)],
            MessageBoxButtons.OKCancel => [("OK", DialogResult.OK), ("Cancel", DialogResult.Cancel)],
            MessageBoxButtons.YesNo => [("Yes", DialogResult.Yes), ("No", DialogResult.No)],
            MessageBoxButtons.YesNoCancel => [("Yes", DialogResult.Yes), ("No", DialogResult.No), ("Cancel", DialogResult.Cancel)],
            MessageBoxButtons.RetryCancel => [("Retry", DialogResult.Retry), ("Cancel", DialogResult.Cancel)],
            MessageBoxButtons.AbortRetryIgnore => [("Abort", DialogResult.Abort), ("Retry", DialogResult.Retry), ("Ignore", DialogResult.Ignore)],
            MessageBoxButtons.CancelTryContinue => [("Cancel", DialogResult.Cancel), ("Try again", DialogResult.TryAgain), ("Continue", DialogResult.Continue)],
            _ => throw new ArgumentOutOfRangeException(nameof(buttons)),
        };
        _defaultIndex = Math.Clamp((int)defaultButton / 256, 0, _choices.Length - 1);
        _cancelResult = buttons == MessageBoxButtons.OK ? DialogResult.OK
            : _choices.Any(choice => choice.Result == DialogResult.Cancel) ? DialogResult.Cancel : DialogResult.None;
        InitializeComponent();
        ApplyTheme();
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keyData)
    {
        if (keyData != (Keys.Control | Keys.C)) return base.ProcessCmdKey(ref message, keyData);
        const string divider = "---------------------------";
        string[] parts = [divider, _caption, divider, _message, divider,
            string.Join("   ", _choices.Select(choice => choice.Text)), divider, string.Empty];
        try { _copyText(string.Join(Environment.NewLine, parts)); }
        catch (System.Runtime.InteropServices.ExternalException error)
        { System.Diagnostics.Trace.TraceWarning("The clipboard was unavailable while copying the message: {0}", error.Message); }
        return true;
    }

    private void dialog_Shown(object? sender, EventArgs e)
    {
        FitWorkingArea();
        btnChoices[_defaultIndex].Select();
    }

    private void dialog_DpiChanged(object? sender, DpiChangedEventArgs e) => BeginInvoke(FitWorkingArea);

    private void dialog_FormClosing(object? sender, FormClosingEventArgs e)
    {
        if (DialogResult != DialogResult.None || e.CloseReason != CloseReason.UserClosing) return;
        if (_cancelResult == DialogResult.None) e.Cancel = true;
        else DialogResult = _cancelResult;
    }
}
