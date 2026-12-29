using System.ComponentModel;
using System.Text;

namespace MultiExplorer;

internal sealed partial class FolderCompareDialog : Form
{
    private const int RelativePathColumnIndex = 0;
    private const int ActionColumnIndex = 4;
    private const int LeftChecksumColumnIndex = 5;
    private const int RightChecksumColumnIndex = 6;
    private readonly Func<FileOperationKind, IEnumerable<string>, string?, Task<Guid?>>
        _startOperation;
    private readonly Func<IReadOnlyList<FileOperationCopyItem>, Task<Guid?>> _startCopyBatch;
    private readonly Font _warningStatusFont;
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private FolderComparisonResult? _comparison;
    private CancellationTokenSource? _scanCancellation;
    private bool _updatingRows;

    internal FolderCompareDialog(string leftRoot, string rightRoot,
        Func<FileOperationKind, IEnumerable<string>, string?, Task<Guid?>>
            startOperation,
        Func<IReadOnlyList<FileOperationCopyItem>, Task<Guid?>> startCopyBatch)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leftRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(rightRoot);
        ArgumentNullException.ThrowIfNull(startOperation);
        ArgumentNullException.ThrowIfNull(startCopyBatch);
        _startOperation = startOperation;
        _startCopyBatch = startCopyBatch;

