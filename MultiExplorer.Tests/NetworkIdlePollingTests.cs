using System.Diagnostics;
using System.Reflection;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class NetworkIdlePollingTests
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public async Task BusyBrowserKeepsOnlyOnePendingPathPollAndAcceptsAnotherAfterCompletion()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.PathPollQueue.");
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                using var host = new ExplorerHost(root.FullName);
                owner.Controls.Add(host);
                using var worker = new BrowserThread(host.Handle, 1, 1, initiallyVisible: false);
                var probe = new ShellQueryProbe();
                Set(host, "_browserThread", worker);
                Set(host, "_browser", probe);
                using var release = new ManualResetEventSlim();
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                worker.Post(() =>
                {
                    entered.TrySetResult();
                    if (!release.Wait(TimeSpan.FromSeconds(8))) throw new TimeoutException("The path poll gate was not released.");
                });
                try
                {
                    await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                    for (int poll = 0; poll < 100; poll++)
                    {
                        Set(host, "_lastPathPolledTick", Environment.TickCount64 - 3000);
                        Assert.Equal(root.FullName, host.GetCurrentPathForPolling());
                    }
                    Assert.Equal(0, probe.PathQueries);
                    release.Set();
                    await worker.InvokeAsync(static () => { });
                    Assert.Equal(1, probe.PathQueries);
                    Set(host, "_lastPathPolledTick", Environment.TickCount64 - 3000);
                    host.GetCurrentPathForPolling();
                    await worker.InvokeAsync(static () => { });
                    Assert.Equal(2, probe.PathQueries);
                }
                finally
                {
                    release.Set();
                    await worker.InvokeAsync(static () => { });
                    Set(host, "_browser", null);
                    Set(host, "_browserThread", null);
                }
            });
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task IdleNetworkWatchdogDoesNotQueryShellPathOrSelectionButExplicitRefreshStillDoes()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.NetworkIdlePolicy.");
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                using var pane = new PanelView { Dock = DockStyle.Fill };
                owner.Controls.Add(pane);
                typeof(PanelView).GetMethod("AddHostInternal", Instance)!.Invoke(pane, [root.FullName]);
                Set(pane, "_active", 0);
                Set(pane, "_lastActivePath", root.FullName);
                Set(pane, "_managedDetailsPath", root.FullName);
                var host = ((List<ExplorerHost>)typeof(PanelView).GetField("_hosts", Instance)!.GetValue(pane)!)[0];
                using var worker = new BrowserThread(host.Handle, 1, 1, initiallyVisible: false);
                var probe = new ShellQueryProbe();
                Set(host, "_browserThread", worker);
                Set(host, "_browser", probe);
                // Model an available mapped/UNC folder using only a local fixture.
                // This test must never probe or enumerate a real network share.
                Set(host, "_networkPathStatus", NetworkPathStatus.Available);
                Set(host, "_nextNetworkCheckTick", long.MaxValue);
                try
                {
                    for (int tick = 0; tick < 4; tick++)
                    {
                        long lastPoll = Environment.TickCount64 - 3000;
                        Set(host, "_lastPathPolledTick", lastPoll);
                        pane.PollPath();
                        await worker.InvokeAsync(static () => { });
                        Assert.Equal(lastPoll, typeof(ExplorerHost).GetField("_lastPathPolledTick", Instance)!.GetValue(host));
                    }
                    Assert.Equal(0, probe.PathQueries);
                    Assert.Equal(0, probe.SelectionQueries);
                    host.RequestSelectionSnapshotRefresh();
                    await worker.InvokeAsync(static () => { });
                    Assert.True(probe.SelectionQueries > 0);
                }
                finally
                {
                    Set(host, "_browser", null);
                    Set(host, "_browserThread", null);
                }
            });
        }
        finally
        {
            Assert.StartsWith(Path.GetTempPath(), root.FullName, StringComparison.OrdinalIgnoreCase);
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task LocalIdlePollingThrottlesSnapshotsButInputRefreshIsImmediate()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.LocalIdlePolicy.");
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                using var pane = new PanelView { Dock = DockStyle.Fill };
                owner.Controls.Add(pane);
                typeof(PanelView).GetMethod("AddHostInternal", Instance)!.Invoke(pane, [root.FullName]);
                Set(pane, "_active", 0);
                Set(pane, "_lastActivePath", root.FullName);
                Set(pane, "_managedDetailsPath", root.FullName);
                var host = ((List<ExplorerHost>)typeof(PanelView).GetField("_hosts", Instance)!.GetValue(pane)!)[0];
                using var worker = new BrowserThread(host.Handle, 1, 1, initiallyVisible: false);
                var probe = new ShellQueryProbe();
                Set(host, "_browserThread", worker);
                Set(host, "_browser", probe);
                Set(host, "_networkPathStatus", NetworkPathStatus.NotNetwork);
                try
                {
                    host.RequestSelectionSnapshotRefresh();
                    await worker.InvokeAsync(static () => { });
                    int before = probe.SelectionSnapshotQueries;
                    Assert.True(before > 0);
                    int queriesPerRefresh = before;
                    for (int tick = 0; tick < 6; tick++)
                    {
                        pane.PollPath();
                        await worker.InvokeAsync(static () => { });
                    }
                    Assert.Equal(before, probe.SelectionSnapshotQueries);
                    host.RequestSelectionSnapshotRefresh();
                    await worker.InvokeAsync(static () => { });
                    Assert.True(probe.SelectionSnapshotQueries > before);
                    before = probe.SelectionSnapshotQueries;
                    probe.BeforeSnapshotQuery = () =>
                    {
                        host.RequestSelectionSnapshotRefresh();
                        host.RequestSelectionSnapshotRefresh();
                    };
                    host.RequestSelectionSnapshotRefresh();
                    // A request posted from inside the first query is behind
                    // the first barrier; the second drains that follow-up.
                    await worker.InvokeAsync(static () => { });
                    await worker.InvokeAsync(static () => { });
                    Assert.Equal(before + 2 * queriesPerRefresh, probe.SelectionSnapshotQueries);
                    await worker.InvokeAsync(static () => { });
                    Assert.Equal(before + 2 * queriesPerRefresh, probe.SelectionSnapshotQueries);
                    before = probe.SelectionSnapshotQueries;
                    Set(host, "_lastSelectionSnapshotRefreshTick", Environment.TickCount64 - ExplorerHost.SelectionFallbackIntervalMilliseconds - 1);
                    pane.PollPath();
                    await worker.InvokeAsync(static () => { });
                    Assert.True(probe.SelectionSnapshotQueries > before);
                }
                finally
                {
                    Set(host, "_browser", null);
                    Set(host, "_browserThread", null);
                }
            });
        }
        finally
        {
            Assert.StartsWith(Path.GetTempPath(), root.FullName, StringComparison.OrdinalIgnoreCase);
            root.Delete(recursive: true);
        }
    }

    private static void Set(object instance, string name, object? value) =>
        instance.GetType().GetField(name, Instance)!.SetValue(instance, value);

    [Theory]
    [InlineData((int)NetworkPathStatus.Available, true)]
    [InlineData((int)NetworkPathStatus.Checking, true)]
    [InlineData((int)NetworkPathStatus.Available, false)]
    public async Task NavigationRefreshesSelectionOnceWithoutRestartingIdleNetworkQueries(int status, bool succeeded)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.NetworkNavigation.");
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                using var pane = new PanelView { Dock = DockStyle.Fill };
                owner.Controls.Add(pane);
                typeof(PanelView).GetMethod("AddHostInternal", Instance)!.Invoke(pane, [root.FullName]);
                Set(pane, "_active", 0);
                Set(pane, "_lastActivePath", root.FullName);
                Set(pane, "_managedDetailsPath", root.FullName);
                var host = ((List<ExplorerHost>)typeof(PanelView).GetField("_hosts", Instance)!.GetValue(pane)!)[0];
                using var worker = new BrowserThread(host.Handle, 1, 1, initiallyVisible: false);
                var probe = new ShellQueryProbe();
                Set(host, "_browserThread", worker);
                Set(host, "_browser", probe);
                Set(host, "_networkPathStatus", (NetworkPathStatus)status);
                Set(host, "_nextNetworkCheckTick", long.MaxValue);
                var previous = new ShellSelectionSnapshot(Path.Combine(root.FullName, "previous"),
                    1, 1, [Path.Combine(root.FullName, "previous", "selected.txt")], SelectionCapabilities.All);
                Set(host, "_cachedCommandSelection", previous);
                try
                {
                    int synchronousQueries = 0;
                    await worker.InvokeAsync(() =>
                    {
                        host.BrowserNavigationCompleted(succeeded);
                        // Count only calls made before the queued selection refresh.
                        synchronousQueries = probe.SelectionSnapshotQueries;
                    });
                    await worker.InvokeAsync(static () => { });
                    if (succeeded)
                    {
                        Assert.True(probe.SelectionSnapshotQueries > synchronousQueries);
                        Assert.NotEqual(previous.FolderPath, host.GetCommandSelectionSnapshot().FolderPath);
                    }
                    else
                    {
                        Assert.Equal(synchronousQueries, probe.SelectionSnapshotQueries);
                        Assert.Same(previous, host.GetCommandSelectionSnapshot());
                    }
                    int settledQueries = probe.SelectionSnapshotQueries;
                    for (int tick = 0; tick < 4; tick++)
                    {
                        pane.PollPath();
                        await worker.InvokeAsync(static () => { });
                    }
                    Assert.Equal(settledQueries, probe.SelectionSnapshotQueries);
                }
                finally
                {
                    Set(host, "_browser", null);
                    Set(host, "_browserThread", null);
                }
            });
        }
        finally
        {
            Assert.StartsWith(Path.GetTempPath(), root.FullName, StringComparison.OrdinalIgnoreCase);
            root.Delete(recursive: true);
        }
    }

    private sealed class ShellQueryProbe : NativeMethods.IExplorerBrowser
    {
        internal int PathQueries;
        internal int SelectionQueries;
        internal int SelectionSnapshotQueries;
        internal Action? BeforeSnapshotQuery;
        public int Initialize(IntPtr parent, ref NativeMethods.RECT bounds, ref NativeMethods.FOLDERSETTINGS settings) => 0;
        public int Destroy() => 0;
        public int SetRect(IntPtr placement, NativeMethods.RECT bounds) => 0;
        public int SetPropertyBag(string name) => 0;
        public int SetEmptyText(string text) => 0;
        public int SetFolderSettings(ref NativeMethods.FOLDERSETTINGS settings) => 0;
        public int Advise(IntPtr events, out uint cookie) { cookie = 0; return 0; }
        public int Unadvise(uint cookie) => 0;
        public int SetOptions(uint flags) => 0;
        public int GetOptions(out uint flags) { flags = 0; return 0; }
        public int BrowseToIDList(IntPtr id, uint flags) => 0;
        public int BrowseToObject(object item, uint flags) => 0;
        public int FillFromObject(object item, int flags) => 0;
        public int RemoveAll() => 0;
        public int GetCurrentView(ref Guid id, out IntPtr view)
        {
            if (id == new Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE"))
                Interlocked.Increment(ref PathQueries);
            if (id == new Guid("1AF3A467-214F-4298-908E-06B03E0B39F9"))
            {
                Interlocked.Increment(ref SelectionQueries);
                if (new StackTrace().GetFrames().Any(frame => frame.GetMethod()?.Name == "RefreshSelectionSnapshots"))
                {
                    Interlocked.Increment(ref SelectionSnapshotQueries);
                    Interlocked.Exchange(ref BeforeSnapshotQuery, null)?.Invoke();
                }
            }
            view = IntPtr.Zero;
            return unchecked((int)0x80004005);
        }
    }
}
