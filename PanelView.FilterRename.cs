namespace MultiExplorer;

public sealed partial class PanelView
{
    private FilterRenameSession? _filterRenameSession;

    private sealed class FilterRenameSession(FilterItemData item, string query,
        ExplorerHost? host, IReadOnlyList<ManagedDetailsListView.ColumnDefinition> columns) : IDisposable
    {
        internal FilterItemData Item { get; } = item;
        internal string Query { get; } = query;
        internal ExplorerHost? Host { get; } = host;
        internal IReadOnlyList<ManagedDetailsListView.ColumnDefinition> ColumnSource { get; } = columns;
        internal ManagedDetailsListView.ColumnDefinition[] Columns { get; } = columns.ToArray();
        internal CancellationTokenSource Cancellation { get; } = new();
        internal bool Committing { get; set; }
        internal bool RestoreFocus { get; set; }
        internal bool MergeStarted { get; set; }
        internal string? MergeDestination { get; set; }
        internal int Direction { get; set; }
        internal string? TargetPath { get; set; }

        public void Dispose()
        {
            Cancellation.Cancel();
            Cancellation.Dispose();
        }
    }

    private sealed class FilterRenameTextBox : TextBox
    {
        protected override bool IsInputKey(Keys keyData) =>
            ManagedDetailsListView.GetRenameDirection(keyData & Keys.KeyCode,
                keyData & Keys.Modifiers) != 0 || base.IsInputKey(keyData);
    }

    private void BeginFilterRename()
    {
        if (!_filterListView.Visible || _filterRenameEditor is not null) return;
        int focused = _filterListView.FocusedItem?.Index ?? -1;
        int index = focused >= 0 && _filterListView.Items[focused].Selected ? focused
            : _filterListView.SelectedIndices.Count > 0 ? _filterListView.SelectedIndices[0] : -1;
        if (index < 0 || index >= _filterItems.Count) return;

        _filterDebounce.Stop();
        _filterCancellation?.Cancel();
        _filterSortGeneration++;
        FilterItemData item = _filterItems[index];
        _filterListView.Items[index].EnsureVisible();
        int nameColumn = Enumerable.Range(0, _filterColumns.Count)
            .FirstOrDefault(column => _filterColumns[column].Id == "Name", -1);
        if (nameColumn < 0) return;
        Rectangle row = ListViewColumnOrder.GetColumnBounds(_filterListView, nameColumn, index);
        int horizontalScroll = row.Left < 0 ? row.Left
            : row.Right > _filterListView.ClientSize.Width
                ? Math.Min(row.Left, row.Right - _filterListView.ClientSize.Width) : 0;
        if (horizontalScroll != 0)
        {
            NativeMethods.SendMessageI(_filterListView.Handle, NativeMethods.LVM_SCROLL,
                (IntPtr)horizontalScroll, IntPtr.Zero);
            row = ListViewColumnOrder.GetColumnBounds(_filterListView, nameColumn, index);
        }
        int inset = LogicalToDeviceUnits(6);
        int left = row.Left + inset + _filterIcons.ImageSize.Width + LogicalToDeviceUnits(4);
        int width = Math.Max(LogicalToDeviceUnits(48),
            Math.Min(row.Right, _filterListView.ClientSize.Width) - left - inset);
        _filterRenameSession = new(item, _filterText, ActiveHost, _filterColumns);
        _filterRenameEditor = txtFilterRename;
        PrepareFilterRenameEditor(item, row, left, width, inset);
        txtFilterRename.BringToFront();
        txtFilterRename.Focus();
        txtFilterRename.Select(0, ManagedDetailsListView.GetInitialRenameSelectionLength(
            item.Name, item.IsDirectory, fileExtensionsVisible: true));
    }

