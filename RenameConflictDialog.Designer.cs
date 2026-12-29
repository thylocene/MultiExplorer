#nullable enable

namespace MultiExplorer;

internal sealed partial class RenameConflictDialog
{
    private TableLayoutPanel tlpFolders = null!;
    private Label lblSummary = null!;
    private Label lblExplanation = null!;
    private Label lblDestination = null!;
    private Label lblSource = null!;
    private Label lblQuestion = null!;
    private RoundedButton btnYes = null!;
    private RoundedButton btnNo = null!;
    private Font? folderFont;

    protected override void Dispose(bool disposing)
    {
        if (disposing) folderFont?.Dispose();
        base.Dispose(disposing);
    }

    private void InitializeComponent()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Confirm Folder Replace";
        Font = SystemFonts.MessageBoxFont;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        ClientSize = new Size(600, 340);

        var tlpRoot = new TableLayoutPanel
        {
            Name = "tlpRoot", Dock = DockStyle.Fill, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(20),
            ColumnCount = 1, RowCount = 5,
        };
        tlpRoot.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int row = 0; row < 5; row++) tlpRoot.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        lblSummary = new Label
        {
            Name = "lblSummary", AutoSize = true, MaximumSize = new Size(540, 0),
            Margin = new Padding(0, 0, 0, 14),
        };
        lblExplanation = new Label
        {
            Name = "lblExplanation", AutoSize = true, MaximumSize = new Size(540, 0),
            Margin = new Padding(0, 0, 0, 18),
        };
        tlpFolders = new TableLayoutPanel
        {
            Name = "tlpFolders", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2, RowCount = 3, Margin = new Padding(0, 0, 0, 16),
        };
        tlpFolders.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tlpFolders.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int row = 0; row < 3; row++) tlpFolders.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        folderFont = new Font("Segoe UI Emoji", 24);
        var lblDestinationIcon = new Label
        {
            Name = "lblDestinationIcon", Text = "📁", AutoSize = true, Font = folderFont,
            Margin = new Padding(0, 0, 12, 12),
        };
        var lblSourceIcon = new Label
        {
            Name = "lblSourceIcon", Text = "📁", AutoSize = true, Font = folderFont,
            Margin = new Padding(0, 8, 12, 0),
        };
        lblDestination = new Label
        {
            Name = "lblDestination", AutoSize = true, MaximumSize = new Size(470, 0),
            Margin = new Padding(0, 0, 0, 12),
        };
        var lblWith = new Label
        {
            Name = "lblWith", Text = "with this one?", AutoSize = true, Margin = new Padding(0, 6, 0, 10),
        };
        lblSource = new Label
        {
            Name = "lblSource", AutoSize = true, MaximumSize = new Size(470, 0),
            Margin = new Padding(0, 8, 0, 0),
        };
        tlpFolders.Controls.Add(lblDestinationIcon, 0, 0);
        tlpFolders.Controls.Add(lblDestination, 1, 0);
        tlpFolders.Controls.Add(lblWith, 0, 1);
        tlpFolders.SetColumnSpan(lblWith, 2);
        tlpFolders.Controls.Add(lblSourceIcon, 0, 2);
        tlpFolders.Controls.Add(lblSource, 1, 2);
        lblQuestion = new Label
        {
            Name = "lblQuestion", Text = "Do you want to merge these folders?", AutoSize = true,
            MaximumSize = new Size(540, 0), Margin = new Padding(0, 0, 0, 18),
        };
        var flpButtons = new FlowLayoutPanel
        {
            Name = "flpButtons", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.RightToLeft, WrapContents = false,
            Anchor = AnchorStyles.Right, Margin = Padding.Empty,
        };
        btnNo = new RoundedButton
        {
            Name = "btnNo", Text = "No", DialogResult = DialogResult.No,
            AutoSize = true, MinimumSize = new Size(100, 34), Padding = new Padding(14, 4, 14, 4),
            Margin = new Padding(8, 0, 0, 0),
        };
        btnYes = new RoundedButton
        {
            Name = "btnYes", Text = "Yes", DialogResult = DialogResult.Yes, UseDangerBackground = true,
            AutoSize = true, MinimumSize = new Size(100, 34), Padding = new Padding(14, 4, 14, 4),
            Margin = Padding.Empty,
        };
        flpButtons.Controls.Add(btnNo);
        flpButtons.Controls.Add(btnYes);
        tlpRoot.Controls.Add(lblSummary, 0, 0);
        tlpRoot.Controls.Add(lblExplanation, 0, 1);
        tlpRoot.Controls.Add(tlpFolders, 0, 2);
        tlpRoot.Controls.Add(lblQuestion, 0, 3);
        tlpRoot.Controls.Add(flpButtons, 0, 4);
        Controls.Add(tlpRoot);
        AcceptButton = btnNo;
        CancelButton = btnNo;
        ResumeLayout(true);
    }
}
