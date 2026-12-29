namespace MultiExplorer;

public sealed partial class PathBar
{
    private void InitializeComponent()
    {
        _font = new Font("Segoe UI", 9.5f, FontStyle.Regular);
        _editorFont = new Font("Segoe UI", 9.5f, FontStyle.Regular);
        _glyphFont = new Font(IconFont, 11f, FontStyle.Regular);
        _editor = new TextBox();
        _historyButton = new RoundedButton { Borderless = true };
        SuspendLayout();
        AccessibleName = "Address bar";
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        TabStop = true;
        Font = _font;
        Height = LogicalToDeviceUnits(32);
        BackColor = ThemeManager.Window;
        ForeColor = ThemeManager.Text;
        BorderStyle = BorderStyle.None;
        _editor.Name = "txtAddress";
        _editor.AccessibleName = "Folder address";
        _editor.TabIndex = 0;
        _editor.Font = _editorFont;
        _editor.BorderStyle = BorderStyle.None;
        _editor.BackColor = ThemeManager.Window;
        _editor.ForeColor = ThemeManager.Text;
        _editor.Visible = false;
        _editor.KeyDown += new KeyEventHandler(OnEditorKeyDown);
        _editor.GotFocus += new EventHandler(OnEditorGotFocus);
        _editor.LostFocus += new EventHandler(OnEditorLostFocus);
        _historyButton.Name = "btnClearAddress";
        _historyButton.Text = "×";
        _historyButton.Font = _editorFont;
        _historyButton.TabStop = true;
        _historyButton.TabIndex = 1;
        _historyButton.Visible = false;
        _historyButton.BackColor = ThemeManager.Window;
        _historyButton.ForeColor = ThemeManager.MutedText;
        _historyButton.Cursor = Cursors.Hand;
        _historyButton.AccessibleName = "Clear address";
        _historyButton.Click += new EventHandler(OnClearAddressClick);
        Controls.Add(_editor);
        Controls.Add(_historyButton);
        AllowDrop = true;
        _editor.PreviewKeyDown += new PreviewKeyDownEventHandler(OnEditorPreviewKeyDown);
        _editor.TextChanged += new EventHandler(OnEditorTextChanged);
        DragEnter += new DragEventHandler(OnArchiveDragOver);
        DragOver += new DragEventHandler(OnArchiveDragOver);
        DragLeave += new EventHandler(OnArchiveDragLeave);
        DragDrop += new DragEventHandler(OnArchiveDragDrop);
        ResumeLayout(false);
    }
}