    private async void OnFilterRenameEditorKeyDown(object? sender, KeyEventArgs e)
    {
        try
        {
            int direction = ManagedDetailsListView.GetRenameDirection(e.KeyCode, e.Modifiers);
            if (_filterRenameSession is { Committing: true } pending)
            {
                if (e.KeyCode is Keys.Enter or Keys.Escape) pending.Direction = 0;
                else if (direction != 0)
                {
                    pending.Direction = direction;
                    pending.TargetPath = GetFilterRenameTarget(pending.Item.FullPath, direction);
                }
                e.SuppressKeyPress = true;
                return;
            }
            if (direction == 0 && e.KeyCode is not (Keys.Enter or Keys.Escape)) return;
            e.SuppressKeyPress = true;
            await FinishFilterRenameAsync(e.KeyCode != Keys.Escape, restoreFocus: true, direction);
        }
        catch (Exception ex) { HandleFilterRenameError(ex); }
    }

    private async void OnFilterRenameEditorLostFocus(object? sender, EventArgs e)
    {
        try
        {
            if (_filterRenameSession is { Committing: true } pending)
            {
                if (FindForm() is { Enabled: false }) return;
                pending.Direction = 0;
                pending.RestoreFocus = false;
                return;
            }
            await FinishFilterRenameAsync(commit: true, restoreFocus: false);
        }
        catch (Exception ex) { HandleFilterRenameError(ex); }
    }

    private void HandleFilterRenameError(Exception exception)
    {
        AppLog.Warn(exception, nameof(FinishFilterRenameAsync), "Could not finish the filtered rename.");
        if (IsDisposed || Disposing || !IsHandleCreated) return;
        if (InvokeRequired)
        {
            try { BeginInvoke((MethodInvoker)CancelFilterRename); }
            catch (InvalidOperationException ex)
            {
                AppLog.Debug(ex, nameof(HandleFilterRenameError), "The rename panel closed before recovery.");
            }
        }
        else CancelFilterRename();
    }

    private void CancelFilterRename()
    {
        FilterRenameSession? session = _filterRenameSession;
        _filterRenameSession = null;
        _filterRenameEditor = null;
        txtFilterRename.Visible = false;
        session?.Dispose();
        ScheduleFilteredMergeRefresh();
    }

    private async Task FinishFilterRenameAsync(bool commit, bool restoreFocus, int direction = 0)
    {
        if (_filterRenameSession is not { Committing: false } session) return;
        if (!commit)
        {
            CancelFilterRename();
            if (restoreFocus && _filterListView.Visible) _filterListView.Focus();
            return;
        }
        session.Committing = true;
        session.RestoreFocus = restoreFocus;
        session.Direction = direction;
        session.TargetPath = GetFilterRenameTarget(session.Item.FullPath, direction);
        string editedName = txtFilterRename.Text;
        txtFilterRename.ReadOnly = true;
        FilterItemData? renamed = await RenameFilteredItemAsync(session, editedName,
            session.Cancellation.Token).ConfigureAwait(false);
        if (IsDisposed || Disposing) return;
        await RunFilterUiAsync(() => CompleteFilterRename(session, renamed)).ConfigureAwait(false);
    }

    private string? GetFilterRenameTarget(string path, int direction)
    {
        int index = FindFilterRenameItem(path);
        if (direction == 0 || index < 0) return null;
        for (int target = index + direction; target >= 0 && target < _filterItems.Count; target += direction)
        {
            string candidate = _filterItems[target].FullPath;
            if (!IsFilteredMergeBusy(candidate)) return candidate;
        }
        return null;
    }

    private int FindFilterRenameItem(string path)
    {
        for (int index = 0; index < _filterItems.Count; index++)
            if (string.Equals(_filterItems[index].FullPath, path, StringComparison.OrdinalIgnoreCase))
                return index;
        return -1;
    }

