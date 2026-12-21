using System.Drawing;
using System.Windows.Forms;

namespace MultiExplorer;

/// <summary>Theme support shared by the main process and the file-operation host.</summary>
internal class OperationDialogForm : Form
{
    private static readonly ThemeRegistration DialogThemes = new(ApplyControl,
        static (control, _) => ThemeManager.ApplyDialogWindowTheme(control.Handle, control is Form));

    protected OperationDialogForm()
    {
        DialogThemes.ApplyTo(this);
    }

    internal void ApplyTheme()
    {
        DialogThemes.ApplyTo(this);
        foreach (OperationDialogForm dialog in OwnedForms.OfType<OperationDialogForm>())
            dialog.ApplyTheme();
    }

    private static void ApplyControl(Control control)
    {
        control.BackColor = control is RoundedButton ? ThemeManager.Surface : ThemeManager.Background;
        control.ForeColor = ThemeManager.Text;
        if (control is ThemedProgressBar progress) progress.ApplyTheme();
        if (control is LinkLabel link)
        {
            link.LinkColor = ThemeManager.AccentText;
            link.ActiveLinkColor = ThemeManager.AccentText;
            link.VisitedLinkColor = ThemeManager.AccentText;
        }
        if (control is DataGridView grid)
        {
            grid.BackgroundColor = ThemeManager.Surface;
            grid.GridColor = ThemeManager.Background;
            DataGridViewCellStyle style = grid.DefaultCellStyle;
            style.BackColor = ThemeManager.Surface;
            style.ForeColor = ThemeManager.Text;
            style.SelectionBackColor = ThemeManager.Surface;
            style.SelectionForeColor = ThemeManager.Text;
            grid.DefaultCellStyle = style;
        }
        control.Invalidate();
    }
}
