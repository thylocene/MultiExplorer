using System.Diagnostics;
using System.Reflection;
using System.Text;
using Xunit.Abstractions;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class ExplorerNavigationStartupTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(true, unchecked((int)0x80004005))]
    [InlineData(false, unchecked((int)0x80004005))]
    [InlineData(false, unchecked((int)0x80070005))]
    public async Task RejectedInitialNavigation_ReportsCompletionWithoutWaitingForShellCallback(
        bool parseFails, int browseResult)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.RejectedNavigation.");
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                using var host = new ExplorerHost(folder.FullName) { Dock = DockStyle.Fill };
                form.Controls.Add(host);
                var browser = new NavigationResultProbe(browseResult);
                var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                int completions = 0;
                host.InitialNavigationCompleted += (_, _) =>
                {
                    completions++;
                    completed.TrySetResult();
                };
                SetBrowser(host, browser);
                try
                {
                    string path = parseFails ? Path.Combine(folder.FullName, "missing") : folder.FullName;
                    Browse(host, path);
                    await completed.Task.WaitAsync(TimeSpan.FromSeconds(2));
                    Assert.Equal(parseFails ? 0 : 1, browser.BrowseCalls);
                    Assert.Equal(1, completions);
                    // A later callback for that same failure must not release
                    // the serialized startup a second time.
                    host.BrowserNavigationCompleted(succeeded: false);
                    await Task.Yield();
                    Assert.Equal(1, completions);
                }
                finally { SetBrowser(host, null); }
            });
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public async Task AcceptedInitialNavigation_WaitsForShellCallback()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.AcceptedNavigation.");
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                using var host = new ExplorerHost(folder.FullName) { Dock = DockStyle.Fill };
                form.Controls.Add(host);
                var browser = new NavigationResultProbe(0);
                var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                host.InitialNavigationCompleted += (_, _) => completed.TrySetResult();
                SetBrowser(host, browser);
                try
                {
                    Browse(host, folder.FullName);
                    await Task.Yield();
                    Assert.Equal(1, browser.BrowseCalls);
                    Assert.False(completed.Task.IsCompleted);
                    host.BrowserNavigationCompleted(succeeded: true);
                    await completed.Task.WaitAsync(TimeSpan.FromSeconds(2));
                }
                finally { SetBrowser(host, null); }
            });
        }
        finally { folder.Delete(recursive: true); }
    }

    private static void Browse(ExplorerHost host, string path) =>
        typeof(ExplorerHost).GetMethod("BrowseTo", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(host, [path, 0u]);

    private static void SetBrowser(ExplorerHost host, NativeMethods.IExplorerBrowser? browser) =>
        typeof(ExplorerHost).GetField("_browser", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(host, browser);

    private sealed class NavigationResultProbe(int browseResult) : NativeMethods.IExplorerBrowser
    {
        internal int BrowseCalls { get; private set; }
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
        public int BrowseToIDList(IntPtr id, uint flags) { BrowseCalls++; return browseResult; }
        public int BrowseToObject(object item, uint flags) => 0;
        public int FillFromObject(object item, int flags) => 0;
        public int RemoveAll() => 0;
        public int GetCurrentView(ref Guid id, out IntPtr view)
        {
            view = IntPtr.Zero;
            return unchecked((int)0x80004005);
        }
    }

    [Theory]
    [InlineData(ApplicationTheme.Light)]
    [InlineData(ApplicationTheme.Dark)]
    public async Task NavigationTree_StartupLayoutAndReadiness(ApplicationTheme theme)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.NavigationStartup.");
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                ApplicationTheme previous = ThemeManager.Current;
                ThemeManager.SetCurrent(theme);
                try
                {
                    using var pane = new PanelView { Dock = DockStyle.Fill };
                    form.Controls.Add(pane);
                    pane.BeginInitialLoading(folder.FullName);
                    pane.Launch([folder.FullName], deferNativeBrowser: true);
                    ExplorerHost host = pane.ActiveHost!;
                    DateTimeOffset started = DateTimeOffset.UtcNow;
                    host.StartupTiming = new StartupTiming(started, started,
                        TimeProvider.System.GetTimestamp(), TimeProvider.System);
                    var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var elapsed = Stopwatch.StartNew();
                    host.BrowserLayoutAvailable += (_, _) =>
                    {
                        IntPtr tree = IntPtr.Zero;
                        NativeMethods.EnumChildWindows(host.Handle, (child, _) =>
                        {
                            var name = new StringBuilder(64);
                            NativeMethods.GetClassName(child, name, name.Capacity);
                            if (name.ToString() != "SysTreeView32") return true;
                            tree = child;
                            return false;
                        }, IntPtr.Zero);
                        output.WriteLine($"{theme}: layout {elapsed.Elapsed.TotalMilliseconds:F1} ms; tree exists={tree != IntPtr.Zero}, visible={NativeMethods.IsWindowVisible(tree)}");
                    };
                    host.InitialNavigationCompleted += (_, _) =>
                        output.WriteLine($"{theme}: native navigation {elapsed.Elapsed.TotalMilliseconds:F1} ms");
                    pane.InitialBrowserReady += (_, _) => ready.TrySetResult();
                    pane.LaunchPreparedBrowser();
                    output.WriteLine($"{theme}: launch queued {elapsed.Elapsed.TotalMilliseconds:F1} ms");
                    await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
                    Assert.False(pane.IsInitialLoading);
                    Assert.DoesNotContain(host.StartupTiming.GetSnapshot(),
                        mark => mark.Stage == "InputActivationStarted");
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    while (!HasVisibleTree(host)) await Task.Delay(20, timeout.Token);
                    foreach (StartupTimingMark mark in host.StartupTiming.GetSnapshot())
                        output.WriteLine($"{theme}: {mark.Stage} {mark.ManagedElapsed.TotalMilliseconds:F1} ms");
                }
                finally { ThemeManager.SetCurrent(previous); }
            });
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(ApplicationTheme.Light)]
    [InlineData(ApplicationTheme.Dark)]
    public async Task NativeRecycleBinNavigation_ReplacesManagedRowsAndCanNavigateBack(ApplicationTheme theme)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.RecycleNavigation.");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "local-file.txt"), "Local preview rows");
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                ApplicationTheme previous = ThemeManager.Current;
                ThemeManager.SetCurrent(theme);
                try
                {
                    using var pane = new PanelView { Dock = DockStyle.Fill };
                    form.Controls.Add(pane);
                    pane.BeginInitialLoading(folder.FullName);
                    var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    pane.InitialBrowserReady += (_, _) => ready.TrySetResult();
                    pane.Launch([folder.FullName]);
                    await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
                    var list = GetField<ManagedDetailsListView>(pane, "_managedDetailsListView");
                    Assert.True(list.Visible);
                    ExplorerHost host = pane.ActiveHost!;
                    var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    host.NavigationChanged += (_, _) => changed.TrySetResult();
                    BrowserThread browser = GetField<BrowserThread>(host, "_browserThread");
                    // Navigate directly through the native browser, as the folder
                    // tree does, without changing the cached filesystem path first.
                    await browser.InvokeAsync(() => typeof(ExplorerHost).GetMethod(
                        "BrowseTo", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(host, [ShellLocation.RecycleBin, 0u]));
                    await changed.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    pane.PollPath();
                    Assert.Equal(ShellLocation.RecycleBin, host.GetCurrentPathForPolling(),
                        ignoreCase: true);
                    Assert.False(list.Visible);
                    Assert.Null(GetField<object?>(host, "_fileDropTarget"));
                    await browser.InvokeAsync(() => Assert.False((bool)typeof(ExplorerHost)
                        .GetMethod("TryRequestFileContextMenu", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(host, [Point.Empty, true])!));
                    var pathBar = GetField<PathBar>(pane, "_pathBar");
                    Assert.Equal(ShellLocation.RecycleBin, GetField<string>(pathBar, "_path"), ignoreCase: true);
                    typeof(PathBar).GetMethod("BuildSegments", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(pathBar, null);
                    Assert.Equal("Recycle Bin", Assert.Single(
                        GetField<List<(Rectangle, int, string)>>(pathBar, "_segs")).Item3);

                    changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    pane.NavigateTo(folder.FullName);
                    await changed.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    while (!list.HasLoadedDirectory(folder.FullName)) await Task.Delay(20, timeout.Token);
                    pane.PollPath();
                    Assert.True(list.Visible);
                    Assert.Equal(folder.FullName, host.GetCurrentPathForPolling(), ignoreCase: true);
                }
                finally { ThemeManager.SetCurrent(previous); }
            });
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(ApplicationTheme.Light)]
    [InlineData(ApplicationTheme.Dark)]
    public async Task SavedRecycleBinTab_RestoresNativeView(ApplicationTheme theme)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            ThemeManager.SetCurrent(theme);
            try
            {
                using var pane = new PanelView { Dock = DockStyle.Fill };
                form.Controls.Add(pane);
                pane.BeginInitialLoading(ShellLocation.RecycleBin);
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                pane.InitialBrowserReady += (_, _) => ready.TrySetResult();
                pane.Launch([ShellLocation.RecycleBin]);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
                Assert.Equal(ShellLocation.RecycleBin, pane.ActiveHost!.GetCurrentPathForPolling(), ignoreCase: true);
                Assert.False(pane.IsInitialLoading);
                Assert.False(GetField<ManagedDetailsListView>(pane, "_managedDetailsListView").Visible);
                Assert.Null(GetField<object?>(pane.ActiveHost, "_fileDropTarget"));
            }
            finally { ThemeManager.SetCurrent(previous); }
        });
    }

    private static bool HasVisibleTree(ExplorerHost host)
    {
        bool visible = false;
        NativeMethods.EnumChildWindows(host.Handle, (child, _) =>
        {
            var name = new StringBuilder(64);
            NativeMethods.GetClassName(child, name, name.Capacity);
            if (name.ToString() != "SysTreeView32") return true;
            visible = NativeMethods.IsWindowVisible(child);
            return false;
        }, IntPtr.Zero);
        return visible;
    }

    private static T GetField<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(instance)!;
}
