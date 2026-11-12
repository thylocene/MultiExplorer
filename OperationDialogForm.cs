using System.Drawing;
using System.Windows.Forms;

namespace MultiExplorer;

/// <summary>Theme support shared by the main process and the file-operation host.</summary>
internal class OperationDialogForm : Form
{
    protected OperationDialogForm()
    {
        BackColor = ThemeManager.Background;
        ForeColor = ThemeManager.Text;
    }

    internal void ApplyTheme()
    {
        ApplyTree(this);
        foreach (OperationDialogForm dialog in OwnedForms.OfType<OperationDialogForm>())
            dialog.ApplyTheme();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ThemeManager.ApplyDialogWindowTheme(Handle, topLevel: true);
    }

    protected override void OnControlAdded(ControlEventArgs e)
    {
        base.OnControlAdded(e);
        if (e.Control is { } control) Attach(control);
    }

    private static void Attach(Control control)
    {
        ApplyControl(control);
        control.HandleCreated += OnChildHandleCreated;
        control.ControlAdded += OnChildAdded;
        foreach (Control child in control.Controls) Attach(child);
    }

    private static void OnChildAdded(object? sender, ControlEventArgs e)
    {
        if (e.Control is { } control) Attach(control);
    }

    private static void OnChildHandleCreated(object? sender, EventArgs e)
    {
        if (sender is Control control)
            ThemeManager.ApplyDialogWindowTheme(control.Handle, topLevel: false);
    }

    private static void ApplyTree(Control control)
    {
        ApplyControl(control);
        foreach (Control child in control.Controls) ApplyTree(child);
    }

    private static void ApplyControl(Control control)
    {
        DisabledControlTheme.ApplyTo(control);
        control.BackColor = control is RoundedButton ? ThemeManager.Surface : ThemeManager.Background;
        control.ForeColor = ThemeManager.Text;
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
        if (control.IsHandleCreated)
            ThemeManager.ApplyDialogWindowTheme(control.Handle, control is Form);
        control.Invalidate();
    }
}
