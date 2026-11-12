namespace MultiExplorer;

public sealed partial class PanelView
{
    private readonly Dictionary<string, string> _filterMergingFolders = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _finishedFilterMerges = new(StringComparer.OrdinalIgnoreCase);
    private bool _filterMergeRefreshRunning;
    private int _filterMergeGeneration;

    private void ResetFilteredMergeTracking()
    {
        _filterMergeGeneration++;
        _filterMergingFolders.Clear();
        _finishedFilterMerges.Clear();
        _filterMergeRefreshRunning = false;
    }

    private bool IsFilteredMergeBusy(string path) => _filterMergingFolders.ContainsKey(path)
        || _filterMergingFolders.Any(pair => !_finishedFilterMerges.Contains(pair.Key)
            && string.Equals(pair.Value, path, StringComparison.OrdinalIgnoreCase));

    private void ScheduleFilteredMergeRefresh()
    {
        if (_filterMergeRefreshRunning || _filterMergingFolders.Count == 0 || IsDisposed || Disposing
            || !_filterListView.Visible || string.IsNullOrEmpty(_filterText) || _filterRenameSession is not null) return;
        _filterMergeRefreshRunning = true;
        _ = RefreshFilteredMergesAsync();
    }

    private async Task RefreshFilteredMergesAsync()
    {
        ExplorerHost? host = ActiveHost;
        string query = _filterText;
        int generation = _filterMergeGeneration;
        string[] sources = _filterMergingFolders.Keys.ToArray();
        string[] finished = _finishedFilterMerges.ToArray();
        CancellationToken token = _renameLifetime.Token;
        HashSet<string>? missing = null;
        try
        {
            missing = await Task.Run(() =>
            {
                var gone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string source in sources)
                {
                    token.ThrowIfCancellationRequested();
                    try { _ = File.GetAttributes(source); }
                    catch (FileNotFoundException) { gone.Add(source); }
                    catch (DirectoryNotFoundException) { gone.Add(source); }
                }
                return gone;
            }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AppLog.Debug(ex, nameof(RefreshFilteredMergesAsync), "Could not refresh merged folders in the filtered list.");
        }
        if (IsDisposed || Disposing) return;
        void Apply()
        {
            if (generation != _filterMergeGeneration) return;
            _filterMergeRefreshRunning = false;
            if (missing is null || _filterRenameSession is not null) return;
            if (!ReferenceEquals(host, ActiveHost) || query != _filterText || !_filterListView.Visible)
            {
                ScheduleFilteredMergeRefresh();
                return;
            }
            RemoveMergedFilterRows(missing);
            foreach (string source in missing.Concat(finished))
            {
                _filterMergingFolders.Remove(source);
                _finishedFilterMerges.Remove(source);
            }
            if (_finishedFilterMerges.Count > 0) ScheduleFilteredMergeRefresh();
        }
        try
        {
            if (InvokeRequired) Invoke(new Action(Apply));
            else Apply();
        }
        catch (InvalidOperationException ex) when (IsDisposed || Disposing)
        {
            AppLog.Debug(ex, nameof(RefreshFilteredMergesAsync), "The filtered view closed before its merge refresh.");
        }
    }

    private void RemoveMergedFilterRows(IReadOnlySet<string> missing)
    {
        FilterItemData[] remaining = _filterItems.Where(item => !missing.Contains(item.FullPath)).ToArray();
        if (remaining.Length == _filterItems.Count) return;
        HashSet<string> selected = _filterListView.SelectedIndices.Cast<int>()
            .Select(index => _filterItems[index].FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string? focused = GetFilterPathAt(_filterListView.FocusedItem?.Index ?? -1);
        if (focused is not null && missing.Contains(focused)
            && _filterMergingFolders.TryGetValue(focused, out string? destination))
        {
            focused = destination;
            selected.Clear();
            selected.Add(destination);
        }
        string? top = GetFilterPathAt(_filterListView.TopItem?.Index ?? -1);
        _filterListView.BeginUpdate();
        try
        {
            // Clear native selection and focus against the old virtual indexes.
            // Shrinking first can leave notifications referring to removed rows.
            _filterListView.SelectedIndices.Clear();
            if (_filterListView.FocusedItem is { } previousFocus) previousFocus.Focused = false;
            _filterItems = remaining;
            _filterVirtualItemCache.Clear();
            _filterListView.VirtualListSize = remaining.Length;
            for (int index = 0; index < remaining.Length; index++)
            {
                string path = remaining[index].FullPath;
                if (selected.Contains(path)) _filterListView.Items[index].Selected = true;
                if (string.Equals(focused, path, StringComparison.OrdinalIgnoreCase)) _filterListView.Items[index].Focused = true;
                if (string.Equals(top, path, StringComparison.OrdinalIgnoreCase)) _filterListView.TopItem = _filterListView.Items[index];
            }
            _filterSortGeneration++;
            ForgetPreparedFilter();
        }
        finally { _filterListView.EndUpdate(); }
        QueueManagedSelectionUiRefresh();
        _filterListView.Invalidate();
    }
}
