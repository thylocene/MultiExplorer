using System.Runtime.InteropServices;

namespace MultiExplorer;

internal sealed partial class ManagedDetailsListView
{
    private ColumnDefinition[] _boundColumns = [];
    private bool _boundCheckBoxes;
    private ManagedDetailsGroupColumn? _boundGroupColumn;
    private bool _boundGroupAscending;
    private Size _boundRowImageSize;
    private bool _preserveRenameRowOrder;
    private RenameTabRequest? _renameTabRequest;
    private RenameContinuation? _renameContinuation;
    private bool _renameOperationPending;
    private bool _stopRenameAfterCommit;

    private sealed record RenameTabRequest(string? TargetPath);
    private sealed record RenameContinuation(
        string FolderPath, string ExpectedPath, string TargetPath, string? EditorText = null);

    internal bool IsRenameContinuationPending => _renameContinuation is not null || _renameOperationPending;

    public override bool PreProcessMessage(ref Message msg)
    {
        if (IsRenameContinuationPending && msg.HWnd == Handle
            && msg.Msg is 0x0100 /* WM_KEYDOWN */ or 0x0102 /* WM_CHAR */)
        {
            // The editor is between rows. Keep keys intended for text editing
            // from activating file commands while its snapshot is loading.
            if (msg.Msg == 0x0100 && (Keys)msg.WParam.ToInt32() is Keys.Enter or Keys.Escape)
            {
                _renameContinuation = null;
                _stopRenameAfterCommit = true;
            }
            return true;
        }
        if (msg.Msg == 0x0100 /* WM_KEYDOWN */)
        {
            Keys key = (Keys)msg.WParam.ToInt32();
            int direction = GetRenameDirection(key, ModifierKeys);
            if (direction != 0 && _editingItemIndex >= 0)
            {
                IntPtr editor = NativeMethods.SendMessageI(Handle,
                    NativeMethods.LVM_GETEDITCONTROL, IntPtr.Zero, IntPtr.Zero);
                if (editor != IntPtr.Zero && msg.HWnd == editor)
                {
                    _renameTabRequest = new(GetPathAt(_editingItemIndex + direction));
                    NativeMethods.SendMessageI(editor, 0x0100,
                        (IntPtr)Keys.Enter, (IntPtr)1);
                    return true;
                }
            }
        }
        return base.PreProcessMessage(ref msg);
    }

    internal static int GetRenameDirection(Keys key, Keys modifiers) => key == Keys.Tab
        ? modifiers switch { Keys.None => 1, Keys.Shift => -1, _ => 0 }
        : 0;

    private void ContinueRenameAfterLoad()
    {
        if (_renameContinuation is not { } continuation) return;
        _renameContinuation = null;
        if (IsDisposed || Disposing || !IsHandleCreated || !Visible || !Enabled || !ContainsFocus
            || !ExplorerHost.PathsReferToSameFolder(continuation.FolderPath, _folderPath)
            || FindDisplayEntry(continuation.ExpectedPath) < 0
            || FindDisplayEntry(continuation.TargetPath) < 0)
            return;

        if (!BeginInlineRename(continuation.TargetPath) || continuation.EditorText is not { } text)
            return;
        IntPtr editor = NativeMethods.SendMessageI(Handle,
            NativeMethods.LVM_GETEDITCONTROL, IntPtr.Zero, IntPtr.Zero);
        if (editor == IntPtr.Zero) return;
        IntPtr buffer = Marshal.StringToHGlobalUni(text);
        try { NativeMethods.SendMessageI(editor, 0x000C /* WM_SETTEXT */, IntPtr.Zero, buffer); }
        finally { Marshal.FreeHGlobal(buffer); }
        NativeMethods.SendMessageI(editor, NativeMethods.EM_SETSEL, IntPtr.Zero, (IntPtr)(-1));
    }

    private void CancelRenameContinuation()
    {
        if (_renameOperationPending) _stopRenameAfterCommit = true;
        _renameTabRequest = null;
        _renameContinuation = null;
    }

    internal void ResetRenameRowOrder() => _preserveRenameRowOrder = false;

