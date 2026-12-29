using System.Reflection;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class FilterKeyboardNavigationTests
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData(Keys.Down, 0)]
    [InlineData(Keys.Up, 2)]
    public Task ArrowsEnterResultsAndContinueNativeRowNavigation(Keys key, int expected) =>
        WithFilterAsync(async (_, list, filter, _) =>
        {
            RenameTestKeys.Dispatch(filter, filter.Handle, key);
            Assert.True(list.Focused);
            Assert.Equal(expected, list.FocusedItem?.Index);
            Assert.Equal(expected, Assert.Single(list.SelectedIndices.Cast<int>()));
            RenameTestKeys.Dispatch(list, list.Handle, key);
            Assert.Equal(1, list.FocusedItem?.Index);
            await Task.CompletedTask;
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task TabCyclesBetweenFilterAndResultsWithoutChangingSelection(bool reverse) =>
        WithFilterAsync(async (_, list, filter, elsewhere) =>
        {
            list.Items[1].Selected = true;
            list.Items[2].Selected = true;
            list.Items[1].Focused = true;
            filter.Select(2, 0);
            Keys modifiers = reverse ? Keys.Shift : Keys.None;
            for (int cycle = 0; cycle < 3; cycle++)
            {
                RenameTestKeys.Dispatch(filter, filter.Handle, Keys.Tab, modifiers);
                Assert.True(list.Focused);
                Assert.Equal(1, list.FocusedItem?.Index);
                Assert.Equal([1, 2], list.SelectedIndices.Cast<int>());
                RenameTestKeys.Dispatch(list, list.Handle, Keys.Tab, modifiers);
                Assert.True(filter.Focused);
                Assert.Equal(2, filter.SelectionStart);
                Assert.False(elsewhere.Focused);
            }
            await Task.CompletedTask;
        });

    [Theory]
    [InlineData(Keys.Down, 0)]
    [InlineData(Keys.Up, 2)]
    public Task ArrowBeforeResultsArriveKeepsFocusAndSelectsTheRequestedBoundary(Keys key, int expected) =>
        WithFilterAsync(async (_, list, filter, _) =>
        {
            Assert.Equal(0, list.VirtualListSize);
            RenameTestKeys.Dispatch(filter, filter.Handle, key);
            Assert.True(list.Focused);
            await UntilAsync(() => list.VirtualListSize == 3);
            Assert.True(list.Focused);
            Assert.Equal(expected, list.FocusedItem?.Index);
            Assert.Equal(expected, Assert.Single(list.SelectedIndices.Cast<int>()));
        }, waitForResults: false);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task LoadingResultsDoesNotStealFocusAfterTheUserLeaves(bool returnToFilter) =>
        WithFilterAsync(async (_, list, filter, elsewhere) =>
        {
            RenameTestKeys.Dispatch(filter, filter.Handle, Keys.Down);
            if (returnToFilter) RenameTestKeys.Dispatch(list, list.Handle, Keys.Tab);
            else elsewhere.Focus();
            await UntilAsync(() => list.VirtualListSize == 3);
            Assert.True(returnToFilter ? filter.Focused : elsewhere.Focused);
        }, waitForResults: false);

    [Fact]
    public Task EmptyResultsRemainKeyboardAccessibleAndEscapeEndsFiltering() =>
        WithFilterAsync(async (_, list, filter, _) =>
        {
            filter.Text = "no matches here";
            await UntilAsync(() => list.VirtualListSize == 0);
            RenameTestKeys.Dispatch(filter, filter.Handle, Keys.Down);
            Assert.True(list.Focused);
            Assert.Empty(list.SelectedIndices);
            RenameTestKeys.Dispatch(list, list.Handle, Keys.Tab);
            Assert.True(filter.Focused);
            RenameTestKeys.Dispatch(filter, filter.Handle, Keys.Escape);
            Assert.False(list.Visible);
            Assert.False(filter.Visible);
        });

    private static async Task WithFilterAsync(Func<PanelView, ListView, TextBox, TextBox, Task> action,
        bool waitForResults = true)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.FilterKeyboard.Tests.");
        Directory.CreateDirectory(Path.Combine(root.FullName, "match-folder"));
        await File.WriteAllTextAsync(Path.Combine(root.FullName, "match-a.txt"), "first");
        await File.WriteAllTextAsync(Path.Combine(root.FullName, "match-b.txt"), "second");
        await File.WriteAllTextAsync(Path.Combine(root.FullName, "ignored.txt"), "keep");
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                using var panel = new PanelView { Dock = DockStyle.Fill };
                using var elsewhere = new TextBox { Dock = DockStyle.Bottom };
                owner.Controls.Add(panel);
                owner.Controls.Add(elsewhere);
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                panel.InitialBrowserReady += (_, _) => ready.TrySetResult();
                panel.Launch([root.FullName]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
                ManagedDetailsListView details = Field<ManagedDetailsListView>(panel, "_managedDetailsListView");
                await UntilAsync(() => details.Visible && details.HasCompletedLoad(root.FullName));
                TextBox filter = Field<TextBox>(panel, "_filterTextBox");
                ListView list = Field<ListView>(panel, "_filterListView");
                filter.Text = "match";
                if (waitForResults) await UntilAsync(() => list.VirtualListSize == 3);
                filter.Focus();
                Assert.True(filter.Focused);
                await action(panel, list, filter, elsewhere);
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(root.FullName);
            root.Delete(recursive: true);
        }
    }

    private static T Field<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, Hidden)!.GetValue(instance)!;

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }
}
