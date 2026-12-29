#nullable enable

namespace MultiExplorer;

internal sealed partial class ThemedMessageDialog
{
    private TableLayoutPanel tlpMessage = null!;
    private PictureBox picIcon = null!;
    private RichTextBox txtMessage = null!;
    private FlowLayoutPanel flpButtons = null!;
    private RoundedButton[] btnChoices = [];

    private void InitializeComponent()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont ?? SystemFonts.DefaultFont;
        Text = _caption;
        Name = "themedMessageDialog";
        AccessibleName = _caption;
        AccessibleDescription = _message;
        AccessibleRole = AccessibleRole.Alert;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ControlBox = _cancelResult != DialogResult.None;
        ClientSize = new Size(560, 230);
        MinimumSize = new Size(360, 180);
        tlpMessage = new TableLayoutPanel
        {
            Name = "tlpMessage", Dock = DockStyle.Fill, Padding = new Padding(16),
            ColumnCount = 2, RowCount = 2,
        };
        tlpMessage.ColumnStyles.Add(new(SizeType.AutoSize));
        tlpMessage.ColumnStyles.Add(new(SizeType.Percent, 100));
        tlpMessage.RowStyles.Add(new(SizeType.Percent, 100));
        tlpMessage.RowStyles.Add(new(SizeType.AutoSize));
        picIcon = new PictureBox
        {
            Name = "picIcon", Size = new Size(32, 32), SizeMode = PictureBoxSizeMode.Zoom,
            Margin = new Padding(0, 0, 12, 0), TabStop = false,
        };
        Icon? icon = _icon switch
        {
            MessageBoxIcon.Error => SystemIcons.Error,
            MessageBoxIcon.Warning => SystemIcons.Warning,
            MessageBoxIcon.Question => SystemIcons.Question,
            MessageBoxIcon.Information => SystemIcons.Information,
            _ => null,
        };
        picIcon.Image = icon?.ToBitmap();
        picIcon.Visible = icon is not null;
        txtMessage = new RichTextBox
        {
            Name = "txtMessage", Dock = DockStyle.Fill, ReadOnly = true, DetectUrls = false,
            BorderStyle = BorderStyle.None, ScrollBars = RichTextBoxScrollBars.Vertical,
            WordWrap = true, Text = _message, Margin = Padding.Empty, TabIndex = 0,
        };
        flpButtons = new FlowLayoutPanel
        {
            Name = "flpButtons", Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true, Margin = new Padding(0, 12, 0, 0), TabIndex = 1,
        };
        btnChoices = new RoundedButton[_choices.Length];
        for (int index = _choices.Length - 1; index >= 0; index--)
        {
            (string text, DialogResult result) = _choices[index];
            var button = new RoundedButton
            {
                Name = "btn" + result, Text = text, DialogResult = result,
                UseDangerBackground = _dangerResult == result,
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(104, 34), Padding = new Padding(12, 5, 12, 5),
                Margin = new Padding(8, 0, 0, 0), TabIndex = index,
            };
            btnChoices[index] = button;
            flpButtons.Controls.Add(button);
            if (result == _cancelResult) CancelButton = button;
        }
        AcceptButton = btnChoices[_defaultIndex];
        tlpMessage.Controls.Add(picIcon, 0, 0);
        tlpMessage.Controls.Add(txtMessage, 1, 0);
        tlpMessage.Controls.Add(flpButtons, 0, 1);
        tlpMessage.SetColumnSpan(flpButtons, 2);
        Controls.Add(tlpMessage);
        Shown += new EventHandler(dialog_Shown);
        DpiChanged += new DpiChangedEventHandler(dialog_DpiChanged);
        FormClosing += new FormClosingEventHandler(dialog_FormClosing);
        ResumeLayout(true);
    }

    private void FitWorkingArea()
    {
        Rectangle area = Screen.FromControl(this).WorkingArea;
        int margin = LogicalToDeviceUnits(24);
        MinimumSize = new Size(Math.Min(MinimumSize.Width, area.Width - margin), Math.Min(MinimumSize.Height, area.Height - margin));
        Size = new Size(Math.Min(Width, area.Width - margin), Math.Min(Height, area.Height - margin));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && picIcon?.Image is { } image)
        {
            picIcon.Image = null;
            image.Dispose();
        }
        base.Dispose(disposing);
    }
}
