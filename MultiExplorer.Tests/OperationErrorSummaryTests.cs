namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class OperationErrorSummaryTests
{
    [Theory]
    [InlineData(1F)] [InlineData(1.5F)] [InlineData(2F)] [InlineData(2.5F)]
    public Task ErrorsAndActionsRemainVisibleAtMinimumSize(float scale) =>
        PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            var errors = new OperationErrorAggregator("Archive creation");
            errors.AddError(@"C:\fixture\first.txt", "Access denied");
            errors.AddError(@"C:\fixture\second.txt", "File is locked");
            errors.AddError(@"C:\fixture\third.txt", string.Concat(Enumerable.Repeat("A long error description. ", 12)));
            int logRequests = 0;
            using var form = new OperationErrorSummaryForm(errors, "Archive creation", () => logRequests++);
            form.StartPosition = FormStartPosition.Manual;
            form.Location = owner.Location;
            form.Scale(new SizeF(scale, scale));
            form.Size = form.MinimumSize;
            form.Show(owner);
            form.PerformLayout();
            var grid = (DataGridView)form.Controls.Find("dgvErrors", true).Single();
            Assert.Equal(3, grid.RowCount);
            Assert.InRange(grid.GetRowDisplayRectangle(2, false).Bottom, 1, grid.ClientSize.Height);
            foreach (DataGridViewRow row in grid.Rows)
            {
                Assert.Equal(row.Cells["colReason"].Value, row.Cells["colReason"].ToolTipText);
                Assert.Equal(row.Cells["colPath"].Value, row.Cells["colPath"].ToolTipText);
            }
            Assert.Equal(3, grid.Rows.Cast<DataGridViewRow>().Select(row => row.Cells["colReason"].Value).Distinct().Count());
            Assert.Equal(new[] { "Access denied", "File is locked" },
                grid.Rows.Cast<DataGridViewRow>().Select(row => Convert.ToString(row.Cells["colReason"].Value))
                    .Where(reason => reason is "Access denied" or "File is locked").Order().ToArray());
            foreach (string name in new[] { "lblHeading", "lblSummary", "dgvErrors", "btnClose", "btnViewLog" })
            {
                Control control = form.Controls.Find(name, true).Single();
                Assert.True(control.Visible);
                Rectangle bounds = form.RectangleToClient(control.RectangleToScreen(control.ClientRectangle));
                Assert.True(form.ClientRectangle.Contains(bounds), $"{name} is clipped at {scale * 100}%: {bounds}.");
            }
            var log = (RoundedButton)form.Controls.Find("btnViewLog", true).Single();
            log.PerformClick();
            Assert.Equal(1, logRequests);
            form.Close();
            return Task.CompletedTask;
        });
}

