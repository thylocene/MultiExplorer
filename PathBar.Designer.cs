namespace MultiExplorer;

public sealed partial class PathBar
{
    private void InitializeComponent()
    {
        AllowDrop = true;
        _editor.PreviewKeyDown += new PreviewKeyDownEventHandler(OnEditorPreviewKeyDown);
        _editor.TextChanged += new EventHandler(OnEditorTextChanged);
        DragEnter += new DragEventHandler(OnArchiveDragOver);
        DragOver += new DragEventHandler(OnArchiveDragOver);
        DragLeave += new EventHandler(OnArchiveDragLeave);
        DragDrop += new DragEventHandler(OnArchiveDragDrop);
    }
}