    private void CompleteFilterRename(FilterRenameSession session, FilterItemData? renamed)
    {
        bool sameView = _filterListView.Visible && ReferenceEquals(session.Host, ActiveHost);
        bool sameQuery = session.Query == _filterText && ReferenceEquals(session.ColumnSource, _filterColumns);
        if (renamed is { } item && sameView && sameQuery)
        {
            int index = FindFilterRenameItem(session.Item.FullPath);
            if (index >= 0)
            {
                FilterItemData[] items = _filterItems.ToArray();
                items[index] = item;
                _filterItems = items;
                _filterSortGeneration++;
                ForgetPreparedFilter();
                _filterVirtualItemCache.Clear();
                _filterListView.RedrawItems(index, index, invalidateOnly: true);
                QueueManagedSelectionUiRefresh();
            }
        }
        if (!ReferenceEquals(_filterRenameSession, session)) return;
        bool focus = session.RestoreFocus && txtFilterRename.ContainsFocus;
        if (session.MergeStarted && session.MergeDestination is { } destination)
            _filterMergingFolders[session.Item.FullPath] = destination;
        if (renamed is null && !session.MergeStarted && session.Direction != 0 && focus && sameView && sameQuery)
        {
            session.Committing = false;
            txtFilterRename.ReadOnly = false;
            txtFilterRename.SelectAll();
            return;
        }
        string? target = session.MergeStarted
            ? GetFilterRenameTarget(session.Item.FullPath, session.Direction) : session.TargetPath;
        int direction = session.Direction;
        CancelFilterRename();
        if (!sameView) return;
        if (!sameQuery)
        {
            if (!string.IsNullOrEmpty(_filterText)) RestartFilterDebounce();
            return;
        }
        if (focus) _filterListView.Focus();
        if ((renamed is null && !session.MergeStarted) || direction == 0 || !focus || target is null) return;
        int targetIndex = FindFilterRenameItem(target);
        if (targetIndex < 0) return;
        _filterListView.SelectedIndices.Clear();
        _filterListView.Items[targetIndex].Selected = true;
        _filterListView.Items[targetIndex].Focused = true;
        BeginFilterRename();
    }

    private async Task<FilterItemData?> RenameFilteredItemAsync(FilterRenameSession session,
        string editedName, CancellationToken cancellationToken)
    {
        try
        {
            FilterItemData item = session.Item;
            if (item.Name == editedName) return item;
            RenameResult result = await _fileRenameService.RenameAsync(item.FullPath,
                editedName, cancellationToken).ConfigureAwait(false);
            session.MergeStarted = result.MergeStarted;
            if (result.MergeStarted)
                session.MergeDestination = Path.Combine(Path.GetDirectoryName(item.FullPath)!, editedName);
            if (result.RenamedPath is not { } destination) return null;
            return await Task.Run(() =>
            {
                var child = new DirectorySnapshotItem(editedName, destination, item.LastWriteTime,
                    item.CreationTime, item.Attributes, item.Length);
                return CreateFilterItem(child, session.Columns,
                    session.Columns.Where(static column => column.PropertyKey is not null).ToArray());
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException
            or NotSupportedException or System.Security.SecurityException)
        {
            AppLog.Warn(ex, nameof(RenameFilteredItemAsync), $"Could not rename \"{session.Item.Name}\".");
            return null;
        }
    }

    private static FilterItemData CreateFilterItem(DirectorySnapshotItem child,
        IReadOnlyList<ManagedDetailsListView.ColumnDefinition> columns,
        IReadOnlyList<ManagedDetailsListView.ColumnDefinition> propertyColumns,
        ManagedDetailsListView.RowDisplayValueCache? displayCache = null)
    {
        displayCache ??= new();
        string extension = child.Extension;
        string type = displayCache.GetType(child.IsDirectory, extension);
        return new(child.Name, type,
            child.FullPath, child.IsDirectory, child.Length, child.LastWriteTime, child.CreationTime,
            child.Attributes, extension,
            ManagedDetailsListView.GetFilterDisplayValues(child, columns, propertyColumns,
                type, extension, displayCache));
    }
}
