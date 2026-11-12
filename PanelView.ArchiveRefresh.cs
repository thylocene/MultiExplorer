namespace MultiExplorer;

public sealed partial class PanelView
{
    internal void RefreshArchiveDestination(string destination)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        DirectorySnapshotCache.Invalidate(destination);
        if (IsDisposed || Disposing || IsBrowsingArchive || ActiveHost is not { } host) return;
        string folder = host.GetCurrentPath();
        if (!ExplorerHost.PathsReferToSameFolder(folder, destination)
            && !ExplorerHost.PathsReferToSameFolder(folder, Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(destination))))
            return;
        DirectorySnapshotCache.Invalidate(folder);
        if (_managedDetailsListView.HasLoadedDirectory(folder))
            _managedDetailsListView.Reload(host.HiddenItemsVisible);
        else RefreshManagedDetailsView(force: true);
        host.ScheduleItemCountRefresh();
        host.QueueArchiveDestinationRefresh();
        if (_filterListView.Visible && !string.IsNullOrEmpty(_filterText)) RestartFilterDebounce();
    }
}
