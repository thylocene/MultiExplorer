#nullable enable

namespace MultiExplorer;

internal sealed partial class CopyConflictDialog
{
    private Label lblPrompt = null!;
    private RoundedButton btnCancel = null!;
    private Font? _dialogFont;

    private void InitializeComponent()
    {
        _dialogFont = new Font("Segoe UI", 10);
        Font = _dialogFont;
        Text = "MultiExplorer — Existing files";
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = ThemeManager.Background;
        ForeColor = ThemeManager.Text;
        var pnlLayout = new TableLayoutPanel
        {
            Name = "pnlLayout", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 1,
        };
        pnlLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        lblPrompt = new Label
        {
            Name = "lblPrompt", AutoSize = true, MaximumSize = new Size(440, 0),
            Margin = new Padding(0, 0, 0, 16),
        };
        var btnReplace = new RoundedButton
        {
            Name = "btnReplace", Text = "Replace existing files", DialogResult = DialogResult.OK,
            UseDangerBackground = true,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
            MinimumSize = new Size(440, 42), Padding = new Padding(12, 7, 12, 7),
            Margin = new Padding(0, 0, 0, 8), BackColor = ThemeManager.Surface, ForeColor = ThemeManager.Text,
        };
        var btnSkip = new RoundedButton
        {
            Name = "btnSkip", Text = "Skip existing files", DialogResult = DialogResult.OK,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
            MinimumSize = new Size(440, 42), Padding = new Padding(12, 7, 12, 7),
            Margin = new Padding(0, 0, 0, 8), BackColor = ThemeManager.Surface, ForeColor = ThemeManager.Text,
        };
        var btnReview = new RoundedButton
        {
            Name = "btnReview", Text = "Let me decide for each file", DialogResult = DialogResult.OK,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
            MinimumSize = new Size(440, 42), Padding = new Padding(12, 7, 12, 7),
            Margin = new Padding(0, 0, 0, 8), BackColor = ThemeManager.Surface, ForeColor = ThemeManager.Text,
        };
        btnCancel = new RoundedButton
        {
            Name = "btnCancel", Text = "Cancel copy", DialogResult = DialogResult.Cancel,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
            MinimumSize = new Size(440, 42), Padding = new Padding(12, 7, 12, 7),
            Margin = new Padding(0, 0, 0, 8), BackColor = ThemeManager.Surface, ForeColor = ThemeManager.Text,
        };
        btnReplace.Click += new EventHandler(btnReplace_Click);
        btnSkip.Click += new EventHandler(btnSkip_Click);
        btnReview.Click += new EventHandler(btnReview_Click);
        pnlLayout.Controls.AddRange([lblPrompt, btnReplace, btnSkip, btnReview, btnCancel]);
        Controls.Add(pnlLayout);
        CancelButton = btnCancel;
        AcceptButton = btnSkip;
        ActiveControl = btnSkip;
    }
}
