#nullable enable

namespace MultiExplorer;

internal sealed partial class FileSearchDialog
{
    private RichTextBox _messages = null!;

    private void InitializeComponent()
    {
        _messages = new RichTextBox
        {
            Name = "searchMessages",
            Dock = DockStyle.Fill,
            ReadOnly = true,
            DetectUrls = false,
            ScrollBars = RichTextBoxScrollBars.Both,
            WordWrap = false,
            BorderStyle = BorderStyle.FixedSingle,
        };
    }
}