    private ManagedFileItem[] PreserveRenameDisplayOrder(ManagedFileItem[] sortedEntries)
    {
        if (!_preserveRenameRowOrder) return sortedEntries;
        if (_displayEntries.Count != sortedEntries.Length)
        {
            ResetRenameRowOrder();
            return sortedEntries;
        }

        var entriesByPath = new Dictionary<string, ManagedFileItem>(
            sortedEntries.Length, StringComparer.OrdinalIgnoreCase);
        foreach (ManagedFileItem entry in sortedEntries)
            if (!entriesByPath.TryAdd(entry.FullPath, entry))
            {
                ResetRenameRowOrder();
                return sortedEntries;
            }

        // The editor changes one name in place. Keep that row order through
        // watcher/poll snapshots until an explicit refresh, sort or navigation.
        // Do not mutate the cached sorted array, which an explicit sort reuses.
        var preserved = new ManagedFileItem[sortedEntries.Length];
        for (int index = 0; index < preserved.Length; index++)
        {
            ManagedFileItem previous = _displayEntries[index];
            string path = previous.FullPath;
            bool renamed = false;
            if (_pendingRenameSourcePath is { } originalPath
                && _pendingSelectionPath is { } renamedPath
                && string.Equals(path, originalPath, StringComparison.OrdinalIgnoreCase))
            {
                path = renamedPath;
                renamed = true;
            }
            if (!entriesByPath.TryGetValue(path, out preserved[index]))
            {
                // Concurrent additions, removals or external renames still
                // follow the normal folder-update and sorting rules.
                ResetRenameRowOrder();
                return sortedEntries;
            }
            ManagedFileItem current = preserved[index];
            if (!renamed && (previous.Modified != current.Modified
                || previous.Created != current.Created || previous.SizeBytes != current.SizeBytes
                || !HaveSameRowAppearance(previous, current)))
            {
                ResetRenameRowOrder();
                return sortedEntries;
            }
        }
        return preserved;
    }

    private bool TryUpdateExistingRows(ManagedFileItem[] displayEntries)
    {
        if (_displayEntries.Count != displayEntries.Length
            || Items.Count != displayEntries.Length
            || !_boundColumns.SequenceEqual(_visibleColumns)
            || _boundCheckBoxes != CheckBoxes
            || _boundGroupColumn != _groupColumn
            || _boundGroupAscending != _groupAscending
            || _boundRowImageSize != _rowHeightImageList.ImageSize
            || !VirtualMode && ShouldVirtualizeRows(displayEntries.Length,
                _groupColumn is not null, CheckBoxes)
            || (!VirtualMode && ShowGroups != (_groupColumn is not null)))
            return false;

        // The rename's watcher may deliver the same snapshot again. Keep native
        // rows, selection, scroll position and any cached virtual items intact.
        if (ReferenceEquals(_displayEntries, displayEntries)) return true;
        bool unchanged = true;
        for (int index = 0; index < displayEntries.Length; index++)
            if (!HaveSameRowAppearance(_displayEntries[index], displayEntries[index]))
            {
                unchanged = false;
                break;
            }
        if (unchanged)
        {
            _displayEntries = displayEntries;
            return true;
        }

        if (VirtualMode && _groupColumn is null && TryUpdateMetadataRows(displayEntries)) return true;

        if (_pendingRenameSourcePath is not { } originalPath
            || _pendingSelectionPath is not { } renamedPath)
            return false;

        int originalIndex = FindDisplayEntry(originalPath);
        int renamedIndex = Array.FindIndex(displayEntries, entry =>
            string.Equals(entry.FullPath, renamedPath, StringComparison.OrdinalIgnoreCase));
        if (originalIndex < 0 || renamedIndex < 0) return false;

        // An isolated rename only replaces one entry. All other rows retain
        // their relative order; concurrent changes use the normal bind instead.
        for (int oldIndex = 0, newIndex = 0; oldIndex < _displayEntries.Count; oldIndex++, newIndex++)
        {
            if (oldIndex == originalIndex) oldIndex++;
            if (newIndex == renamedIndex) newIndex++;
            if (oldIndex >= _displayEntries.Count || newIndex >= displayEntries.Length) break;
            if (!HaveSameRowAppearance(_displayEntries[oldIndex], displayEntries[newIndex]))
                return false;
        }

        ListViewItem? renamedItem = VirtualMode ? null : Items[originalIndex];
        _displayEntries = displayEntries;
        _displayGeneration++;
        _contentColumnWidths = null;
        _pendingSelectionPath = null;
        _pendingRenameSourcePath = null;
        _hoveredItemIndex = -1;

        BeginUpdate();
        try
        {
            if (VirtualMode)
            {
                // Owner-data label editing needs neither materialization nor a
                // temporary zero item count. Refresh just the affected range.
                _virtualItemCache.Clear();
                SetAllItemStates(selected: false);
                RedrawItems(Math.Min(originalIndex, renamedIndex),
                    Math.Max(originalIndex, renamedIndex), invalidateOnly: true);
            }
            else if (renamedItem is not null)
            {
                ManagedFileItem entry = displayEntries[renamedIndex];
                renamedItem.Tag = entry.FullPath;
                for (int column = 0; column < _visibleColumns.Count; column++)
                    renamedItem.SubItems[column].Text = entry.GetDisplayValue(_visibleColumns[column]);
                renamedItem.ImageIndex = GetRowIconIndex(entry);
                if (originalIndex != renamedIndex)
                {
                    Items.RemoveAt(originalIndex);
                    Items.Insert(renamedIndex, renamedItem);
                }
                if (!_preserveRenameRowOrder) UpdateRenamedItemGroup(renamedItem, entry);
            }
        }
        finally
        {
            EndUpdate();
        }

        ListViewItem selectedItem = Items[renamedIndex];
        selectedItem.Selected = true;
        selectedItem.Focused = true;
        if (CheckBoxes) selectedItem.Checked = true;
        if (_fitColumnContents) ApplyResponsiveColumnWidths();
        return true;
    }

