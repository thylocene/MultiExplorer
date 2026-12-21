using System.Reflection;
using Xunit.Abstractions;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class ParentNavigationSelectionTests(ITestOutputHelper output)
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public async Task Backspace_DuringParentLoadingContinuesUpAndIgnoresLateRows()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.PendingBackspace.");
        string middle = root.CreateSubdirectory("middle").FullName;
        string child = Directory.CreateDirectory(Path.Combine(middle, "child")).FullName;
        var pending = new TaskCompletionSource<DirectorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                using var pane = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(pane);
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                pane.InitialBrowserReady += (_, _) => ready.TrySetResult();
                pane.Launch([child]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
                var list = (ManagedDetailsListView)typeof(PanelView)
                    .GetField("_managedDetailsListView", Hidden)!.GetValue(pane)!;
                await UntilAsync(() => list.Visible && list.HasCompletedLoad(child));
                FieldInfo loaderField = typeof(ManagedDetailsListView).GetField("_snapshotLoader", Hidden)!;
                var loader = (Func<string, CancellationToken, Task<DirectorySnapshot>>)loaderField.GetValue(list)!;
                loaderField.SetValue(list, (Func<string, CancellationToken, Task<DirectorySnapshot>>)((path, cancellationToken) =>
                    ExplorerHost.PathsReferToSameFolder(path, middle)
                        ? pending.Task.WaitAsync(cancellationToken) : loader(path, cancellationToken)));
                Assert.True(list.Focus());
                pane.ExecuteCommand(CommandBar.Cmd.GoToParent);
                await UntilAsync(() => !list.Visible && typeof(PanelView)
                    .GetField("_navigationFocusRestoration", Hidden)!.GetValue(pane) is not null);
                Assert.True(NativeMethods.PostMessage(NativeMethods.GetFocus(), 0x0100, (IntPtr)Keys.Back, (IntPtr)1));
                await UntilAsync(() => list.Visible && list.HasCompletedLoad(root.FullName));
                pending.TrySetResult(await loader(middle, CancellationToken.None));
                await Task.Delay(100);
                Assert.Equal(root.FullName, pane.CurrentPath());
                Assert.True(list.HasCompletedLoad(root.FullName));
                Assert.True(list.Focused);
                AssertSelection(list, middle);
            });
        }
        finally
        {
            pending.TrySetCanceled();
            foreach (string path in new[] { child, middle, root.FullName }) DirectorySnapshotCache.Invalidate(path);
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ParentNavigation_DoesNotReclaimFocusMovedDuringLoading(bool directX)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.NavigationFocus.");
        string child = root.CreateSubdirectory("child").FullName;
        var pending = new TaskCompletionSource<DirectorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                using var pane = new PanelView { Dock = DockStyle.Fill };
                using var input = new TextBox { Dock = DockStyle.Bottom };
                form.Controls.Add(pane);
                form.Controls.Add(input);
                pane.SetDirect3DRendering(directX);
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                pane.InitialBrowserReady += (_, _) => ready.TrySetResult();
                pane.Launch([child]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
                var list = (ManagedDetailsListView)typeof(PanelView)
                    .GetField("_managedDetailsListView", Hidden)!.GetValue(pane)!;
                await UntilAsync(() => list.Visible && list.HasCompletedLoad(child));
                FieldInfo loaderField = typeof(ManagedDetailsListView).GetField("_snapshotLoader", Hidden)!;
                var loader = (Func<string, CancellationToken, Task<DirectorySnapshot>>)loaderField.GetValue(list)!;
                loaderField.SetValue(list, (Func<string, CancellationToken, Task<DirectorySnapshot>>)((path, cancellationToken) =>
                    ExplorerHost.PathsReferToSameFolder(path, root.FullName)
                        ? pending.Task.WaitAsync(cancellationToken) : loader(path, cancellationToken)));
                Assert.True(list.Focus());
                pane.ExecuteCommand(CommandBar.Cmd.GoToParent);
                await UntilAsync(() => !list.Visible && typeof(PanelView)
                    .GetField("_navigationFocusRestoration", Hidden)!.GetValue(pane) is not null);
                Assert.True(input.Focus());
                pending.TrySetResult(await loader(root.FullName, CancellationToken.None));
                await UntilAsync(() => list.Visible && list.HasCompletedLoad(root.FullName));
                await Task.Delay(100);
                Assert.True(input.Focused, "Finishing navigation must preserve the user's newer focus choice.");
                AssertSelection(list, child);
            });
        }
        finally
        {
            pending.TrySetCanceled();
            DirectorySnapshotCache.Invalidate(child);
            DirectorySnapshotCache.Invalidate(root.FullName);
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Backspace_RepeatedlyNavigatesParentsWithoutLosingFileListFocus(bool directX)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.Backspace.");
        string first = root.CreateSubdirectory("folder1").FullName;
        string second = Directory.CreateDirectory(Path.Combine(first, "folder2")).FullName;
        string third = Directory.CreateDirectory(Path.Combine(second, "folder3")).FullName;
        string fourth = Directory.CreateDirectory(Path.Combine(third, "folder4")).FullName;
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                using var pane = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(pane);
                pane.SetDirect3DRendering(directX);
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                pane.InitialBrowserReady += (_, _) => ready.TrySetResult();
                pane.Launch([fourth]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
                var list = (ManagedDetailsListView)typeof(PanelView)
                    .GetField("_managedDetailsListView", Hidden)!.GetValue(pane)!;
                await UntilAsync(() => list.Visible && list.HasCompletedLoad(fourth));
                Assert.True(list.Focus());
                string departed = fourth;
                foreach (string parent in new[] { third, second, first })
                {
                    output.WriteLine($"Before Backspace: {pane.CurrentPath()}, focus={Control.FromHandle(NativeMethods.GetFocus())?.GetType().Name}, listFocused={list.Focused}");
                    Assert.True(list.Focused, "Backspace navigation lost keyboard focus from the file list.");
                    Assert.True(NativeMethods.PostMessage(NativeMethods.GetFocus(), 0x0100, (IntPtr)Keys.Back, (IntPtr)1));
                    Assert.True(NativeMethods.PostMessage(list.Handle, 0x0101, (IntPtr)Keys.Back, (IntPtr)1));
                    await UntilAsync(() => list.Visible && list.HasCompletedLoad(parent));
                    await Task.Delay(100);
                    output.WriteLine($"After Backspace: {pane.CurrentPath()}, focus={Control.FromHandle(NativeMethods.GetFocus())?.GetType().Name}, listFocused={list.Focused}");
                    AssertSelection(list, departed);
                    Assert.True(list.Focused, "The displayed parent folder must retain file-list keyboard focus.");
                    departed = parent;
                }
            });
        }
        finally
        {
            foreach (string path in new[] { fourth, third, second, first, root.FullName })
                DirectorySnapshotCache.Invalidate(path);
            root.Delete(recursive: true);
        }
    }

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
