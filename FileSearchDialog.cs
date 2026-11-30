using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.CompilerServices;
using System.Text;

namespace MultiExplorer;

internal sealed class FileSearchDialog : Form
{
    private readonly IFileSearchService _service;
    private readonly AppSettings _settings;
    private readonly Action _saveSettings;
    private readonly Action<IReadOnlyList<string>, Control, Point, Action> _showContextMenu;
    private readonly Action<string> _openFile;
    private readonly Func<string, Task<QuickLookFailure?>> _previewFile;
    private readonly FilePreviewController _filePreviewController;
    private readonly ComboBox _fileName;
    private readonly ComboBox _containingText;
    private readonly ComboBox _lookIn;
    private readonly CheckBox _subfolders;
    private readonly CheckBox _matchCase;
    private readonly CheckBox _useRegex;
    private readonly SearchDatesPanel _dates;
    private readonly TabControl _criteria;
    private readonly RoundedButton _browse;
    private readonly RoundedButton _start;
    private readonly RoundedButton _stop;
    private readonly Label _status;
    private readonly DataGridView _files;
    private readonly TextBox _messages;
    private readonly RichTextBox _hits;
    private readonly RoundedButton _previousHits;
    private readonly RoundedButton _nextHits;
    private readonly Label _hitPageLabel;
    private sealed record HitLine(string Text, int MatchStart = -1, int MatchLength = 0);
    private readonly record struct HitHighlight(int Start, int Length);
    private sealed record HitPage(string Text, HitHighlight[] Highlights);
    private readonly List<HitPage> _hitPages = [];
    private HitHighlight[] _displayedHitHighlights = [];
    private IAsyncEnumerator<HitLine>? _hitLines;
    private CancellationTokenSource? _hitCancellation;
    private Task _hitRenderTask = Task.CompletedTask;
    private bool _hasMoreHitLines;
    private int _hitPage;
    private readonly Dictionary<string, Label> _summary = [];
    private readonly List<FileSearchResult> _results = [];
    private readonly ConcurrentQueue<SearchUpdate> _updates = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 150 };
    private readonly ToolTip _toolTip = new() { ShowAlways = true };
    private readonly Stopwatch _elapsed = new();
    private readonly SearchPauseGate _pause = new();
    private CancellationTokenSource? _cancellation;
    private SearchStatistics? _statistics;
    private bool _contentSearch;
    private bool _hitsDirty;
    private bool _positionRestored;
    private bool _quickLookPending;

    internal FileSearchDialog(string initialFolder, AppSettings settings,
        IFileSearchService service, Action saveSettings,
        Action<IReadOnlyList<string>, Control, Point, Action> showContextMenu,
        Action<string>? openFile = null,
        Func<string, Task<QuickLookFailure?>>? previewFile = null, ViewerShutdownCoordinator? viewerShutdown = null,
        IOfficeDocumentRenderer? officeRenderer = null)
    {
        ArgumentNullException.ThrowIfNull(initialFolder);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(saveSettings);
        ArgumentNullException.ThrowIfNull(showContextMenu);
        _filePreviewController = new FilePreviewController(officeRenderer: officeRenderer,
            viewerShutdown: viewerShutdown, allowMultipleViewerWindows: () => settings.AllowMultipleViewerWindows);
        _settings = settings;
        _service = service;
        _saveSettings = saveSettings;
        _showContextMenu = showContextMenu;
        _openFile = openFile ?? (path => Process.Start(FileLaunch.CreateStartInfo(path)));
        _previewFile = previewFile ?? (path => _filePreviewController.ToggleAsync(this, _settings.SelectedFileViewer, path));

        SuspendLayout();
        Name = "fileSearchDialog";
        Text = "File search";
        Font = SystemFonts.MessageBoxFont;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimumSize = new Size(760, 520);
        ClientSize = new Size(1120, 740);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(10),
        };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Absolute, 230));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        var menu = new MenuStrip { Dock = DockStyle.Fill };
        var edit = new ToolStripMenuItem("&Edit");
        edit.DropDownItems.Add(new ToolStripMenuItem("Select &All", null,
            (_, _) => SelectAllResults()) { ShortcutKeyDisplayString = "Ctrl+A" });
        edit.DropDownItems.Add("Select &None", null, (_, _) => SelectNoResults());
        menu.Items.Add(edit);
        MainMenuStrip = menu;
        layout.Controls.Add(menu, 0, 0);

        var criteria = _criteria = CreateTabs("searchCriteria");
        var main = new TabPage("Main") { Padding = new Padding(10), AutoScroll = true };
        var dates = new TabPage("Dates") { Padding = new Padding(10), AutoScroll = true };
        _dates = new SearchDatesPanel();
        dates.Controls.Add(_dates);
        var syntax = new TabPage("Search Syntax") { Padding = new Padding(10) };
        criteria.TabPages.AddRange([main, dates, syntax]);
        syntax.Controls.Add(new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
            ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None,
            Text = "FILE NAME\r\n"
                + "*.txt — text files     *.xls;*.doc — either extension\r\n"
                + "*.png;*.jpg:holiday — PNG/JPG names containing holiday\r\n"
                + "NOT:*.doc;*.xls — exclude these extensions\r\n"
                + "holiday;NOT:*.exe;*.dll — names containing holiday, except EXE/DLL files\r\n"
                + "* and ? use Windows wildcards. Plain names match part of a file name. A blank field matches all names.\r\n\r\n"
                + "CONTAINING TEXT\r\n"
                + "work AND document, or work document — both terms anywhere in the same file\r\n"
                + "work OR document — either term     work NOT document — work without document\r\n"
                + "\"work document\" — exact phrase     (work AND doc) OR (special AND case)\r\n"
                + "NOT is evaluated first, then AND, then OR. Terms are literal text, including partial words. Quote AND, OR or NOT to search for those words. A blank field searches names only.\r\n\r\n"
                + "REGULAR EXPRESSIONS\r\n"
                + "Check Regular expression to use .NET regex syntax instead of Boolean operators. Match case still applies.\r\n"
                + @"^class — class at the start of any line     ^\s*class\b — allow indentation" + "\r\n"
                + @"work|document — either word     \bclass\b — whole word" + "\r\n"
                + @"^ and $ are line anchors. For Windows line endings use \r?$ at the end of a line. (?s) lets a dot match newlines." + "\r\n"
                + "Each regex match is a hit, including zero-width matches. Regex searches buffer up to 64 MiB of decoded text per file; larger files and regex timeouts are reported in Summary.\r\n\r\n"
                + "LOOK IN\r\n"
                + "Separate full folder paths with semicolons, or use Add folder. Duplicate paths are removed; child paths covered by another root are removed when Search subfolders is checked. Junctions and symbolic links are not followed.\r\n\r\n"
                + "DATES\r\n"
                + "Optional On or After / On or Before limits for Modified, Created and Last Accessed. Check a limit, then choose its date from the calendar; Include time adds hours, minutes and seconds. All enabled limits apply together.\r\n"
                + "Date-only limits include the whole day; timed limits include the selected second. Times use the local time zone. Last Accessed uses the timestamp recorded by Windows before content is read; Windows may delay access-time updates. Restrictions start off whenever you reopen Search.\r\n\r\n"
                + "TEXT SUPPORT AND HITS\r\n"
                + "Content searches support text files, including source code, logs, CSV and JSON. Text is not extracted from Office, PDF, archive or other binary files. UTF-8, Unicode with a byte-order mark, and Windows text encoding are supported.\r\n"
                + "Text counts positive-term occurrences in matching files (not excluded NOT terms). Each hit highlights its matching text in the excerpt; zero-width regex hits highlight the (zero-width match) label. Hits are paged so all matches remain available. Pending counts discovered files awaiting content search. Stop keeps partial results.\r\n"
                + "Select files to see their hits; Edit > Select All shows hits for all results. Right-click for file actions; double-click to open. Press Space on a selected result to preview it with the file viewer chosen in Settings > Integration. Search results are a snapshot; run Start again after moving, renaming or deleting files.",
        });
        layout.Controls.Add(criteria, 0, 1);
        var fields = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, RowCount = 4,
        };
        fields.ColumnStyles.Add(new(SizeType.AutoSize));
        fields.ColumnStyles.Add(new(SizeType.Percent, 100));
        fields.ColumnStyles.Add(new(SizeType.AutoSize));
        for (int row = 0; row < 4; row++) fields.RowStyles.Add(new(SizeType.AutoSize));
        _fileName = CreateHistory("searchFileName", settings.SearchFileNameHistory,
            settings.SearchLastFileName ?? settings.SearchFileNameHistory?.FirstOrDefault() ?? "*");
        _containingText = CreateHistory("searchContainingText", settings.SearchContentHistory,
            settings.SearchLastContainingText ?? settings.SearchContentHistory?.FirstOrDefault() ?? "");
        _lookIn = CreateHistory("searchLookIn", settings.SearchFolderHistory, SearchFolders.Format([initialFolder]));
        _browse = CreateButton("searchBrowse", "Add folder…");
        _browse.Click += (_, _) => Browse();
        AddField(0, "&File name:", _fileName);
        AddField(1, "Containing &text:", _containingText);
        AddField(2, "&Look in:", _lookIn);
        fields.Controls.Add(_browse, 2, 2);
        var options = new FlowLayoutPanel
        {
            AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(0, 4, 0, 0),
        };
        _subfolders = new CheckBox { Name = "searchSubfolders", Text = "Search &subfolders", AutoSize = true,
            Checked = settings.SearchSubfolders, Margin = new Padding(0, 3, 20, 3) };
        _matchCase = new CheckBox { Name = "searchMatchCase", Text = "Match &case (content)", AutoSize = true,
            Checked = settings.SearchMatchCase, Margin = new Padding(0, 3, 20, 3) };
        _useRegex = new CheckBox { Name = "searchUseRegex", Text = "&Regular expression", AutoSize = true,
            Checked = settings.SearchUseRegex };
        _toolTip.SetToolTip(_subfolders, "Search the selected folders and all their subfolders.");
        _toolTip.SetToolTip(_matchCase,
            "Match uppercase and lowercase letters exactly in Containing text. File names are always case-insensitive.");
        _toolTip.SetToolTip(_useRegex,
            "Treat Containing text as a .NET regular expression. Enter containing text to enable this option.");
        _containingText.TextChanged += (_, _) => UpdateRegexAvailability();
        _containingText.EnabledChanged += (_, _) => UpdateRegexAvailability();
        UpdateRegexAvailability();
        options.Controls.AddRange([_subfolders, _matchCase, _useRegex]);
        fields.Controls.Add(options, 1, 3);
        fields.SetColumnSpan(options, 2);
        main.Controls.Add(fields);

        var panes = new SplitContainer
        {
            Name = "searchResultsSplit", Dock = DockStyle.Fill, Orientation = Orientation.Vertical,
            Size = new Size(1080, 430), SplitterDistance = 570, Panel1MinSize = 200, Panel2MinSize = 200,
        };
        _files = new DataGridView
        {
            Name = "searchFiles", Dock = DockStyle.Fill, VirtualMode = true, EditMode = DataGridViewEditMode.EditProgrammatically,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            RowHeadersVisible = false, MultiSelect = true, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None, EnableHeadersVisualStyles = false,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
            BorderStyle = BorderStyle.FixedSingle,
        };
        _files.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "File name",
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 40, SortMode = DataGridViewColumnSortMode.NotSortable });
        _files.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Folder location", ReadOnly = true,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 60, SortMode = DataGridViewColumnSortMode.NotSortable });
        _files.CellValueNeeded += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.RowIndex < _results.Count)
                e.Value = e.ColumnIndex == 0 ? _results[e.RowIndex].Name : _results[e.RowIndex].Folder;
        };
        _files.SelectionChanged += (_, _) => _hitsDirty = true;
        _files.CellValidating += (_, e) =>
        {
            if (!_files.IsCurrentCellInEditMode || e.ColumnIndex != 0) return;
            string name = Convert.ToString(e.FormattedValue) ?? "";
            if (string.IsNullOrWhiteSpace(name) || name is "." or ".."
                || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            { e.Cancel = true; ShowError("Enter a valid file name, or press Escape to cancel the rename."); }
        };
        _files.CellValuePushed += async (_, e) =>
        {
            if (e.ColumnIndex == 0 && e.RowIndex >= 0 && e.RowIndex < _results.Count)
                await RenameResultAsync(e.RowIndex, Convert.ToString(e.Value) ?? "");
        };
        _files.CellEndEdit += (_, e) => { if (e.RowIndex >= 0) _files.Rows[e.RowIndex].Cells[0].ReadOnly = true; };
        _files.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) OpenResult(e.RowIndex); };
        _files.CellMouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Right || e.RowIndex < 0) return;
            if (!_files.Rows[e.RowIndex].Selected)
            {
                _files.ClearSelection();
                _files.CurrentCell = _files.Rows[e.RowIndex].Cells[0];
                _files.Rows[e.RowIndex].Selected = true;
            }
        };
        _files.CellMouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Right && e.RowIndex >= 0)
                ShowResultContextMenu(_files.PointToClient(Cursor.Position));
        };
        _files.KeyDown += async (_, e) =>
        {
            if (_files.IsCurrentCellInEditMode) return;
            if (e.KeyData == Keys.Space && _settings.SelectedFileViewer != FileViewerMode.Disabled)
            {
                e.Handled = e.SuppressKeyPress = true;
                await PreviewSelectedResultAsync();
                return;
            }
            if (e.KeyCode == Keys.F2 && e.Modifiers == Keys.None)
            { BeginRename(); e.Handled = e.SuppressKeyPress = true; return; }
            if (e.KeyCode == Keys.Enter && e.Modifiers == Keys.None && _files.CurrentCell is { } cell)
            { OpenResult(cell.RowIndex); e.Handled = e.SuppressKeyPress = true; }
            else if (e.KeyData is (Keys.Shift | Keys.F10) or Keys.Apps)
            {
                Point location = _files.CurrentCell is { } current
                    ? _files.GetCellDisplayRectangle(0, current.RowIndex, true).Location : new Point(10, 10);
                ShowResultContextMenu(location);
                e.Handled = e.SuppressKeyPress = true;
            }
        };
        panes.Panel1.Controls.Add(_files);
        var details = CreateTabs("searchDetails");
        var summary = new TabPage("Summary") { AutoScroll = true, Padding = new Padding(8) };
        var hits = new TabPage("Hits") { Padding = new Padding(8) };
        details.TabPages.AddRange([summary, hits]);
        _hits = new RichTextBox
        {
            Name = "searchHits", Dock = DockStyle.Fill, ReadOnly = true,
            ScrollBars = RichTextBoxScrollBars.Both, WordWrap = false,
            BorderStyle = BorderStyle.FixedSingle, DetectUrls = false,
        };
        ShowHitMessage("Select a result to see its hits.");
        var hitLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        hitLayout.ColumnStyles.Add(new(SizeType.Percent, 100));
        hitLayout.RowStyles.Add(new(SizeType.Percent, 100));
        hitLayout.RowStyles.Add(new(SizeType.AutoSize));
        var hitNavigation = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
        _previousHits = CreateButton("searchPreviousHits", "Previous");
        _nextHits = CreateButton("searchNextHits", "Next");
        _previousHits.Enabled = _nextHits.Enabled = false;
        _hitPageLabel = new Label { AutoSize = true, Anchor = AnchorStyles.Left, Text = "No selection", Margin = new Padding(10) };
        _previousHits.Click += async (_, _) => await MoveHitsPageAsync(-1);
        _nextHits.Click += async (_, _) => await MoveHitsPageAsync(1);
        hitNavigation.Controls.AddRange([_previousHits, _nextHits, _hitPageLabel]);
        hitLayout.Controls.Add(_hits, 0, 0);
        hitLayout.Controls.Add(hitNavigation, 0, 1);
        hits.Controls.Add(hitLayout);
        var summaryLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 8, MinimumSize = new Size(0, 300),
        };
        summaryLayout.ColumnStyles.Add(new(SizeType.AutoSize));
        summaryLayout.ColumnStyles.Add(new(SizeType.Percent, 100));
        string[] metrics = ["Found", "Text", "Searched", "Pending", "Checked", "Status", "Completed"];
        for (int row = 0; row < metrics.Length; row++)
        {
            string metric = metrics[row];
            summaryLayout.RowStyles.Add(new(SizeType.AutoSize));
            summaryLayout.Controls.Add(new Label { AutoSize = true, Text = metric,
                Anchor = AnchorStyles.Left, Margin = new Padding(0, 4, 12, 4) }, 0, row);
            var value = new Label { Name = "searchSummary" + metric, AutoSize = true,
                Dock = DockStyle.Fill, Text = "—", Margin = new Padding(0, 4, 0, 4) };
            _summary[metric] = value;
            summaryLayout.Controls.Add(value, 1, row);
        }
        summaryLayout.RowStyles.Add(new(SizeType.Percent, 100));
        _messages = CreateReadOnlyText("searchMessages");
        _messages.Text = "Ready. Content search supports text files; see Search syntax for examples.";
        summaryLayout.Controls.Add(_messages, 0, 7);
        summaryLayout.SetColumnSpan(_messages, 2);
        summary.Controls.Add(summaryLayout);
        panes.Panel2.Controls.Add(details);
        layout.Controls.Add(panes, 0, 2);

        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4,
            Padding = new Padding(0, 8, 0, 0) };
        footer.ColumnStyles.Add(new(SizeType.Percent, 100));
        for (int i = 0; i < 3; i++) footer.ColumnStyles.Add(new(SizeType.AutoSize));
        _status = new Label { Name = "searchStatus", Text = "Ready", AutoSize = true,
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        _start = CreateButton("searchStart", "Start");
        _stop = CreateButton("searchStop", "Stop");
        _stop.Enabled = false;
        var close = CreateButton("searchClose", "Close");
        close.Click += (_, _) => Close();
        _start.Click += async (_, _) => await StartOrToggleAsync();
        _stop.Click += (_, _) => StopSearch();
        footer.Controls.Add(_status, 0, 0);
        footer.Controls.Add(_start, 1, 0);
        footer.Controls.Add(_stop, 2, 0);
        footer.Controls.Add(close, 3, 0);
        layout.Controls.Add(footer, 0, 3);
        Controls.Add(layout);
        AcceptButton = _start;
        CancelButton = close;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ApplyTheme();
        UpdateGridMetrics();
        _timer.Tick += (_, _) => { DrainUpdates(); UpdateClock(); if (_hitsDirty) ShowHits(); };
        Shown += (_, _) =>
        {
            ThemeManager.ApplyNativeWindow(Handle);
            UpdateGridMetrics();
            _fileName.Focus();
            _fileName.Select(_fileName.Text.Length, 0);
            _containingText.Select(_containingText.Text.Length, 0);
            _lookIn.Select(_lookIn.Text.Length, 0);
            _timer.Start();
        };
        FormClosing += (_, _) => { _cancellation?.Cancel(); _pause.Resume(); };
        ResumeLayout(true);

        if (_settings.SearchDialogPosition is not null)
        {
            StartPosition = FormStartPosition.Manual;
            // Create the window on the saved monitor so WinForms initializes
            // its controls at that monitor's DPI before restoring the offset.
            if (FindSavedScreen() is { } screen) Location = screen.WorkingArea.Location;
        }

        void AddField(int row, string label, ComboBox field)
        {
            fields.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 6, 12, 6), TabIndex = row * 2 }, 0, row);
            field.TabIndex = row * 2 + 1;
            fields.Controls.Add(field, 1, row);
            if (row != 2) fields.SetColumnSpan(field, 2);
        }
    }

    private Screen? FindSavedScreen() => Screen.AllScreens.FirstOrDefault(screen =>
        string.Equals(screen.DeviceName, _settings.SearchDialogPosition?.MonitorName,
            StringComparison.OrdinalIgnoreCase));

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        if (_settings.SearchDialogPosition is { } saved)
        {
            Screen? savedScreen = FindSavedScreen();
            Rectangle working = (savedScreen ?? Screen.FromControl(Owner ?? this)).WorkingArea;
            // Moving the handle first lets WinForms apply a different monitor's
            // DPI before we use DeviceDpi and the resulting window size.
            Location = working.Location;
            FitWorkingArea(working);
            if (savedScreen is not null)
                Location = saved.RestoreLocation(working, Size, DeviceDpi);
            else
            {
                Rectangle anchor = Owner?.Bounds ?? working;
                Location = new Point(anchor.Left + (anchor.Width - Width) / 2,
                    anchor.Top + (anchor.Height - Height) / 2);
                FitWorkingArea(working);
            }
        }
        else
            FitWorkingArea(Screen.FromControl(this).WorkingArea);
        _positionRestored = true;
    }

    private void FitWorkingArea(Rectangle working)
    {
        MinimumSize = new(Math.Min(MinimumSize.Width, working.Width), Math.Min(MinimumSize.Height, working.Height));
        Size = new(Math.Min(Width, working.Width), Math.Min(Height, working.Height));
        Location = new(Math.Clamp(Left, working.Left, working.Right - Width),
            Math.Clamp(Top, working.Top, working.Bottom - Height));
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel || !_positionRestored) return;
        Rectangle bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        Screen screen = Screen.FromRectangle(bounds);
        _settings.SearchDialogPosition = new SearchDialogPosition(screen.DeviceName,
            bounds.Left - screen.WorkingArea.Left, bounds.Top - screen.WorkingArea.Top, DeviceDpi);
        RememberCurrentInputs();
        _saveSettings();
    }

    private static TabControl CreateTabs(string name)
    {
        return new SearchTabs { Name = name, Dock = DockStyle.Fill };
    }

    // Native owner drawing covers individual tabs but leaves the unused strip
    // white in dark mode. Paint the entire tab surface while retaining native
    // tab selection, keyboard navigation and accessible page semantics.
    private sealed class SearchTabs : TabControl
    {
        private int _hovered = -1;
        internal SearchTabs()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            UpdateTabMetrics();
        }
        private void UpdateTabMetrics()
        {
            Padding = new Point(LogicalToDeviceUnits(14), LogicalToDeviceUnits(4));
            ItemSize = new Size(0, Font.Height + LogicalToDeviceUnits(16));
            Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(ThemeManager.Background);
            using var border = new Pen(ThemeManager.Border);
            Rectangle page = DisplayRectangle;
            page.Inflate(1, 1);
            e.Graphics.DrawRectangle(border, page);
            for (int index = 0; index < TabCount; index++)
            {
                Rectangle bounds = GetTabRect(index);
                bounds = new(bounds.X + 2, bounds.Y + 2, bounds.Width - 4, bounds.Height - 2);
                if (bounds.Width <= 0 || bounds.Height <= 0) continue;
                bool selected = index == SelectedIndex;
                Color fill = selected ? ThemeManager.ActiveTabBackground
                    : index == _hovered ? ThemeManager.Hover : ThemeManager.Surface;
                int radius = LogicalToDeviceUnits(7);
                SmoothingMode previous = e.Graphics.SmoothingMode;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using var outline = TabBar.TopRoundedRect(bounds, radius);
                using var background = new SolidBrush(fill);
                e.Graphics.FillPath(background, outline);
                if (selected)
                {
                    using var openBorder = TabBar.TopRoundedRectBorder(bounds, radius);
                    e.Graphics.DrawPath(border, openBorder);
                    using var accent = new SolidBrush(ThemeManager.Accent);
                    e.Graphics.FillRectangle(accent, bounds.X + radius, bounds.Y + LogicalToDeviceUnits(1),
                        bounds.Width - radius * 2, LogicalToDeviceUnits(3));
                }
                else e.Graphics.DrawPath(border, outline);
                e.Graphics.SmoothingMode = previous;
                Color text = selected ? ThemeManager.ActiveTabText : ThemeManager.Text;
                TextRenderer.DrawText(e.Graphics, TabPages[index].Text, Font, bounds,
                    text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                if (selected && Focused)
                    ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(bounds, -LogicalToDeviceUnits(5),
                        -LogicalToDeviceUnits(5)), text, fill);
            }
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int hovered = -1;
            for (int index = 0; index < TabCount; index++)
                if (GetTabRect(index).Contains(e.Location)) { hovered = index; break; }
            if (_hovered != hovered) { _hovered = hovered; Invalidate(); }
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = -1; Invalidate(); }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); UpdateTabMetrics(); }
        protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); UpdateTabMetrics(); }
        protected override void OnSelectedIndexChanged(EventArgs e) { base.OnSelectedIndexChanged(e); Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    }

    private static TextBox CreateReadOnlyText(string name) => new()
    {
        Name = name, Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
        ScrollBars = ScrollBars.Both, WordWrap = false, BorderStyle = BorderStyle.FixedSingle,
    };
    private static RoundedButton CreateButton(string name, string text) => new()
    {
        Name = name, Text = text, AutoSize = true, MinimumSize = new Size(100, 34),
        Anchor = AnchorStyles.Right, Margin = new Padding(8, 2, 0, 2), Padding = new Padding(10, 3, 10, 3),
    };
    private static ComboBox CreateHistory(string name, IEnumerable<string>? history, string initial)
    {
        var field = new ComboBox { Name = name, Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDown,
            MaxDropDownItems = 15, IntegralHeight = false, Margin = new Padding(0, 4, 0, 4), MaxLength = 8192 };
        field.Items.AddRange((history ?? []).Where(value => !string.IsNullOrWhiteSpace(value)).Take(30).Cast<object>().ToArray());
        field.Text = initial;
        field.DropDown += (_, _) =>
        {
            int width = field.Items.Cast<string>().Select(value => TextRenderer.MeasureText(value, field.Font).Width)
                .DefaultIfEmpty(field.Width).Max() + SystemInformation.VerticalScrollBarWidth + 20;
            field.DropDownWidth = Math.Max(field.Width, Math.Min(width, Screen.FromControl(field).WorkingArea.Width - 40));
        };
        return field;
    }

    private void Browse()
    {
        using var dialog = new FolderBrowserDialog { Description = "Add a folder to search", UseDescriptionForTitle = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        AddSearchFolder(dialog.SelectedPath);
    }

    internal void AddSearchFolder(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string selected = SearchFolders.Format([path]);
        string value = string.IsNullOrWhiteSpace(_lookIn.Text) ? selected : _lookIn.Text + ";" + selected;
        try { _lookIn.Text = SearchFolders.Format(SearchFolders.Normalize(value, _subfolders.Checked)); }
        catch (ArgumentException ex) { ShowError(ex.Message); }
    }

    internal async Task StartOrToggleAsync()
    {
        if (_cancellation is not null)
        {
            if (_cancellation.IsCancellationRequested) return;
            if (_pause.IsPaused) { _pause.Resume(); _start.Text = "Pause"; }
            else { _pause.Pause(); _start.Text = "Resume"; }
            UpdateClock();
            return;
        }
        FileSearchOptions options;
        try
        {
            options = new(SearchFolders.Normalize(_lookIn.Text, _subfolders.Checked), _subfolders.Checked,
                new FileNameSearchExpression(_fileName.Text), string.IsNullOrWhiteSpace(_containingText.Text)
                    ? null : new TextSearchExpression(_containingText.Text, _matchCase.Checked, _useRegex.Checked),
                _dates.GetRestrictions());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        { ShowError(ex.Message); return; }
        string originalFolders = _lookIn.Text;
        _lookIn.Text = SearchFolders.Format(options.Folders);
        RememberHistory();
        _contentSearch = options.Content is not null;
        _statistics = new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, "Searching", TimeSpan.Zero, null);
        _hitCancellation?.Cancel();
        ReleaseResults();
        _files.RowCount = 0;
        _messages.Clear();
        ShowHitMessage("Select a result to see its hits.");
        _updates.Clear();
        _pause.Resume();
        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        SetRunning(true);
        _elapsed.Restart();
        if (!string.Equals(originalFolders, _lookIn.Text, StringComparison.Ordinal))
            _messages.AppendText("Information: Look in paths normalized; duplicates and covered child folders removed.\r\n");
        try
        {
            _statistics = await _service.SearchAsync(options, _pause, new SearchProgress(_updates), cancellation.Token);
            if (!IsDisposed) DrainUpdates();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (!IsDisposed) _messages.AppendText("Information: Search stopped. Results are incomplete.\r\n");
            _statistics = _statistics with { Status = "Stopped", Pending = 0, Completed = DateTimeOffset.Now };
        }
        catch (Exception ex)
        {
            // This is the async UI boundary: keep the experimental search failure
            // local and report it without terminating the file manager.
            AppLog.Warn(ex, nameof(FileSearchDialog), "File search failed.");
            if (!IsDisposed) { DrainUpdates(); _messages.AppendText($"Error: Search failed — {ex.Message}\r\n"); }
            if (_statistics is not null) _statistics = _statistics with
                { Status = "Failed", Pending = 0, Completed = DateTimeOffset.Now };
        }
        finally
        {
            _elapsed.Stop();
            _statistics = _statistics with { Elapsed = _elapsed.Elapsed };
            _cancellation = null;
            _pause.Resume();
            if (!IsDisposed) { SetRunning(false); UpdateSummary(); UpdateClock(); }
            else ReleaseResults();
        }
    }

    internal void StopSearch()
    {
        if (_cancellation is null) return;
        _cancellation.Cancel();
        _pause.Resume();
        _start.Text = "Start";
        _start.Enabled = _stop.Enabled = false;
        _status.Text = "Stopping…";
    }

    private void UpdateRegexAvailability()
    {
        bool hasContent = !string.IsNullOrWhiteSpace(_containingText.Text);
        if (!hasContent) _useRegex.Checked = false;
        _useRegex.Enabled = hasContent && _containingText.Enabled;
    }

    private void SetRunning(bool running)
    {
        foreach (Control control in new Control[] { _fileName, _containingText, _lookIn, _browse, _subfolders, _matchCase, _dates })
            control.Enabled = !running;
        _start.Text = running ? "Pause" : "Start";
        _start.Enabled = true;
        _stop.Enabled = running;
        _status.ForeColor = ThemeManager.Text;
    }

    private void RememberHistory()
    {
        // Rebuilding a ComboBox's history can briefly clear its displayed text.
        // Preserve the option for the unchanged query across that refresh.
        bool useRegex = _useRegex.Checked;
        RememberCurrentInputs();
        _settings.SearchFileNameHistory = Remember(_fileName);
        _settings.SearchContentHistory = Remember(_containingText);
        _settings.SearchFolderHistory = Remember(_lookIn);
        _useRegex.Checked = useRegex && !string.IsNullOrWhiteSpace(_containingText.Text);
        _settings.SearchSubfolders = _subfolders.Checked;
        _settings.SearchMatchCase = _matchCase.Checked;
        _settings.SearchUseRegex = _useRegex.Checked;
        _saveSettings();
    }

    private void RememberCurrentInputs()
    {
        _settings.SearchLastFileName = _fileName.Text;
        _settings.SearchLastContainingText = _containingText.Text;
    }
    private static List<string> Remember(ComboBox field)
    {
        string current = field.Text;
        List<string> values = field.Items.Cast<string>().Prepend(current)
            .Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.Ordinal).Take(30).ToList();
        field.Items.Clear();
        field.Items.AddRange(values.Cast<object>().ToArray());
        field.Text = current;
        return values;
    }

    private sealed class SearchProgress(ConcurrentQueue<SearchUpdate> updates) : IProgress<SearchUpdate>
    {
        public void Report(SearchUpdate value) => updates.Enqueue(value);
    }

    private void DrainUpdates()
    {
        int previousCount = _results.Count;
        var messages = new StringBuilder();
        while (_updates.TryDequeue(out SearchUpdate? update))
        {
            _results.AddRange(update.Results);
            foreach (string message in update.Messages) messages.AppendLine(message);
            _statistics = update.Statistics;
        }
        if (messages.Length > 0) _messages.AppendText(messages.ToString());
        if (_results.Count != previousCount)
        {
            _files.RowCount = _results.Count;
            if (previousCount == 0) _files.ClearSelection();
        }
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        SearchStatistics? s = _statistics;
        _summary["Found"].Text = CountAndSize(s?.Found ?? 0, s?.FoundBytes ?? 0);
        _summary["Text"].Text = _contentSearch ? $"{s?.TextHits ?? 0:N0} hits" : "Not applicable";
        _summary["Searched"].Text = _contentSearch ? CountAndSize(s?.Searched ?? 0, s?.SearchedBytes ?? 0) : "Not applicable";
        _summary["Pending"].Text = $"{s?.Pending ?? 0:N0} files";
        _summary["Checked"].Text = CountAndSize(s?.Checked ?? 0, s?.CheckedBytes ?? 0);
        _summary["Completed"].Text = s?.Completed?.ToLocalTime().ToString("G") ?? "—";
    }

    private void UpdateClock()
    {
        string state = _cancellation?.IsCancellationRequested == true ? "Stopping"
            : _pause.IsPaused ? "Paused" : _cancellation is not null ? "Searching" : _statistics?.Status ?? "Ready";
        TimeSpan elapsed = _cancellation is not null ? _elapsed.Elapsed : _statistics?.Elapsed ?? _elapsed.Elapsed;
        string text = $"{state} · {elapsed:hh\\:mm\\:ss}";
        _summary["Status"].Text = text;
        if (_status.ForeColor != ThemeManager.Error) _status.Text = text;
    }
    private static string CountAndSize(long count, long size) => $"{count:N0} files · {FormatSize(size)}";
    private static string FormatSize(long size) => size >= 1000 * 1000 * 1000
        ? $"{size / (1000d * 1000 * 1000):N2} GB" : size >= 1000 * 1000
        ? $"{size / (1000d * 1000):N2} MB" : size >= 1000 ? $"{size / 1000d:N2} KB" : $"{size:N0} bytes";

    internal void SelectAllResults() { _files.SelectAll(); _hitsDirty = true; }
    private void SelectNoResults() => _files.ClearSelection();
    private int[] SelectedIndices() => _files.SelectedRows.Cast<DataGridViewRow>()
        .Select(row => row.Index).Where(index => index >= 0 && index < _results.Count).Order().ToArray();

    private void ShowHits()
    {
        _hitsDirty = false;
        CancellationTokenSource? previousCancellation = _hitCancellation;
        previousCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _hitCancellation = cancellation;
        FileSearchResult[] selected = SelectedIndices().Select(index => _results[index]).ToArray();
        _previousHits.Enabled = _nextHits.Enabled = false;
        _hitRenderTask = ResetHitsAsync(_hitRenderTask, previousCancellation, selected, _contentSearch, cancellation.Token);
    }

    private async Task ResetHitsAsync(Task previous, CancellationTokenSource? previousCancellation,
        FileSearchResult[] selected, bool contentSearch, CancellationToken cancellationToken)
    {
        await previous;
        previousCancellation?.Dispose();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_hitLines is not null) await _hitLines.DisposeAsync();
            _hitLines = EnumerateHitLinesAsync(selected, contentSearch, cancellationToken).GetAsyncEnumerator(cancellationToken);
            _hitPages.Clear();
            _hasMoreHitLines = await _hitLines.MoveNextAsync();
            await LoadHitsPageAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        { System.Diagnostics.Debug.WriteLine("Search hit selection changed."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { if (!IsDisposed) ShowHitMessage($"Could not read search hits: {ex.Message}"); }
        finally
        {
            if (IsDisposed && _hitLines is not null)
            {
                await _hitLines.DisposeAsync();
                _hitLines = null;
                _hitCancellation?.Dispose();
            }
        }
    }

    private static async IAsyncEnumerable<HitLine> EnumerateHitLinesAsync(FileSearchResult[] results,
        bool contentSearch, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (FileSearchResult result in results)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new(contentSearch ? result.Path : result.Name);
            if (contentSearch)
            {
                yield return new($"{result.HitCount:N0} hits");
                if (result.HitArchive is { } archive)
                {
                    await foreach (SearchHit hit in archive.ReadAsync(cancellationToken))
                        yield return FormatHitLine(hit);
                }
                else
                    foreach (SearchHit hit in result.Hits)
                        yield return FormatHitLine(hit);
            }
            yield return new("");
        }
    }

    private static HitLine FormatHitLine(SearchHit hit)
    {
        // Keep one displayed character per source character so the saved match
        // offsets survive tabs, line breaks and other control characters.
        static string SingleLine(string value) => string.Create(value.Length, value, static (span, source) =>
        {
            for (int i = 0; i < source.Length; i++) span[i] = char.IsControl(source[i]) ? ' ' : source[i];
        });

        string label = $"  Line {hit.Line:N0} [";
        string term = SingleLine(hit.Term);
        string prefix = $"{label}{term}]: ";
        string preview = SingleLine(hit.Preview);
        string text = prefix + preview;
        if (hit.MatchStart < 0 || hit.MatchStart > preview.Length) return new(text);
        if (hit.MatchLength == 0) return new(text, label.Length, term.Length);
        return new(text, prefix.Length + hit.MatchStart,
            Math.Min(hit.MatchLength, preview.Length - hit.MatchStart));
    }

    private async Task MoveHitsPageAsync(int direction)
    {
        if (!_hitRenderTask.IsCompleted || _hitCancellation is null) return;
        int next = _hitPage + direction;
        if (next < 0) return;
        if (next < _hitPages.Count) { DisplayHitsPage(next); return; }
        if (!_hasMoreHitLines) return;
        _previousHits.Enabled = _nextHits.Enabled = false;
        _hitRenderTask = LoadHitsPageAsync(_hitCancellation.Token);
        await _hitRenderTask;
    }

    private async Task LoadHitsPageAsync(CancellationToken cancellationToken)
    {
        try
        {
            var text = new StringBuilder();
            var highlights = new List<HitHighlight>();
            for (int line = 0; line < 200 && _hasMoreHitLines && _hitLines is not null; line++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                HitLine hit = _hitLines.Current;
                if (hit.MatchStart >= 0 && hit.MatchLength > 0)
                    highlights.Add(new(text.Length + hit.MatchStart, hit.MatchLength));
                // RichTextBox uses a single LF per displayed line.
                text.Append(hit.Text).Append('\n');
                _hasMoreHitLines = await _hitLines.MoveNextAsync();
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (IsDisposed) return;
            _hitPages.Add(new(text.Length == 0 ? "Select a result to see its hits." : text.ToString(),
                highlights.ToArray()));
            DisplayHitsPage(_hitPages.Count - 1);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        { System.Diagnostics.Debug.WriteLine("Search hit page loading cancelled."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { if (!IsDisposed) ShowHitMessage($"Could not read search hits: {ex.Message}"); }
    }

    private void DisplayHitsPage(int page)
    {
        _hitPage = page;
        HitPage content = _hitPages[page];
        _displayedHitHighlights = content.Highlights;
        _hits.Text = content.Text;
        ApplyHitHighlights();
        _hits.Select(0, 0);
        _hits.ScrollToCaret();
        _hitPageLabel.Text = $"Page {page + 1:N0}";
        _previousHits.Enabled = page > 0;
        _nextHits.Enabled = page + 1 < _hitPages.Count || _hasMoreHitLines;
    }

    private void ShowHitMessage(string message)
    {
        _displayedHitHighlights = [];
        _hits.Text = message;
        ApplyHitHighlights();
    }

    private void ApplyHitHighlights()
    {
        int selectionStart = _hits.SelectionStart;
        int selectionLength = _hits.SelectionLength;
        _hits.SelectAll();
        _hits.SelectionColor = ThemeManager.Text;
        _hits.SelectionBackColor = ThemeManager.Window;
        Color background = ThemeManager.IsDark ? Color.FromArgb(218, 176, 74) : Color.FromArgb(255, 235, 130);
        foreach (HitHighlight highlight in _displayedHitHighlights)
        {
            _hits.Select(highlight.Start, highlight.Length);
            _hits.SelectionBackColor = background;
            _hits.SelectionColor = Color.FromArgb(25, 25, 25);
        }
        _hits.Select(selectionStart, selectionLength);
    }

    private void ReleaseResults()
    {
        foreach (FileSearchResult result in _results) result.HitArchive?.Dispose();
        _results.Clear();
        while (_updates.TryDequeue(out SearchUpdate? update))
            foreach (FileSearchResult result in update.Results) result.HitArchive?.Dispose();
    }

    private void ShowResultContextMenu(Point location)
    {
        string[] paths = SelectedIndices().Select(index => _results[index].Path).ToArray();
        if (paths.Length > 0) _showContextMenu(paths, _files, location, BeginRename);
    }

    private void BeginRename()
    {
        int[] selected = SelectedIndices();
        if (selected.Length != 1) return;
        int index = selected[0];
        DataGridViewCell cell = _files.Rows[index].Cells[0];
        cell.ReadOnly = false;
        _files.CurrentCell = cell;
        _files.Focus();
        if (_files.BeginEdit(selectAll: false) && _files.EditingControl is TextBox editor)
            editor.Select(0, ManagedDetailsListView.GetInitialRenameSelectionLength(
                _results[index].Name, isDirectory: false, fileExtensionsVisible: true));
    }

    internal async Task RenameResultAsync(int index, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (index < 0 || index >= _results.Count) return;
        FileSearchResult result = _results[index];
        try
        {
            if (string.IsNullOrWhiteSpace(name) || name is "." or ".."
                || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Enter a valid file name.");
            string destination = Path.Combine(result.Folder, name);
            if (result.Path.Equals(destination, StringComparison.Ordinal)) return;
            await Task.Run(() => File.Move(result.Path, destination));
            DirectorySnapshotCache.Invalidate(result.Folder);
            if (IsDisposed || index >= _results.Count || !ReferenceEquals(_results[index], result)) return;
            _results[index] = result with { Path = destination };
            _files.InvalidateRow(index);
            _hitsDirty = true;
            _status.ForeColor = ThemeManager.Text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or System.Security.SecurityException)
        { if (!IsDisposed) ShowError($"Could not rename {result.Name}: {ex.Message}"); }
    }
    private void OpenResult(int index)
    {
        if (index < 0 || index >= _results.Count) return;
        try { _openFile(_results[index].Path); }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
        { ShowError($"Could not open {_results[index].Name}: {ex.Message}"); }
    }

    private async Task PreviewSelectedResultAsync()
    {
        if (_quickLookPending) return;
        int index = _files.CurrentRow is { Selected: true } row
            ? row.Index : SelectedIndices().FirstOrDefault(-1);
        if (index < 0 || index >= _results.Count) return;
        string path = _results[index].Path;
        _quickLookPending = true;
        try
        {
            QuickLookFailure? failure = await _previewFile(path);
            if (!IsDisposed && failure is { } unavailable)
                ShowError(unavailable switch
                {
                    QuickLookFailure.NotInstalled => "QuickLook could not be found. If it is installed, start QuickLook and press Space again.",
                    QuickLookFailure.NotRunning => "Start QuickLook, then press Space again.",
                    _ => "Could not communicate with QuickLook. Ensure it is running, then press Space again.",
                });
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Warn(ex, nameof(PreviewSelectedResultAsync), "File preview failed.");
            if (!IsDisposed) ShowError($"Could not preview {Path.GetFileName(path)}: {ex.Message}");
        }
        finally { _quickLookPending = false; }
    }
    private void ShowError(string message) { _status.ForeColor = ThemeManager.Error; _status.Text = message; }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.F)) { _criteria.SelectedIndex = 0; _fileName.Focus(); return true; }
        if (keyData == (Keys.Control | Keys.A) && _files.ContainsFocus) { SelectAllResults(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        UpdateGridMetrics();
        if (_positionRestored)
            BeginInvoke(() =>
            {
                if (!IsDisposed && WindowState == FormWindowState.Normal)
                    FitWorkingArea(Screen.FromControl(this).WorkingArea);
            });
    }
    private void UpdateGridMetrics()
    {
        int rowHeight = _files.Font.Height + (int)Math.Round(12f * DeviceDpi / 96f);
        _files.RowTemplate.Height = rowHeight;
        _files.ColumnHeadersHeight = rowHeight + (int)Math.Round(4f * DeviceDpi / 96f);
        _files.RowHeightInfoNeeded -= OnRowHeightNeeded;
        _files.RowHeightInfoNeeded += OnRowHeightNeeded;
        if (_files.RowCount > 0) _files.UpdateRowHeightInfo(0, updateToEnd: true);
    }
    private void OnRowHeightNeeded(object? sender, DataGridViewRowHeightInfoNeededEventArgs e) =>
        e.Height = _files.RowTemplate.Height;
    internal void ApplyTheme()
    {
        _filePreviewController.ApplyTheme();
        ThemeManager.ApplyTo(this);
        ApplyHitHighlights();
        if (IsHandleCreated) ThemeManager.ApplyNativeWindow(Handle);
        _files.BackgroundColor = ThemeManager.Window;
        _files.GridColor = ThemeManager.Border;
        _files.DefaultCellStyle.BackColor = ThemeManager.Window;
        _files.DefaultCellStyle.ForeColor = ThemeManager.Text;
        _files.DefaultCellStyle.SelectionBackColor = ThemeManager.ActiveSelection;
        _files.DefaultCellStyle.SelectionForeColor = ThemeManager.ActiveSelectionText;
        _files.ColumnHeadersDefaultCellStyle.BackColor = ThemeManager.Surface;
        _files.ColumnHeadersDefaultCellStyle.ForeColor = ThemeManager.Text;
        _files.ColumnHeadersDefaultCellStyle.SelectionBackColor = ThemeManager.Surface;
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _filePreviewController.Dispose();
            _timer.Dispose();
            _toolTip.Dispose();
            _cancellation?.Cancel();
            _hitCancellation?.Cancel();
            _pause.Resume();
            if (_cancellation is null) ReleaseResults();
            _ = CloseHitReaderAsync();
        }
        base.Dispose(disposing);
    }

    private async Task CloseHitReaderAsync()
    {
        await _hitRenderTask;
        if (_hitLines is not null) { await _hitLines.DisposeAsync(); _hitLines = null; }
        _hitCancellation?.Dispose();
        _hitCancellation = null;
    }
}