        InitializeComponent();
        _warningStatusFont = new Font(_status.Font, _status.Font.Style | FontStyle.Bold);
        _leftPath.Text = leftRoot;
        _rightPath.Text = rightRoot;
        ThemeManager.ApplyTo(this);
        ApplyGridTheme();
        UpdateGridMetrics();
        SetBusy(true);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        UpdateGridMetrics();
    }

    private void UpdateGridMetrics()
    {
        // DataGridView rows and header heights are not child controls, so they
        // need explicit sizes when the dialog moves to a monitor with a new DPI.
        int inset = Math.Max(1, (int)Math.Round(12f * _grid.DeviceDpi / 96f));
        int rowHeight = _grid.Font.Height + inset;
        _grid.RowTemplate.Height = rowHeight;
        _grid.ColumnHeadersHeight = rowHeight + inset / 2;
        foreach (DataGridViewRow row in _grid.Rows)
            row.Height = rowHeight;
    }

    private void SetChecksumColumnsVisible(bool visible)
    {
        _grid.Columns[LeftChecksumColumnIndex].Visible = visible;
        _grid.Columns[RightChecksumColumnIndex].Visible = visible;
    }

    private void BrowseForFolder(TextBox pathBox, string description)
    {
        ArgumentNullException.ThrowIfNull(pathBox);
        string currentPath = pathBox.Text.Trim();
        using var dialog = new FolderBrowserDialog
        {
            Description = description,
            UseDescriptionForTitle = true,
            InitialDirectory = currentPath,
            SelectedPath = currentPath,
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            pathBox.Text = dialog.SelectedPath;
    }

    private void InvalidateComparison(string message = "Folders changed. Select Compare again to see the results.")
    {
        _comparison = null;
        _differenceCounts.Clear();
        _grid.Rows.Clear();
        SetChecksumColumnsVisible(_compareChecksums.Checked);
        if (FolderComparisonService.AreRootsOverlapping(
                _leftPath.Text, _rightPath.Text))
            ShowComparisonWarning(FolderComparisonService.OverlappingRootsMessage);
        else
        {
            _status.ForeColor = ThemeManager.Text;
            _status.ResetFont();
            _status.Text = message;
        }
        SetBusy(false);
    }

    private void ShowComparisonWarning(string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        _status.ForeColor = ThemeManager.IsDark
            ? Color.FromArgb(255, 198, 198)
            : Color.FromArgb(140, 24, 36);
        _status.Font = _warningStatusFont;
        _status.Text = $"⚠️ {message}";
    }

    private async Task ScanAsync()
    {
        if (_scanCancellation is not null) return;
        string leftRoot = _leftPath.Text.Trim();
        string rightRoot = _rightPath.Text.Trim();
        using var cancellation = new CancellationTokenSource();
        _scanCancellation = cancellation;
        _comparison = null;
        _grid.Rows.Clear();
        SetBusy(true);
        _status.ForeColor = ThemeManager.Text;
        _status.ResetFont();
        _status.Text = _compareChecksums.Checked
            ? "Comparing folders and SHA-256 file checksums..."
            : "Comparing folders...";
        try
        {
            if (leftRoot.Length == 0 || rightRoot.Length == 0)
                throw new ArgumentException("Choose a folder for both left and right.");
            FolderComparisonResult result = await FolderComparisonService.CompareAsync(
                leftRoot, rightRoot, cancellation.Token, compareChecksums: _compareChecksums.Checked);
            if (IsDisposed || cancellation.IsCancellationRequested) return;
            ShowComparisonResult(result);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (!IsDisposed) _status.Text = "Comparison cancelled.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                   or ArgumentException or InvalidOperationException)
        {
            AppLog.Debug(ex, nameof(FolderCompareDialog),
                "Could not compare both folders completely.");
            if (!IsDisposed)
                ShowComparisonWarning(ex.Message);
        }
        finally
        {
            _scanCancellation = null;
            if (!IsDisposed) SetBusy(false);
        }
    }

    internal void ShowComparisonResult(FolderComparisonResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        _comparison = result;
        _status.ForeColor = ThemeManager.Text;
        _status.ResetFont();
        _grid.Rows.Clear();
        _grid.SuspendLayout();
        _updatingRows = true;
        try
        {
            SetChecksumColumnsVisible(result.ComparedChecksums);
            foreach (FolderDifference difference in FolderComparisonService.GetItemsForActions(result))
                AddDifferenceRow(difference);
            if (_grid.Rows.Count > 1)
                _grid.Sort(_grid.Columns[RelativePathColumnIndex],
                    ListSortDirection.Ascending);
        }
        finally
        {
            _updatingRows = false;
            _grid.ResumeLayout();
        }
        UpdateDifferenceCounts();
        ApplyDifferenceFilter();
        SetBusy(false);
    }

    private void AddDifferenceRow(FolderDifference difference)
    {
        int index = _grid.Rows.Add(
            difference.RelativePath,
            difference.Kind == FolderDifferenceKind.Same
                ? _comparison?.ComparedChecksums == true ? "Same contents" : "Same size/time"
                : DifferenceLabel(difference.Kind),
            ItemLabel(difference.Left),
            ItemLabel(difference.Right));
        DataGridViewRow row = _grid.Rows[index];
        row.Tag = difference;
        SetChecksumCell(row.Cells[LeftChecksumColumnIndex], difference.Left);
        SetChecksumCell(row.Cells[RightChecksumColumnIndex], difference.Right);
        var actionCell = (DataGridViewComboBoxCell)row.Cells[ActionColumnIndex];
        if (difference.Left?.IsDirectory == true || difference.Right?.IsDirectory == true)
            actionCell.ToolTipText = "Skip also skips every file and subfolder below this folder.";
        foreach (FolderSyncAction action in Enum.GetValues<FolderSyncAction>())
        {
            if (difference.Allows(action))
                actionCell.Items.Add(ActionLabel(action));
        }
        actionCell.Value = ActionLabel(difference.SuggestedAction);
    }

    private static void SetChecksumCell(DataGridViewCell cell, FolderItemSnapshot? item)
    {
        string checksum = item is { IsDirectory: false, IsReparsePoint: false, Checksum: { } value }
            ? value : "—";
        cell.Value = checksum;
        cell.ToolTipText = checksum;
    }

    private void SetAllActions(FolderSyncAction action)
    {
        _grid.EndEdit();
        _updatingRows = true;
        try
        {
            foreach (DataGridViewRow row in _grid.Rows)
            {
                if (row.Visible && row.Tag is FolderDifference difference)
                    row.Cells[ActionColumnIndex].Value = ActionLabel(
                        difference.Allows(action) ? action : FolderSyncAction.Skip);
            }
        }
        finally { _updatingRows = false; }
        ApplyFolderSkipsToRows();
        UpdateStatus();
    }

    private void ApplyFolderSkipsToRows()
    {
        DataGridViewRow[] rows = _grid.Rows.Cast<DataGridViewRow>()
            .Where(static row => row.Tag is FolderDifference).ToArray();
        FolderSyncSelection[] selections = rows.Select(row => new FolderSyncSelection(
            (FolderDifference)row.Tag!, ParseAction(Convert.ToString(row.Cells[ActionColumnIndex].Value))))
            .ToArray();
        IReadOnlyList<FolderSyncSelection> effective = FolderComparisonService.ApplyFolderSkips(selections);
        _updatingRows = true;
        try
        {
            for (int index = 0; index < rows.Length; index++)
                if (selections[index].Action != effective[index].Action)
                    rows[index].Cells[ActionColumnIndex].Value = ActionLabel(effective[index].Action);
        }
        finally { _updatingRows = false; }
    }

    private void UpdateStatus()
    {
        int selected = GetSelections().Count(selection =>
            selection.Action != FolderSyncAction.Skip);
        _status.Text = _comparison is { } comparison
            ? FormatComparisonStatus(comparison, selected,
                _grid.Rows.Cast<DataGridViewRow>().Count(static row => row.Visible
                    && row.Tag is FolderDifference { Kind: FolderDifferenceKind.Same }))
            : "Comparison has not completed.";
        UpdateDifferenceFilterControls();
        UpdateActionAvailability();
    }

    internal static string FormatComparisonStatus(
        FolderComparisonResult comparison, int selectedActions,
        int displayedMatches = -1)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        ArgumentOutOfRangeException.ThrowIfNegative(selectedActions);

        int leftFiles = comparison.LeftItems.Values.Count(
            static item => !item.IsDirectory);
        int rightFiles = comparison.RightItems.Values.Count(
            static item => !item.IsDirectory);
        string matches = displayedMatches >= 0
            ? $"{displayedMatches:N0} matches shown; "
            : string.Empty;
        if (comparison.Differences.Count == 0)
        {
            string selection = selectedActions > 0 ? $"; {selectedActions:N0} selected." : ".";
            return leftFiles == rightFiles
                ? $"Compared {leftFiles:N0} files per pane; {matches}no differences{selection}"
                : $"Compared {leftFiles:N0} left / {rightFiles:N0} right files; {matches}no differences{selection}";
        }

        string differenceLabel = comparison.Differences.Count == 1
            ? "difference" : "differences";
        return $"Compared {leftFiles:N0} left / {rightFiles:N0} right files; "
            + $"{matches}{comparison.Differences.Count:N0} {differenceLabel}; {selectedActions:N0} selected.";
    }

    private IReadOnlyList<FolderSyncSelection> GetSelections()
    {
        return _grid.Rows.Cast<DataGridViewRow>()
            .Where(static row => row.Visible && row.Tag is FolderDifference)
            .Select(row => new FolderSyncSelection(
                (FolderDifference)row.Tag!,
                ParseAction(Convert.ToString(
                    row.Cells[ActionColumnIndex].Value))))
            .ToArray();
    }

    private async Task ApplyAsync()
    {
        if (_comparison is null) return;
        _grid.EndEdit();
        IReadOnlyList<FolderSyncSelection> selections = GetSelections();
        IReadOnlyList<FolderSyncPlanItem> plan;
        try
        {
            plan = FolderComparisonService.BuildPlan(_comparison, selections);
        }
        catch (ArgumentException ex)
        {
            _status.Text = ex.Message;
            return;
        }
        if (plan.Count == 0) return;

        using (var review = new FolderSyncReviewDialog(plan))
        {
            if (review.ShowDialog(this) != DialogResult.OK) return;
        }

        int deleteCount = plan.Count(static item => item.Action is
            FolderSyncAction.DeleteLeft or FolderSyncAction.DeleteRight);
        if (deleteCount > 0
            && MessageBox.Show(this,
                $"Delete {deleteCount:N0} selected item(s)? Deletions on network shares may be permanent.",
                "Confirm folder comparison deletions",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2,
                dangerResult: DialogResult.Yes) != DialogResult.Yes)
            return;

        SetBusy(true);
        _status.Text = "Checking that the compared items have not changed...";
        try
        {
            await FolderComparisonService.ValidatePlanAsync(
                _comparison, selections, _lifetimeCancellation.Token);
        }
        catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                   or InvalidOperationException)
        {
            if (!IsDisposed)
            {
                _status.Text = ex.Message;
                SetBusy(false);
            }
            return;
        }
        if (IsDisposed || _lifetimeCancellation.IsCancellationRequested) return;

        if (await StartPlanAsync(plan) is { } failure)
        {
            _status.Text = failure;
            SetBusy(false);
            return;
        }
        DialogResult = DialogResult.OK;
        Close();
    }

    /// <summary>
    /// Starts a reviewed plan and returns null when everything started, or the
    /// status message to show. Copies run first: a copy batch that cannot start
    /// then leaves every item in place, and an item that is both copied and
    /// deleted keeps its data.
    /// </summary>
    internal async Task<string?> StartPlanAsync(IReadOnlyList<FolderSyncPlanItem> plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        string[] deletions = plan
            .Where(static item => item.Action is FolderSyncAction.DeleteLeft
                or FolderSyncAction.DeleteRight)
            .Select(static item => item.SourcePath)
            .ToArray();
        if (!await StartCopiesAsync(plan))
            return "The copy operation could not start; nothing was deleted. Check the log, then compare again.";
        if (deletions.Length > 0
            && await _startOperation(FileOperationKind.Delete, deletions, null) is null)
            return "The copy operations were started, but the delete operation was not. Check the log, then compare again.";
        return null;
    }

    internal async Task<bool> StartCopiesAsync(IReadOnlyList<FolderSyncPlanItem> plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        FileOperationCopyItem[] copies = plan
            .Where(static item => item.DestinationDirectory is not null)
            .Select(static item => new FileOperationCopyItem(item.SourcePath, item.DestinationDirectory!))
            .ToArray();
        return copies.Length == 0 || await _startCopyBatch(copies) is not null;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _leftPath.Enabled = !busy;
        _rightPath.Enabled = !busy;
        _browseLeft.Enabled = !busy;
        _browseRight.Enabled = !busy;
        _compareChecksums.Enabled = !busy;
        _rescan.Enabled = !busy;
        _grid.Enabled = !busy;
        UpdateTextCompareAvailability();
        UpdateDifferenceFilterControls();
        UpdateActionAvailability();
    }

    private void ApplyGridTheme()
    {
        lblComparisonHint.ForeColor = ThemeManager.MutedText;
        _grid.BackgroundColor = ThemeManager.Window;
        _grid.GridColor = ThemeManager.Border;
        _grid.EnableHeadersVisualStyles = false;
        _grid.ColumnHeadersDefaultCellStyle.BackColor = ThemeManager.Surface;
        _grid.ColumnHeadersDefaultCellStyle.ForeColor = ThemeManager.Text;
        _grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = ThemeManager.Surface;
        _grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = ThemeManager.Text;
        _grid.DefaultCellStyle.BackColor = ThemeManager.Window;
        _grid.DefaultCellStyle.ForeColor = ThemeManager.Text;
        _grid.DefaultCellStyle.SelectionBackColor = ThemeManager.ActiveSelection;
        _grid.DefaultCellStyle.SelectionForeColor = ThemeManager.ActiveSelectionText;
        _grid.AlternatingRowsDefaultCellStyle.BackColor = ThemeManager.Surface;
    }

    private void OnGridCellPainting(object? sender,
        DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex != -1 || e.ColumnIndex < 0
            || e.Graphics is not { } graphics) return;

        Rectangle bounds = e.CellBounds;
        using (var background = new SolidBrush(ThemeManager.Surface))
            graphics.FillRectangle(background, bounds);
        using (var border = new Pen(ThemeManager.Border))
        {
            graphics.DrawLine(border, bounds.Left, bounds.Bottom - 1,
                bounds.Right - 1, bounds.Bottom - 1);
            graphics.DrawLine(border, bounds.Right - 1, bounds.Top,
                bounds.Right - 1, bounds.Bottom - 1);
        }

        int inset = Math.Max(4, (int)Math.Round(9f * _grid.DeviceDpi / 96f));
        int glyphWidth = Math.Max(7, (int)Math.Round(9f * _grid.DeviceDpi / 96f));
        int glyphHeight = Math.Max(5, (int)Math.Round(6f * _grid.DeviceDpi / 96f));
        SortOrder direction = _grid.Columns[e.ColumnIndex].HeaderCell.SortGlyphDirection;
        int glyphSpace = direction == SortOrder.None ? 0 : glyphWidth + inset;
        var textBounds = new Rectangle(bounds.Left + inset, bounds.Top,
            Math.Max(0, bounds.Width - inset * 2 - glyphSpace), bounds.Height);
        TextRenderer.DrawText(graphics,
            Convert.ToString(e.FormattedValue) ?? string.Empty,
            e.CellStyle?.Font ?? _grid.Font, textBounds, ThemeManager.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter
            | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis
            | TextFormatFlags.NoPrefix);

        if (direction != SortOrder.None)
        {
            int centerX = bounds.Right - inset - glyphWidth / 2;
            int centerY = bounds.Top + bounds.Height / 2;
            int halfWidth = glyphWidth / 2;
            int halfHeight = glyphHeight / 2;
            Point[] triangle = direction == SortOrder.Ascending
                ? [new(centerX, centerY - halfHeight),
                    new(centerX - halfWidth, centerY + halfHeight),
                    new(centerX + halfWidth, centerY + halfHeight)]
                : [new(centerX - halfWidth, centerY - halfHeight),
                    new(centerX + halfWidth, centerY - halfHeight),
                    new(centerX, centerY + halfHeight)];
            using var glyph = new SolidBrush(ThemeManager.AccentText);
            graphics.FillPolygon(glyph, triangle);
        }

        e.Handled = true;
    }

    private static string DifferenceLabel(FolderDifferenceKind kind) => kind switch
    {
        FolderDifferenceKind.OnlyLeft => "Left only",
        FolderDifferenceKind.OnlyRight => "Right only",
        FolderDifferenceKind.LeftNewer => "Left newer",
        FolderDifferenceKind.RightNewer => "Right newer",
        FolderDifferenceKind.DifferentSize => "Different size",
        FolderDifferenceKind.DifferentContent => "Different contents",
        FolderDifferenceKind.TypeConflict => "File/folder conflict",
        FolderDifferenceKind.ReparsePoint => "Link (skipped)",
        _ => "Different",
    };

    private static string ItemLabel(FolderItemSnapshot? item) => item switch
    {
        null => "—",
        { IsReparsePoint: true } => "Link",
        { IsDirectory: true } => "Folder",
        _ => $"{item.Length:N0} B  ·  {item.LastWriteTimeUtc.ToLocalTime():g}",
    };

    private static string ActionLabel(FolderSyncAction action) => action switch
    {
        FolderSyncAction.Skip => "Skip",
        FolderSyncAction.CopyLeftToRight => "Copy left → right",
        FolderSyncAction.CopyRightToLeft => "Copy right → left",
        FolderSyncAction.DeleteLeft => "Delete left",
        FolderSyncAction.DeleteRight => "Delete right",
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    private static FolderSyncAction ParseAction(string? label) => label switch
    {
        "Copy left → right" => FolderSyncAction.CopyLeftToRight,
        "Copy right → left" => FolderSyncAction.CopyRightToLeft,
        "Delete left" => FolderSyncAction.DeleteLeft,
        "Delete right" => FolderSyncAction.DeleteRight,
        _ => FolderSyncAction.Skip,
    };

    private sealed class ComparisonGrid : DataGridView
    {
        private readonly DarkGridScrollBar[] _scrollBarThemes;

        internal ComparisonGrid()
        {
            DoubleBuffered = true;
            _scrollBarThemes = [new(VerticalScrollBar), new(HorizontalScrollBar)];
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (ThemeManager.IsDark && !SystemInformation.HighContrast
                && VerticalScrollBar.Visible && HorizontalScrollBar.Visible)
            {
                // DataGridView otherwise leaves a light square where its two
                // scrollbars meet, even after their controls are themed.
                using var background = new SolidBrush(ThemeManager.Surface);
                e.Graphics.FillRectangle(background, new Rectangle(
                    VerticalScrollBar.Left, HorizontalScrollBar.Top,
                    VerticalScrollBar.Width, HorizontalScrollBar.Height));
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                foreach (DarkGridScrollBar theme in _scrollBarThemes)
                    theme.Dispose();
            base.Dispose(disposing);
        }

        protected override void ScaleControl(SizeF factor, BoundsSpecified specified)
        {
            var widths = Columns.Cast<DataGridViewColumn>()
                .Select(static column => (column.Width, column.MinimumWidth)).ToArray();
            base.ScaleControl(factor, specified);

            // Column widths are outside the control tree. Scale the current
            // user-adjusted widths instead of restoring the initial defaults.
            for (int i = 0; i < widths.Length; i++)
            {
                DataGridViewColumn column = Columns[i];
                column.MinimumWidth = Math.Max(2,
                    (int)Math.Round(widths[i].MinimumWidth * factor.Width));
                column.Width = Math.Max(column.MinimumWidth,
                    (int)Math.Round(widths[i].Width * factor.Width));
            }
        }
    }
}

internal sealed class FolderSyncReviewDialog : Form
{
    internal FolderSyncReviewDialog(IReadOnlyList<FolderSyncPlanItem> plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        SuspendLayout();
        Text = "Review folder changes";
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimumSize = new Size(680, 400);
        ClientSize = new Size(900, 560);
        Font = SystemFonts.MessageBoxFont;

        int copies = plan.Count(static item => item.Action is
            FolderSyncAction.CopyLeftToRight or FolderSyncAction.CopyRightToLeft);
        int deletions = plan.Count - copies;
        var text = new StringBuilder()
            .Append(copies).Append(" copy item(s), ")
            .Append(deletions).AppendLine(" delete item(s)")
            .AppendLine();
        if (deletions > 0)
            text.AppendLine("Deletion on network shares may be permanent. Review every path below.")
                .AppendLine();
        foreach (FolderSyncPlanItem item in plan)
        {
            text.Append(item.Action switch
                {
                    FolderSyncAction.CopyLeftToRight => "COPY LEFT → RIGHT",
                    FolderSyncAction.CopyRightToLeft => "COPY RIGHT → LEFT",
                    FolderSyncAction.DeleteLeft => "DELETE LEFT",
                    FolderSyncAction.DeleteRight => "DELETE RIGHT",
                    _ => "SKIP",
                })
                .Append("  ").AppendLine(item.SourcePath);
            if (item.DestinationDirectory is not null)
                text.Append("    to ").AppendLine(item.TargetPath);
        }

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Padding = new Padding(18),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var preview = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            Text = text.ToString(),
            Font = new Font(FontFamily.GenericMonospace, 9f),
        };
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            Margin = new Padding(0, 10, 0, 0),
        };
        var start = new RoundedButton
        {
            Name = "reviewStartOperations",
            Text = "Start operations", AutoSize = true,
            MinimumSize = new Size(150, 38),
            UseDangerBackground = true,
            DialogResult = DialogResult.OK,
        };
        var cancel = new RoundedButton
        {
            Name = "reviewCancel",
            Text = "Cancel", AutoSize = true,
            MinimumSize = new Size(110, 38),
            DialogResult = DialogResult.Cancel,
        };
        buttons.Controls.Add(start);
        buttons.Controls.Add(cancel);
        layout.Controls.Add(preview, 0, 0);
        layout.Controls.Add(buttons, 0, 1);
        Controls.Add(layout);
        AcceptButton = start;
        CancelButton = cancel;
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ThemeManager.ApplyTo(this);
        Shown += (_, _) => ThemeManager.ApplyNativeWindow(Handle);
        ResumeLayout(performLayout: true);
    }
}
