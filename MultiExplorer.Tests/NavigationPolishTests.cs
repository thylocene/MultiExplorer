using System.Diagnostics;
using System.Reflection;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class NavigationPolishTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData("Name", true)]
    [InlineData("DateModified", false)]
    public Task RevisitingLargeFolderBindsPreparedOrderAndWidthsBeforeReturning(string sort, bool ascending) =>
        PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            using var folders = new Folders();
            DirectorySnapshot first = Snapshot(folders[0], 30_000);
            DirectorySnapshot second = Snapshot(folders[1], 600);
            using var list = new ManagedDetailsListView((path, _) => Task.FromResult(path == first.Path ? first : second))
                { Dock = DockStyle.Fill };
            form.Controls.Add(list);
            list.SetSortState(sort, ascending);
            list.SetFitColumnContents(true);
            var clock = Stopwatch.StartNew();
            list.ShowDirectory(first.Path, true);
            await Until(() => list.HasLoadedDirectory(first.Path));
            double cold = clock.Elapsed.TotalMilliseconds;
            object rows = Field(list, "_displayEntries");
            object widths = Field(list, "_measuredContentWidths");
            list.ShowDirectory(second.Path, true);
            await Until(() => list.HasLoadedDirectory(second.Path));
            clock.Restart();
            list.ShowDirectory(first.Path, true);
            double warm = clock.Elapsed.TotalMilliseconds;
            Assert.True(list.HasLoadedDirectory(first.Path), "A valid revisit must bind synchronously.");
            Assert.Same(rows, Field(list, "_displayEntries"));
            Assert.Same(widths, Field(list, "_measuredContentWidths"));
            Assert.Equal(30_000, list.VirtualListSize);
            output.WriteLine($"30,000 rows, {sort}: first bind {cold:F1} ms; prepared revisit {warm:F2} ms.");
        });

    [Fact]
    public Task ColdNavigationDoesNotClearRowsBeforeReplacementAndLateCompletionCannotReplaceNewerFolder() =>
        PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            using var folders = new Folders();
            DirectorySnapshot first = Snapshot(folders[0], 600), latest = Snapshot(folders[2], 700);
            var delayed = new TaskCompletionSource<DirectorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var list = new ManagedDetailsListView((path, _) => path == folders[1]
                ? delayed.Task : Task.FromResult(path == first.Path ? first : latest)) { Dock = DockStyle.Fill };
            form.Controls.Add(list);
            list.ShowDirectory(first.Path, true);
            await Until(() => list.HasLoadedDirectory(first.Path));
            list.Items[10].Selected = true;
            list.ShowDirectory(folders[1], true);
            Assert.True(list.IsLoadingDirectory(folders[1]));
            Assert.True(list.VirtualMode);
            Assert.Equal(600, list.VirtualListSize);
            Assert.False(list.HasLoadedDirectory(folders[1]));
            Assert.Empty(list.SelectedPaths);
            list.ShowDirectory(latest.Path, true);
            await Until(() => list.HasLoadedDirectory(latest.Path));
            delayed.SetResult(Snapshot(folders[1], 800));
            await Task.Delay(100);
            Assert.True(list.HasLoadedDirectory(latest.Path));
            Assert.Equal(700, list.Items.Count);
            Assert.StartsWith(latest.Path, list.Items[0].Tag as string ?? list.Items[0].Text);
        });

    [Fact]
    public Task BackgroundPreparationRetainsActiveWatchAndCanBeCancelled() =>
        PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            using var folders = new Folders();
            var delayed = new TaskCompletionSource<DirectorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken preparationToken = default;
            using var list = new ManagedDetailsListView((path, token) =>
            {
                if (path != folders[1]) return Task.FromResult(Snapshot(path, 600));
                preparationToken = token;
                return delayed.Task.WaitAsync(token);
            }) { Dock = DockStyle.Fill };
            form.Controls.Add(list);
            list.ShowDirectory(folders[0], true);
            await Until(() => list.HasLoadedDirectory(folders[0]));
            object activeWatch = Field(list, "_folderWatchSubscription");
            list.PrepareNavigation(folders[1]);
            Assert.Same(activeWatch, Field(list, "_folderWatchSubscription"));
            Assert.True(list.HasLoadedDirectory(folders[0]));
            list.CancelDirectoryLoad();
            Assert.True(preparationToken.IsCancellationRequested);
            Assert.Equal(0, Count(Field(list, "_recentFolderWatches")));
        });

    [Fact]
    public Task CompletedPreparationAvoidsAnotherBackgroundSortAtNavigation() =>
        PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            using var folders = new Folders();
            DirectorySnapshot snapshot = Snapshot(folders[1], 30_000);
            using var list = new ManagedDetailsListView((_, _) => Task.FromResult(snapshot)) { Dock = DockStyle.Fill };
            form.Controls.Add(list);
            list.SetSortState("DateModified", false);
            list.PrepareNavigation(snapshot.Path);
            await ((Task)Field(list, "_navigationPreparationTask")).WaitAsync(TimeSpan.FromSeconds(5));
            list.ShowDirectory(snapshot.Path, false);
            Assert.True(list.HasLoadedDirectory(snapshot.Path));
            Assert.Equal(30_000, list.Items.Count);
        });

    [Fact]
    public Task RecentFolderChangesInvalidateTheRevisitAndWatchCountIsBounded() =>
        PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            using var folders = new Folders(ManagedDetailsListView.MaximumPreparedDirectories + 3);
            string oldFile = Path.Combine(folders[0], "old.txt");
            await File.WriteAllTextAsync(oldFile, "old");
            using var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
            form.Controls.Add(list);
            list.ShowDirectory(folders[0], true);
            await Until(() => list.HasLoadedDirectory(folders[0]));
            DirectorySnapshot before = await DirectorySnapshotCache.GetAsync(folders[0], CancellationToken.None);
            list.ShowDirectory(folders[1], true);
            await Until(() => list.HasLoadedDirectory(folders[1]));
            string added = Path.Combine(folders[0], "new.txt");
            await File.WriteAllTextAsync(added, "new");
            DirectorySnapshot? current = before;
            await UntilAsync(async () =>
            {
                current = await DirectorySnapshotCache.GetAsync(folders[0], CancellationToken.None);
                return current.Items.Any(item => item.FullPath == added);
            });
            Assert.NotSame(before, current);
            list.ShowDirectory(folders[0], true);
            await Until(() => list.HasLoadedDirectory(folders[0]));
            Assert.Equal(2, list.Items.Count);
            for (int index = 2; index < folders.Length; index++)
            {
                list.ShowDirectory(folders[index], true);
                await Until(() => list.HasLoadedDirectory(folders[index]));
            }
            Assert.Equal(ManagedDetailsListView.MaximumPreparedDirectories, Count(Field(list, "_recentFolderWatches")));
            Assert.InRange(Count(Field(list, "_preparedDirectories")), 1, ManagedDetailsListView.MaximumPreparedDirectories);
            list.CancelDirectoryLoad();
            Assert.Equal(0, Count(Field(list, "_recentFolderWatches")));
        });

    [Fact]
    public Task ReorderedVirtualRefreshPreservesSelectionFocusAndTopRowByPath() =>
        PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            using var folders = new Folders();
            DirectorySnapshot current = Snapshot(folders[0], 1000);
            using var list = new ManagedDetailsListView((_, _) => Task.FromResult(current)) { Dock = DockStyle.Fill };
            form.Controls.Add(list);
            list.ShowDirectory(current.Path, true);
            await Until(() => list.HasLoadedDirectory(current.Path));
            list.Items[300].Selected = true;
            list.Items[300].Focused = true;
            list.TopItem = list.Items[290];
            string selected = list.SelectedPath!;
            string top = list.TopItem!.Text;
            var added = current.Items[0] with { Name = "aaaa.txt", FullPath = Path.Combine(current.Path, "aaaa.txt") };
            current = new(current.Path, DateTime.UtcNow, [added, .. current.Items]);
            list.Reload(true);
            await Until(() => list.HasCompletedLoad(current.Path));
            Assert.Equal([selected], list.SelectedPaths);
            Assert.Equal(301, list.FocusedItem!.Index);
            Assert.Equal(top, list.TopItem!.Text);
            Assert.Equal(1001, list.VirtualListSize);
        });

    private static DirectorySnapshot Snapshot(string path, int count) => new(path, DateTime.UtcNow,
        Enumerable.Range(0, count).Select(index => new DirectorySnapshotItem($"file-{index:D6}.txt",
            Path.Combine(path, $"file-{index:D6}.txt"), new DateTime(2026, 11, 1).AddMinutes(index % 100),
            new DateTime(2026, 10, 1), FileAttributes.Normal, index)).ToArray());
    private static object Field(object instance, string name) => instance.GetType().GetField(name, Hidden)!.GetValue(instance)!;
    private static int Count(object collection) => (int)collection.GetType().GetProperty("Count")!.GetValue(collection)!;
    internal static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition()) await Task.Delay(15, timeout.Token);
    }
    private static async Task UntilAsync(Func<Task<bool>> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!await condition()) await Task.Delay(15, timeout.Token);
    }
    private sealed class Folders : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("MultiExplorer.NavigationPolish.");
        private readonly string[] _paths;
        internal Folders(int count = 3) => _paths = Enumerable.Range(0, count)
            .Select(index => Directory.CreateDirectory(Path.Combine(_root.FullName, $"folder-{index}")).FullName).ToArray();
        internal int Length => _paths.Length;
        internal string this[int index] => _paths[index];
        public void Dispose() => _root.Delete(recursive: true);
    }
}
