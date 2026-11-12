using System.Drawing;
using System.Windows.Forms;

namespace MultiExplorer;

internal sealed class CopyConflictDialog : OperationDialogForm
{
    internal CopyConflictChoice Choice { get; private set; } = CopyConflictChoice.Ask;

    internal CopyConflictDialog(long conflicts)
    {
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
        Font = new Font("Segoe UI", 10);
        var layout = new TableLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 1,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.Controls.Add(new Label
        {
            Text = $"{conflicts:N0} existing files or folders were found.\n\n"
                + "Choose how to handle existing items:",
            AutoSize = true, MaximumSize = new Size(440, 0),
            Margin = new Padding(0, 0, 0, 16),
        });
        RoundedButton replace = CreateButton("Replace existing files", DialogResult.OK);
        replace.Click += (_, _) => Choice = CopyConflictChoice.Replace;
        RoundedButton skip = CreateButton("Skip existing files", DialogResult.OK);
        skip.Click += (_, _) => Choice = CopyConflictChoice.Skip;
        RoundedButton review = CreateButton("Let me decide for each file", DialogResult.OK);
        review.Click += (_, _) => Choice = CopyConflictChoice.ChoosePerFile;
        RoundedButton cancel = CreateButton("Cancel copy", DialogResult.Cancel);
        layout.Controls.Add(replace);
        layout.Controls.Add(skip);
        layout.Controls.Add(review);
        layout.Controls.Add(cancel);
        Controls.Add(layout);
        CancelButton = cancel;
        AcceptButton = skip;
        ActiveControl = skip;
    }

    private static RoundedButton CreateButton(string text, DialogResult result) => new()
    {
        Text = text, DialogResult = result, AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
        MinimumSize = new Size(440, 42), Padding = new Padding(12, 7, 12, 7),
        Margin = new Padding(0, 0, 0, 8),
        BackColor = ThemeManager.Surface, ForeColor = ThemeManager.Text,
    };
}
