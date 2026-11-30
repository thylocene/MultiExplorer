using System.Drawing.Drawing2D;

namespace MultiExplorer;

internal sealed partial class BreadcrumbFolderPopup : Form
{
    private readonly string _parentPath;
    private readonly IBreadcrumbFolderSource _source;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly LatestProgress _progress = new();
    private CancellationTokenSource? _filterCancellation;
    private BreadcrumbFolder[] _folders = [];
    private BreadcrumbFolder[] _visibleFolders = [];
    private string _appliedFilter = string.Empty;
    private string? _pressedFolderPath;
    private string? _loadError;
    private long _filterVersion;
    private bool _loading = true;
    private bool _filtering;
    private bool _applyingBatch;
    private bool _closing;
    private Control? _anchor;
    private Point _anchorPoint;

    internal event EventHandler<string>? FolderChosen;

    internal BreadcrumbFolderPopup(string parentPath, IBreadcrumbFolderSource source, string? displayName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parentPath);
        ArgumentNullException.ThrowIfNull(source);
        _parentPath = parentPath;
        _source = source;
        InitializeComponent();
        lblParent.Text = displayName ?? Path.TrimEndingDirectorySeparator(parentPath);
        tipContext.SetToolTip(lblParent, displayName ?? parentPath);
        _appearanceReady = true;
        UpdateAppearanceMetrics();
    }

    internal void ShowBelow(Control anchor, Point point)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        _anchor = anchor;
        _anchorPoint = point;
        Show(anchor.FindForm());
    }

    internal void ApplyTheme()
    {
        if (InvokeRequired) { BeginInvoke(new Action(ApplyTheme)); return; }
        ThemeManager.ApplyTo(this);
        BackColor = pnlLayout.BackColor = pnlFooter.BackColor = lvwFolders.BackColor
            = lblParent.BackColor = lblHint.BackColor = lblFilter.BackColor
            = lblStatus.BackColor = ThemeManager.Surface;
        pnlSearch.BackColor = pnlSearchIcon.BackColor = txtFilter.BackColor = btnClear.BackColor = ThemeManager.Window;
        lblParent.ForeColor = lblHint.ForeColor = btnClear.ForeColor = ThemeManager.MutedText;
        UpdateStatus();
        Invalidate(true);
    }

    private async void BreadcrumbFolderPopup_Shown(object? sender, EventArgs e)
    {
        try
        {
            ApplyTheme();
            PlaceWithinWorkingArea();
            txtFilter.Focus();
            tmrFolderUpdates.Start();
            try
            {
                await _source.LoadAsync(_parentPath, _progress, _lifetime.Token);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Debug(ex, nameof(BreadcrumbFolderPopup),
                    $"Could not finish loading subfolders of \"{_parentPath}\".");
                _loadError = ex is UnauthorizedAccessException
                    ? "Access to this folder was denied."
                    : "Couldn’t finish loading folders. Check the folder or connection.";
            }
            if (_closing) return;
            tmrFolderUpdates.Stop();
            _loading = false;
            if (_progress.TakeLatest() is { } batch) _folders = batch.Folders;
            await ApplyFilterAsync(debounce: false);
        }
        catch (OperationCanceledException) when (_closing) { return; }
        catch (Exception ex) { ReportFailure(ex); }
    }

    private async void tmrFolderUpdates_Tick(object? sender, EventArgs e)
    {
        if (_closing || _applyingBatch) return;
        try
        {
            _applyingBatch = true;
            if (_progress.TakeLatest() is not { } batch) return;
            _folders = batch.Folders;
            await ApplyFilterAsync(debounce: false);
        }
        catch (Exception ex) { ReportFailure(ex); }
        finally { _applyingBatch = false; }
    }

    private async void txtFilter_TextChanged(object? sender, EventArgs e)
    {
        try
        {
            _pressedFolderPath = null;
            btnClear.Visible = txtFilter.Text.Length > 0;
            await ApplyFilterAsync(debounce: true);
        }
        catch (Exception ex) { ReportFailure(ex); }
    }

    private async Task ApplyFilterAsync(bool debounce)
    {
        if (_closing) return;
        _hoveredFolderIndex = -1;
        long version = ++_filterVersion;
        _filterCancellation?.Cancel();
        string query = txtFilter.Text.Trim();
        BreadcrumbFolder[] folders = _folders;
        if (query.Length == 0)
        {
            _filterCancellation = null;
            SetVisibleFolders(folders, query);
            return;
        }

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _filterCancellation = cancellation;
        _filtering = true;
        UpdateStatus();
        try
        {
            if (debounce) await Task.Delay(120, cancellation.Token);
            BreadcrumbFolder[] matches = await Task.Run(() =>
            {
                var result = new List<BreadcrumbFolder>();
                foreach (BreadcrumbFolder folder in folders)
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (folder.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                        result.Add(folder);
                }
                return result.ToArray();
            }, cancellation.Token);
            if (!_closing && version == _filterVersion)
                SetVisibleFolders(matches, query);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return; }
        finally
        {
            if (ReferenceEquals(_filterCancellation, cancellation))
                _filterCancellation = null;
        }
    }

    private void SetVisibleFolders(BreadcrumbFolder[] folders, string query)
    {
        if (InvokeRequired)
        {
            BeginInvoke(new Action(() => SetVisibleFolders(folders, query)));
            return;
        }
        if (_closing) return;
        bool preservePosition = query == _appliedFilter;
        int selected = lvwFolders.SelectedIndices.Count > 0 ? lvwFolders.SelectedIndices[0] : -1;
        int top = lvwFolders.VirtualListSize > 0 ? lvwFolders.TopItem?.Index ?? -1 : -1;
        string? selectedPath = preservePosition && selected >= 0 && selected < _visibleFolders.Length
            ? _visibleFolders[selected].FullPath : null;
        string? topPath = preservePosition && top >= 0 && top < _visibleFolders.Length
            ? _visibleFolders[top].FullPath : null;
        lvwFolders.BeginUpdate();
        try
        {
            _visibleFolders = folders;
            _appliedFilter = query;
            lvwFolders.SelectedIndices.Clear();
            lvwFolders.VirtualListSize = folders.Length;
            int newSelected = selectedPath is null ? -1 : Array.FindIndex(folders,
                folder => string.Equals(folder.FullPath, selectedPath, StringComparison.OrdinalIgnoreCase));
            if (folders.Length > 0)
            {
                lvwFolders.SelectedIndices.Add(Math.Max(0, newSelected));
                lvwFolders.Items[Math.Max(0, newSelected)].Focused = true;
            }
            int newTop = topPath is null ? -1 : Array.FindIndex(folders,
                folder => string.Equals(folder.FullPath, topPath, StringComparison.OrdinalIgnoreCase));
            if (newTop >= 0) lvwFolders.TopItem = lvwFolders.Items[newTop];
        }
        finally { lvwFolders.EndUpdate(); }
        UpdateFolderColumnWidth();
        _filtering = false;
        lvwFolders.Invalidate();
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        lblStatus.ForeColor = _loadError is null ? ThemeManager.MutedText : ThemeManager.Error;
        lblHint.Text = btnClear.Focused ? "Enter to clear" : "Enter to open";
        lblHint.Visible = _loadError is null && (btnClear.Focused || _visibleFolders.Length > 0) && !_filtering;
        lblStatus.Text = _loadError ?? (_filtering ? "Filtering folders…"
            : _loading ? $"Loading folders… {_folders.Length:N0} found"
            : _folders.Length == 0 ? "No subfolders"
            : _visibleFolders.Length == 0 ? "No matching folders"
            : _visibleFolders.Length == _folders.Length ? $"{_folders.Length:N0} folders"
            : $"{_visibleFolders.Length:N0} of {_folders.Length:N0} folders");
    }

    private void lvwFolders_RetrieveVirtualItem(object? sender, RetrieveVirtualItemEventArgs e)
    {
        BreadcrumbFolder? folder = e.ItemIndex >= 0 && e.ItemIndex < _visibleFolders.Length
            ? _visibleFolders[e.ItemIndex] : null;
        e.Item = new ListViewItem(folder?.Name ?? string.Empty)
        {
            ImageIndex = 0,
            ToolTipText = folder?.FullPath ?? string.Empty,
        };
    }

    private void lvwFolders_SearchForVirtualItem(object? sender, SearchForVirtualItemEventArgs e)
    {
        string? text = e.Text;
        if (!e.IsTextSearch || string.IsNullOrEmpty(text) || _visibleFolders.Length == 0) return;
        for (int offset = 0; offset < _visibleFolders.Length; offset++)
        {
            int index = (Math.Max(0, e.StartIndex) + offset) % _visibleFolders.Length;
            if (!_visibleFolders[index].Name.StartsWith(text, StringComparison.OrdinalIgnoreCase)) continue;
            e.Index = index;
            return;
        }
    }

    private void lvwFolders_ClientSizeChanged(object? sender, EventArgs e) => UpdateFolderColumnWidth();

    private void UpdateFolderColumnWidth() =>
        colFolder.Width = Math.Max(1, lvwFolders.ClientSize.Width
            - SystemInformation.VerticalScrollBarWidth - LogicalToDeviceUnits(6));

    private void lvwFolders_MouseDown(object? sender, MouseEventArgs e)
    {
        _pressedFolderPath = null;
        if (e.Button != MouseButtons.Left || _closing || _filtering) return;
        if (lvwFolders.GetItemAt(e.X, e.Y) is { } item
            && item.Index >= 0 && item.Index < _visibleFolders.Length)
            _pressedFolderPath = _visibleFolders[item.Index].FullPath;
    }

    private void lvwFolders_MouseClick(object? sender, MouseEventArgs e)
    {
        string? path = _pressedFolderPath;
        _pressedFolderPath = null;
        if (e.Button != MouseButtons.Left || _closing || _filtering || path is null) return;
        // Sorted progress can insert a row between mouse-down and mouse-up.
        // Commit the folder that was pressed, rather than hit-testing a new row.
        CommitFolder(path);
    }

    private void ChooseFolder(int index)
    {
        if (_closing || _filtering || index < 0 || index >= _visibleFolders.Length) return;
        CommitFolder(_visibleFolders[index].FullPath);
    }

    private void CommitFolder(string path)
    {
        Close();
        FolderChosen?.Invoke(this, path);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { Close(); return true; }
        if (keyData == Keys.Enter)
        {
            if (btnClear.Focused)
                btnClear.PerformClick();
            else if (lvwFolders.SelectedIndices.Count > 0)
                ChooseFolder(lvwFolders.SelectedIndices[0]);
            return true;
        }
        if (txtFilter.Focused && keyData is Keys.Down or Keys.Up)
        {
            lvwFolders.Focus();
            if (lvwFolders.SelectedIndices.Count > 0)
                lvwFolders.EnsureVisible(lvwFolders.SelectedIndices[0]);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void BreadcrumbFolderPopup_Deactivate(object? sender, EventArgs e) => Close();
    private void BreadcrumbFolderPopup_FormClosed(object? sender, FormClosedEventArgs e) => CancelOperations();

    private void CancelOperations()
    {
        if (_closing) return;
        _closing = true;
        tmrFolderUpdates.Stop();
        _filterCancellation?.Cancel();
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private void ReportFailure(Exception exception)
    {
        AppLog.Warn(exception, nameof(BreadcrumbFolderPopup),
            $"Could not display subfolders of \"{_parentPath}\".");
        if (_closing) return;
        tmrFolderUpdates.Stop();
        _loading = _filtering = false;
        _loadError = "Couldn’t load folders.";
        UpdateStatus();
    }

    private void PlaceWithinWorkingArea()
    {
        if (_anchor is null || _anchor.IsDisposed) return;
        Rectangle area = Screen.FromControl(_anchor).WorkingArea;
        Size = new(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
        Point point = _anchor.PointToScreen(_anchorPoint);
        if (point.Y + Height > area.Bottom)
            point.Y = _anchor.PointToScreen(Point.Empty).Y - Height;
        Location = new(Math.Clamp(point.X, area.Left, Math.Max(area.Left, area.Right - Width)),
            Math.Clamp(point.Y, area.Top, Math.Max(area.Top, area.Bottom - Height)));
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        PopupVisuals.DisableNonClientShadow(Handle);
        UpdatePopupRegion();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        UpdatePopupRegion();
    }

    private void UpdatePopupRegion()
    {
        if (!IsHandleCreated || Width <= 0 || Height <= 0) return;
        using GraphicsPath path = PopupVisuals.CreateBottomRoundedPath(ClientRectangle,
            LogicalToDeviceUnits(PopupVisuals.CornerRadiusLogical));
        Region? previous = Region;
        Region = new Region(path);
        previous?.Dispose();
        pnlLayout.Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        DrawPopupOutline(e.Graphics);
    }

    private void pnlLayout_Paint(object? sender, PaintEventArgs e)
    {
        GraphicsState state = e.Graphics.Save();
        try
        {
            // The docked panel covers the rounded corners inside the form's
            // rectangular padding. Paint that part of the same outline here.
            e.Graphics.TranslateTransform(-pnlLayout.Left, -pnlLayout.Top);
            DrawPopupOutline(e.Graphics);
        }
        finally { e.Graphics.Restore(state); }
    }

    private void DrawPopupOutline(Graphics graphics)
    {
        using GraphicsPath path = PopupVisuals.CreateBottomRoundedPath(
            new RectangleF(0.5f, 0.5f, Width - 1F, Height - 1F),
            LogicalToDeviceUnits(PopupVisuals.CornerRadiusLogical));
        using var pen = new Pen(ThemeManager.Border);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.DrawPath(pen, path);
    }

    private sealed class LatestProgress : IProgress<BreadcrumbFolderBatch>
    {
        private BreadcrumbFolderBatch? _latest;
        public void Report(BreadcrumbFolderBatch value) => Interlocked.Exchange(ref _latest, value);
        internal BreadcrumbFolderBatch? TakeLatest() => Interlocked.Exchange(ref _latest, null);
    }
}
