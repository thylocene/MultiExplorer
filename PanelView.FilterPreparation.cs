namespace MultiExplorer;

public sealed partial class PanelView
{
    private DirectorySnapshot? _preparedFilterSnapshot;
    private IReadOnlyList<ManagedDetailsListView.ColumnDefinition>? _preparedFilterColumns;
    private IReadOnlyList<FilterItemData>? _preparedFilterItems;
    private string _preparedFilterText = string.Empty;
    private bool _preparedFilterShowHiddenItems;
    private FilterSortState? _preparedFilterSort;
    private int _filterSortGeneration;

    private readonly record struct FilterSortState(string ColumnId, int ColumnIndex,
        bool Ascending, bool FoldersFirst);

    private FilterSortState CaptureFilterSortState()
    {
        if (_filterColumns.Count == 0) return new(string.Empty, 0, true, true);
        string id = _filterColumns[_filterSortColumn].Id;
        return new(id, _filterSortColumn, _filterSortAscending,
            id != "Name" || !_sortFoldersWithFilesByName);
    }

    private static IReadOnlyList<FilterItemData> BuildSortedFilterItems(IReadOnlyList<FilterItemData> items,
        IReadOnlyList<FilterItemData> previousItems, FilterSortState state, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (items.Count <= 1 || state.ColumnId.Length == 0) return items;
        var previousOrder = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (state.ColumnId != "Name")
            for (int index = 0; index < previousItems.Count; index++)
                previousOrder.TryAdd(previousItems[index].FullPath, index);
        var comparer = Comparer<FilterItemData>.Create((left, right) =>
        {
            int comparison = state.ColumnId switch
            {
                "Name" => CompareText(left.Name, right.Name),
                "Type" => CompareText(left.Type, right.Type),
                "Size" => left.Length.CompareTo(right.Length),
                "DateModified" => left.LastWriteTime.CompareTo(right.LastWriteTime),
                "DateCreated" => left.CreationTime.CompareTo(right.CreationTime),
                "Attributes" => left.Attributes.CompareTo(right.Attributes),
                "Extension" => CompareText(left.Extension, right.Extension),
                "FullPath" => CompareText(left.FullPath, right.FullPath),
                _ => CompareText(left.DisplayValues[state.ColumnIndex], right.DisplayValues[state.ColumnIndex]),
            };
            return state.Ascending ? comparison : -Math.Sign(comparison);
        });
        FilterItemData[] sorted = items.OrderBy(item => state.FoldersFirst && !item.IsDirectory ? 1 : 0)
            .ThenBy(static item => item, comparer)
            .ThenBy(item => previousOrder.GetValueOrDefault(item.FullPath, int.MaxValue)).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        return sorted;
    }

    private async Task ResortFilterItemsAsync()
    {
        int generation = ++_filterSortGeneration;
        IReadOnlyList<FilterItemData> source = _filterItems;
        FilterSortState state = CaptureFilterSortState();
        try
        {
            IReadOnlyList<FilterItemData> sorted = await Task.Run(() => BuildSortedFilterItems(source, source, state));
            void Publish()
            {
                if (IsDisposed || Disposing || generation != _filterSortGeneration
                    || !ReferenceEquals(source, _filterItems) || state != CaptureFilterSortState()) return;
                PublishResortedFilterItems(sorted);
            }
            if (IsDisposed || Disposing) return;
            if (InvokeRequired) BeginInvoke((MethodInvoker)Publish);
            else Publish();
        }
        catch (Exception ex) { AppLog.Warn(ex, nameof(ResortFilterItemsAsync), "Could not sort the filtered files."); }
    }

    private void ForgetPreparedFilter()
    {
        _preparedFilterSnapshot = null;
        _preparedFilterColumns = null;
        _preparedFilterItems = null;
        _preparedFilterText = string.Empty;
        _preparedFilterShowHiddenItems = false;
        _preparedFilterSort = null;
    }
}
