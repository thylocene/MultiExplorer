using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class ResponsivenessTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public async Task RevisitLargeFolder_ReportsTimeToUsableRows()
    {
        using var large = new SnapshotFolder(100000);
        using var small = new SnapshotFolder(10);
        await PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            using var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
            form.Controls.Add(list);
            var watch = Stopwatch.StartNew();
            large.Install();
            list.ShowDirectory(large.Path, true);
            await UntilAsync(() => list.HasLoadedDirectory(large.Path));
            output.WriteLine($"First 100,000-row load: {watch.Elapsed.TotalMilliseconds:N1} ms.");
            object firstEntries = Get<object>(list, "_entries");
            object firstOrder = Get<object>(list, "_displayEntries");

            small.Install();
            list.ShowDirectory(small.Path, true);
            await UntilAsync(() => list.HasLoadedDirectory(small.Path));
            large.Install(); // A fresh scan object with the same metadata.
            watch.Restart();
            list.ShowDirectory(large.Path, true);
            await UntilAsync(() => list.HasLoadedDirectory(large.Path));
            output.WriteLine($"Revisit 100,000 rows: {watch.Elapsed.TotalMilliseconds:N1} ms; "
                + $"reused entries: {ReferenceEquals(firstEntries, Get<object>(list, "_entries"))}; "
                + $"reused ordering: {ReferenceEquals(firstOrder, Get<object>(list, "_displayEntries"))}.");
            Assert.True(list.VirtualMode);
            Assert.Equal(100000, list.VirtualListSize);
            Assert.Equal("file-000000.txt", list.Items[0].Text);
            Assert.Equal("file-099999.txt", list.Items[99999].Text);
            Assert.Same(firstEntries, Get<object>(list, "_entries"));
            Assert.Same(firstOrder, Get<object>(list, "_displayEntries"));
        });
    }

    [Fact]
    public async Task LargeFilter_ReportsTypingAndNarrowingLatency()
    {
        using var folder = new SnapshotFolder(100000);
        await PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            using var pane = new PanelView { Dock = DockStyle.Fill };
            form.Controls.Add(pane);
            Invoke(pane, "AddHostInternal", folder.Path);
            Set(pane, "_active", 0);
            var list = Get<ListView>(pane, "_filterListView");
            list.Visible = true;
            folder.Install();
            long previousTick = Stopwatch.GetTimestamp();
            double longestGap = 0;
            using var heartbeat = new System.Windows.Forms.Timer { Interval = 15 };
            heartbeat.Tick += (_, _) =>
            {
                long now = Stopwatch.GetTimestamp();
                longestGap = Math.Max(longestGap, Stopwatch.GetElapsedTime(previousTick, now).TotalMilliseconds);
                previousTick = now;
            };
            heartbeat.Start();
            foreach (string query in new[] { "file-", "file-099" })
            {
                Set(pane, "_filterText", query);
                previousTick = Stopwatch.GetTimestamp();
                longestGap = 0;
                var watch = Stopwatch.StartNew();
                await (Task)Invoke(pane, "PopulateFilterListAsync", query)!;
                longestGap = Math.Max(longestGap, Stopwatch.GetElapsedTime(previousTick).TotalMilliseconds);
                output.WriteLine($"Filter '{query}': {watch.Elapsed.TotalMilliseconds:N1} ms; "
                    + $"longest UI heartbeat gap: {longestGap:N1} ms.");
                Assert.Equal(query == "file-" ? 100000 : 1000, list.VirtualListSize);
            }
        });
    }

    [Fact]
    public async Task PreparedRows_RefreshChangedMetadataAndVisibilityAndHonorCurrentSort()
    {
        using var folder = new SnapshotFolder(3000);
        await PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            using var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
            form.Controls.Add(list);
            folder.Install();
            list.ShowDirectory(folder.Path, true);
            await UntilAsync(() => list.HasCompletedLoad(folder.Path));
            object firstEntries = Get<object>(list, "_entries");

            folder.Rows[0] = folder.Rows[0] with { Length = 987654321, Attributes = FileAttributes.Hidden };
            folder.Install();
            list.Reload(true);
            await UntilAsync(() => list.HasCompletedLoad(folder.Path));
            Assert.NotSame(firstEntries, Get<object>(list, "_entries"));
            list.SetSortState("Size", false);
            await (Task)Invoke(list, "RefreshDisplayAsync")!;
            Assert.Equal("file-000000.txt", list.Items[0].Text);

            object updatedEntries = Get<object>(list, "_entries");
            folder.Install();
            list.Reload(false);
            await UntilAsync(() => list.HasCompletedLoad(folder.Path));
            Assert.NotSame(updatedEntries, Get<object>(list, "_entries"));
            Assert.Equal(2999, list.VirtualListSize);
            list.SetSortState("Name", false);
            await (Task)Invoke(list, "RefreshDisplayAsync")!;
            Assert.Equal("file-002999.txt", list.Items[0].Text);
            Assert.Equal("file-000001.txt", list.Items[2998].Text);
            list.ApplyShellDisplaySettings(compactMode: false, showItemCheckBoxes: false,
                showFileExtensions: false, showHiddenItems: false);
            await UntilAsync(() => list.HasCompletedLoad(folder.Path));
            Assert.Equal("file-002999", list.Items[0].Text);

            // A sort of the old folder may finish after navigation starts.
            using var other = new SnapshotFolder(10);
            Set(list, "_sortColumnId", "Size");
            Task oldSort = (Task)Invoke(list, "RefreshDisplayAsync")!;
            other.Install();
            list.ShowDirectory(other.Path, true);
            await oldSort;
            await UntilAsync(() => list.HasCompletedLoad(other.Path));
            Assert.Equal(10, list.Items.Count);
            Assert.StartsWith(other.Path, (string)list.Items[0].Tag!);
        });
    }

    [Theory]
    [InlineData(10)]
    [InlineData(100001)]
    public async Task PreparedRows_BoundRetainedDirectoriesAndItemsAndClearOnDisposal(int count)
    {
        int capacity = Math.Min(ManagedDetailsListView.MaximumPreparedDirectories,
            ManagedDetailsListView.MaximumPreparedDirectoryItems / count);
        SnapshotFolder[] folders = Enumerable.Range(0, capacity + 1)
            .Select(_ => new SnapshotFolder(count)).ToArray();
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                using var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
                form.Controls.Add(list);
                object? firstRows = null;
                var cache = Get<ICollection>(list, "_preparedDirectories");
                foreach (SnapshotFolder folder in folders)
                {
                    folder.Install();
                    list.ShowDirectory(folder.Path, true);
                    await UntilAsync(() => list.HasCompletedLoad(folder.Path));
                    firstRows ??= Get<object>(list, "_entries");
                    Assert.True(cache.Count <= ManagedDetailsListView.MaximumPreparedDirectories);
                    int retained = cache.Cast<object>().Sum(rows => ((DirectorySnapshot)rows.GetType()
                        .GetProperty("Snapshot", Instance)!.GetValue(rows)!).Items.Count);
                    Assert.True(retained <= ManagedDetailsListView.MaximumPreparedDirectoryItems);
                }
                Assert.True(cache.Count < folders.Length, "The fixture must exceed a cache limit and evict an entry.");
                folders[0].Install();
                list.ShowDirectory(folders[0].Path, true);
                await UntilAsync(() => list.HasCompletedLoad(folders[0].Path));
                Assert.NotSame(firstRows, Get<object>(list, "_entries"));
                list.Dispose();
                Assert.Empty(cache);
            });
        }
        finally { foreach (SnapshotFolder folder in folders) folder.Dispose(); }
    }

    [Fact]
    public async Task Filter_NarrowingReusesFormattedRowsButFreshSnapshotsAndBackspaceRebuild()
    {
        using var folder = new SnapshotFolder(1000);
        await PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            using PanelView pane = CreateFilterPane(form, folder);
            var list = Get<ListView>(pane, "_filterListView");
            await FilterAsync(pane, "file-");
            object original = ((IList)Get<object>(pane, "_filterItems"))[999]!;
            string[] values = (string[])original.GetType().GetProperty("DisplayValues")!.GetValue(original)!;
            await FilterAsync(pane, "file-000999");
            Assert.Equal(1, list.VirtualListSize);
            object narrowed = ((IList)Get<object>(pane, "_filterItems"))[0]!;
            Assert.Same(values, narrowed.GetType().GetProperty("DisplayValues")!.GetValue(narrowed));
            await FilterAsync(pane, "file-");
            Assert.Equal(1000, list.VirtualListSize);

            folder.Rows[0] = folder.Rows[0] with
            {
                Name = "file-099999.txt", FullPath = Path.Combine(folder.Path, "file-099999.txt")
            };
            folder.Install();
            await FilterAsync(pane, "file-099");
            Assert.Equal(1, list.VirtualListSize);
            Assert.Equal("file-099999.txt", list.Items[0].Text);
        });
    }

    [Fact]
    public async Task Filter_HonorsHiddenVisibilityWhileNarrowingAndTogglingCachedResults()
    {
        using var folder = new SnapshotFolder(1000);
        folder.Rows[0] = folder.Rows[0] with { Attributes = FileAttributes.Hidden };
        await PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            using PanelView pane = CreateFilterPane(form, folder);
            ExplorerHost host = pane.GetTabHost(0);
            if (host.HiddenItemsVisible) host.ToggleHiddenItems();
            var list = Get<ListView>(pane, "_filterListView");

            await FilterAsync(pane, "file-");
            Assert.Equal(999, list.VirtualListSize);
            Assert.DoesNotContain(Enumerable.Range(0, list.VirtualListSize),
                index => list.Items[index].Text == "file-000000.txt");

            pane.ExecuteCommand(CommandBar.Cmd.ShowHiddenItems);
            await UntilAsync(() => list.VirtualListSize == 1000);
            await FilterAsync(pane, "file-000000");
            Assert.Equal(1, list.VirtualListSize);
            Assert.Equal("file-000000.txt", list.Items[0].Text);

            pane.ExecuteCommand(CommandBar.Cmd.ShowHiddenItems);
            await UntilAsync(() => list.VirtualListSize == 0);
            await FilterAsync(pane, "file-");
            Assert.Equal(999, list.VirtualListSize);
        });
    }

    [Fact]
    public async Task Filter_SupersededQueriesAndSortsCannotReplaceLatestResults()
    {
        using var folder = new SnapshotFolder(100000);
        await PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            using PanelView pane = CreateFilterPane(form, folder);
            var list = Get<ListView>(pane, "_filterListView");
            Task obsoleteQuery = FilterAsync(pane, "file-");
            Task latestQuery = FilterAsync(pane, "file-099999");
            await Task.WhenAll(obsoleteQuery, latestQuery);
            Assert.Equal(1, list.VirtualListSize);
            Assert.Equal("file-099999.txt", list.Items[0].Text);

            Task broadQuery = FilterAsync(pane, "file-");
            Set(pane, "_filterSortAscending", false);
            await broadQuery;
            Assert.Equal("file-099999.txt", list.Items[0].Text);
            list.Items[0].Selected = true;
            list.Items[0].Focused = true;
            string selectedPath = (string)list.Items[0].Tag!;
            Set(pane, "_filterSortAscending", true);
            await (Task)Invoke(pane, "ResortFilterItemsAsync")!;
            Assert.Equal("file-000000.txt", list.Items[0].Text);
            Assert.Equal(selectedPath, list.Items[list.SelectedIndices[0]].Tag);
            Assert.Equal(selectedPath, list.FocusedItem!.Tag);

            Set(pane, "_filterSortAscending", false);
            Task obsoleteSort = (Task)Invoke(pane, "ResortFilterItemsAsync")!;
            await FilterAsync(pane, "file-000000");
            await obsoleteSort;
            Assert.Equal(1, list.VirtualListSize);
            Assert.Equal("file-000000.txt", list.Items[0].Text);
        });
    }

    private static PanelView CreateFilterPane(Form form, SnapshotFolder folder)
    {
        var pane = new PanelView { Dock = DockStyle.Fill };
        form.Controls.Add(pane);
        Invoke(pane, "AddHostInternal", folder.Path);
        Set(pane, "_active", 0);
        Get<ListView>(pane, "_filterListView").Visible = true;
        folder.Install();
        return pane;
    }

    private static Task FilterAsync(PanelView pane, string query)
    {
        Set(pane, "_filterText", query);
        return (Task)Invoke(pane, "PopulateFilterListAsync", query)!;
    }

    private static T Get<T>(object target, string name) =>
        (T)target.GetType().GetField(name, Instance)!.GetValue(target)!;
    private static void Set(object target, string name, object value) =>
        target.GetType().GetField(name, Instance)!.SetValue(target, value);
    private static object? Invoke(object target, string name, params object[] args) =>
        target.GetType().GetMethod(name, Instance)!.Invoke(target, args);
    private static async Task UntilAsync(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!ready()) await Task.Delay(10, timeout.Token);
    }

    private sealed class SnapshotFolder : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("MultiExplorer.Responsiveness.");
        private static readonly ConcurrentDictionary<string, DirectorySnapshotCache.SnapshotState> Snapshots =
            (ConcurrentDictionary<string, DirectorySnapshotCache.SnapshotState>)typeof(DirectorySnapshotCache)
                .GetField("Snapshots", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        internal string Path => _folder.FullName;
        internal DirectorySnapshotItem[] Rows { get; }

        internal SnapshotFolder(int count)
        {
            Rows = Enumerable.Range(0, count).Select(index => new DirectorySnapshotItem(
                $"file-{index:D6}.txt", System.IO.Path.Combine(Path, $"file-{index:D6}.txt"),
                DateTime.Today, DateTime.Today, FileAttributes.Normal, index % 1024)).ToArray();
        }

        internal void Install()
        {
            var snapshot = new DirectorySnapshot(Path, DateTime.UtcNow, Rows.ToArray());
            Snapshots[Path] = new(Path, (_, _) => Task.FromResult(snapshot));
        }

        public void Dispose()
        {
            Snapshots.TryRemove(Path, out _);
            _folder.Delete();
        }
    }
}
