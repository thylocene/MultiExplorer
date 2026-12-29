using System.Diagnostics;

namespace MultiExplorer;

internal sealed partial class ArchiveBrowserControl : UserControl
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ListViewScrollBar _scrollBar;
    private readonly ArchivePasswordSession _passwords;
    private CancellationTokenSource? _operation;
    private ArchiveCatalog? _catalog;
    private ArchiveItem[] _rows = [];
    private string _folder = string.Empty;
    private readonly List<string> _temporaryFolders = [];
    private int _sortColumn;
    private bool _descending;
    private int _columnsDpi = 96;
    private bool _disposed;
    private bool _selectionUiRefreshPending;

    internal string ArchivePath { get; }
    internal string DisplayPath => ArchivePath + (_folder.Length == 0 ? string.Empty : "\\" + _folder.Replace('/', '\\'));
    internal int ItemCount => _rows.Length;
    internal int SelectionCount => lvEntries.SelectedIndices.Count;
    internal bool IsBusy => _catalog is null || _operation is not null;
    internal event EventHandler? CloseRequested;
    internal event EventHandler? StateChanged;

    internal ArchiveBrowserControl(string archivePath, Func<int, string, DialogResult>? confirmDropOverwrite = null,
        Func<IProgress<ArchiveDropUpdate>>? createExtractionUpdates = null)
    {
        ArchivePath = archivePath;
        _confirmDropOverwrite = confirmDropOverwrite;
        _createExtractionUpdates = createExtractionUpdates;
        InitializeComponent();
        _passwords = new ArchivePasswordSession(PromptForPassword);
        _scrollBar = new ListViewScrollBar(lvEntries);
        ApplyTheme();
    }

    internal async Task LoadArchiveAsync()
    {
        StartOperation();
        CancellationTokenSource operation = _operation!;
        prgReading.Value = 0;
        prgReading.Style = ProgressBarStyle.Marquee;
        prgReading.Visible = true;
        var progress = new CoalescingUiProgress<ArchiveLoadingProgress>(this, update =>
        {
            if (!ReferenceEquals(_operation, operation) || operation.IsCancellationRequested) return;
            lblStatus.Text = update.Percentage is { } percentage
                ? $"Reading archive: {percentage}% — {update.EntriesRead:N0} entries"
                : $"Reading archive: {update.EntriesRead:N0} entries";
            if (update.CurrentItem is { } item) lblStatus.Text += Environment.NewLine + item;
            prgReading.Style = update.Percentage.HasValue ? ProgressBarStyle.Continuous : ProgressBarStyle.Marquee;
            prgReading.Value = Math.Clamp(update.Percentage ?? 0, 0, 100);
        });
        try
        {
            ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(ArchivePath, operation.Token, _passwords, progress);
            if (IsDisposed || Disposing) return;
            _catalog = catalog;
            ShowFolder(string.Empty);
        }
        finally
        {
            if (!IsDisposed && !Disposing) prgReading.Visible = false;
            FinishOperation();
        }
    }

    private string? PromptForPassword(ArchivePasswordException exception)
    {
        if (IsDisposed || Disposing) return null;
        if (InvokeRequired) return (string?)Invoke(() => PromptForPassword(exception));
        using var dialog = new ArchivePasswordDialog(ArchivePath, exception.PasswordRejected);
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.Password : null;
    }

    internal void ApplyTheme()
    {
        ThemeManager.ApplyTo(this);
        ThemeManager.ApplyToolStrip(cmsEntries);
        lvEntries.BackColor = ThemeManager.Window;
        lvEntries.ForeColor = ThemeManager.Text;
        lvEntries.Invalidate();
    }

    internal void FocusList() => lvEntries.Focus();

    internal void SetInputFocus(bool hasInputFocus) => lvEntries.SetInputFocus(hasInputFocus);

    internal bool TryNavigateDisplayPath(string path)
    {
        if (IsBusy) return false;
        string trimmed = path.TrimEnd('\\', '/');
        if (string.Equals(trimmed, ArchivePath, StringComparison.OrdinalIgnoreCase))
        {
            ShowFolder(string.Empty);
            return true;
        }
        if (!trimmed.StartsWith(ArchivePath + "\\", StringComparison.OrdinalIgnoreCase)) return false;
        string folder = trimmed[(ArchivePath.Length + 1)..].Replace('\\', '/');
        if (!_catalog!.ContainsFolder(folder)) return false;
        ShowFolder(folder);
        return true;
    }

    internal void GoUp()
    {
        if (IsBusy) return;
        if (_folder.Length == 0) CloseRequested?.Invoke(this, EventArgs.Empty);
        else ShowFolder(ArchiveCatalog.Parent(_folder));
    }

    private void ShowFolder(string folder)
    {
        _folder = folder;
        _rows = _catalog!.GetChildren(folder).ToArray();
        SortRows();
        lblPath.Text = ArchiveCatalog.GetFormatName(ArchivePath) + " archive — " + DisplayPath;
        lblStatus.Text = $"{_rows.Length:N0} items · Read-only archive";
        UpdateActions();
        FocusList();
    }

    private void SortRows()
    {
        lvEntries.SelectedIndices.Clear();
        Array.Sort(_rows, (left, right) =>
        {
            int folderOrder = right.IsDirectory.CompareTo(left.IsDirectory);
            if (folderOrder != 0) return folderOrder;
            int result = _sortColumn switch
            {
                1 => left.Length.CompareTo(right.Length),
                2 => string.Compare(Path.GetExtension(left.Name), Path.GetExtension(right.Name), StringComparison.OrdinalIgnoreCase),
                3 => left.Modified.CompareTo(right.Modified),
                _ => string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase),
            };
            return _descending ? -result : result;
        });
        lvEntries.VirtualListSize = _rows.Length;
        lvEntries.SetSortState(_sortColumn, !_descending);
        lvEntries.Invalidate(true);
    }

    private void UpdateActions()
    {
        btnUp.Enabled = !IsBusy;
        btnExtractSelected.Enabled = miExtractSelected.Enabled = !IsBusy && SelectionCount > 0;
        btnExtractAll.Enabled = miExtractAll.Enabled = !IsBusy;
        miOpen.Enabled = !IsBusy && SelectionCount == 1;
        btnCancel.Visible = _operation is not null;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void ChangeSelection(CommandBar.Cmd command)
    {
        if (IsBusy) return;
        lvEntries.BeginUpdate();
        try
        {
            for (int index = 0; index < _rows.Length; index++)
                lvEntries.Items[index].Selected = command switch
                {
                    CommandBar.Cmd.SelectAll => true,
                    CommandBar.Cmd.InvertSelection => !lvEntries.Items[index].Selected,
                    _ => false,
                };
        }
        finally { lvEntries.EndUpdate(); }
        UpdateActions();
    }

    internal void OpenSelection() => lvEntries_ItemActivate(this, EventArgs.Empty);

    private async void lvEntries_ItemActivate(object? sender, EventArgs e)
    {
        if (IsBusy || SelectionCount != 1) return;
        try
        {
            ArchiveItem item = _rows[lvEntries.SelectedIndices[0]];
            if (item.IsDirectory) { ShowFolder(item.Path); return; }
            string temporary = Path.Combine(Path.GetTempPath(), "MultiExplorer", "ArchivePreview", Guid.NewGuid().ToString("N"));
            _temporaryFolders.Add(temporary);
            StartOperation();
            lblStatus.Text = $"Opening {item.Name}…";
            await _catalog!.ExtractAsync(temporary, _folder, [item.Path], false, null, _operation!.Token, _passwords);
            if (IsDisposed || Disposing) return;
            using Process? process = Process.Start(FileLaunch.CreateStartInfo(Path.Combine(temporary, item.Name)));
            lblStatus.Text = "Opened a temporary copy. Use Extract to keep files or make changes.";
        }
        catch (OperationCanceledException) { SetStatus("Opening cancelled."); }
        catch (Exception ex) { ShowError("Unable to open the archive item", ex); }
        finally { FinishOperation(); }
    }

    private async void btnExtract_Click(object? sender, EventArgs e)
    {
        if (IsBusy) return;
        try
        {
            bool all = ReferenceEquals(sender, btnExtractAll) || ReferenceEquals(sender, miExtractAll);
            string[]? selected = all ? null : lvEntries.SelectedIndices.Cast<int>().Select(index => _rows[index].Path).ToArray();
            if (selected is { Length: 0 }) return;
            using var dialog = new ArchiveExtractDialog(Path.Combine(Path.GetDirectoryName(ArchivePath)!, Path.GetFileNameWithoutExtension(ArchivePath)));
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            await ExtractWithProgressAsync(dialog.Destination, all ? string.Empty : _folder,
                selected, dialog.Overwrite, _createExtractionUpdates?.Invoke());
        }
        catch (OperationCanceledException) { SetStatus("Extraction cancelled. Completed files have been kept."); }
        catch (Exception ex) { ShowError("Unable to extract the archive", ex); }
    }

    private void StartOperation()
    {
        _operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        UpdateActions();
    }

    private void FinishOperation()
    {
        _operation?.Dispose();
        _operation = null;
        if (!IsDisposed && !Disposing) UpdateActions();
    }

    private void SetStatus(string message)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired) { BeginInvoke(() => SetStatus(message)); return; }
        lblStatus.Text = message;
    }

    private void ShowError(string title, Exception exception)
    {
        AppLog.Error(exception, title);
        if (IsDisposed || Disposing) return;
        lblStatus.Text = title + ".";
        MessageBox.Show(this, exception.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    private void lvEntries_RetrieveVirtualItem(object? sender, RetrieveVirtualItemEventArgs e)
    {
        if ((uint)e.ItemIndex >= (uint)_rows.Length) { e.Item = new ListViewItem(); return; }
        ArchiveItem item = _rows[e.ItemIndex];
        e.Item = new ListViewItem([item.Name,
            item.IsDirectory ? string.Empty : $"{item.Length:N0} B",
            item.IsDirectory ? "Folder" : Path.GetExtension(item.Name).TrimStart('.').ToUpperInvariant() + " file",
            item.Modified == default ? string.Empty : item.Modified.LocalDateTime.ToString("g")]);
    }

    private void lvEntries_ColumnClick(object? sender, ColumnClickEventArgs e)
    {
        if (IsBusy || e.Column < 0 || e.Column >= lvEntries.Columns.Count) return;
        _descending = _sortColumn == e.Column && !_descending;
        _sortColumn = e.Column;
        SortRows();
        UpdateActions();
    }

    private void lvEntries_ItemSelectionChanged(object? sender, ListViewItemSelectionChangedEventArgs e)
        => QueueSelectionUiRefresh();

    private void lvEntries_VirtualItemsSelectionRangeChanged(object? sender, ListViewVirtualItemsSelectionRangeChangedEventArgs e)
        => QueueSelectionUiRefresh();

    private void QueueSelectionUiRefresh()
    {
        if (_selectionUiRefreshPending || !IsHandleCreated || IsDisposed || Disposing) return;
        _selectionUiRefreshPending = true;
        // Wait until the native control has finished updating its selection,
        // and coalesce the notifications from a multi-row change.
        BeginInvoke((MethodInvoker)(() =>
        {
            _selectionUiRefreshPending = false;
            if (!IsDisposed && !Disposing) UpdateActions();
        }));
    }
    private void lvEntries_HandleCreated(object? sender, EventArgs e)
    {
        ThemeManager.ApplyNativeWindow(lvEntries.Handle);
        ScaleColumnWidths();
    }
    private void btnUp_Click(object? sender, EventArgs e) => GoUp();
    private void lvEntries_BackgroundDoubleClick(object? sender, EventArgs e) => GoUp();
    private void btnClose_Click(object? sender, EventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
    private void btnCancel_Click(object? sender, EventArgs e) => _operation?.Cancel();
    private void ArchiveBrowserControl_DpiChangedAfterParent(object? sender, EventArgs e)
        => ScaleColumnWidths();

    private void ScaleColumnWidths()
    {
        foreach (ColumnHeader column in lvEntries.Columns) column.Width = (int)Math.Round(column.Width * (double)DeviceDpi / _columnsDpi);
        _columnsDpi = DeviceDpi;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData is Keys.Back or (Keys.Alt | Keys.Up)) { GoUp(); return true; }
        if (keyData == (Keys.Control | Keys.A)) { ChangeSelection(CommandBar.Cmd.SelectAll); return true; }
        if (keyData == Keys.Escape && _operation is not null) { _operation.Cancel(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _lifetime.Cancel();
            _dropProgressForm?.Complete("Extraction cancelled.", closeImmediately: true);
            _dropProgressForm = null;
            _lifetime.Dispose();
            _passwords.Dispose();
            _scrollBar.Dispose();
            cmsEntries.Dispose();
            // Files opened externally may remain locked; do not disrupt their owner.
            foreach (string temporary in _temporaryFolders)
            {
                try { if (Directory.Exists(temporary)) Directory.Delete(temporary, recursive: true); }
                catch (IOException ex) { AppLog.Debug(ex, "Could not remove archive preview files"); }
                catch (UnauthorizedAccessException ex) { AppLog.Debug(ex, "Could not remove archive preview files"); }
            }
        }
        base.Dispose(disposing);
    }
}
