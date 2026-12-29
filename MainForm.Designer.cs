namespace MultiExplorer;

public partial class MainForm
{
    private void InitializeComponent()
    {
        _leftPanel.ShowApplicationMenu = false;
        _rightPanel.ShowApplicationMenu = true;
        Disposed += new EventHandler(MainForm_Disposed);
        _leftPanel.ArchiveDropRequested += new EventHandler<ArchiveDropEventArgs>(OnArchiveDropRequested);
        _rightPanel.ArchiveDropRequested += new EventHandler<ArchiveDropEventArgs>(OnArchiveDropRequested);
        _leftPanel.NavigationPanesToggleRequested += new EventHandler(OnNavigationPanesToggleRequested);
        _rightPanel.NavigationPanesToggleRequested += new EventHandler(OnNavigationPanesToggleRequested);
        _leftPanel.ArchiveExtractionObserverFactory = () => new ArchiveDropObserver(this);
        _rightPanel.ArchiveExtractionObserverFactory = () => new ArchiveDropObserver(this);
    }
}
