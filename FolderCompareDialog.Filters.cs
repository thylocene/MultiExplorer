using System.ComponentModel;

namespace MultiExplorer;

internal sealed partial class FolderCompareDialog
{
    private readonly HashSet<FolderDifferenceKind> _hiddenDifferenceKinds = [];
    private readonly Dictionary<FolderDifferenceKind, int> _differenceCounts = [];
    private bool _updatingDifferenceFilters;
    private bool _busy;

    private void differenceFilter_Click(object? sender, EventArgs e)
    {
        if (((SyncDropDownMenu)cmsDifferenceFilter).DismissSourceClick()) return;
        cmsDifferenceFilter.Show(btnDifferenceFilter, new Point(0, btnDifferenceFilter.Height));
    }

    private void differenceFilter_MouseUp(object? sender, MouseEventArgs e) =>
        ((SyncDropDownMenu)cmsDifferenceFilter).ClearSourceClick();

    private void differenceFilter_MouseDown(object? sender, MouseEventArgs e) =>
        ((SyncDropDownMenu)cmsDifferenceFilter).RecordSourceMouseDown(e.Button);

    private void differenceFilter_Opening(object? sender, CancelEventArgs e)
    {
        UpdateDifferenceFilterControls();
        ThemeManager.ApplyToolStrip(cmsDifferenceFilter);
    }

    private sealed class DifferenceCategoryMenuItem : ToolStripMenuItem
    {
        // Keep category clicks open without cancelling menu closure, so the
        // normal WinForms handling of outside clicks and Escape stays active.
        protected override bool DismissWhenClicked => false;
    }

    private sealed class SyncDropDownMenu(IContainer container, bool closeOnEnter = false)
        : ContextMenuStrip(container), IMessageFilter
    {
        private bool _dismissalFilterInstalled;
        private bool _dismissedBySourceClick;
        private int? _outsideClickMessageTime;
        private readonly List<Control> _outsideClickControls = [];

        protected override void OnItemClicked(ToolStripItemClickedEventArgs e)
        {
            // ToolStripDropDown also closes here, independently of the item's
            // DismissWhenClicked setting. Category clicks must leave menu mode
            // intact so the regular outside-click filter can still dismiss it.
            if (e.ClickedItem is not DifferenceCategoryMenuItem) base.OnItemClicked(e);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible && !_dismissalFilterInstalled)
            {
                // Keep observing input while the popup is visible even if the
                // standard ToolStrip menu tracking has released it.
                Application.AddMessageFilter(this);
                _dismissalFilterInstalled = true;
                if (SourceControl?.FindForm() is { } owner) WatchOutsideClicks(owner);
            }
            else if (!Visible) StopDismissalFilter();
        }

