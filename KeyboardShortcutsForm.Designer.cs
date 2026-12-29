#nullable enable

namespace MultiExplorer;

internal sealed partial class KeyboardShortcutsForm
{
    private System.ComponentModel.IContainer? components;
    private TableLayoutPanel tlpContent = null!;
    private TableLayoutPanel tlpFooter = null!;
    private TextBox txtFilter = null!;
    private KeyboardShortcutsGrid dgvShortcuts = null!;
    private DataGridViewTextBoxColumn colShortcut = null!;
    private DataGridViewTextBoxColumn colAction = null!;
    private Label lblHint = null!;
    private RoundedButton btnClose = null!;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _titleIcon?.Dispose();
            _titleIcon = null;
            components?.Dispose();
        }
        base.Dispose(disposing);
    }

    private void InitializeComponent()
    {
        components = new System.ComponentModel.Container();
        tlpContent = new TableLayoutPanel();
        tlpFooter = new TableLayoutPanel();
        txtFilter = new TextBox();
        dgvShortcuts = new KeyboardShortcutsGrid();
        colShortcut = new DataGridViewTextBoxColumn();
        colAction = new DataGridViewTextBoxColumn();
        lblHint = new Label();
        btnClose = new RoundedButton();
        SuspendLayout();
        tlpContent.SuspendLayout();
        tlpFooter.SuspendLayout();
        ((System.ComponentModel.ISupportInitialize)dgvShortcuts).BeginInit();
        tlpContent.Name = "tlpContent";
        tlpContent.Dock = DockStyle.Fill;
        tlpContent.Padding = new Padding(16);
        tlpContent.ColumnCount = 1;
        tlpContent.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        tlpContent.RowCount = 3;
        tlpContent.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpContent.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        tlpContent.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpContent.Controls.Add(txtFilter, 0, 0);
        tlpContent.Controls.Add(dgvShortcuts, 0, 1);
        tlpContent.Controls.Add(tlpFooter, 0, 2);
        txtFilter.Name = "txtFilter";
        txtFilter.AccessibleName = "Search keyboard shortcuts";
        txtFilter.PlaceholderText = "Search shortcuts or actions…";
        txtFilter.Dock = DockStyle.Fill;
        txtFilter.Margin = new Padding(0, 0, 0, 12);
        txtFilter.TabIndex = 0;
        txtFilter.TextChanged += new EventHandler(txtFilter_TextChanged);
        dgvShortcuts.Name = "dgvShortcuts";
        dgvShortcuts.AccessibleName = "Keyboard shortcuts";
        dgvShortcuts.Dock = DockStyle.Fill;
        dgvShortcuts.Margin = new Padding(0, 0, 0, 12);
        dgvShortcuts.TabIndex = 1;
        dgvShortcuts.AutoGenerateColumns = false;
        dgvShortcuts.ReadOnly = true;
        dgvShortcuts.AllowUserToAddRows = false;
        dgvShortcuts.AllowUserToDeleteRows = false;
        dgvShortcuts.AllowUserToResizeRows = false;
        dgvShortcuts.RowHeadersVisible = false;
        dgvShortcuts.MultiSelect = false;
        dgvShortcuts.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        dgvShortcuts.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
        dgvShortcuts.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        dgvShortcuts.EnableHeadersVisualStyles = false;
        dgvShortcuts.BorderStyle = BorderStyle.None;
        dgvShortcuts.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        dgvShortcuts.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        colShortcut.Name = "colShortcut";
        colShortcut.HeaderText = "Shortcut";
        colShortcut.DataPropertyName = nameof(KeyboardShortcut.Shortcut);
        colShortcut.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        colShortcut.FillWeight = 36F;
        colShortcut.SortMode = DataGridViewColumnSortMode.NotSortable;
        colAction.Name = "colAction";
        colAction.HeaderText = "Action";
        colAction.DataPropertyName = nameof(KeyboardShortcut.Action);
        colAction.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        colAction.FillWeight = 64F;
        colAction.SortMode = DataGridViewColumnSortMode.NotSortable;
        dgvShortcuts.Columns.AddRange(colShortcut, colAction);
        tlpFooter.Name = "tlpFooter";
        tlpFooter.AutoSize = true;
        tlpFooter.Dock = DockStyle.Fill;
        tlpFooter.Margin = Padding.Empty;
        tlpFooter.ColumnCount = 2;
        tlpFooter.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        tlpFooter.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tlpFooter.RowCount = 1;
        tlpFooter.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpFooter.Controls.Add(lblHint, 0, 0);
        tlpFooter.Controls.Add(btnClose, 1, 0);
        lblHint.Name = "lblHint";
        lblHint.Text = "Esc to close";
        lblHint.AutoSize = true;
        lblHint.Dock = DockStyle.Fill;
        lblHint.TextAlign = ContentAlignment.MiddleLeft;
        lblHint.Margin = new Padding(0, 0, 12, 0);
        btnClose.Name = "btnClose";
        btnClose.Text = "Close";
        btnClose.AutoSize = true;
        btnClose.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        btnClose.Padding = new Padding(20, 8, 20, 8);
        btnClose.Margin = Padding.Empty;
        btnClose.TabIndex = 2;
        btnClose.DialogResult = DialogResult.Cancel;
        btnClose.Click += new EventHandler(btnClose_Click);
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont;
        ClientSize = new Size(940, 620);
        MinimumSize = new Size(560, 320);
        Controls.Add(tlpContent);
        CancelButton = btnClose;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        MaximizeBox = false;
        Text = "Keyboard shortcuts";
        ShowIcon = true;
        using (Stream? iconStream = GetType().Assembly.GetManifestResourceStream("MultiExplorer.MultiExplorer-Installer.ico"))
        {
            if (iconStream is not null)
            {
                using var embeddedIcon = new Icon(iconStream);
                _titleIcon = (Icon)embeddedIcon.Clone();
                Icon = _titleIcon;
            }
        }
        Shown += new EventHandler(KeyboardShortcutsForm_Shown);
        ((System.ComponentModel.ISupportInitialize)dgvShortcuts).EndInit();
        tlpFooter.ResumeLayout(false);
        tlpFooter.PerformLayout();
        tlpContent.ResumeLayout(false);
        tlpContent.PerformLayout();
        ResumeLayout(false);
    }

    private void UpdateGridMetrics()
    {
        int rowHeight = LogicalToDeviceUnits(28);
        dgvShortcuts.RowTemplate.MinimumHeight = rowHeight;
        dgvShortcuts.RowTemplate.Height = rowHeight;
        dgvShortcuts.DefaultCellStyle.Padding = new Padding(LogicalToDeviceUnits(8), LogicalToDeviceUnits(6),
            LogicalToDeviceUnits(8), LogicalToDeviceUnits(6));
        colShortcut.MinimumWidth = LogicalToDeviceUnits(120);
        colAction.MinimumWidth = LogicalToDeviceUnits(180);
        dgvShortcuts.MeasureRows(force: true);
    }

    private void PrepareWindow(Form owner)
    {
        Owner = owner;
        KeyboardShortcutsPlacement? saved = _settings.KeyboardShortcutsPlacement;
        Screen? savedScreen = saved is null ? null : Screen.AllScreens.FirstOrDefault(screen =>
            string.Equals(screen.DeviceName, saved.MonitorName, StringComparison.OrdinalIgnoreCase));
        Rectangle area = (savedScreen ?? Screen.FromControl(owner)).WorkingArea;
        StartPosition = FormStartPosition.Manual;
        Location = area.Location;
        _ = Handle;
        PerformAutoScale();
        if (saved is not null)
        {
            Bounds = saved.RestoreBounds(area,
                new Size(LogicalToDeviceUnits(560), LogicalToDeviceUnits(320)), Size, DeviceDpi);
            if (savedScreen is null) CenterOverOwner(owner);
        }
        else CenterOverOwner(owner);
        FitWorkingArea();
        CreateChildHandles(this);
        PerformLayout();
        UpdateGridMetrics();
        ThemeManager.ApplyNativeWindow(Handle);
        int disabled = 1;
        NativeMethods.DwmSetWindowAttribute(Handle, 3 /* DWMWA_TRANSITIONS_FORCEDISABLED */, ref disabled, sizeof(int));
    }

    private void CenterOverOwner(Form owner) =>
        Location = new Point(owner.Left + (owner.Width - Width) / 2, owner.Top + (owner.Height - Height) / 2);

    private static void CreateChildHandles(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            _ = child.Handle;
            CreateChildHandles(child);
        }
    }

    private void FitWorkingArea()
    {
        Rectangle area = Screen.FromControl(this).WorkingArea;
        MinimumSize = new Size(Math.Min(LogicalToDeviceUnits(560), area.Width), Math.Min(LogicalToDeviceUnits(320), area.Height));
        Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
        Location = new Point(Math.Clamp(Left, area.Left, Math.Max(area.Left, area.Right - Width)),
            Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - Height)));
    }
}
