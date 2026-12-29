using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using Xunit.Abstractions;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class ApplicationPerformanceTests(ITestOutputHelper output)
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public async Task FolderChangeBursts_PublishLatestContentsAndRetainSelection()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.ChangeBurst.");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "original.txt"), "keep selected");
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                using var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
                form.Controls.Add(list);
                list.ShowDirectory(root.FullName, true);
                await UntilAsync(() => list.HasCompletedLoad(root.FullName));
                list.Items[0].Selected = true;
                list.Items[0].Focused = true;
                using var messages = new DispatchProbe(list.Handle);
                var changed = typeof(ManagedDetailsListView).GetMethod("OnFolderSnapshotChanged", Hidden)!
                    .CreateDelegate<Action>(list);
                const int notifications = 2000;
                for (int round = 1; round <= 2; round++)
                {
                    await File.WriteAllTextAsync(Path.Combine(root.FullName, $"added-{round}.txt"), "new");
                    int before = messages.RegisteredMessages;
                    var elapsed = Stopwatch.StartNew();
                    await Task.Run(() =>
                    {
                        for (int index = 0; index < notifications; index++) changed();
                    });
                    await messages.DrainAsync();
                    output.WriteLine($"{notifications:N0} folder notifications, round {round}: "
                        + $"{messages.RegisteredMessages - before} registered dispatch messages; "
                        + $"{elapsed.Elapsed.TotalMilliseconds:F3} ms to drain.");
                    await UntilAsync(() => list.Items.Count == round + 1 && list.HasCompletedLoad(root.FullName));
                    Assert.Equal("original.txt", Assert.Single(list.SelectedItems.Cast<ListViewItem>()).Text);
                    Assert.Equal("original.txt", list.FocusedItem!.Text);
                    Assert.Contains(list.Items.Cast<ListViewItem>(), item => item.Text == $"added-{round}.txt");
                }
            });
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task SnapshotScan_PreservesMetadataAndReportsAllocations()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.ScanPerformance.");
        try
        {
            await Task.Run(() =>
            {
                for (int index = 0; index < 5000; index++)
                    File.WriteAllText(Path.Combine(root.FullName, $"file-{index:D5}.txt"), "contents");
                Directory.CreateDirectory(Path.Combine(root.FullName, "folder", "nested"));
                File.WriteAllText(Path.Combine(root.FullName, "文書.txt"), "unicode");
                File.SetAttributes(Path.Combine(root.FullName, "file-00000.txt"), FileAttributes.Hidden | FileAttributes.System);
                var expected = root.EnumerateFileSystemInfos().ToDictionary(item => item.Name,
                    item => new DirectorySnapshotItem(item.Name, item.FullName, item.LastWriteTime,
                        item.CreationTime, item.Attributes, item is FileInfo file ? file.Length : 0));
                DirectorySnapshot? snapshot = null;
                Measure("Scan 5,002 local entries", () =>
                    snapshot = DirectorySnapshotCache.LoadSnapshot(root.FullName, CancellationToken.None));
                Assert.Equal(expected.Count, snapshot!.Items.Count);
                foreach (DirectorySnapshotItem item in snapshot.Items) Assert.Equal(expected[item.Name], item);
                Assert.DoesNotContain(snapshot.Items, item => item.Name == "nested");
            });
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void EmptySnapshot_HonorsPreCancelledToken()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.CancelledScan.");
        try
        {
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() =>
                DirectorySnapshotCache.LoadSnapshot(root.FullName, cancellation.Token));
        }
        finally { root.Delete(); }
    }

    [Theory]
    [InlineData("report", 50000)]
    [InlineData("*.txt;*.csv:report;NOT:*.bak", 50000)]
    [InlineData("NOT:*.bak", 100000)]
    [InlineData("", 100000)]
    public void FileNameMatching_PreservesBooleanPatternsAndReportsAllocations(string query, int expected)
    {
        var expression = new FileNameSearchExpression(query);
        string[] names = ["report.txt", "other.csv", "report.csv", "notes.txt"];
        int matched = 0;
        Measure($"Match 100,000 names: '{query}'", () =>
        {
            matched = 0;
            for (int index = 0; index < 100000; index++)
                if (expression.Matches(names[index % names.Length])) matched++;
        });
        Assert.Equal(expected, matched);
    }

    [Fact]
    public void SearchCounters_PublishImmutableAccurateSnapshotsAcrossConcurrentUpdates()
    {
        var updates = new ConcurrentQueue<SearchUpdate>();
        Type stateType = typeof(FileSearchService).GetNestedType("SearchState", BindingFlags.NonPublic)!;
        object state = Activator.CreateInstance(stateType, Hidden | BindingFlags.Public,
            null, [new ImmediateProgress(updates)], null)!;
        var check = stateType.GetMethod("Check", Hidden)!.CreateDelegate<Action<long, bool>>(state);
        var searched = stateType.GetMethod("Searched", Hidden)!.CreateDelegate<Action<long, bool>>(state);
        var pending = stateType.GetMethod("ChangePending", Hidden)!.CreateDelegate<Action<int>>(state);
        Measure("100,000 search-counter cycles", () =>
        {
            for (int index = 0; index < 100000; index++)
            {
                check(10, true);
                searched(10, index % 2 == 0);
                pending(1);
                pending(-1);
            }
        });
        Parallel.For(0, 1000, _ => check(10, false));
        SearchStatistics final = (SearchStatistics)stateType.GetMethod("Finish", Hidden)!.Invoke(state, ["Completed"])!;
        Assert.Equal(801000, final.Checked);
        Assert.Equal(8010000, final.CheckedBytes);
        Assert.Equal(800000, final.Searched);
        Assert.Equal(8000000, final.SearchedBytes);
        Assert.Equal(1000, final.NameExcluded);
        Assert.Equal(400000, final.ContentExcluded);
        Assert.Equal(0, final.Pending);
        Assert.NotNull(final.Completed);
        Assert.Equal("Completed", final.Status);
        Assert.All(updates.SkipLast(1), update =>
        {
            Assert.Equal("Searching", update.Statistics.Status);
            Assert.Null(update.Statistics.Completed);
            Assert.True(update.Statistics.Checked <= final.Checked);
        });
        Assert.Equal(final, updates.Last().Statistics);
    }

    [Theory]
    [InlineData("DateModified")]
    [InlineData("Size")]
    [InlineData("Type")]
    public async Task UnchangedMetadataSort_ReusesOrderAndReportsAllocations(string column)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            using var list = new ManagedDetailsListView();
            await Task.Run(() =>
            {
                DirectorySnapshot snapshot = Snapshot(50000);
                object prepared = Invoke(list, "PrepareDirectoryRows", snapshot, true, true,
                    Array.Empty<ManagedDetailsListView.ColumnDefinition>(), CancellationToken.None)!;
                object entries = prepared.GetType().GetProperty("Entries", Hidden)!.GetValue(prepared)!;
                object state = SortState(column);
                Array initial = (Array)Invoke(prepared, "GetDisplayOrder", entries, state)!;
                Array repeated = initial;
                Measure($"Unchanged 50,000-row {column} order", () =>
                    repeated = (Array)Invoke(prepared, "GetDisplayOrder", repeated, state)!);
                Assert.Equal(Paths(initial), Paths(repeated));
                Assert.True(ReferenceEquals(initial, repeated), "Unchanged metadata rows were sorted again.");

                Array reversed = Array.CreateInstance(initial.GetType().GetElementType()!, initial.Length);
                Array.Copy(initial, reversed, initial.Length);
                Array.Reverse(reversed);
                Array reordered = (Array)Invoke(prepared, "GetDisplayOrder", reversed, state)!;
                Array reference = (Array)typeof(ManagedDetailsListView).GetMethod("BuildDisplayEntries",
                    BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [entries, reversed, state])!;
                Assert.Equal(Paths(reference), Paths(reordered));
                Assert.NotSame(initial, reordered);
            });
        });
    }

    private void Measure(string name, Action action)
    {
        action();
        double[] times = new double[7];
        long[] allocations = new long[7];
        for (int index = 0; index < times.Length; index++)
        {
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            long started = Stopwatch.GetTimestamp();
            action();
            times[index] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            allocations[index] = GC.GetAllocatedBytesForCurrentThread() - allocated;
        }
        output.WriteLine($"{name}: median {times.Order().ElementAt(3):F3} ms; "
            + $"median {allocations.Order().ElementAt(3):N0} allocated bytes.");
    }

    private static DirectorySnapshot Snapshot(int count) => new("not-read-folder", DateTime.UtcNow,
        Enumerable.Range(0, count).Select(index => new DirectorySnapshotItem($"file-{index:D6}.txt",
            $"not-read-folder\\file-{index:D6}.txt", new DateTime(2026, 11, 1).AddMinutes(index % 100),
            new(2026, 10, 1), FileAttributes.Archive, index % 17)).ToArray());

    private static object SortState(string column) => Activator.CreateInstance(
        typeof(ManagedDetailsListView).GetNestedType("DisplaySortState", BindingFlags.NonPublic)!,
        Hidden | BindingFlags.Public, null, [column, false, false, null, true], null)!;

    private static string[] Paths(IEnumerable rows) => rows.Cast<object>().Select(row =>
        (string)row.GetType().GetProperty("FullPath")!.GetValue(row)!).ToArray();

    private static object? Invoke(object target, string method, params object[] arguments) =>
        target.GetType().GetMethod(method, Hidden)!.Invoke(target, arguments);

    private static async Task UntilAsync(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!ready()) await Task.Delay(10, timeout.Token);
    }

    private sealed class DispatchProbe : NativeWindow, IDisposable
    {
        private const uint BarrierMessage = 0x8000 + 271;
        private TaskCompletionSource? _drained;
        internal int RegisteredMessages { get; private set; }
        internal DispatchProbe(IntPtr handle) => AssignHandle(handle);
        internal Task DrainAsync()
        {
            _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Assert.True(NativeMethods.PostMessage(Handle, BarrierMessage, IntPtr.Zero, IntPtr.Zero));
            return _drained.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == BarrierMessage) { _drained?.TrySetResult(); return; }
            if (message.Msg >= 0xC000) RegisteredMessages++;
            base.WndProc(ref message);
        }
        public void Dispose() => ReleaseHandle();
    }

    private sealed class ImmediateProgress(ConcurrentQueue<SearchUpdate> updates) : IProgress<SearchUpdate>
    {
        public void Report(SearchUpdate value) => updates.Enqueue(value);
    }
}
