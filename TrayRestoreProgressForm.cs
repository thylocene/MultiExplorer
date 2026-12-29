namespace MultiExplorer;

internal sealed partial class TrayRestoreProgressForm : Form
{
    private readonly bool _activate;

    internal TrayRestoreProgressForm(bool activate)
    {
        _activate = activate;
        InitializeComponent();
        BackColor = ThemeManager.Window;
        ForeColor = ThemeManager.Text;
    }

    protected override bool ShowWithoutActivation => !_activate;

    private void btnCancel_Click(object? sender, EventArgs e) => Close();
}