        protected override void OnClosed(ToolStripDropDownClosedEventArgs e)
        {
            // The standard menu filter can close us before the source button's
            // MouseDown event. Correlate that closure with the same queued
            // mouse message so its later Click does not reopen the popup.
            _outsideClickMessageTime = e.CloseReason == ToolStripDropDownCloseReason.AppClicked
                ? NativeMethods.GetMessageTime() : null;
            base.OnClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) StopDismissalFilter();
            base.Dispose(disposing);
        }

        private void StopDismissalFilter()
        {
            if (!_dismissalFilterInstalled) return;
            Application.RemoveMessageFilter(this);
            _dismissalFilterInstalled = false;
            foreach (Control control in _outsideClickControls)
                control.MouseDown -= outsideControl_MouseDown;
            _outsideClickControls.Clear();
        }

        private void WatchOutsideClicks(Control control)
        {
            // Directly delivered native mouse messages bypass IMessageFilter.
            // Watch the actual dialog controls as well while the popup is open.
            control.MouseDown += outsideControl_MouseDown;
            _outsideClickControls.Add(control);
            foreach (Control child in control.Controls) WatchOutsideClicks(child);
        }

        private void outsideControl_MouseDown(object? sender, MouseEventArgs e)
        {
            if (!Visible) return;
            if (ReferenceEquals(sender, SourceControl) && e.Button == MouseButtons.Left)
                _dismissedBySourceClick = true;
            Close(ToolStripDropDownCloseReason.AppClicked);
        }

        internal bool DismissSourceClick()
        {
            if (_dismissedBySourceClick)
            {
                _dismissedBySourceClick = false;
                return true;
            }
            if (!Visible) return false;
            Close(ToolStripDropDownCloseReason.AppClicked);
            return true;
        }

        internal void ClearSourceClick() => _dismissedBySourceClick = false;

        internal void RecordSourceMouseDown(MouseButtons button)
        {
            if (button == MouseButtons.Left)
                _dismissedBySourceClick = Visible || _outsideClickMessageTime == NativeMethods.GetMessageTime();
        }

        bool IMessageFilter.PreFilterMessage(ref Message message)
        {
            if (!Visible) return false;
            if (message.Msg is 0x0100 or 0x0104 // WM_KEYDOWN / WM_SYSKEYDOWN
                && TryDismissFromKey((Keys)message.WParam.ToInt32())) return true;

            bool clientClick = message.Msg is 0x0201 or 0x0204 or 0x0207 or 0x020B;
            bool nonClientClick = message.Msg is 0x00A1 or 0x00A4 or 0x00A7 or 0x00AB;
            if (!clientClick && !nonClientClick) return false;
            if (message.HWnd == Handle)
            {
                long position = message.LParam.ToInt64();
                var point = new Point((short)(position & 0xffff), (short)((position >> 16) & 0xffff));
                if (nonClientClick ? Bounds.Contains(point) : ClientRectangle.Contains(point)) return false;
            }
            else if (NativeMethods.IsChild(Handle, message.HWnd)) return false;

            if (clientClick && message.Msg == 0x0201 && message.HWnd == SourceControl?.Handle)
                _dismissedBySourceClick = true;
            Close(ToolStripDropDownCloseReason.AppClicked);
            // Let the clicked control receive the same click normally.
            return false;
        }

        protected override bool ProcessCmdKey(ref Message message, Keys keyData) =>
            TryDismissFromKey(keyData) || base.ProcessCmdKey(ref message, keyData);

        protected override bool ProcessDialogKey(Keys keyData) =>
            TryDismissFromKey(keyData) || base.ProcessDialogKey(keyData);

        private bool TryDismissFromKey(Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            if (!Visible || key != Keys.Escape && !(closeOnEnter && key == Keys.Enter)) return false;
            Close(ToolStripDropDownCloseReason.Keyboard);
            return true;
        }
    }

    private void differenceCategory_CheckedChanged(object? sender, EventArgs e)
    {
        if (_updatingDifferenceFilters
            || sender is not ToolStripMenuItem { Tag: FolderDifferenceKind kind } item) return;
        if (item.Checked) _hiddenDifferenceKinds.Remove(kind);
        else _hiddenDifferenceKinds.Add(kind);
        ApplyDifferenceFilter();
    }

    private void hideMatchingDifferences_Click(object? sender, EventArgs e)
    {
        _hiddenDifferenceKinds.Add(FolderDifferenceKind.Same);
        ApplyDifferenceFilter();
    }

    private void resetDifferenceFilter_Click(object? sender, EventArgs e)
    {
        _hiddenDifferenceKinds.Clear();
        ApplyDifferenceFilter();
    }

    private void ApplyDifferenceFilter()
    {
        if (InvokeRequired)
        {
            BeginInvoke(new Action(ApplyDifferenceFilter));
            return;
        }
        if (IsDisposed || Disposing) return;
        _grid.EndEdit();
        DataGridViewCell? current = _grid.CurrentCell;
        if (current?.OwningRow?.Tag is FolderDifference selected
            && _hiddenDifferenceKinds.Contains(selected.Kind))
            _grid.CurrentCell = null;
        _grid.SuspendLayout();
        try
        {
            // This grid is unbound. Keep each row and its edited action so
            // restoring a category never discards the user's choices or sort.
            foreach (DataGridViewRow row in _grid.Rows)
            {
                bool visible = row.Tag is FolderDifference difference
                    && !_hiddenDifferenceKinds.Contains(difference.Kind);
                if (row.Visible != visible) row.Visible = visible;
            }
            if (_grid.CurrentCell is null)
            {
                DataGridViewRow? first = _grid.Rows.Cast<DataGridViewRow>()
                    .FirstOrDefault(static row => row.Visible);
                if (first is not null) _grid.CurrentCell = first.Cells[RelativePathColumnIndex];
            }
        }
        finally { _grid.ResumeLayout(); }
        UpdateStatus();
    }

    private void UpdateDifferenceCounts()
    {
        _differenceCounts.Clear();
        foreach (DataGridViewRow row in _grid.Rows)
            if (row.Tag is FolderDifference difference)
                _differenceCounts[difference.Kind] = _differenceCounts.GetValueOrDefault(difference.Kind) + 1;
    }

    private void UpdateDifferenceFilterControls()
    {
        int categoryCount = _differenceCounts.Count;
        int shownCategoryCount = _differenceCounts.Keys.Count(kind => !_hiddenDifferenceKinds.Contains(kind));
        bool filtered = shownCategoryCount < categoryCount;
        int visible = _grid.Rows.Cast<DataGridViewRow>().Count(static row => row.Visible);
        btnDifferenceFilter.Enabled = !_busy && categoryCount > 0;
        miShowAllDifferences.Enabled = !_busy && _comparison is not null && _hiddenDifferenceKinds.Count > 0;
        btnDifferenceFilter.Text = filtered
            ? $"{shownCategoryCount} of {categoryCount} categories ▾"
            : "All categories ▾";
        lblDifferenceFilterStatus.Text = _comparison is null
            ? ""
            : $"Showing {visible:N0} of {_grid.Rows.Count:N0} entries.";
        miCopyLeftToRight.Text = filtered ? "Copy shown left → right" : "Copy all left → right";
        miCopyRightToLeft.Text = filtered ? "Copy shown right → left" : "Copy all right → left";
        miSkipAll.Text = filtered ? "Skip shown" : "Skip all";
        _apply.Text = filtered ? "Review shown actions..." : "Review actions...";

        _updatingDifferenceFilters = true;
        try
        {
            foreach (ToolStripMenuItem item in cmsDifferenceFilter.Items.OfType<ToolStripMenuItem>())
            {
                if (item.Tag is not FolderDifferenceKind kind) continue;
                int count = _comparison is null ? 0 : _differenceCounts.GetValueOrDefault(kind);
                string label = kind == FolderDifferenceKind.Same
                    ? (_comparison?.ComparedChecksums ?? _compareChecksums.Checked)
                        ? "Same contents" : "Same size/time"
                    : DifferenceLabel(kind);
                item.Text = $"{label} ({count:N0})";
                item.Checked = !_hiddenDifferenceKinds.Contains(kind);
                // Counts include hidden rows, so an unchecked category can
                // always be selected again even if it hides the last row.
                item.Visible = count > 0;
                item.Enabled = !_busy && count > 0;
            }
        }
        finally { _updatingDifferenceFilters = false; }
        miHideMatchingDifferences.Visible = _differenceCounts.GetValueOrDefault(FolderDifferenceKind.Same) > 0;
        miHideMatchingDifferences.Enabled = !_busy && miHideMatchingDifferences.Available
            && !_hiddenDifferenceKinds.Contains(FolderDifferenceKind.Same);
    }

    private void UpdateActionAvailability()
    {
        bool hasVisibleRows = !_busy && _comparison is not null
            && _grid.Rows.Cast<DataGridViewRow>().Any(static row => row.Visible);
        btnBulkActions.Enabled = hasVisibleRows;
        miCopyLeftToRight.Enabled = hasVisibleRows;
        miCopyRightToLeft.Enabled = hasVisibleRows;
        miSkipAll.Enabled = hasVisibleRows;
        _apply.Enabled = hasVisibleRows && GetSelections()
            .Any(static selection => selection.Action != FolderSyncAction.Skip);
    }
}
