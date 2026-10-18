namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class FolderCompareDialogTests
{
    [Fact]
    public void EditingFolderPaths_ClearsResultsUntilComparedAgain()
    {
        RunOnSta(() =>
        {
            using var form = new FolderCompareDialog(@"C:\site1", @"C:\site2",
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
            using var form = new FolderCompareDialog(@"C:\site1", @"C:\site2",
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
            using var form = new FolderCompareDialog(@"C:\site1", @"C:\site2",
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
            Assert.True(Find<RoundedButton>(form,
                "compareCopyAllLeftToRight").Enabled);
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
            using var form = new FolderCompareDialog(@"C:\site1", @"C:\site2",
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
            using var form = new FolderCompareDialog(@"C:\site1", @"C:\site2",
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

            Click(Find<RoundedButton>(form, "compareCopyAllLeftToRight"));
            Assert.All(grid.Rows.Cast<DataGridViewRow>(), row =>
                Assert.Equal("Copy left → right", row.Cells[4].Value));
            Click(Find<RoundedButton>(form, "compareCopyAllRightToLeft"));
            Assert.All(grid.Rows.Cast<DataGridViewRow>(), row =>
                Assert.Equal("Copy right → left", row.Cells[4].Value));
            Assert.Contains("3 selected",
                Find<Label>(form, "comparisonStatus").Text);

            RoundedButton skipAll = Find<RoundedButton>(form, "compareSkipAll");
            skipAll.GetType().GetMethod("OnClick",
                System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(skipAll, [EventArgs.Empty]);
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
            using var form = new FolderCompareDialog(@"C:\site1", @"C:\site2",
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
            Click(Find<RoundedButton>(form, "compareCopyAllLeftToRight"));
            Assert.Equal("Copy left → right", rows["left-only.txt"].Cells[4].Value);
            Assert.Equal("Skip", rows["right-only.txt"].Cells[4].Value);
            Assert.Equal("Skip", rows["conflict"].Cells[4].Value);
            Click(Find<RoundedButton>(form, "compareCopyAllRightToLeft"));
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
            using var form = new FolderCompareDialog(@"C:\site1", @"C:\site2",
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
            using var form = new FolderCompareDialog(
                @"\\192.168.1.116\storage_sdb\MultiExplorer-latest\a very long nested folder name\documents",
                @"\\192.168.1.116\storage_sdb\MultiExplorer-archive\a very long nested folder name\documents",
                (_, _, _) => Task.FromResult<Guid?>(null));

            Assert.Equal(AutoScaleMode.Dpi, form.AutoScaleMode);
            Assert.Equal(new SizeF(96f, 96f), form.AutoScaleDimensions);
            Find<CheckBox>(form, "compareChecksums").Checked = checksums;

            RoundedButton[] buttons =
            [
                Find<RoundedButton>(form, "compareBrowseLeft"),
                Find<RoundedButton>(form, "compareBrowseRight"),
                Find<RoundedButton>(form, "compareCopyAllLeftToRight"),
                Find<RoundedButton>(form, "compareCopyAllRightToLeft"),
                Find<RoundedButton>(form, "compareSkipAll"),
                Find<RoundedButton>(form, "compareAgain"),
                Find<RoundedButton>(form, "compareReviewActions"),
                Find<RoundedButton>(form, "compareClose"),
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
            Assert.Equal(buttons[6].Top, buttons[7].Top);
            Assert.Equal(buttons[6].Height, buttons[7].Height);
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
            Assert.Equal(new SizeF(96f, 96f), form.AutoScaleDimensions);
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
            using var form = new FolderCompareDialog(@"C:\left", @"C:\right",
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
            using var form = new FolderCompareDialog(@"C:\left", @"C:\right",
                (_, _, _) => Task.FromResult<Guid?>(null));
            var grid = Find<DataGridView>(form, "comparisonGrid");
            var checkbox = Find<CheckBox>(form, "compareChecksums");
            Assert.True(grid.AllowUserToResizeColumns);
            Assert.Equal(120, grid.Columns[4].Width);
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
            using var form = new FolderCompareDialog(@"C:\left", @"C:\right", (_, _, _) => Task.FromResult<Guid?>(null));
            var items = Enumerable.Range(0, 1005).Select(index => new FolderItemSnapshot(
                $"file-{index:D4}.txt", false, false, 10, DateTime.UtcNow)).ToDictionary(item => item.RelativePath);
            var comparison = new FolderComparisonResult(@"C:\left", @"C:\right", [], items, items);
            form.ShowComparisonResult(comparison);
            var grid = Find<DataGridView>(form, "comparisonGrid");
            Assert.Equal(1005, grid.Rows.Count);
            Click(Find<RoundedButton>(form, "compareCopyAllLeftToRight"));
            Assert.All(grid.Rows.Cast<DataGridViewRow>(), row => Assert.Equal("Copy left → right", row.Cells[4].Value));
            var selections = grid.Rows.Cast<DataGridViewRow>().Select(row => new FolderSyncSelection(
                (FolderDifference)row.Tag!, FolderSyncAction.CopyLeftToRight));
            Assert.Equal(1005, FolderComparisonService.BuildPlan(comparison, selections).Count);

            Find<CheckBox>(form, "compareChecksums").Checked = true;
            Assert.Empty(grid.Rows);
            Assert.False(Find<RoundedButton>(form, "compareReviewActions").Enabled);
            Assert.False(Find<RoundedButton>(form, "compareCopyAllLeftToRight").Enabled);
            Assert.True(Find<RoundedButton>(form, "compareAgain").Enabled);
            Assert.Contains("Comparison option changed", Find<Label>(form, "comparisonStatus").Text);

            form.ShowComparisonResult(comparison with { ComparedChecksums = true });
            Assert.All(grid.Rows.Cast<DataGridViewRow>(), row => Assert.Equal("Same contents", row.Cells[1].Value));
        });
    }

    private static void Click(RoundedButton button) => button.GetType().GetMethod("OnClick",
        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
        .Invoke(button, [EventArgs.Empty]);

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
