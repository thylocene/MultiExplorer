using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using Xunit.Abstractions;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class ReviewRegressionTests(ITestOutputHelper output)
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;

    [Fact]
    public async Task NetworkChangesRefreshAutomaticallyWithoutResettingColumnsOrSort()
    {
        await WithPanel(async (panel, host, list, localFolder) =>
        {
            string path = $@"\\review-server\share\{Guid.NewGuid():N}";
            var cache = (ConcurrentDictionary<string, DirectorySnapshotCache.SnapshotState>)
                typeof(DirectorySnapshotCache).GetField("Snapshots", Static)!.GetValue(null)!;
            int reads = 0;
            DirectorySnapshot BuildSnapshot(bool changed, DateTime captured)
            {
                string[] names = changed ? ["old.txt", "new.txt"] : ["old.txt"];
                return new(path, captured, names.Select(name => new DirectorySnapshotItem(name,
                    Path.Combine(path, name), DateTime.Now, DateTime.Now, FileAttributes.Normal, 3)).ToArray());
            }
            var refresh = new TaskCompletionSource<DirectorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            var state = new DirectorySnapshotCache.SnapshotState(path, (_, _) =>
                Interlocked.Increment(ref reads) == 3 ? refresh.Task
                    : Task.FromResult(BuildSnapshot(reads > 1, DateTime.UtcNow)));
            Assert.True(cache.TryAdd(path, state));
            try
            {
                Set(host, "_currentPath", path);
                Set(host, "_networkPathStatus", NetworkPathStatus.Available);
                Set(host, "_nextNetworkCheckTick", long.MaxValue);
                Set(host, "_nextPathRefreshTick", long.MaxValue);
                Set(panel, "_lastActivePath", path);
                Invoke(panel, "RefreshManagedDetailsView", true);
                try { await WaitUntil(() => list.Visible && list.HasLoadedDirectory(path)); }
                finally
                {
                    output.WriteLine($"Initial network load: reads={reads}, visible={list.Visible}, "
                        + $"loaded={list.HasLoadedDirectory(path)}, completed={list.HasCompletedLoad(path)}, "
                        + $"hostPath={host.GetCurrentPath()}, listPath={Get<string>(list, "_folderPath")}, "
                        + $"status={host.NetworkStatus}, suppressed={Get<bool>(panel, "_managedDetailsOverlaySuppressed")}.");
                }
                Assert.Single(list.Items);
                var columns = list.VisibleColumnDefinitions.Where(c => c.Id != "Extension")
                    .Append(new ManagedDetailsListView.ColumnDefinition("Extension", "Extension", 100, 100)).ToArray();
                list.SetVisibleColumns(columns);
                list.SetSortState("Extension", false);
                // The shared network monitor detects changes without an F5 request.
                await WaitUntil(() => reads >= 2 && list.Items.Count == 2);
                Assert.Contains(list.VisibleColumnDefinitions, c => c.Id == "Extension");
                Assert.Equal("Extension", Get<string>(list, "_sortColumnId"));
                Assert.False(list.IsSortAscending);
                DirectorySnapshotCache.Invalidate(path);
                Invoke(panel, "RefreshManagedDetailsView", true);
                await WaitUntil(() => reads >= 3);
                Invoke(panel, "PositionManagedDetailsView");
                Assert.True(list.Visible); // Do not expose the Shell view during a refresh.
                refresh.SetResult(BuildSnapshot(true, DateTime.UtcNow));
                await WaitUntil(() => list.HasCompletedLoad(path));
                Assert.Contains(list.VisibleColumnDefinitions, c => c.Id == "Extension");
                Assert.Equal("Extension", Get<string>(list, "_sortColumnId"));
                Assert.False(list.IsSortAscending);
                Set(host, "_currentPath", localFolder);
                Set(host, "_networkPathStatus", NetworkPathStatus.NotNetwork);
                Invoke(panel, "RefreshManagedDetailsView", true);
                await WaitUntil(() => list.HasLoadedDirectory(localFolder));
                Assert.False(cache.ContainsKey(path));
                output.WriteLine("Network change detected automatically; columns/sort preserved after automatic and forced refresh; snapshot released on leaving.");
            }
            finally { refresh.TrySetResult(BuildSnapshot(true, DateTime.UtcNow)); cache.TryRemove(path, out _); }
        });
    }

    [Fact]
    public async Task UnchangedSelectionReusesCachedPathsAndAvoidsLargeAllocations()
    {
        await WithPanel(async (panel, host, list, folder) =>
        {
            Set(host, "_nextPathRefreshTick", long.MaxValue);
            foreach (int count in new[] { 10000, 50000, 100000 })
            {
                DateTime stamp = DateTime.Now;
                DirectorySnapshotItem[] rows = Enumerable.Range(0, count).Select(i =>
                    new DirectorySnapshotItem($"file-{i:D6}.txt", Path.Combine(folder, $"file-{i:D6}.txt"),
                        stamp, stamp, FileAttributes.Normal, 1)).ToArray();
                var snapshot = new DirectorySnapshot(folder, DateTime.UtcNow, rows);
                var visibleColumns = list.VisibleColumnDefinitions;
                object entries = await Task.Run(() => typeof(ManagedDetailsListView)
                    .GetMethod("BuildEntries", Static)!.Invoke(null,
                        [snapshot, true, true, visibleColumns, CancellationToken.None])!);
                Set(list, "_entries", entries);
                Invoke(list, "PopulateItems", new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                list.SelectAllItems();
                Assert.Equal(count, list.SelectedIndices.Count);
                Set(panel, "_selectedSizeHost", host);
                Set(panel, "_selectedSizePaths", rows.Select(r => r.FullPath)
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray());
                Invoke(panel, "RefreshSelectionDependentUi", host);
                string[] cached = Get<string[]>(panel, "_selectionPaths");
                long allocated = GC.GetAllocatedBytesForCurrentThread();
                var watch = Stopwatch.StartNew();
                const int iterations = 8;
                for (int i = 0; i < iterations; i++) Invoke(panel, "RefreshSelectionDependentUi", host);
                watch.Stop();
                Assert.Same(cached, Get<string[]>(panel, "_selectionPaths"));
                Assert.True((GC.GetAllocatedBytesForCurrentThread() - allocated) / iterations < 100_000);

                output.WriteLine($"UNCHANGED SELECTION {count:N0}: {watch.Elapsed.TotalMilliseconds / iterations:F2} ms and {(GC.GetAllocatedBytesForCurrentThread() - allocated) / iterations:N0} allocated bytes per UI refresh.");
                list.SelectedIndices.Clear();
                Invoke(panel, "RefreshSelectionDependentUi", host);
                Assert.Empty(Get<string[]>(panel, "_selectionPaths"));
                list.Items[0].Selected = true;
                Invoke(panel, "RefreshSelectionDependentUi", host);
                Assert.Single(Get<string[]>(panel, "_selectionPaths"));
            }
        });
    }

    private static T Get<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, Instance)!.GetValue(instance)!;
    private static void Set(object instance, string name, object value) =>
        instance.GetType().GetField(name, Instance)!.SetValue(instance, value);
    private static void Invoke(object instance, string name, params object[] args) =>
        instance.GetType().GetMethod(name, Instance)!.Invoke(instance, args);
    private static Task WithPanel(Func<PanelView, ExplorerHost, ManagedDetailsListView, string, Task> action) =>
        (Task)typeof(NetworkDetailsSpacingTests).GetMethod("WithPanelAsync", Static)!.Invoke(null, [action])!;
    private static async Task WaitUntil(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }
}