    private bool HaveSameRowAppearance(ManagedFileItem left, ManagedFileItem right)
    {
        if (left == right) return true;
        if (left.FullPath != right.FullPath || left.Attributes != right.Attributes
            || left.Extension != right.Extension || left.IsDirectory != right.IsDirectory)
            return false;
        foreach (ColumnDefinition column in _visibleColumns)
            if (left.GetDisplayValue(column) != right.GetDisplayValue(column)) return false;
        return true;
    }

    private bool TryUpdateMetadataRows(ManagedFileItem[] displayEntries)
    {
        int first = -1, last = -1;
        for (int index = 0; index < displayEntries.Length; index++)
        {
            if (_displayEntries[index].FullPath != displayEntries[index].FullPath) return false;
            if (HaveSameRowAppearance(_displayEntries[index], displayEntries[index])) continue;
            if (first < 0) first = index;
            last = index;
        }
        _displayEntries = displayEntries;
        if (first < 0) return true;
        _displayGeneration++;
        _contentColumnWidths = null;
        _hoveredItemIndex = -1;
        _virtualItemCache.RemoveRange(first, last);
        if (IsHandleCreated) RedrawItems(first, last, invalidateOnly: true);
        return true;
    }

    private void UpdateRenamedItemGroup(ListViewItem item, ManagedFileItem entry)
    {
        if (_groupColumn is not { } groupColumn) return;
        string name = GetGroupName(entry, groupColumn);
        ListViewGroup? oldGroup = item.Group;
        if (oldGroup?.Header == name) return;
        ListViewGroup? group = Groups.Cast<ListViewGroup>().FirstOrDefault(candidate => candidate.Header == name);
        if (group is null)
        {
            group = new ListViewGroup(name, HorizontalAlignment.Left);
            int index = 0;
            while (index < Groups.Count && (_groupAscending
                ? StringComparer.CurrentCultureIgnoreCase.Compare(Groups[index].Header, name) < 0
                : StringComparer.CurrentCultureIgnoreCase.Compare(Groups[index].Header, name) > 0))
                index++;
            Groups.Insert(index, group);
        }
        item.Group = group;
        if (oldGroup is { Items.Count: 0 }) Groups.Remove(oldGroup);
    }
}
