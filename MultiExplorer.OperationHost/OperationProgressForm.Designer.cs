#nullable enable

namespace MultiExplorer;

internal sealed partial class OperationProgressForm
{
    private Icon? _titleIcon;

    private void InitializeComponent()
    {
        ShowIcon = true;
        using Stream? iconStream = typeof(OperationProgressForm).Assembly
            .GetManifestResourceStream("MultiExplorer.MultiExplorer-Installer.ico");
        if (iconStream is null) return;
        using var embeddedIcon = new Icon(iconStream);
        _titleIcon = (Icon)embeddedIcon.Clone();
        Icon = _titleIcon;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _titleIcon?.Dispose();
            _titleIcon = null;
        }
        base.Dispose(disposing);
    }
}
