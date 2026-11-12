using System.Reflection;
using Xunit.Abstractions;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class ParentNavigationSelectionTests(ITestOutputHelper output)
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData(@"C:\books\author", @"C:\books", @"C:\books\author")]
    [InlineData(@"C:\books\author\series", @"C:\books", @"C:\books\author")]
    [InlineData(@"C:\BOOKS\author\", @"c:\books\", @"C:\BOOKS\author")]
    [InlineData(@"C:\books", @"C:\", @"C:\books")]
    [InlineData(@"C:\books", @"C:\books", null)]
    [InlineData(@"C:\books", @"C:\books\author", null)]
    [InlineData(@"C:\books\author", @"C:\other", null)]
    [InlineData("", @"C:\books", null)]
    public void ParentNavigation_SelectsOnlyTheChildOfAnAncestor(string previous, string destination, string? expected) =>
        Assert.Equal(expected, ManagedDetailsListView.GetParentNavigationChild(previous, destination));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BlankDoubleClick_KeepsTheDepartedFolderSelectedThroughRefreshes(bool virtualRows)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.ParentNavigation.");
        string child = Directory.CreateDirectory(Path.Combine(root.FullName, "z-return-here")).FullName;
        string other = Directory.CreateDirectory(Path.Combine(root.FullName, "aaa-other")).FullName;
        if (virtualRows)
            for (int index = 0; index < 520; index++)
                Directory.CreateDirectory(Path.Combine(root.FullName, $"filler-{index:D4}"));
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                using var pane = new PanelView { Dock = DockStyle.Fill };
                using var text = new TextBox { Dock = DockStyle.Bottom };
                form.Controls.Add(pane);
                form.Controls.Add(text);
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                pane.InitialBrowserReady += (_, _) => ready.TrySetResult();
                pane.Launch([child]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
                output.WriteLine("Initial folder is ready.");
                var list = (ManagedDetailsListView)typeof(PanelView)
                    .GetField("_managedDetailsListView", Hidden)!.GetValue(pane)!;
                await UntilAsync(() => list.Visible && list.HasCompletedLoad(child));
                list.Focus();
                var point = new Point(list.ClientSize.Width / 2, list.ClientSize.Height - 10);
                IntPtr coordinates = (IntPtr)((point.Y << 16) | (point.X & 0xffff));
                for (int click = 0; click < 2; click++)
                {
                    Assert.True(NativeMethods.PostMessage(list.Handle,
                        click == 0 ? 0x0201u : 0x0203u, (IntPtr)1, coordinates));
                    Assert.True(NativeMethods.PostMessage(list.Handle, 0x0202, IntPtr.Zero, coordinates));
                }
                await UntilAsync(() => list.Visible && list.HasCompletedLoad(root.FullName)
                    && list.SelectedPath == child);
                output.WriteLine("Parent navigation selected the departed folder.");
                Assert.Equal(virtualRows, list.VirtualMode);
                AssertSelection(list, child);

                int loads = 0;
                list.DirectoryLoadCompleted += (_, _) => loads++;
                text.Focus();
                pane.RefreshCurrentFolder();
                await UntilAsync(() => loads > 0 && list.HasCompletedLoad(root.FullName));
                output.WriteLine("Explicit refresh completed.");
                AssertSelection(list, child);
                Assert.True(text.Focused);

                int before = loads;
                Directory.CreateDirectory(Path.Combine(root.FullName, "external-change"));
                await UntilAsync(() => loads > before && list.Items.Count == (virtualRows ? 523 : 3));
                output.WriteLine("Watcher refresh completed.");
                AssertSelection(list, child);
                Assert.True(text.Focused);

                int index = Enumerable.Range(0, list.Items.Count).Single(i => list.Items[i].Tag as string == other);
                list.SelectedIndices.Clear();
                list.Items[index].Selected = true;
                list.Items[index].Focused = true;
                list.Items[index].EnsureVisible();
                before = loads;
                pane.RefreshCurrentFolder();
                await UntilAsync(() => loads > before && list.HasCompletedLoad(root.FullName));
                output.WriteLine("Later user selection survived another refresh.");
                AssertSelection(list, other);
                Assert.True(text.Focused);
            });
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(child);
            DirectorySnapshotCache.Invalidate(root.FullName);
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SelectionRequest_IsCancelledWhenNavigationChanges(bool requestBeforeLoad)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.ParentSelectionCancel.");
        string child = Directory.CreateDirectory(Path.Combine(root.FullName, "child")).FullName;
        string other = Directory.CreateDirectory(Path.Combine(root.FullName, "other")).FullName;
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                using var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
                form.Controls.Add(list);
                if (requestBeforeLoad) list.SelectAfterNavigation(root.FullName, child);
                list.ShowDirectory(root.FullName, true);
                if (!requestBeforeLoad) list.SelectAfterNavigation(root.FullName, child);
                list.ShowDirectory(other, true);
                await UntilAsync(() => list.HasCompletedLoad(other));
                list.ShowDirectory(root.FullName, true);
                await UntilAsync(() => list.HasCompletedLoad(root.FullName));
                Assert.Null(list.SelectedPath);
                Assert.Null(list.FocusedItem);
            });
        }
        finally { DirectorySnapshotCache.Invalidate(root.FullName); root.Delete(recursive: true); }
    }

    private static void AssertSelection(ManagedDetailsListView list, string path)
    {
        Assert.Equal(path, list.SelectedPath);
        Assert.Equal(path, list.FocusedItem?.Tag);
        Assert.Single(list.SelectedPaths);
        Rectangle row = list.GetItemRect(list.FocusedItem!.Index);
        Assert.True(row.Top >= 0 && row.Bottom <= list.ClientSize.Height,
            $"The selected folder is outside the visible list: {row}.");
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }
}
