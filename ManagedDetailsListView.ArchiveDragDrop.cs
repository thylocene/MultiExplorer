namespace MultiExplorer;

internal sealed partial class ManagedDetailsListView
{
    private ArchiveDragSelection? _archiveDragSelection;
    internal event EventHandler<ArchiveDropEventArgs>? ArchiveDropRequested;

    private string GetArchiveDropDestination(Point clientPoint)
    {
        int index = HitTest(clientPoint).Item?.Index ?? -1;
        return index >= 0 && index < Items.Count && _displayEntries[index].IsDirectory
            ? _displayEntries[index].FullPath : _folderPath;
    }
}
