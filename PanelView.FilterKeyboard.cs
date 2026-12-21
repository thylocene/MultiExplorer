namespace MultiExplorer;

public sealed partial class PanelView
{
    private bool _filterKeyboardFromEnd;

    private void OnClearFilterClicked(object? sender, EventArgs e) => ClearFilter();

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_filterBar is { Visible: true } && _filterListView is { Visible: true }
            && _filterText.Length > 0 && _filterRenameEditor is null)
        {
            if (keyData == Keys.Tab || keyData == (Keys.Tab | Keys.Shift))
            {
                if (_filterTextBox.Focused && FocusFilterResults(fromEnd: false)) return true;
                if (_filterListView.Focused && _filterTextBox.Focus()) return true;
            }
            else if (_filterTextBox.Focused && (keyData is Keys.Up or Keys.Down)
                && FocusFilterResults(fromEnd: keyData == Keys.Up))
                return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    private bool FocusFilterResults(bool fromEnd)
    {
        _filterKeyboardFromEnd = fromEnd;
        if (!_filterListView.Focus()) return false;
        EnsureFilterKeyboardSelection();
        return true;
    }

    private void EnsureFilterKeyboardSelection()
    {
        // A query can finish after the user moves to another pane or back to
        // the text box. Complete keyboard entry only while the list has focus.
        if (!_filterListView.Focused || _filterItems.Count == 0) return;

        int index = _filterListView.FocusedItem?.Index ?? -1;
        if (_filterListView.SelectedIndices.Count > 0)
        {
            if (index < 0 || !_filterListView.Items[index].Selected)
                index = _filterListView.SelectedIndices[0];
        }
        else
        {
            index = _filterKeyboardFromEnd ? _filterItems.Count - 1 : 0;
            _filterListView.Items[index].Selected = true;
        }
        _filterListView.Items[index].Focused = true;
        _filterListView.Items[index].EnsureVisible();
    }
}
