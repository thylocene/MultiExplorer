namespace MultiExplorer;

public partial class MainForm
{
    private void InitializeComponent()
    {
        _leftPanel.ArchiveDropRequested += new EventHandler<ArchiveDropEventArgs>(OnArchiveDropRequested);
        _rightPanel.ArchiveDropRequested += new EventHandler<ArchiveDropEventArgs>(OnArchiveDropRequested);
        _leftPanel.ArchiveExtractionObserverFactory = () => new ArchiveDropObserver(this);
        _rightPanel.ArchiveExtractionObserverFactory = () => new ArchiveDropObserver(this);
    }
}
