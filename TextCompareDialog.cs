namespace MultiExplorer;

internal sealed record TextCompareFilePair(string RelativePath, string LeftPath, string RightPath);

internal sealed partial class TextCompareDialog : OperationDialogForm
{
    private readonly IReadOnlyList<TextCompareFilePair> _files;
    private readonly TextMergeFileService _fileService;
    private readonly CancellationTokenSource _lifetime = new();
    private TextFileDocument? _left;
    private TextFileDocument? _right;
    private TextMergeBuffer? _draft;
    private TextDiffResult? _diff;
    private TextMergeBackup? _backup;
    private int _fileIndex;
    private int _destinationIndex;
    private bool _busy;
    private bool _synchronizing;
    private bool _loadingPair;
    internal HashSet<string> SavedRelativePaths { get; } = new(StringComparer.OrdinalIgnoreCase);
    private bool DestinationIsRight => _destinationIndex == 0;
    private TextFileDocument? Target => DestinationIsRight ? _right : _left;
    private TextFileDocument? Source => DestinationIsRight ? _left : _right;
    private IReadOnlyList<TextMergeLine> LeftLines => DestinationIsRight ? _left?.Lines ?? [] : _draft?.Lines ?? [];
    private IReadOnlyList<TextMergeLine> RightLines => DestinationIsRight ? _draft?.Lines ?? [] : _right?.Lines ?? [];
    internal bool IsDirty => _draft is not null && Target is { } target && !_draft.Lines.SequenceEqual(target.Lines);

