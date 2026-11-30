using System.ComponentModel;

namespace MultiExplorer;

internal sealed partial class KeyboardShortcutsForm : Form
{
    private readonly BindingList<KeyboardShortcut> _matches = [];
    private readonly AppSettings _settings;
    private Icon? _titleIcon;
    private bool _prepared;
    private bool _hasBeenShown;
    private bool _warming;

    internal KeyboardShortcutsForm() : this(new AppSettings()) { }

    internal KeyboardShortcutsForm(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        InitializeComponent();
        dgvShortcuts.DataSource = _matches;
        UpdateMatches();
        ApplyTheme();
    }

    internal void PrepareForDisplay(Form owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (_prepared) return;
        PrepareWindow(owner);
        _prepared = true;
        WarmFirstPresentation(owner);
    }

    protected override bool ShowWithoutActivation => _warming || base.ShowWithoutActivation;

    private void WarmFirstPresentation(Form owner)
    {
        int cloak = 1;
        if (NativeMethods.DwmSetWindowAttribute(Handle, NativeMethods.DWMWA_CLOAK, ref cloak, sizeof(int)) < 0)
            return;
        _warming = true;
        try
        {
            // Complete WinForms' one-time Load/Shown, native visibility and
            // first-paint work while DWM keeps this nonactivating window hidden.
            Show(owner);
            Update();
            dgvShortcuts.Update();
        }
        finally
        {
            Hide();
            _warming = false;
            cloak = 0;
            NativeMethods.DwmSetWindowAttribute(Handle, NativeMethods.DWMWA_CLOAK, ref cloak, sizeof(int));
        }
    }

    internal void FocusSearch() => txtFilter.Focus();

    internal void CapturePlacement()
    {
        if (!_hasBeenShown) return;
        Rectangle bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        Screen screen = Screen.FromRectangle(bounds);
        _settings.KeyboardShortcutsPlacement = new(screen.DeviceName,
            bounds.X - screen.WorkingArea.Left, bounds.Y - screen.WorkingArea.Top,
            bounds.Width, bounds.Height, DeviceDpi);
    }

    internal void ApplyTheme()
    {
        ThemeManager.ApplyTo(this);
        dgvShortcuts.BackgroundColor = ThemeManager.Window;
        dgvShortcuts.GridColor = ThemeManager.Border;
        dgvShortcuts.DefaultCellStyle.BackColor = ThemeManager.Window;
        dgvShortcuts.DefaultCellStyle.ForeColor = ThemeManager.Text;
        dgvShortcuts.DefaultCellStyle.SelectionBackColor = ThemeManager.ActiveSelection;
        dgvShortcuts.DefaultCellStyle.SelectionForeColor = ThemeManager.ActiveSelectionText;
        dgvShortcuts.ColumnHeadersDefaultCellStyle.BackColor = ThemeManager.Surface;
        dgvShortcuts.ColumnHeadersDefaultCellStyle.ForeColor = ThemeManager.Text;
        dgvShortcuts.ColumnHeadersDefaultCellStyle.SelectionBackColor = ThemeManager.Surface;
        dgvShortcuts.ColumnHeadersDefaultCellStyle.SelectionForeColor = ThemeManager.Text;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            Close();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        UpdateGridMetrics();
        if (IsHandleCreated)
            BeginInvoke((Action)(() =>
            {
                if (!IsDisposed && !Disposing) FitWorkingArea();
            }));
    }

    private void KeyboardShortcutsForm_Shown(object? sender, EventArgs e)
    {
        if (!_warming) txtFilter.Focus();
    }

    protected override void OnLoad(EventArgs e)
    {
        if (!_prepared && Owner is { } owner)
        {
            // A caller may show the form directly rather than prewarming it.
            // Finish placement here without recursively showing it from Load.
            PrepareWindow(owner);
            _prepared = true;
        }
        base.OnLoad(e);
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        if (Visible && !_warming) _hasBeenShown = true;
        base.OnVisibleChanged(e);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        CapturePlacement();
        if (e.CloseReason == CloseReason.UserClosing)
        {
            // Preserve controls, native handles and measured rows for the next
            // shortcut press. Actual owner shutdown still disposes the popup.
            e.Cancel = true;
            Hide();
            txtFilter.Clear();
        }
        base.OnFormClosing(e);
    }

    private void txtFilter_TextChanged(object? sender, EventArgs e) => UpdateMatches();
    private void btnClose_Click(object? sender, EventArgs e) => Close();

    private void UpdateMatches()
    {
        string query = txtFilter.Text.Trim();
        string chordQuery = query.Replace(" ", string.Empty, StringComparison.Ordinal);
        _matches.RaiseListChangedEvents = false;
        try
        {
            _matches.Clear();
            foreach (KeyboardShortcut entry in KeyboardShortcutCatalog.Entries)
            {
                if (entry.Shortcut.Replace(" ", string.Empty, StringComparison.Ordinal)
                        .Contains(chordQuery, StringComparison.OrdinalIgnoreCase)
                    || entry.Action.Contains(query, StringComparison.OrdinalIgnoreCase))
                    _matches.Add(entry);
            }
        }
        finally
        {
            _matches.RaiseListChangedEvents = true;
            _matches.ResetBindings();
        }
        lblHint.Text = _matches.Count == 0 ? "No matching shortcuts · Esc to close" : "Esc to close";
    }
}
