namespace MultiExplorer;

public sealed partial class PanelView
{
    private FilterRenameTextBox txtFilterRename = null!;

    private void InitializeComponent()
    {
        txtFilterRename = new FilterRenameTextBox();
        txtFilterRename.Name = "txtFilterRename";
        txtFilterRename.Visible = false;
        txtFilterRename.TabStop = false;
        txtFilterRename.BorderStyle = BorderStyle.FixedSingle;
        txtFilterRename.KeyDown += new KeyEventHandler(OnFilterRenameEditorKeyDown);
        txtFilterRename.LostFocus += new EventHandler(OnFilterRenameEditorLostFocus);
        BackColor = ThemeManager.Window;
        // Keep each pane's familiar controls together: tabs, commands, address.
        _commandBar.TabIndex = 1;
        _pathBar.TabIndex = 2;
        Controls.SetChildIndex(_pathBar, 0);
        Controls.SetChildIndex(_commandBar, 1);
        Controls.SetChildIndex(_tabBar, 2);
        _itemCountLabel.Click += new EventHandler(OnArchiveProgressClicked);
        _tabBar.FolderDropRequested += new EventHandler<FolderTabDropRequestedEventArgs>(OnFolderDropRequested);
        _pathBar.ArchiveDropRequested += new EventHandler<ArchiveDropEventArgs>(OnArchiveDropRequested);
        _managedDetailsListView.ArchiveDropRequested += new EventHandler<ArchiveDropEventArgs>(OnArchiveDropRequested);
    }

    private void PrepareFilterRenameEditor(FilterItemData item, Rectangle row,
        int left, int width, int inset)
    {
        txtFilterRename.Text = item.Name;
        txtFilterRename.Font = _filterListView.Font;
        txtFilterRename.BackColor = ThemeManager.Window;
        txtFilterRename.ForeColor = ThemeManager.Text;
        txtFilterRename.ReadOnly = false;
        txtFilterRename.Bounds = new Rectangle(left,
            row.Top + Math.Max(0, (row.Height - _filterListView.Font.Height - inset) / 2),
            width, Math.Max(_filterListView.Font.Height + inset, row.Height));
        if (txtFilterRename.Parent != _filterListView) _filterListView.Controls.Add(txtFilterRename);
        txtFilterRename.Visible = true;
    }

    // The archive covers the complete content area, including optional preview
    // and details panels, while leaving the pane's tabs and address bar available.
    private void PositionArchiveViews()
    {
        foreach (ArchiveSession session in _archives.Values)
            session.View.Bounds = _content.Bounds;
    }
}
