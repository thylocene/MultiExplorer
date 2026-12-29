namespace MultiExplorer;

internal sealed partial class ManagedDetailsListView
{
    private (string FolderPath, string ItemPath)? _navigationSelection;

    internal static string? GetParentNavigationChild(string previousPath, string destinationPath)
    {
        ArgumentNullException.ThrowIfNull(previousPath);
        ArgumentNullException.ThrowIfNull(destinationPath);
        if (!Path.IsPathFullyQualified(previousPath) || !Path.IsPathFullyQualified(destinationPath)
            || ExplorerHost.PathsReferToSameFolder(previousPath, destinationPath)) return null;

        string child = Path.TrimEndingDirectorySeparator(previousPath);
        while (Path.GetDirectoryName(child) is { } parent)
        {
            if (ExplorerHost.PathsReferToSameFolder(parent, destinationPath)) return child;
            child = parent;
        }
        return null;
    }

    internal void SelectAfterNavigation(string folderPath, string itemPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(itemPath);
        _navigationSelection = (folderPath, itemPath);
        if (HasCompletedLoad(folderPath) && HasLoadedDirectory(folderPath))
            ApplyNavigationSelection(folderPath);
    }

    internal void CancelNavigationSelection() => _navigationSelection = null;

    private void ApplyNavigationSelection(string folderPath)
    {
        if (_navigationSelection is not { } selection
            || !ExplorerHost.PathsReferToSameFolder(selection.FolderPath, folderPath)
            || !HasLoadedDirectory(folderPath)) return;

        // Consume this navigation once. Later refreshes preserve the user's
        // current selection and must not reselect the folder after another click.
        _navigationSelection = null;
        int index = FindDisplayEntry(selection.ItemPath);
        if (index < 0) return;
        SelectedIndices.Clear();
        Items[index].Selected = true;
        Items[index].Focused = true;
        Items[index].EnsureVisible();
    }
}
