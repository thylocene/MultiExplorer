namespace MultiExplorer;

internal sealed partial class ArchiveCatalog
{
    internal Task<int> CountDropConflictsAsync(string destination, string folder,
        IReadOnlyCollection<string> selectedPaths, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        ArgumentNullException.ThrowIfNull(selectedPaths);
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(destination))
                throw new DirectoryNotFoundException("Drop the selection on an existing file-system folder.");
            string prefix = folder.Length == 0 ? string.Empty : folder + "/";
            HashSet<string> selection = selectedPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!ContainsFolder(folder) || selection.Any(path => !_items.ContainsKey(path)
                    || !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("The selection does not belong to this archive folder.", nameof(selectedPaths));
            int conflicts = 0;
            foreach (ArchiveItem item in _items.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (item.IsDirectory || !item.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    || !IsSelected(item.Path, selection)) continue;
                string relative = item.Path[prefix.Length..].Replace('/', Path.DirectorySeparatorChar);
                if (File.Exists(Path.Combine(destination, relative))) conflicts++;
            }
            return conflicts;
        }, cancellationToken);
    }
}
