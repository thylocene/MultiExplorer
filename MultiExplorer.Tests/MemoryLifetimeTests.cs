using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using Xunit.Abstractions;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class MemoryLifetimeTests(ITestOutputHelper output)
{
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static ConcurrentDictionary<string, DirectorySnapshotCache.SnapshotState> Snapshots =>
        (ConcurrentDictionary<string, DirectorySnapshotCache.SnapshotState>)
            typeof(DirectorySnapshotCache).GetField("Snapshots", Static)!.GetValue(null)!;

    [Fact]
    public async Task UnwatchedSnapshots_AreBoundedAndExpire_WithoutEvictingActiveReaders()
    {
        string prefix = $@"C:\cache-lifetime-{Guid.NewGuid():N}";
        var release = new TaskCompletionSource<DirectorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        string activePath = Path.Combine(prefix, "active");
        var active = new DirectorySnapshotCache.SnapshotState(activePath, (_, _) => release.Task);
        Snapshots[activePath] = active;
        Task<DirectorySnapshot> pending = active.GetAsync(CancellationToken.None)!;
        try
        {
            for (int i = 0; i < 35; i++)
            {
                string path = Path.Combine(prefix, i.ToString());
                var state = new DirectorySnapshotCache.SnapshotState(path,
                    (_, _) => Task.FromResult(new DirectorySnapshot(path, DateTime.UtcNow, [])));
                Snapshots[path] = state;
                await state.GetAsync(CancellationToken.None)!;
            }
            DirectorySnapshotCache.TrimUnusedSnapshots(DateTime.UtcNow);
            Assert.True(Snapshots.Keys.Count(key => key.StartsWith(prefix))
                <= DirectorySnapshotCache.MaximumUnwatchedSnapshots + 1);
            DirectorySnapshotCache.TrimUnusedSnapshots(DateTime.UtcNow.AddMinutes(2));
            Assert.Same(active, Snapshots[activePath]);
            Assert.Single(Snapshots.Keys.Where(key => key.StartsWith(prefix)));
            release.SetResult(new(activePath, DateTime.UtcNow, []));
            await pending;
            DirectorySnapshotCache.TrimUnusedSnapshots(DateTime.UtcNow.AddMinutes(2));
            Assert.DoesNotContain(Snapshots.Keys, key => key.StartsWith(prefix));
        }
        finally
        {
            release.TrySetResult(new(activePath, DateTime.UtcNow, []));
            foreach (string key in Snapshots.Keys.Where(key => key.StartsWith(prefix))) Snapshots.TryRemove(key, out _);
        }
    }

    [Fact]
    public async Task UnwatchedSnapshot_ItemBudgetReleasesOversizedEntries()
    {
        string path = $@"C:\cache-large-{Guid.NewGuid():N}";
        var state = new DirectorySnapshotCache.SnapshotState(path, (_, _) => Task.FromResult(
            new DirectorySnapshot(path, DateTime.UtcNow,
                new DirectorySnapshotItem[DirectorySnapshotCache.MaximumUnwatchedItems + 1])));
        Snapshots[path] = state;
        await state.GetAsync(CancellationToken.None)!;
        DirectorySnapshotCache.TrimUnusedSnapshots(DateTime.UtcNow);
        Assert.False(Snapshots.ContainsKey(path));
    }

    [Fact]
    public void DisposedWatcher_IgnoresQueuedErrorsInsteadOfReopening()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("MultiExplorer.WatcherLifetime.");
        try
        {
            var watches = (IDictionary)typeof(DirectorySnapshotCache).GetField("Watches", Static)!.GetValue(null)!;
            using IDisposable subscription = DirectorySnapshotCache.Watch(directory.FullName, () => { });
            object registration = watches[directory.FullName]!;
            subscription.Dispose();
            registration.GetType().GetMethod("OnError", Instance)!.Invoke(registration,
                [this, new ErrorEventArgs(new IOException("Queued error after disposal"))]);
            Assert.Null(registration.GetType().GetField("_watcher", Instance)!.GetValue(registration));
            Assert.False(watches.Contains(directory.FullName));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void StartPinCache_IsBoundedAndRemovesExpiredEntries()
    {
        Type type = typeof(StartPinService);
        Type valueType = type.GetNestedType("CachedPinState", BindingFlags.NonPublic)!;
        var cache = (IDictionary)type.GetField("PinStateCache", Static)!.GetValue(null)!;
        cache.Clear();
        for (int i = 0; i < 600; i++)
            cache[$"fixture-{i}"] = Activator.CreateInstance(valueType,
                [false, DateTime.UtcNow.AddMinutes(1)])!;
        StartPinService.TrimPinStateCache(DateTime.UtcNow);
        Assert.Equal(StartPinService.MaximumCachedPinStates, cache.Count);
        StartPinService.TrimPinStateCache(DateTime.UtcNow.AddMinutes(2));
        Assert.Empty(cache);
    }

    [Fact]
    public async Task RepeatedFileListAndPreviewDisposal_ReleasesControlsWatchersAndWorkerThreads()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("MultiExplorer.ControlLifetime.");
        string file = Path.Combine(directory.FullName, "preview.md");
        await File.WriteAllTextAsync(file, "test");
        var completed = new TaskCompletionSource<WeakReference[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new Form { ShowInTaskbar = false,
                    StartPosition = FormStartPosition.Manual, Location = new(-30000, -30000) };
                form.Shown += async (_, _) =>
                {
                    try { completed.SetResult(await ExerciseControlsAsync(form, directory.FullName, file)); }
                    catch (Exception ex) { completed.TrySetException(ex); }
                    finally { form.Close(); }
                };
                Application.Run(form);
            }
            catch (Exception ex) { completed.TrySetException(ex); }
            finally { exited.TrySetResult(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try
        {
            WeakReference[] references = await completed.Task.WaitAsync(TimeSpan.FromSeconds(30));
            await exited.Task.WaitAsync(TimeSpan.FromSeconds(5));
            for (int i = 0; i < 3 && references.Any(reference => reference.IsAlive); i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                await Task.Delay(50);
            }
            output.WriteLine($"After 12 open/close cycles: {references.Count(reference => reference.IsAlive)} of {references.Length} controls retained.");
            Assert.All(references, reference => Assert.False(reference.IsAlive));
            Assert.False(Snapshots.ContainsKey(directory.FullName));
        }
        finally { directory.Delete(true); }
    }

    private static async Task<WeakReference[]> ExerciseControlsAsync(Form form, string directory, string file)
    {
        var references = new List<WeakReference>();
        for (int i = 0; i < 12; i++)
        {
            var list = new ManagedDetailsListView { Dock = DockStyle.Fill };
            form.Controls.Add(list);
            list.ShowDirectory(directory, true);
            await WaitUntilAsync(() => list.HasLoadedDirectory(directory));
            if (i == 0)
            {
                var snapshot = new DirectorySnapshot(directory, DateTime.UtcNow,
                    Enumerable.Range(0, 300).Select(index => new DirectorySnapshotItem($"item.ext{index}",
                        Path.Combine(directory, $"item.ext{index}"), DateTime.Now, DateTime.Now,
                        FileAttributes.Normal, 1)).ToArray());
                var entries = (IEnumerable)typeof(ManagedDetailsListView).GetMethod("BuildEntries", Static)!
                    .Invoke(null, [snapshot, true, true, list.VisibleColumnDefinitions, CancellationToken.None])!;
                MethodInfo icon = typeof(ManagedDetailsListView).GetMethod("GetRowIconIndex", Instance)!;
                foreach (object entry in entries) icon.Invoke(list, [entry]);
                var icons = (IDictionary)typeof(ManagedDetailsListView).GetField("_rowIconIndexes", Instance)!.GetValue(list)!;
                Assert.InRange(icons.Count, ManagedDetailsListView.MaximumCachedRowIcons - 1,
                    ManagedDetailsListView.MaximumCachedRowIcons);
                Assert.True(list.SmallImageList!.Images.Count <= ManagedDetailsListView.MaximumCachedRowIcons + 2);
            }
            references.Add(new(list));
            form.Controls.Remove(list);
            list.Dispose();
            var pane = new PreviewPane(new NoHandlerFactory()) { Dock = DockStyle.Fill };
            form.Controls.Add(pane);
            pane.Preview(file);
            await WaitUntilAsync(() => (bool)typeof(PreviewPane).GetField("_previewUnavailable", Instance)!.GetValue(pane)!);
            var worker = (PreviewHandlerWorker)typeof(PreviewPane).GetField("_handlerWorker", Instance)!.GetValue(pane)!;
            references.Add(new(pane));
            references.Add(new(worker));
            form.Controls.Remove(pane);
            pane.Dispose();
            await worker.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        }
        return references.ToArray();
    }

    [Fact]
    public async Task NativePaneDisposal_ReleasesPanelsAndBrowserHosts()
    {
        var references = new List<WeakReference>();
        for (int i = 0; i < 4; i++)
        {
            Func<PanelView, ExplorerHost, ManagedDetailsListView, string, Task> inspect = (panel, host, list, _) =>
            {
                references.Add(new(panel));
                references.Add(new(host));
                references.Add(new(list));
                return Task.CompletedTask;
            };
            await (Task)typeof(NetworkDetailsSpacingTests).GetMethod("WithPanelAsync", Static)!
                .Invoke(null, [inspect])!;
        }
        for (int i = 0; i < 5 && references.Any(reference => reference.IsAlive); i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            await Task.Delay(100);
        }
        output.WriteLine($"After 4 native pane cycles: {references.Count(reference => reference.IsAlive)} of {references.Count} objects retained.");
        Assert.All(references, reference => Assert.False(reference.IsAlive));
    }

    private static async Task WaitUntilAsync(Func<bool> ready)
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!ready()) await Task.Delay(10, cancellation.Token);
    }

    private sealed class NoHandlerFactory : IPreviewHandlerFactory
    {
        public NativeMethods.IPreviewHandler? Create(string path) => null;
    }
}
