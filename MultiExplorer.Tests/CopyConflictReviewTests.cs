using System.Drawing;
using System.Windows.Forms;

namespace MultiExplorer.Tests;

public sealed class CopyConflictReviewTests
{
    [Fact]
    public void Choices_OnlyCopySelectedSourcesAndKeepUnselectedDestinations()
    {
        CopyPlan plan = MakePlan(4);
        var selection = new CopyConflictSelection(plan);
        selection.Select(0, source: true, selected: true); // Replace.
        selection.Select(1, source: false, selected: true); // Destination only.
        selection.Select(2, source: true, selected: true);
        selection.Select(2, source: false, selected: true); // Keep both.
        CopyPlan selected = selection.CreatePlan();
        Assert.Equal(3, selected.ReviewedItems.Count); // Includes the new file.
        Assert.Contains(selected.ReviewedItems, item => item.Source.EndsWith("0.txt") && item.ReplaceExisting);
        Assert.Contains(selected.ReviewedItems, item => item.Source.EndsWith("2.txt") && !item.ReplaceExisting);
        Assert.DoesNotContain(selected.ReviewedItems, item => item.Source.EndsWith("1.txt") || item.Source.EndsWith("3.txt"));
        Assert.Equal(3, selected.GetMetrics(CopyConflictChoice.ChoosePerFile).ItemCount);
        Assert.Equal(30UL, selected.GetMetrics(CopyConflictChoice.ChoosePerFile).TotalBytes);
    }

    [Fact]
    public void SkipMatching_OverridesBothSelectionsAndRestoresThemWhenCleared()
    {
        var selection = new CopyConflictSelection(MakePlan(4));
        selection.SelectAll(source: true, selected: true);
        selection.SelectAll(source: false, selected: true);
        Assert.Equal(2, selection.MatchingCount);
        selection.SkipMatching = true;
        Assert.False(selection.IsSelected(0, source: true));
        Assert.False(selection.IsSelected(0, source: false));
        selection.Select(0, source: true, selected: true);
        Assert.Equal(3, selection.CreatePlan().ReviewedItems.Count);
        selection.SkipMatching = false;
        Assert.True(selection.IsSelected(0, source: true));
        Assert.True(selection.IsSelected(0, source: false));
        Assert.Equal(5, selection.CreatePlan().ReviewedItems.Count);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    [InlineData(2.5f)]
    public async Task Review_VirtualRowsSelectionsAndLayoutSurviveScalingAsync(float scale)
    {
        await OnStaAsync(() =>
        {
            using var dialog = new CopyConflictReviewDialog(MakePlan(10_000));
            Assert.Equal(AutoScaleMode.Dpi, dialog.AutoScaleMode);
            // WinForms updates the design baseline to the monitor DPI during construction.
            Assert.Equal(new SizeF(dialog.DeviceDpi, dialog.DeviceDpi), dialog.AutoScaleDimensions);
            dialog.Scale(new SizeF(scale, scale));
            dialog.Show();
            dialog.PerformLayout();
            Control[] controls = Descendants(dialog).ToArray();
            DataGridView grid = Assert.Single(controls.OfType<DataGridView>());
            Assert.True(grid.VirtualMode);
            Assert.Equal(10_000, grid.RowCount);
            Assert.True(grid.RowTemplate.Height >= 104 * scale - 1);
            grid[0, 9999].Value = true;
            grid[2, 9999].Value = true;
            grid.FirstDisplayedScrollingRowIndex = 9999;
            Assert.Contains(dialog.SelectedPlan.ReviewedItems, item => item.Source.EndsWith("9999.txt") && !item.ReplaceExisting);
            foreach (Button button in controls.OfType<Button>())
            {
                Assert.IsType<RoundedButton>(button);
                Size text = TextRenderer.MeasureText(button.Text, button.Font);
                Assert.True(button.Width >= text.Width + button.Padding.Horizontal);
                Assert.True(button.Height >= text.Height + button.Padding.Vertical);
            }
            // Internal scrollbars are managed by DataGridView and may be hidden.
            foreach (Control control in controls.Where(control => control.Parent is not DataGridView))
                Assert.True(control.Parent!.ClientRectangle.Contains(control.Bounds),
                    $"{control.GetType().Name} '{control.Text}' {control.Bounds} exceeds {control.Parent.ClientRectangle}");
            dialog.Scale(new SizeF(1 / scale, 1 / scale));
            Assert.InRange(grid.RowTemplate.Height, 103, 105);
            Assert.True((bool)grid[0, 9999].Value!);
            Assert.True((bool)grid[2, 9999].Value!);
            Assert.Equal("Continue", Assert.IsType<RoundedButton>(dialog.AcceptButton).Text);
            Assert.Equal("Cancel", Assert.IsType<RoundedButton>(dialog.CancelButton).Text);
        });
    }

    internal static CopyPlan MakePlan(int count)
    {
        DateTime time = new(2026, 10, 14, 0, 0, 0, DateTimeKind.Utc);
        return new(new(count + 1, (ulong)(count + 1) * 10, true), count,
            [new CopyCandidate(@"C:\Source\new.txt", @"C:\Destination") { ItemCount = 1, Bytes = 10 }])
        {
            ConflictItems = Enumerable.Range(0, count).Select(index => new CopyConflict(
                new CopyCandidate($@"C:\Source\{index}.txt", @"C:\Destination") { ItemCount = 1, Bytes = 10 },
                new($@"C:\Source\{index}.txt", FileAttributes.Normal, 10, time),
                new($@"C:\Destination\{index}.txt", FileAttributes.Normal, index % 2 == 0 ? 10 : 20, time))).ToArray(),
        };
    }

    private static IEnumerable<Control> Descendants(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(child => new[] { child }.Concat(Descendants(child)));

    private static Task OnStaAsync(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completion.SetResult(); }
            catch (Exception ex) { completion.SetException(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }
}
