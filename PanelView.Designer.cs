#nullable enable

namespace MultiExplorer;

public sealed partial class PanelView
{
    private TableLayoutPanel _filterBar = null!;
    private Label _filterPrefix = null!;
    private TextBox _filterTextBox = null!;
    private RoundedButton _clearBtn = null!;
    private Font? _filterInputFont;
    private FilterRenameTextBox txtFilterRename = null!;

    private void InitializeComponent()
    {
        _filterBar = new TableLayoutPanel();
        _filterPrefix = new Label();
        _filterTextBox = new TextBox();
        _clearBtn = new RoundedButton { Borderless = true, UseSurfaceBackground = true, CornerRadius = 0f };
        _filterInputFont = new Font(Font.FontFamily, Math.Max(10.5f, Font.SizeInPoints + 1.5f), FontStyle.Regular, GraphicsUnit.Point);
        _filterBar.SuspendLayout();
        _filterBar.Name = "pnlFilter";
        _filterBar.TabIndex = 1;
        _filterBar.Dock = DockStyle.Top;
        _filterBar.Height = 36;
        _filterBar.Visible = false;
        _filterBar.BackColor = ThemeManager.Filter;
        _filterBar.ColumnCount = 3;
        _filterBar.RowCount = 1;
        _filterBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92f));
        _filterBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        _filterBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 38f));
        _filterBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        _filterPrefix.Name = "lblFilterContains";
        _filterPrefix.Text = "Contains:";
        _filterPrefix.AutoSize = false;
        _filterPrefix.Width = 92;
        _filterPrefix.Dock = DockStyle.Fill;
        _filterPrefix.Margin = Padding.Empty;
        _filterPrefix.TextAlign = ContentAlignment.MiddleLeft;
        _filterPrefix.Padding = new Padding(6, 0, 0, 0);
        _filterPrefix.Font = _filterInputFont;
        _filterPrefix.ForeColor = ThemeManager.MutedText;
        _filterTextBox.Name = "txtFilter";
        _filterTextBox.AccessibleName = "Filter files";
        _filterTextBox.TabIndex = 0;
        _filterTextBox.Dock = DockStyle.None;
        _filterTextBox.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _filterTextBox.Margin = Padding.Empty;
        _filterTextBox.BorderStyle = BorderStyle.None;
        _filterTextBox.Font = _filterInputFont;
        _filterTextBox.BackColor = ThemeManager.Filter;
        _filterTextBox.ForeColor = ThemeManager.Text;
        _filterTextBox.TextChanged += new EventHandler(OnFilterTextBoxChanged);
        _filterTextBox.KeyDown += new KeyEventHandler(OnFilterTextBoxKeyDown);
        _clearBtn.Name = "btnClearFilter";
        _clearBtn.Text = "×";
        _clearBtn.Dock = DockStyle.Fill;
        _clearBtn.Margin = Padding.Empty;
        _clearBtn.Width = 38;
        _clearBtn.FlatStyle = FlatStyle.Flat;
        _clearBtn.Cursor = Cursors.Hand;
        _clearBtn.TabStop = true;
        _clearBtn.TabIndex = 1;
        _clearBtn.Font = _filterInputFont;
        _clearBtn.AccessibleName = "Clear filter";
        _clearBtn.FlatAppearance.BorderSize = 0;
        _clearBtn.Click += new EventHandler(OnClearFilterClicked);
        _filterBar.Controls.Add(_filterTextBox, 1, 0);
        _filterBar.Controls.Add(_clearBtn, 2, 0);
        _filterBar.Controls.Add(_filterPrefix, 0, 0);
        _filterBar.ResumeLayout(false);
        _filterBar.PerformLayout();
        txtFilterRename = new FilterRenameTextBox();
        txtFilterRename.Name = "txtFilterRename";
        txtFilterRename.Visible = false;
        txtFilterRename.TabStop = false;
        txtFilterRename.BorderStyle = BorderStyle.FixedSingle;
        txtFilterRename.KeyDown += new KeyEventHandler(OnFilterRenameEditorKeyDown);
        txtFilterRename.LostFocus += new EventHandler(OnFilterRenameEditorLostFocus);
        _filterTextBox.AccessibleDescription = "Type to filter. Up or Down enters the results. Tab switches between the filter and results. Escape clears the filter.";
        _filterListView.AccessibleDescription = "Use arrow keys to select results. Tab returns to the filter text. Escape clears the filter. During rename, Tab edits the next item.";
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

    private void ScaleFilterControls()
    {
        int textHeight = Math.Max(_filterTextBox.PreferredHeight,
            TextRenderer.MeasureText(_filterPrefix.Text, _filterPrefix.Font).Height + LogicalToDeviceUnits(2));
        int padding = LogicalToDeviceUnits(6);
        _filterBar.Height = textHeight + padding * 2;
        _filterBar.Padding = Padding.Empty;
        _filterPrefix.Padding = new Padding(LogicalToDeviceUnits(6), 0, 0, 0);
        _filterBar.ColumnStyles[0].Width = Math.Max(LogicalToDeviceUnits(92),
            TextRenderer.MeasureText(_filterPrefix.Text, _filterPrefix.Font).Width + LogicalToDeviceUnits(12));
        _filterBar.ColumnStyles[2].Width = LogicalToDeviceUnits(38);
        _initialLoadingProgress.Height = LogicalToDeviceUnits(4);
        SyncFilterColumnWidths();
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