    internal TextCompareDialog(IReadOnlyList<TextCompareFilePair> files, int initialIndex,
        TextMergeFileService fileService)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(fileService);
        if (files.Count == 0) throw new ArgumentException("Choose at least one pair of files.", nameof(files));
        ArgumentOutOfRangeException.ThrowIfNegative(initialIndex);
        if (initialIndex >= files.Count) throw new ArgumentOutOfRangeException(nameof(initialIndex));
        _files = files.ToArray();
        _fileIndex = initialIndex;
        _fileService = fileService;
        InitializeComponent();
        ThemeManager.ApplyTo(this);
        ApplyComparisonTheme();
        UpdateGridMetrics();
        SetBusy(true);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        UpdateGridMetrics();
    }

    private void ApplyComparisonTheme()
    {
        foreach (DataGridView grid in new[] { dgvLeft, dgvRight })
        {
            grid.BackgroundColor = ThemeManager.Window;
            grid.GridColor = ThemeManager.Window;
            grid.DefaultCellStyle.BackColor = ThemeManager.Window;
            grid.DefaultCellStyle.ForeColor = ThemeManager.Text;
            grid.DefaultCellStyle.SelectionBackColor = ThemeManager.Surface;
            grid.DefaultCellStyle.SelectionForeColor = ThemeManager.Text;
        }
    }

    // Grid row/column metrics live outside the child-control scaling tree.
    private void UpdateGridMetrics()
    {
        foreach (DataGridView grid in new[] { dgvLeft, dgvRight })
        {
            if (grid is null) continue;
            int height = grid.Font.Height + (int)Math.Ceiling(7F * grid.DeviceDpi / 96F);
            grid.RowTemplate.Height = height;
            foreach (DataGridViewRow row in grid.Rows) row.Height = height;
            grid.Columns[0].Width = (int)Math.Ceiling((_binary is null ? 70F : 125F) * grid.DeviceDpi / 96F);
            UpdateTextColumnWidth(grid);
        }
    }

    private void UpdateTextColumnWidth(DataGridView grid)
    {
        IReadOnlyList<TextMergeLine> lines = grid == dgvLeft ? LeftLines : RightLines;
        string longest = _binary is not null ? new string('0', 67)
            : lines.OrderByDescending(line => line.Text.Length).FirstOrDefault()?.Text ?? "";
        // Measure only the longest line; a fixed-pitch font keeps this inexpensive.
        int width = TextRenderer.MeasureText(longest.Replace("\t", "    "), grid.Font,
            Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width + 24;
        grid.Columns[1].Width = Math.Max(100, Math.Max(grid.ClientSize.Width - grid.Columns[0].Width - SystemInformation.VerticalScrollBarWidth - 4, Math.Min(width, 100000)));
        if (grid.IsHandleCreated) ThemeManager.ApplyNativeWindow(grid.Handle);
    }

    internal async Task LoadPairAsync(int index)
    {
        _loadingPair = true;
        UpdateCommands();
        try
        {
            TextCompareFilePair pair = _files[index];
            _fileIndex = index;
            _left = _right = null;
            _draft = null;
            _diff = null;
            _backup = null;
            _binary = null;
            _binaryPageStart = 0;
            pnlDifferenceOverview.SetData(DifferenceOverviewData.Empty);
            dgvLeft.RowCount = dgvRight.RowCount = 0;
            lblLeftPath.Text = pair.LeftPath;
            lblRightPath.Text = pair.RightPath;
            tipPaths.SetToolTip(lblLeftPath, pair.LeftPath);
            tipPaths.SetToolTip(lblRightPath, pair.RightPath);
            lblStatus.Text = $"Reading and comparing {pair.RelativePath}…";
            FileComparisonContent content = await FileComparisonService.LoadAsync(pair.LeftPath, pair.RightPath, _lifetime.Token);
            if (IsDisposed || _lifetime.IsCancellationRequested) return;
            _binary = content.Binary;
            _left = content.LeftText;
            _right = content.RightText;
            ConfigureComparisonMode();
            UpdateGridMetrics();
            if (_binary is not null)
            {
                pnlDifferenceOverview.SetData(_binary.Overview);
                ShowBinaryPage(0);
                SelectChange(1, fromStart: true);
                return;
            }
            _draft = new(Target!.Lines);
            _backup = await _fileService.FindLatestBackupAsync(Target.Path, _lifetime.Token, Target.Hash);
            await RecompareAsync();
            SelectChange(1, fromStart: true);
        }
        finally { _loadingPair = false; if (!IsDisposed) UpdateCommands(); }
    }

    private async Task RecompareAsync()
    {
        IReadOnlyList<TextMergeLine> left = LeftLines, right = RightLines;
        (TextDiffResult result, DifferenceOverviewData overview) = await Task.Run(() =>
        {
            TextDiffResult diff = TextDiffService.Compare(left, right, _lifetime.Token);
            return (diff, DifferenceOverviewData.FromText(diff, _lifetime.Token));
        }, _lifetime.Token);
        if (IsDisposed) return;
        int first = Math.Max(0, dgvLeft.FirstDisplayedScrollingRowIndex);
        int current = dgvLeft.CurrentCell?.RowIndex ?? 0;
        _synchronizing = true;
        try
        {
            _diff = result;
            pnlDifferenceOverview.SetData(overview);
            dgvLeft.RowCount = dgvRight.RowCount = result.Rows.Count;
            if (result.Rows.Count > 0)
            {
                int selected = Math.Min(current, result.Rows.Count - 1);
                dgvLeft.CurrentCell = dgvLeft[1, selected];
                dgvRight.CurrentCell = dgvRight[1, selected];
                dgvLeft.FirstDisplayedScrollingRowIndex = Math.Min(first, result.Rows.Count - 1);
                dgvRight.FirstDisplayedScrollingRowIndex = dgvLeft.FirstDisplayedScrollingRowIndex;
            }
            UpdateTextColumnWidth(dgvLeft);
            UpdateTextColumnWidth(dgvRight);
            dgvLeft.Invalidate();
            dgvRight.Invalidate();
        }
        finally { _synchronizing = false; }
        UpdateOverviewViewport();
        RefreshStatus();
    }

    private void RefreshStatus()
    {
        if (_binary is not null) { RefreshBinaryStatus(); return; }
        if (_left is null || _right is null || _diff is null) return;
        string encoding = Target!.Encoding.WebName;
        string ending = Target.PreferredEnding switch { "\r\n" => "CRLF", "\n" => "LF", _ => "CR" };
        lblStatus.Text = $"File {_fileIndex + 1} of {_files.Count}: {_files[_fileIndex].RelativePath}  |  {_diff.Blocks.Count} change blocks  |  Destination: {encoding}, {ending}"
            + (IsDirty ? "  |  Unsaved draft" : "  |  No unsaved changes");
        lblLeftPath.Text = _left.Path + (!DestinationIsRight && IsDirty ? "  [draft]" : "");
        lblRightPath.Text = _right.Path + (DestinationIsRight && IsDirty ? "  [draft]" : "");
        UpdateCommands();
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        UseWaitCursor = busy;
        UpdateCommands();
    }

    private void UpdateCommands()
    {
        bool loaded = !_busy && _left is not null && _right is not null && _diff is not null;
        bool binaryLoaded = !_busy && _binary is not null;
        pnlDifferenceOverview.Enabled = !_busy && !_loadingPair && pnlDifferenceOverview.Data.RowCount > 0;
        btnPreviousFile.Enabled = !_busy && _fileIndex > 0;
        btnNextFile.Enabled = !_busy && _fileIndex + 1 < _files.Count;
        btnPreviousChange.Enabled = btnNextChange.Enabled = loaded && _diff!.Blocks.Count > 0
            || binaryLoaded && _binary!.ChangeRows.Length > 0;
        btnUseChange.Enabled = loaded && SelectedBlock() >= 0;
        btnUseChange.Text = DestinationIsRight ? "Use left change →" : "← Use right change";
        btnUndo.Enabled = loaded && _draft!.CanUndo;
        btnRedo.Enabled = loaded && _draft!.CanRedo;
        btnSave.Enabled = loaded && IsDirty;
        btnSave.Text = DestinationIsRight ? "Save right" : "Save left";
        btnRestoreBackup.Enabled = loaded && _backup is not null;
        cmbDestination.Enabled = loaded;
        btnPreviousPage.Enabled = binaryLoaded && _binaryPageStart > 0;
        btnNextPage.Enabled = binaryLoaded && _binaryPageStart + BinaryPageRows < _binary!.RowCount;
        btnClose.Enabled = !_busy || _loadingPair;
        dgvLeft.Enabled = dgvRight.Enabled = !_busy;
    }

    private int SelectedBlock()
    {
        int row = dgvLeft.CurrentCell?.RowIndex ?? -1;
        return _diff is not null && row >= 0 && row < _diff.Rows.Count ? _diff.Rows[row].BlockIndex : -1;
    }

    private void SelectChange(int direction, bool fromStart = false)
    {
        if (_binary is not null) { SelectBinaryChange(direction, fromStart); return; }
        if (_diff is null || _diff.Blocks.Count == 0) return;
        int current = fromStart ? -1 : dgvLeft.CurrentCell?.RowIndex ?? -1;
        int[] starts = _diff.Rows.Select((row, index) => (row, index))
            .Where(pair => pair.row.BlockIndex >= 0 && (pair.index == 0
                || _diff.Rows[pair.index - 1].BlockIndex != pair.row.BlockIndex))
            .Select(pair => pair.index).ToArray();
        int selected = direction > 0
            ? starts.FirstOrDefault(row => row > current, starts[0])
            : starts.LastOrDefault(row => row < current, starts[^1]);
        dgvLeft.CurrentCell = dgvLeft[1, selected];
        dgvLeft.FirstDisplayedScrollingRowIndex = selected;
        dgvRight.FirstDisplayedScrollingRowIndex = selected;
    }

    private bool DiscardDraftIfConfirmed() => !IsDirty || MessageBox.Show(this,
        "Discard the unsaved merge draft? Your files have not been changed.", "Compare & merge",
        MessageBoxButtons.YesNo, MessageBoxIcon.Question, dangerResult: DialogResult.Yes) == DialogResult.Yes;

    private async Task RunCommandAsync(Func<Task> command)
    {
        if (_busy) return;
        SetBusy(true);
        try { await command(); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return; }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(TextCompareDialog), "Compare and merge could not complete.");
            if (!IsDisposed)
            {
                lblStatus.Text = ex.Message;
                MessageBox.Show(this, ex.Message, "Compare & merge", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
        finally { if (!IsDisposed) SetBusy(false); }
    }

    private async void dialog_Shown(object? sender, EventArgs e)
    {
        try
        {
            ThemeManager.ApplyNativeWindow(Handle);
            SetBusy(false);
            await RunCommandAsync(() => LoadPairAsync(_fileIndex));
        }
        catch (Exception ex) { AppLog.Warn(ex, nameof(TextCompareDialog), "Could not open comparison."); }
    }

    private async void previousFile_Click(object? sender, EventArgs e)
    {
        try { if (DiscardDraftIfConfirmed()) await RunCommandAsync(() => LoadPairAsync(_fileIndex - 1)); }
        catch (Exception ex) { AppLog.Warn(ex, nameof(TextCompareDialog), "Could not select previous file."); }
    }

    private async void nextFile_Click(object? sender, EventArgs e)
    {
        try { if (DiscardDraftIfConfirmed()) await RunCommandAsync(() => LoadPairAsync(_fileIndex + 1)); }
        catch (Exception ex) { AppLog.Warn(ex, nameof(TextCompareDialog), "Could not select next file."); }
    }

    private void previousChange_Click(object? sender, EventArgs e) => SelectChange(-1);
    private void nextChange_Click(object? sender, EventArgs e) => SelectChange(1);

    private async void useChange_Click(object? sender, EventArgs e)
    {
        try
        {
            int block = SelectedBlock();
            if (block < 0 || _draft is null || _diff is null || Source is null || Target is null) return;
            await RunCommandAsync(async () =>
            {
                _draft.Apply(_diff.Blocks[block], Source.Lines, DestinationIsRight, Target.PreferredEnding);
                await RecompareAsync();
            });
        }
        catch (Exception ex) { AppLog.Warn(ex, nameof(TextCompareDialog), "Could not merge change."); }
    }

    private async void undo_Click(object? sender, EventArgs e)
    {
        try { await RunCommandAsync(async () => { _draft?.Undo(); await RecompareAsync(); }); }
        catch (Exception ex) { AppLog.Warn(ex, nameof(TextCompareDialog), "Could not undo merge."); }
    }

    private async void redo_Click(object? sender, EventArgs e)
    {
        try { await RunCommandAsync(async () => { _draft?.Redo(); await RecompareAsync(); }); }
        catch (Exception ex) { AppLog.Warn(ex, nameof(TextCompareDialog), "Could not redo merge."); }
    }

    private async void destination_SelectedIndexChanged(object? sender, EventArgs e)
    {
        try
        {
            if (_synchronizing || cmbDestination.SelectedIndex == _destinationIndex) return;
            if (!DiscardDraftIfConfirmed())
            {
                _synchronizing = true;
                try { cmbDestination.SelectedIndex = _destinationIndex; }
                finally { _synchronizing = false; }
                return;
            }
            _destinationIndex = cmbDestination.SelectedIndex;
            await RunCommandAsync(async () =>
            {
                _draft = new(Target!.Lines);
                _backup = await _fileService.FindLatestBackupAsync(Target.Path, _lifetime.Token, Target.Hash);
                await RecompareAsync();
            });
        }
        catch (Exception ex) { AppLog.Warn(ex, nameof(TextCompareDialog), "Could not change merge destination."); }
    }

    private async void save_Click(object? sender, EventArgs e)
    {
        try
        {
            if (!IsDirty || Target is null || Source is null || _draft is null) return;
            await RunCommandAsync(async () =>
            {
                lblStatus.Text = "Saving merge and creating rollback backup…";
                _backup = await _fileService.SaveAsync(Target, Source, _draft.Lines, _lifetime.Token);
                SavedRelativePaths.Add(_files[_fileIndex].RelativePath);
                await LoadPairAsync(_fileIndex);
                lblStatus.Text += "  |  Saved; Restore backup can undo this save.";
            });
        }
        catch (Exception ex) { AppLog.Warn(ex, nameof(TextCompareDialog), "Could not save merge."); }
    }

    private async void restoreBackup_Click(object? sender, EventArgs e)
    {
        try
        {
            if (_backup is null || !DiscardDraftIfConfirmed()) return;
            if (MessageBox.Show(this, $"Restore the file as it was before the last merge save?\n\n{_backup.TargetPath}",
                "Restore merge backup", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                dangerResult: DialogResult.Yes) != DialogResult.Yes) return;
            TextMergeBackup backup = _backup;
            await RunCommandAsync(async () =>
            {
                await _fileService.RestoreAsync(backup, _lifetime.Token);
                SavedRelativePaths.Add(_files[_fileIndex].RelativePath);
                await LoadPairAsync(_fileIndex);
                lblStatus.Text += "  |  Original file restored.";
            });
        }
        catch (Exception ex) { AppLog.Warn(ex, nameof(TextCompareDialog), "Could not restore merge backup."); }
    }

    private void close_Click(object? sender, EventArgs e) => Close();
    private void dialog_FormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_busy && !_loadingPair) { e.Cancel = true; return; }
        if (!DiscardDraftIfConfirmed()) { e.Cancel = true; return; }
        _lifetime.Cancel();
    }

    private void dialog_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_busy) return;
        RoundedButton? command = e.KeyCode switch
        {
            Keys.F7 => e.Shift ? btnPreviousChange : btnNextChange,
            Keys.S when e.Control => btnSave,
            Keys.Z when e.Control => btnUndo,
            Keys.Y when e.Control => btnRedo,
            Keys.Escape => btnClose,
            _ => null,
        };
        if (command is null) return;
        e.Handled = e.SuppressKeyPress = true;
        if (command.Enabled) command.PerformClick();
    }
}
