namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class FolderCompareDialogTests
{
    [Fact]
    public void EditingFolderPaths_ClearsResultsUntilComparedAgain()
    {
        RunOnSta(() =>
        {
            using var form = CreateDialog(@"C:\site1", @"C:\site2",
                (_, _, _) => Task.FromResult<Guid?>(null));
            TextBox leftPath = Find<TextBox>(form, "compareLeftPath");
            TextBox rightPath = Find<TextBox>(form, "compareRightPath");
            Assert.Equal(@"C:\site1", leftPath.Text);
            Assert.Equal(@"C:\site2", rightPath.Text);

            var item = new FolderItemSnapshot("file.txt", false, false, 100,
                DateTime.UtcNow);
            form.ShowComparisonResult(new FolderComparisonResult(@"C:\site1",
                @"C:\site2", [],
                new Dictionary<string, FolderItemSnapshot> { [item.RelativePath] = item },
                new Dictionary<string, FolderItemSnapshot> { [item.RelativePath] = item }));
            DataGridView grid = Find<DataGridView>(form, "comparisonGrid");
            Assert.Single(grid.Rows.Cast<DataGridViewRow>());

            leftPath.Text = @"C:\another-site";

            Assert.Empty(grid.Rows);
            Assert.Equal("Folders changed. Select Compare again to see the results.",
                Find<Label>(form, "comparisonStatus").Text);
            Assert.False(Find<RoundedButton>(form, "compareReviewActions").Enabled);
            Assert.True(Find<RoundedButton>(form, "compareAgain").Enabled);
        });
    }

    [Fact]
    public void EditingFolderPaths_ShowsOverlapWarningImmediately()
    {
        RunOnSta(() =>
        {
            using var form = CreateDialog(@"C:\site1", @"C:\site2",
                (_, _, _) => Task.FromResult<Guid?>(null));
            TextBox leftPath = Find<TextBox>(form, "compareLeftPath");
            TextBox rightPath = Find<TextBox>(form, "compareRightPath");
            Label status = Find<Label>(form, "comparisonStatus");
            string warning = $"⚠️ {FolderComparisonService.OverlappingRootsMessage}";

            rightPath.Text = @"C:\site1\child";
            Assert.Equal(warning, status.Text);
            Assert.True(status.Font.Bold);
            Assert.Equal(ThemeManager.IsDark
                    ? Color.FromArgb(255, 198, 198)
                    : Color.FromArgb(140, 24, 36),
                status.ForeColor);

            rightPath.Text = @"C:\site1";
            Assert.Equal(warning, status.Text);

            rightPath.Text = @"C:\site2";
            Assert.Equal("Folders changed. Select Compare again to see the results.",
                status.Text);
            Assert.False(status.Font.Bold);

            leftPath.Text = @"C:\site2\child";
            Assert.Equal(warning, status.Text);
        });
    }

    [Fact]
    public void MatchingFiles_AllowManualActionsWithACompletedStatus()
    {
        RunOnSta(() =>
        {
            using var form = CreateDialog(@"C:\site1", @"C:\site2",
                (_, _, _) => Task.FromResult<Guid?>(null));
            var left = new Dictionary<string, FolderItemSnapshot>(
                StringComparer.OrdinalIgnoreCase);
            var right = new Dictionary<string, FolderItemSnapshot>(
                StringComparer.OrdinalIgnoreCase);
            foreach (int index in Enumerable.Range(1, 4))
            {
                string name = $"file-{index}.txt";
                var snapshot = new FolderItemSnapshot(name, false, false, 100,
                    DateTime.UtcNow);
                left.Add(name, snapshot);
                right.Add(name, snapshot);
            }

            form.ShowComparisonResult(new FolderComparisonResult(@"C:\site1",
                @"C:\site2", [], left, right));

            DataGridView grid = Find<DataGridView>(form, "comparisonGrid");
            Assert.Equal(4, grid.Rows.Count);
            Assert.All(grid.Rows.Cast<DataGridViewRow>(), row =>
            {
                Assert.Equal("Same size/time", row.Cells[1].Value);
                Assert.Equal("Skip", row.Cells[4].Value);
                Assert.False(row.ReadOnly);
                Assert.Equal(FolderDifferenceKind.Same, Assert.IsType<FolderDifference>(row.Tag).Kind);
                var action = Assert.IsAssignableFrom<DataGridViewComboBoxCell>(row.Cells[4]);
                Assert.Contains("Copy left → right", action.Items.Cast<string>());
                Assert.Contains("Copy right → left", action.Items.Cast<string>());
            });
            Assert.Equal("Compared 4 files per pane; 4 matches shown; no differences.",
                Find<Label>(form, "comparisonStatus").Text);
            Assert.True(BulkAction(form, "miCopyLeftToRight").Enabled);
            Assert.False(Find<RoundedButton>(form,
                "compareReviewActions").Enabled);
            grid.Rows[0].Cells[4].Value = "Copy right → left";
            Assert.True(Find<RoundedButton>(form, "compareReviewActions").Enabled);
            Assert.Contains("1 selected", Find<Label>(form, "comparisonStatus").Text);
        });
    }

    [Fact]
    public void MixedResults_ShowMatchingFilesAlongsideDifferenceRows()
    {
        RunOnSta(() =>
        {
            using var form = CreateDialog(@"C:\site1", @"C:\site2",
                (_, _, _) => Task.FromResult<Guid?>(null));
            var left = new Dictionary<string, FolderItemSnapshot>(
                StringComparer.OrdinalIgnoreCase);
            var right = new Dictionary<string, FolderItemSnapshot>(
                StringComparer.OrdinalIgnoreCase);
            foreach (string name in new[] { "alpha.txt", "beta.txt", "gamma.txt" })
            {
                var snapshot = new FolderItemSnapshot(name, false, false, 100,
                    DateTime.UtcNow);
                left.Add(name, snapshot);
                right.Add(name, snapshot);
            }

            var differentLeft = new FolderItemSnapshot("zeta-different.txt",
                false, false, 100, DateTime.UtcNow);
            var differentRight = differentLeft with { Length = 200 };
            left.Add(differentLeft.RelativePath, differentLeft);
            right.Add(differentRight.RelativePath, differentRight);
            var difference = new FolderDifference(differentLeft.RelativePath,
                FolderDifferenceKind.DifferentSize, differentLeft, differentRight);
            form.ShowComparisonResult(new FolderComparisonResult(@"C:\site1",
                @"C:\site2", [difference], left, right));

            DataGridView grid = Find<DataGridView>(form, "comparisonGrid");
            Assert.Equal(4, grid.Rows.Count);
            Assert.Equal(["alpha.txt", "beta.txt", "gamma.txt", "zeta-different.txt"],
                grid.Rows.Cast<DataGridViewRow>()
                    .Select(static row => (string)row.Cells[0].Value!)
                    .ToArray());
            Assert.Equal(3, grid.Rows.Cast<DataGridViewRow>().Count(row =>
                !row.ReadOnly && row.Tag is FolderDifference { Kind: FolderDifferenceKind.Same }
                && Equals(row.Cells[1].Value, "Same size/time")));
            DataGridViewRow differenceRow = Assert.Single(
                grid.Rows.Cast<DataGridViewRow>(), row => row.Tag is FolderDifference
                    { Kind: not FolderDifferenceKind.Same });
            Assert.False(differenceRow.ReadOnly);
            Assert.Equal("Skip", differenceRow.Cells[4].Value);
            Assert.Equal("Compared 4 left / 4 right files; 3 matches shown; "
                + "1 difference; 0 selected.",
                Find<Label>(form, "comparisonStatus").Text);
            grid.Sort(grid.Columns[4],
                System.ComponentModel.ListSortDirection.Ascending);
            Assert.Same(grid.Columns[4], grid.SortedColumn);
            Assert.Equal(4, grid.Rows.Count);
        });
    }

    [Fact]
    public void SingleActionColumn_SupportsManualEditsAndBothBulkDirections()
    {
        RunOnSta(() =>
        {
            using var form = CreateDialog(@"C:\site1", @"C:\site2",
                (_, _, _) => Task.FromResult<Guid?>(null));
            var left = new Dictionary<string, FolderItemSnapshot>(
                StringComparer.OrdinalIgnoreCase);
            var right = new Dictionary<string, FolderItemSnapshot>(
                StringComparer.OrdinalIgnoreCase);
            var differences = new List<FolderDifference>();
            DateTime baseline = new(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);
            foreach ((string name, int leftOffset, int rightOffset) in
                     new[]
                     {
                         ("left-newer.txt", 60, 0),
                         ("right-newer.txt", 0, 60),
                         ("similar-times.txt", 1, 0),
                     })
            {
                var leftItem = new FolderItemSnapshot(name, false, false,
                    100, baseline.AddSeconds(leftOffset));
                var rightItem = new FolderItemSnapshot(name, false, false,
                    200, baseline.AddSeconds(rightOffset));
                left.Add(name, leftItem);
                right.Add(name, rightItem);
                differences.Add(new FolderDifference(name,
                    FolderDifferenceKind.DifferentSize, leftItem, rightItem));
            }

            form.ShowComparisonResult(new FolderComparisonResult(@"C:\site1",
                @"C:\site2", differences, left, right));
            DataGridView grid = Find<DataGridView>(form, "comparisonGrid");
            Assert.Equal(5, grid.Columns.Cast<DataGridViewColumn>().Count(column => column.Visible));
            Assert.Equal("Action", grid.Columns[4].HeaderText);
            Assert.False(grid.Columns[4].ReadOnly);
            Assert.Empty(form.Controls.Find("compareSelectSuggested", true));

            Dictionary<string, string?> suggestions = grid.Rows
                .Cast<DataGridViewRow>()
                .ToDictionary(row => (string)row.Cells[0].Value!,
                    row => (string?)row.Cells[4].Value,
                    StringComparer.OrdinalIgnoreCase);
            Assert.Equal("Copy left → right", suggestions["left-newer.txt"]);
            Assert.Equal("Copy right → left", suggestions["right-newer.txt"]);
            Assert.Equal("Skip", suggestions["similar-times.txt"]);

            Dictionary<string, DataGridViewRow> rows = grid.Rows
                .Cast<DataGridViewRow>()
                .ToDictionary(row => (string)row.Cells[0].Value!,
                    StringComparer.OrdinalIgnoreCase);
            Assert.Contains("2 selected",
                Find<Label>(form, "comparisonStatus").Text);
            Assert.True(Find<RoundedButton>(form,
                "compareReviewActions").Enabled);

            rows["left-newer.txt"].Cells[4].Value = "Skip";
            rows["right-newer.txt"].Cells[4].Value = "Copy left → right";
            rows["similar-times.txt"].Cells[4].Value = "Copy right → left";
            Assert.Equal("Skip", rows["left-newer.txt"].Cells[4].Value);

            Click(BulkAction(form, "miCopyLeftToRight"));
            Assert.All(grid.Rows.Cast<DataGridViewRow>(), row =>
                Assert.Equal("Copy left → right", row.Cells[4].Value));
            Click(BulkAction(form, "miCopyRightToLeft"));
            Assert.All(grid.Rows.Cast<DataGridViewRow>(), row =>
                Assert.Equal("Copy right → left", row.Cells[4].Value));
            Assert.Contains("3 selected",
                Find<Label>(form, "comparisonStatus").Text);

            BulkAction(form, "miSkipAll").PerformClick();
            Assert.All(grid.Rows.Cast<DataGridViewRow>(), row =>
                Assert.Equal("Skip", row.Cells[4].Value));
            Assert.Contains("0 selected",
                Find<Label>(form, "comparisonStatus").Text);
            Assert.False(Find<RoundedButton>(form,
                "compareReviewActions").Enabled);
        });
    }

    [Fact]
    public void MissingItemsAreChosenForCopy_WhileConflictsRemainSkipped()
    {
        RunOnSta(() =>
        {
            using var form = CreateDialog(@"C:\site1", @"C:\site2",
                (_, _, _) => Task.FromResult<Guid?>(null));
            DateTime modified = new(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);
            var leftOnly = new FolderItemSnapshot("left-only.txt", false, false,
                100, modified);
            var rightOnly = new FolderItemSnapshot("right-only.txt", false, false,
                100, modified);
            var leftConflict = new FolderItemSnapshot("conflict", false, false,
                100, modified);
            var rightConflict = new FolderItemSnapshot("conflict", true, false,
                0, modified);
            FolderDifference[] differences =
            [
                new(leftOnly.RelativePath, FolderDifferenceKind.OnlyLeft,
                    leftOnly, null),
                new(rightOnly.RelativePath, FolderDifferenceKind.OnlyRight,
                    null, rightOnly),
                new(leftConflict.RelativePath, FolderDifferenceKind.TypeConflict,
                    leftConflict, rightConflict),
            ];
            form.ShowComparisonResult(new FolderComparisonResult(@"C:\site1",
                @"C:\site2", differences,
                new Dictionary<string, FolderItemSnapshot>
                {
                    [leftOnly.RelativePath] = leftOnly,
                    [leftConflict.RelativePath] = leftConflict,
                },
                new Dictionary<string, FolderItemSnapshot>
                {
                    [rightOnly.RelativePath] = rightOnly,
                    [rightConflict.RelativePath] = rightConflict,
                }));

            DataGridView grid = Find<DataGridView>(form, "comparisonGrid");
            Dictionary<string, DataGridViewRow> rows = grid.Rows
                .Cast<DataGridViewRow>()
                .ToDictionary(row => (string)row.Cells[0].Value!,
                    StringComparer.OrdinalIgnoreCase);
            Assert.Equal("Copy left → right",
                rows["left-only.txt"].Cells[4].Value);
            Assert.Equal("Copy right → left",
                rows["right-only.txt"].Cells[4].Value);
            Assert.Equal("Skip", rows["conflict"].Cells[4].Value);
            Assert.Contains("2 selected",
                Find<Label>(form, "comparisonStatus").Text);
            Click(BulkAction(form, "miCopyLeftToRight"));
            Assert.Equal("Copy left → right", rows["left-only.txt"].Cells[4].Value);
            Assert.Equal("Skip", rows["right-only.txt"].Cells[4].Value);
            Assert.Equal("Skip", rows["conflict"].Cells[4].Value);
            Click(BulkAction(form, "miCopyRightToLeft"));
            Assert.Equal("Skip", rows["left-only.txt"].Cells[4].Value);
            Assert.Equal("Copy right → left", rows["right-only.txt"].Cells[4].Value);
            Assert.Equal("Skip", rows["conflict"].Cells[4].Value);
        });
    }

    [Fact]
    public void Headers_SortAllColumnsWithoutSelectionHighlight()
    {
        RunOnSta(() =>
        {
            using var form = CreateDialog(@"C:\site1", @"C:\site2",
                (_, _, _) => Task.FromResult<Guid?>(null));
            DataGridView grid = Find<DataGridView>(form, "comparisonGrid");

            Assert.False(grid.EnableHeadersVisualStyles);
            Assert.Equal(ThemeManager.Surface,
                grid.ColumnHeadersDefaultCellStyle.BackColor);
            Assert.Equal(ThemeManager.Surface,
                grid.ColumnHeadersDefaultCellStyle.SelectionBackColor);
            Assert.Equal(ThemeManager.Text,
                grid.ColumnHeadersDefaultCellStyle.SelectionForeColor);
            Assert.All(grid.Columns.Cast<DataGridViewColumn>(), column =>
                Assert.Equal(DataGridViewColumnSortMode.Automatic, column.SortMode));

            var first = new FolderItemSnapshot("a.txt", false, false, 1,
                DateTime.UtcNow);
            var second = new FolderItemSnapshot("b.txt", false, false, 1,
                DateTime.UtcNow);
            form.ShowComparisonResult(new FolderComparisonResult(@"C:\site1",
                @"C:\site2", [],
                new Dictionary<string, FolderItemSnapshot>
                {
                    [first.RelativePath] = first,
                    [second.RelativePath] = second,
                },
                new Dictionary<string, FolderItemSnapshot>
                {
                    [first.RelativePath] = first,
                    [second.RelativePath] = second,
                }));

            Assert.Same(grid.Columns[0], grid.SortedColumn);
            Assert.Equal(SortOrder.Ascending, grid.SortOrder);
            grid.Sort(grid.Columns[0], System.ComponentModel.ListSortDirection.Descending);
            Assert.Equal("b.txt", grid.Rows[0].Cells[0].Value);
            Assert.Equal(SortOrder.Descending, grid.SortOrder);
        });
    }

    [Theory]
    [InlineData(1f, false)]
    [InlineData(1.5f, false)]
    [InlineData(2f, false)]
    [InlineData(2.5f, false)]
    [InlineData(1f, true)]
    [InlineData(1.5f, true)]
    [InlineData(2f, true)]
    [InlineData(2.5f, true)]
    public void CompareDialog_ScalesAllControlsAndUsesRoundedButtons(float scale, bool checksums)
    {
        RunOnSta(() =>
        {
            using var form = CreateDialog(
                @"\\192.0.2.116\sample-share\MultiExplorer-latest\a very long nested folder name\documents",
                @"\\192.0.2.116\sample-share\MultiExplorer-archive\a very long nested folder name\documents",
                (_, _, _) => Task.FromResult<Guid?>(null));

            Assert.Equal(AutoScaleMode.Dpi, form.AutoScaleMode);
            Assert.Equal(new SizeF(form.DeviceDpi, form.DeviceDpi), form.AutoScaleDimensions);
            Find<CheckBox>(form, "compareChecksums").Checked = checksums;

            RoundedButton[] buttons =
            [
                Find<RoundedButton>(form, "compareBrowseLeft"),
                Find<RoundedButton>(form, "compareBrowseRight"),
                Find<RoundedButton>(form, "btnTextCompare"),
                Find<RoundedButton>(form, "btnBulkActions"),
                Find<RoundedButton>(form, "compareAgain"),
                Find<RoundedButton>(form, "compareReviewActions"),
                Find<RoundedButton>(form, "compareClose"),
                Find<RoundedButton>(form, "btnDifferenceFilter"),
            ];
            DataGridView grid = Find<DataGridView>(form, "comparisonGrid");
            Size originalButtonSize = buttons[0].Size;
            int originalRowHeight = grid.RowTemplate.Height;
            int[] originalColumnWidths = grid.Columns.Cast<DataGridViewColumn>()
                .Select(column => column.Width).ToArray();

            form.Scale(new SizeF(scale, scale));
            form.PerformLayout();

            Assert.All(grid.Columns.Cast<DataGridViewColumn>(), column =>
            {
                Assert.Equal(DataGridViewAutoSizeColumnMode.None, column.AutoSizeMode);
                Assert.Equal((int)Math.Round(originalColumnWidths[column.Index] * scale), column.Width);
            });
            Assert.Equal(checksums, grid.Columns["leftChecksum"]!.Visible);
            Assert.Equal(checksums, grid.Columns["rightChecksum"]!.Visible);
            Assert.True(originalRowHeight >= grid.Font.Height);
            if (scale > 1f)
            {
                Assert.True(buttons[0].Width > originalButtonSize.Width);
                Assert.True(buttons[0].Height > originalButtonSize.Height);
            }
            AssertControlsFit(form);
            AssertNoOverlap(buttons);
            Assert.Equal(Find<RoundedButton>(form, "compareReviewActions").Top, Find<RoundedButton>(form, "compareClose").Top);
            Assert.Equal(Find<RoundedButton>(form, "compareReviewActions").Height, Find<RoundedButton>(form, "compareClose").Height);
        });
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    [InlineData(2.5f)]
    public void ReviewDialog_ScalesAllControlsAndUsesRoundedButtons(float scale)
    {
        RunOnSta(() =>
        {
            FolderSyncPlanItem[] plan =
            [
                new(FolderSyncAction.CopyLeftToRight,
                    @"C:\Data\Left\long example filename.txt",
                    @"C:\Data\Right",
                    @"C:\Data\Right\long example filename.txt"),
            ];
            using var form = new FolderSyncReviewDialog(plan);

            Assert.Equal(AutoScaleMode.Dpi, form.AutoScaleMode);
            Assert.Equal(new SizeF(form.DeviceDpi, form.DeviceDpi), form.AutoScaleDimensions);
            RoundedButton start = Find<RoundedButton>(form, "reviewStartOperations");
            RoundedButton cancel = Find<RoundedButton>(form, "reviewCancel");
            Size originalButtonSize = start.Size;

            form.Scale(new SizeF(scale, scale));
            form.PerformLayout();

            if (scale > 1f)
            {
                Assert.True(start.Width > originalButtonSize.Width);
                Assert.True(start.Height > originalButtonSize.Height);
            }
            AssertControlsFit(form);
            AssertNoOverlap([start, cancel]);
        });
    }

    private static T Find<T>(Control parent, string name) where T : Control =>
        Assert.IsAssignableFrom<T>(parent.Controls.Find(name, true).Single());

    private static void AssertControlsFit(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            // DataGridView retains old bounds for scrollbars after hiding them
            // when the scaled viewport becomes wide enough for its columns.
            if (child is ScrollBar && !child.Visible) continue;
            Assert.True(parent.ClientRectangle.Contains(child.Bounds),
                $"{child.GetType().Name} {child.Name} bounds {child.Bounds} exceed "
                + $"{parent.GetType().Name} {parent.Name} client area {parent.ClientRectangle}.");
            AssertControlsFit(child);
        }
    }

    private static void AssertNoOverlap(IReadOnlyList<RoundedButton> buttons)
    {
        for (int i = 0; i < buttons.Count; i++)
        {
            for (int j = i + 1; j < buttons.Count; j++)
            {
                if (buttons[i].Parent != buttons[j].Parent) continue;
                Assert.False(buttons[i].Bounds.IntersectsWith(buttons[j].Bounds),
                    $"Buttons {buttons[i].Name} and {buttons[j].Name} overlap.");
            }
        }
    }

    [Fact]
    public void ChecksumColumns_ShowFullValuesOnlyForChecksumComparisons()
    {
        RunOnSta(() =>
        {
            using var form = CreateDialog(@"C:\left", @"C:\right",
                (_, _, _) => Task.FromResult<Guid?>(null));
            var grid = Find<DataGridView>(form, "comparisonGrid");
            var checkbox = Find<CheckBox>(form, "compareChecksums");
            DataGridViewColumn leftColumn = grid.Columns["leftChecksum"]!;
            DataGridViewColumn rightColumn = grid.Columns["rightChecksum"]!;
            Assert.False(leftColumn.Visible);
            Assert.False(rightColumn.Visible);
            checkbox.Checked = true;
            Assert.True(leftColumn.Visible);
            Assert.True(rightColumn.Visible);
            Assert.True(leftColumn.ReadOnly);
            Assert.True(rightColumn.ReadOnly);

            string leftHash = new('A', 64);
            string rightHash = new('B', 64);
            var left = new FolderItemSnapshot("different.txt", false, false, 3,
                DateTime.UtcNow, leftHash);
            var right = left with { Checksum = rightHash };
            var matched = left with { RelativePath = "same.txt" };
            var leftOnly = left with { RelativePath = "left-only.txt" };
            var rightOnly = right with { RelativePath = "right-only.txt" };
            var folder = new FolderItemSnapshot("folder", true, false, 0, DateTime.MinValue);
            var link = new FolderItemSnapshot("link", false, true, 0, DateTime.MinValue);
            FolderDifference[] differences =
            [
                new(left.RelativePath, FolderDifferenceKind.DifferentContent, left, right),
                new(leftOnly.RelativePath, FolderDifferenceKind.OnlyLeft, leftOnly, null),
                new(rightOnly.RelativePath, FolderDifferenceKind.OnlyRight, null, rightOnly),
                new(folder.RelativePath, FolderDifferenceKind.OnlyLeft, folder, null),
                new(link.RelativePath, FolderDifferenceKind.ReparsePoint, link, null),
            ];
            var comparison = new FolderComparisonResult(@"C:\left", @"C:\right", differences,
                new[] { left, matched, leftOnly, folder, link }.ToDictionary(item => item.RelativePath),
                new[] { right, matched, rightOnly }.ToDictionary(item => item.RelativePath),
                ComparedChecksums: true);
            form.ShowComparisonResult(comparison);
            Dictionary<string, DataGridViewRow> rows = grid.Rows.Cast<DataGridViewRow>()
                .ToDictionary(row => (string)row.Cells[0].Value!);
            Assert.Equal(leftHash, rows["different.txt"].Cells["leftChecksum"].Value);
            Assert.Equal(rightHash, rows["different.txt"].Cells["rightChecksum"].Value);
            Assert.Equal(leftHash, rows["same.txt"].Cells["leftChecksum"].Value);
            Assert.Equal(leftHash, rows["same.txt"].Cells["rightChecksum"].Value);
            Assert.Equal(leftHash, rows["left-only.txt"].Cells["leftChecksum"].Value);
            Assert.Equal("—", rows["left-only.txt"].Cells["rightChecksum"].Value);
            Assert.Equal("—", rows["right-only.txt"].Cells["leftChecksum"].Value);
            Assert.Equal(rightHash, rows["right-only.txt"].Cells["rightChecksum"].Value);
            Assert.Equal("—", rows["folder"].Cells["leftChecksum"].Value);
            Assert.Equal("—", rows["link"].Cells["leftChecksum"].Value);
            Assert.Equal(leftHash, rows["different.txt"].Cells["leftChecksum"].ToolTipText);
            Assert.True(leftColumn.Width >= TextRenderer.MeasureText(leftHash, grid.Font).Width);
            Assert.True(rightColumn.Width >= TextRenderer.MeasureText(rightHash, grid.Font).Width);
            Assert.True(grid.Columns[4].Width < grid.Columns[2].Width);

            grid.Sort(rightColumn, System.ComponentModel.ListSortDirection.Ascending);
            Assert.Same(rightColumn, grid.SortedColumn);
            rows["same.txt"].Cells[4].Value = "Copy right → left";
            Assert.True(Find<RoundedButton>(form, "compareReviewActions").Enabled);

            checkbox.Checked = false;
            Assert.False(leftColumn.Visible);
            Assert.False(rightColumn.Visible);
            Assert.Empty(grid.Rows);
            Assert.False(Find<RoundedButton>(form, "compareReviewActions").Enabled);
        });
    }

    [Fact]
    public void ColumnWidths_AreIndependentAndSurviveComparisonsAndChecksumChanges()
    {
        RunOnSta(() =>
        {
            using var form = CreateDialog(@"C:\left", @"C:\right",
                (_, _, _) => Task.FromResult<Guid?>(null));
            var grid = Find<DataGridView>(form, "comparisonGrid");
            var checkbox = Find<CheckBox>(form, "compareChecksums");
            Assert.True(grid.AllowUserToResizeColumns);
            Assert.Equal((int)Math.Round(120f * form.DeviceDpi / 96f), grid.Columns[4].Width);
            Assert.All(grid.Columns.Cast<DataGridViewColumn>(), column =>
                Assert.Equal(DataGridViewTriState.True, column.Resizable));
            int[] widths = grid.Columns.Cast<DataGridViewColumn>()
                .Select(column => column.Width).ToArray();
            grid.Columns[4].Width = 90;
            widths[4] = 90;
            Assert.Equal(widths, grid.Columns.Cast<DataGridViewColumn>().Select(column => column.Width));

            checkbox.Checked = true;
            grid.Columns["leftChecksum"]!.Width = 240;
            grid.Columns["rightChecksum"]!.Width = 270;
            widths[5] = 240;
            widths[6] = 270;
            var item = new FolderItemSnapshot("file.txt", false, false, 3,
                DateTime.UtcNow, new string('A', 64));
            var items = new Dictionary<string, FolderItemSnapshot> { [item.RelativePath] = item };
            var comparison = new FolderComparisonResult(@"C:\left", @"C:\right", [], items, items, true);
            form.ShowComparisonResult(comparison);
            form.ShowComparisonResult(comparison);
            checkbox.Checked = false;
            checkbox.Checked = true;
            form.ShowComparisonResult(comparison);
            Assert.Equal(widths, grid.Columns.Cast<DataGridViewColumn>().Select(column => column.Width));

            form.Scale(new SizeF(1.5f, 1.5f));
            Assert.Equal(widths.Select(width => (int)Math.Round(width * 1.5f)),
                grid.Columns.Cast<DataGridViewColumn>().Select(column => column.Width));
        });
    }

    [Fact]
    public void BulkActions_IncludeAllMatchingFilesAndChecksumChangesInvalidateTheResult()
    {
        RunOnSta(() =>
        {
            using var form = CreateDialog(@"C:\left", @"C:\right", (_, _, _) => Task.FromResult<Guid?>(null));
            var items = Enumerable.Range(0, 1005).Select(index => new FolderItemSnapshot(
                $"file-{index:D4}.txt", false, false, 10, DateTime.UtcNow)).ToDictionary(item => item.RelativePath);
            var comparison = new FolderComparisonResult(@"C:\left", @"C:\right", [], items, items);
            form.ShowComparisonResult(comparison);
            var grid = Find<DataGridView>(form, "comparisonGrid");
            Assert.Equal(1005, grid.Rows.Count);
            Click(BulkAction(form, "miCopyLeftToRight"));
            Assert.All(grid.Rows.Cast<DataGridViewRow>(), row => Assert.Equal("Copy left → right", row.Cells[4].Value));
            var selections = grid.Rows.Cast<DataGridViewRow>().Select(row => new FolderSyncSelection(
                (FolderDifference)row.Tag!, FolderSyncAction.CopyLeftToRight));
            Assert.Equal(1005, FolderComparisonService.BuildPlan(comparison, selections).Count);

            Find<CheckBox>(form, "compareChecksums").Checked = true;
            Assert.Empty(grid.Rows);
            Assert.False(Find<RoundedButton>(form, "compareReviewActions").Enabled);
            Assert.False(BulkAction(form, "miCopyLeftToRight").Enabled);
            Assert.True(Find<RoundedButton>(form, "compareAgain").Enabled);
            Assert.Contains("Comparison option changed", Find<Label>(form, "comparisonStatus").Text);

            form.ShowComparisonResult(comparison with { ComparedChecksums = true });
            Assert.All(grid.Rows.Cast<DataGridViewRow>(), row => Assert.Equal("Same contents", row.Cells[1].Value));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DifferenceFilters_PreserveChoicesAndSortAndExcludeHiddenActionsFromReview(bool checksums)
    {
        RunOnSta(() =>
        {
            using var form = CreateDialog(@"C:\left", @"C:\right", (_, _, _) => Task.FromResult<Guid?>(null));
            FolderComparisonResult comparison = FilterComparison(checksums);
            form.ShowComparisonResult(comparison);
            var grid = Find<DataGridView>(form, "comparisonGrid");
            DataGridViewRow same = grid.Rows.Cast<DataGridViewRow>().Single(row =>
                row.Tag is FolderDifference { Kind: FolderDifferenceKind.Same });
            DataGridViewRow leftOnly = grid.Rows.Cast<DataGridViewRow>().Single(row =>
                row.Tag is FolderDifference { Kind: FolderDifferenceKind.OnlyLeft });
            same.Cells[4].Value = "Delete left";
            grid.Sort(grid.Columns[1], System.ComponentModel.ListSortDirection.Descending);

            Category(form, FolderDifferenceKind.Same).PerformClick();
            Category(form, FolderDifferenceKind.OnlyLeft).PerformClick();

            Assert.False(same.Visible);
            Assert.False(leftOnly.Visible);
            Assert.Same(grid.Columns[1], grid.SortedColumn);
            Assert.Equal(SortOrder.Descending, grid.SortOrder);
            Assert.Contains("Showing 7 of 9", Find<Label>(form, "lblDifferenceFilterStatus").Text);
            Click(BulkAction(form, "miSkipAll"));
            Assert.All(grid.Rows.Cast<DataGridViewRow>().Where(row => row.Visible),
                row => Assert.Equal("Skip", row.Cells[4].Value));
            Assert.Equal("Delete left", same.Cells[4].Value);
            Assert.Equal("Copy left → right", leftOnly.Cells[4].Value);
            Assert.False(Find<RoundedButton>(form, "compareReviewActions").Enabled);

            Click(BulkAction(form, "miCopyLeftToRight"));
            IReadOnlyList<FolderSyncSelection> selected = Selections(form);
            Assert.DoesNotContain(selected, item => item.Difference.Kind is FolderDifferenceKind.Same or FolderDifferenceKind.OnlyLeft);
            IReadOnlyList<FolderSyncPlanItem> plan = FolderComparisonService.BuildPlan(comparison, selected);
            Assert.NotEmpty(plan);
            Assert.DoesNotContain(plan, item => item.SourcePath.EndsWith("match.txt", StringComparison.OrdinalIgnoreCase)
                || item.SourcePath.EndsWith("OnlyLeft.txt", StringComparison.OrdinalIgnoreCase));

            Click(FilterAction(form, "miShowAllDifferences"));
            Assert.All(grid.Rows.Cast<DataGridViewRow>(), row => Assert.True(row.Visible));
            Assert.Equal("Delete left", same.Cells[4].Value);
            Assert.Equal("Copy left → right", leftOnly.Cells[4].Value);
            Assert.Same(grid.Columns[1], grid.SortedColumn);
            Assert.Contains(Selections(form), item => item.Difference.Kind == FolderDifferenceKind.Same
                && item.Action == FolderSyncAction.DeleteLeft);
        });
    }

    [Fact]
    public void DifferenceFilters_HidingEveryCategoryDisablesActionsAndShowAllRestoresRows()
    {
        RunOnSta(() =>
        {
            using var form = CreateDialog(@"C:\left", @"C:\right", (_, _, _) => Task.FromResult<Guid?>(null));
            form.ShowComparisonResult(FilterComparison(checksums: true));
            var grid = Find<DataGridView>(form, "comparisonGrid");
            foreach (FolderDifferenceKind kind in Enum.GetValues<FolderDifferenceKind>())
                Category(form, kind).Checked = false;

            Assert.Equal(9, grid.Rows.Count);
            Assert.DoesNotContain(grid.Rows.Cast<DataGridViewRow>(), row => row.Visible);
            Assert.Empty(Selections(form));
            Assert.Contains("Showing 0 of 9", Find<Label>(form, "lblDifferenceFilterStatus").Text);
            foreach (string name in new[] { "miCopyLeftToRight", "miCopyRightToLeft", "miSkipAll" })
                Assert.False(BulkAction(form, name).Enabled);
            Assert.False(Find<RoundedButton>(form, "compareReviewActions").Enabled);
            Assert.False(Find<RoundedButton>(form, "btnBulkActions").Enabled);
            Assert.True(Find<RoundedButton>(form, "btnDifferenceFilter").Enabled);
            Assert.True(FilterAction(form, "miShowAllDifferences").Enabled);

            Click(FilterAction(form, "miShowAllDifferences"));
            Assert.All(grid.Rows.Cast<DataGridViewRow>(), row => Assert.True(row.Visible));
            Assert.True(BulkAction(form, "miCopyLeftToRight").Enabled);
            Assert.False(FilterAction(form, "miShowAllDifferences").Enabled);
        });
    }

    [Fact]
    public void DifferenceFilters_RetainCategoriesAcrossComparisonsAndUpdateMatchLabels()
    {
        RunOnSta(() =>
        {
            using var form = CreateDialog(@"C:\left", @"C:\right", (_, _, _) => Task.FromResult<Guid?>(null));
            form.ShowComparisonResult(FilterComparison(checksums: false));
            Assert.StartsWith("Same size/time", Category(form, FolderDifferenceKind.Same).Text);
            ContextMenuStrip menu = Find<RoundedButton>(form, "btnDifferenceFilter").ContextMenuStrip!;
            ((ToolStripMenuItem)menu.Items["miHideMatchingDifferences"]!).PerformClick();
            Assert.False(Category(form, FolderDifferenceKind.Same).Checked);

            Find<CheckBox>(form, "compareChecksums").Checked = true;
            Assert.False(Find<RoundedButton>(form, "btnDifferenceFilter").Enabled);
            form.ShowComparisonResult(FilterComparison(checksums: true));
            Assert.StartsWith("Same contents", Category(form, FolderDifferenceKind.Same).Text);
            Assert.False(Category(form, FolderDifferenceKind.Same).Checked);
            Assert.DoesNotContain(Find<DataGridView>(form, "comparisonGrid").Rows.Cast<DataGridViewRow>(),
                row => row.Visible && row.Tag is FolderDifference { Kind: FolderDifferenceKind.Same });
        });
    }

    [Fact]
    public void DifferenceFilters_OnlyListCategoriesPresentInTheComparison()
    {
        RunOnSta(() =>
        {
            using var form = CreateDialog(@"C:\left", @"C:\right", (_, _, _) => Task.FromResult<Guid?>(null));
            form.ShowComparisonResult(FilterComparison(checksums: true));
            Category(form, FolderDifferenceKind.OnlyLeft).PerformClick();

            var match = new FolderItemSnapshot("match.txt", false, false, 10, DateTime.UtcNow, new string('A', 64));
            var items = new Dictionary<string, FolderItemSnapshot> { [match.RelativePath] = match };
            form.ShowComparisonResult(new FolderComparisonResult(@"C:\left", @"C:\right", [], items, items, true));

            foreach (FolderDifferenceKind kind in Enum.GetValues<FolderDifferenceKind>())
                Assert.Equal(kind == FolderDifferenceKind.Same, Category(form, kind).Available);
            Assert.Equal("All categories ▾", Find<RoundedButton>(form, "btnDifferenceFilter").Text);

            Category(form, FolderDifferenceKind.Same).PerformClick();
            Assert.True(Category(form, FolderDifferenceKind.Same).Available);
            Assert.True(Category(form, FolderDifferenceKind.Same).Enabled);
            Assert.Equal("0 of 1 categories ▾", Find<RoundedButton>(form, "btnDifferenceFilter").Text);

            form.ShowComparisonResult(FilterComparison(checksums: true));
            Assert.All(Enum.GetValues<FolderDifferenceKind>(), kind => Assert.True(Category(form, kind).Available));
            Assert.False(Category(form, FolderDifferenceKind.OnlyLeft).Checked);
            Assert.False(Category(form, FolderDifferenceKind.Same).Checked);

            form.ShowComparisonResult(new FolderComparisonResult(@"C:\left", @"C:\right", [],
                new Dictionary<string, FolderItemSnapshot>(), new Dictionary<string, FolderItemSnapshot>()));
            Assert.All(Enum.GetValues<FolderDifferenceKind>(), kind => Assert.False(Category(form, kind).Available));
            Assert.False(Find<RoundedButton>(form, "btnDifferenceFilter").Enabled);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DifferenceFilters_MenuDismissesOutsideClickAndEscape(bool dark)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async host =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                using var form = CreateDialog(@"C:\left", @"C:\right", (_, _, _) => Task.FromResult<Guid?>(null));
                form.ShowComparisonResult(FilterComparison(checksums: true));
                host.ClientSize = form.ClientSize;
                // Show the real controls without starting a scan of the model paths.
                host.Controls.Add(form.Controls[0]);
                RoundedButton filter = Find<RoundedButton>(host, "btnDifferenceFilter");
                ContextMenuStrip menu = filter.ContextMenuStrip!;
                var grid = Find<DataGridView>(host, "comparisonGrid");
                var leftPath = Find<TextBox>(host, "compareLeftPath");

                // Posted mouse messages go through the real WinForms menu filter.
                // Direct SendMessage/PerformClick calls bypass click-away handling.
                Click(filter);
                menu.Location = new Point(-30000, -30000);
                PostClick(leftPath, new Point(10, 10));
                await WaitForMenuDismissalAsync(menu);

                grid.CurrentCell = grid.Rows.Cast<DataGridViewRow>().Single(row =>
                    row.Tag is FolderDifference { Kind: FolderDifferenceKind.Same }).Cells[0];
                Click(filter);
                menu.Location = new Point(-30000, -30000);
                ToolStripMenuItem category = menu.Items.OfType<ToolStripMenuItem>()
                    .Single(item => item.Tag is FolderDifferenceKind.Same);
                PostClick(menu, new Point(category.Bounds.Left + 20, category.Bounds.Top + category.Height / 2));
                await Task.Delay(80);
                Assert.False(category.Checked);
                Assert.True(menu.Visible);
                PostClick(leftPath, new Point(10, 10));
                await WaitForMenuDismissalAsync(menu);

                Click(filter);
                menu.Location = new Point(-30000, -30000);
                ToolStripMenuItem leftOnly = menu.Items.OfType<ToolStripMenuItem>()
                    .Single(item => item.Tag is FolderDifferenceKind.OnlyLeft);
                PostClick(menu, new Point(leftOnly.Bounds.Left + 20, leftOnly.Bounds.Top + leftOnly.Height / 2));
                await Task.Delay(80);
                Assert.False(leftOnly.Checked);
                Assert.True(menu.Visible);
                // While the popup has mouse capture, an outside click can be
                // delivered to the popup itself with out-of-bounds coordinates.
                PostClick(menu, new Point(-20, -20));
                await WaitForMenuDismissalAsync(menu);

                foreach (Keys key in new[] { Keys.Escape, Keys.Enter })
                {
                    Click(filter);
                    menu.Location = new Point(-30000, -30000);
                    category.Select();
                    bool checkedBefore = category.Checked;
                    Assert.True(NativeMethods.PostMessage(menu.Handle, 0x0100, (IntPtr)key, IntPtr.Zero));
                    Assert.True(NativeMethods.PostMessage(menu.Handle, 0x0101, (IntPtr)key, IntPtr.Zero));
                    await WaitForMenuDismissalAsync(menu);
                    Assert.Equal(checkedBefore, category.Checked);
                    Assert.True(host.Visible);
                }

                Click(filter);
                menu.Location = new Point(-30000, -30000);
                ToolStripItem showAll = menu.Items["miShowAllDifferences"]!;
                PostClick(menu, new Point(showAll.Bounds.Left + 20, showAll.Bounds.Top + showAll.Height / 2));
                await WaitForMenuDismissalAsync(menu);
                Assert.All(grid.Rows.Cast<DataGridViewRow>(), row => Assert.True(row.Visible));
            }
            finally { ThemeManager.SetCurrent(previous); }
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task SyncMenus_DirectMouseMessagesDismissWithoutSwallowingInput(bool dark, bool actions)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async host =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                using var form = CreateDialog(@"C:\left", @"C:\right", (_, _, _) => Task.FromResult<Guid?>(null));
                form.ShowComparisonResult(FilterComparison(checksums: true));
                host.ClientSize = form.ClientSize;
                host.Controls.Add(form.Controls[0]);
                RoundedButton filter = Find<RoundedButton>(host, actions ? "btnBulkActions" : "btnDifferenceFilter");
                ContextMenuStrip menu = filter.ContextMenuStrip!;
                foreach (string name in new[] { "compareLeftPath", "lblDifferenceFilterStatus", "comparisonGrid" })
                {
                    Click(filter);
                    menu.Location = new Point(-30000, -30000);
                    Assert.True(menu.Visible);
                    Control target = Find<Control>(host, name);
                    bool received = false;
                    MouseEventHandler recordClick = (_, _) => received = true;
                    target.MouseDown += recordClick;
                    try
                    {
                        // SendMessage bypasses both Application message filters
                        // and the ToolStrip modal menu loop.
                        IntPtr point = (IntPtr)((10 << 16) | 10);
                        NativeMethods.SendMessageI(target.Handle, 0x0201, (IntPtr)1, point);
                        NativeMethods.SendMessageI(target.Handle, 0x0202, IntPtr.Zero, point);
                    }
                    finally { target.MouseDown -= recordClick; }
                    Assert.True(received);
                    await WaitForMenuDismissalAsync(menu);
                }

                Click(filter);
                Assert.True(menu.Visible);
                Click(filter);
                Assert.False(menu.Visible);
                Click(filter);
                Assert.True(menu.Visible);
                menu.Close();
            }
            finally { ThemeManager.SetCurrent(previous); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActionsMenu_PostedClicksAndEscapeDismissWithoutChangingActions(bool dark)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async host =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                using var form = CreateDialog(@"C:\left", @"C:\right", (_, _, _) => Task.FromResult<Guid?>(null));
                form.ShowComparisonResult(FilterComparison(checksums: true));
                host.ClientSize = form.ClientSize;
                host.Controls.Add(form.Controls[0]);
                var button = Find<RoundedButton>(host, "btnBulkActions");
                ContextMenuStrip menu = button.ContextMenuStrip!;
                FolderSyncSelection[] original = Selections(form).OrderBy(item => item.Difference.RelativePath).ToArray();
                foreach (string name in new[] { "compareLeftPath", "lblDifferenceFilterStatus", "comparisonGrid" })
                {
                    Click(button);
                    menu.Location = new Point(-30000, -30000);
                    Assert.True(menu.Visible);
                    PostClick(Find<Control>(host, name), new Point(10, 10));
                    await WaitForMenuDismissalAsync(menu);
                    Assert.Equal(original, Selections(form).OrderBy(item => item.Difference.RelativePath).ToArray());
                }
                Click(button);
                menu.Location = new Point(-30000, -30000);
                PostClick(menu, new Point(-20, -20));
                await WaitForMenuDismissalAsync(menu);
                Click(button);
                menu.Location = new Point(-30000, -30000);
                PostClick(button, new Point(10, 10));
                await WaitForMenuDismissalAsync(menu);
                Assert.Equal(original, Selections(form).OrderBy(item => item.Difference.RelativePath).ToArray());
                Click(button);
                menu.Location = new Point(-30000, -30000);
                menu.Items["miSkipAll"]!.Select();
                Assert.True(NativeMethods.PostMessage(menu.Handle, 0x0100, (IntPtr)Keys.Escape, IntPtr.Zero));
                Assert.True(NativeMethods.PostMessage(menu.Handle, 0x0101, (IntPtr)Keys.Escape, IntPtr.Zero));
                await WaitForMenuDismissalAsync(menu);
                Assert.Equal(original, Selections(form).OrderBy(item => item.Difference.RelativePath).ToArray());
                Click(button);
                menu.Location = new Point(-30000, -30000);
                menu.Items["miSkipAll"]!.Select();
                Assert.True(NativeMethods.PostMessage(menu.Handle, 0x0100, (IntPtr)Keys.Enter, IntPtr.Zero));
                Assert.True(NativeMethods.PostMessage(menu.Handle, 0x0101, (IntPtr)Keys.Enter, IntPtr.Zero));
                await WaitForMenuDismissalAsync(menu);
                Assert.All(Selections(form), selection => Assert.Equal(FolderSyncAction.Skip, selection.Action));
                Assert.True(host.Visible);
            }
            finally { ThemeManager.SetCurrent(previous); }
        });
    }

    private static void PostClick(Control target, Point location)
    {
        IntPtr position = (IntPtr)((location.Y << 16) | (location.X & 0xffff));
        Assert.True(NativeMethods.PostMessage(target.Handle, 0x0201, (IntPtr)1, position));
        Assert.True(NativeMethods.PostMessage(target.Handle, 0x0202, IntPtr.Zero, position));
    }

    private static async Task WaitForMenuDismissalAsync(ContextMenuStrip menu)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(2);
        while (menu.Visible && DateTime.UtcNow < deadline) await Task.Delay(15);
        Assert.False(menu.Visible);
    }

    private static ToolStripMenuItem Category(FolderCompareDialog form, FolderDifferenceKind kind) =>
        Find<RoundedButton>(form, "btnDifferenceFilter").ContextMenuStrip!.Items.OfType<ToolStripMenuItem>()
            .Single(item => item.Tag is FolderDifferenceKind category && category == kind);

    private static IReadOnlyList<FolderSyncSelection> Selections(FolderCompareDialog form) =>
        (IReadOnlyList<FolderSyncSelection>)typeof(FolderCompareDialog).GetMethod("GetSelections",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(form, null)!;

    private static FolderComparisonResult FilterComparison(bool checksums)
    {
        DateTime time = new(2026, 10, 27, 0, 0, 0, DateTimeKind.Utc);
        var left = new Dictionary<string, FolderItemSnapshot>();
        var right = new Dictionary<string, FolderItemSnapshot>();
        var differences = new List<FolderDifference>();
        foreach (FolderDifferenceKind kind in Enum.GetValues<FolderDifferenceKind>())
        {
            if (kind == FolderDifferenceKind.Same) continue;
            string name = kind + ".txt";
            FolderItemSnapshot? leftItem = kind == FolderDifferenceKind.OnlyRight ? null
                : new(name, false, kind == FolderDifferenceKind.ReparsePoint, 10, time, new string('A', 64));
            FolderItemSnapshot? rightItem = kind == FolderDifferenceKind.OnlyLeft ? null
                : new(name, kind == FolderDifferenceKind.TypeConflict, false,
                    kind == FolderDifferenceKind.DifferentSize ? 20 : 10, time.AddMinutes(1), new string('B', 64));
            if (leftItem is not null) left.Add(name, leftItem);
            if (rightItem is not null) right.Add(name, rightItem);
            differences.Add(new(name, kind, leftItem, rightItem));
        }
        var match = new FolderItemSnapshot("match.txt", false, false, 10, time, new string('C', 64));
        left.Add(match.RelativePath, match);
        right.Add(match.RelativePath, match);
        return new(@"C:\left", @"C:\right", differences, left, right, checksums);
    }

    [Fact]
    public async Task SyncCopies_StartOneBatchWithAllDestinationsAndBothDirections()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async _ =>
        {
            int calls = 0;
            IReadOnlyList<FileOperationCopyItem>? submitted = null;
            using var form = new FolderCompareDialog(@"C:\left", @"C:\right",
                (_, _, _) => throw new InvalidOperationException("Copies must use the shared batch."),
                items => { calls++; submitted = items; return Task.FromResult<Guid?>(Guid.NewGuid()); });
            FolderSyncPlanItem[] plan =
            [
                new(FolderSyncAction.CopyLeftToRight, @"C:\left\one\same.txt", @"C:\right\one", @"C:\right\one\same.txt"),
                new(FolderSyncAction.CopyRightToLeft, @"C:\right\two\same.txt", @"C:\left\two", @"C:\left\two\same.txt"),
                new(FolderSyncAction.DeleteLeft, @"C:\left\delete.txt", null, @"C:\left\delete.txt"),
            ];
            Assert.True(await form.StartCopiesAsync(plan));
            Assert.Equal(1, calls);
            Assert.Equal(new[]
            {
                new FileOperationCopyItem(plan[0].SourcePath, plan[0].DestinationDirectory!),
                new FileOperationCopyItem(plan[1].SourcePath, plan[1].DestinationDirectory!),
            }, submitted);
            Assert.True(await form.StartCopiesAsync([]));
            Assert.Equal(1, calls);
        });
    }

    [Fact]
    public async Task SyncPlan_StartsCopiesBeforeDeletionsAndDeletesNothingWhenCopiesCannotStart()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async _ =>
        {
            var order = new List<string>();
            var deleted = new List<string[]>();
            using var refusesCopies = new FolderCompareDialog(@"C:\left", @"C:\right",
                (_, paths, _) => { order.Add("delete"); deleted.Add(paths.ToArray()); return Task.FromResult<Guid?>(Guid.NewGuid()); },
                _ => { order.Add("copy"); return Task.FromResult<Guid?>(null); });
            FolderSyncPlanItem[] plan =
            [
                new(FolderSyncAction.CopyLeftToRight, @"C:\left\one.txt", @"C:\right", @"C:\right\one.txt"),
                new(FolderSyncAction.DeleteLeft, @"C:\left\gone.txt", null, @"C:\left\gone.txt"),
            ];

            string? failure = await refusesCopies.StartPlanAsync(plan);

            Assert.NotNull(failure);
            Assert.Contains("nothing was deleted", failure);
            Assert.Empty(deleted);
            Assert.Equal(["copy"], order);

            // When both halves start, the copies are still dispatched first.
            order.Clear();
            using var accepts = new FolderCompareDialog(@"C:\left", @"C:\right",
                (_, paths, _) => { order.Add("delete"); deleted.Add(paths.ToArray()); return Task.FromResult<Guid?>(Guid.NewGuid()); },
                _ => { order.Add("copy"); return Task.FromResult<Guid?>(Guid.NewGuid()); });
            Assert.Null(await accepts.StartPlanAsync(plan));
            Assert.Equal(["copy", "delete"], order);
            Assert.Equal([@"C:\left\gone.txt"], Assert.Single(deleted));
        });
    }

    private static FolderCompareDialog CreateDialog(string left, string right,
        Func<FileOperationKind, IEnumerable<string>, string?, Task<Guid?>> startOperation) =>
        new(left, right, startOperation, _ => Task.FromResult<Guid?>(null));

    private static void Click(RoundedButton button) => button.GetType().GetMethod("OnClick",
        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
        .Invoke(button, [EventArgs.Empty]);

    private static void Click(ToolStripMenuItem item) => item.PerformClick();

    private static ToolStripMenuItem BulkAction(Control parent, string name) =>
        (ToolStripMenuItem)Find<RoundedButton>(parent, "btnBulkActions").ContextMenuStrip!.Items[name]!;

    private static ToolStripMenuItem FilterAction(Control parent, string name) =>
        (ToolStripMenuItem)Find<RoundedButton>(parent, "btnDifferenceFilter").ContextMenuStrip!.Items[name]!;

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw failure;
    }
}
