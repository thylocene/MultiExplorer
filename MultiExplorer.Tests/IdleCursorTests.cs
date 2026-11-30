using System.Reflection;
using System.Runtime.InteropServices;
using Xunit.Abstractions;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class IdleCursorTests(ITestOutputHelper output)
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public async Task HistoryRefresh_LeavesIdleWindowsAndModalDialogsAloneAndRefreshesAfterActivityAsync()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.IdleHistory.");
        string? previousStore = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, Path.Combine(folder.FullName, "operations"));
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "sample.txt"), "sample");
            await PanelInitialLoadingTests.RunOnStaAsync(async _ =>
            {
                var settings = new AppSettings
                {
                    LeftPanelTabs = [folder.FullName], RightPanelTabs = [folder.FullName],
                    LeftPanelPath = folder.FullName, RightPanelPath = folder.FullName,
                    MinimizeToTray = false, WindowWidth = 1280, WindowHeight = 720,
                    ShowWindowModifiers = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
                    ShowWindowVk = (int)Keys.F23,
                };
                using var main = new MainForm(settings, false, startupFolder: null,
                    synchronizeStartupRegistration: static () => Task.CompletedTask, saveSettings: static _ => { });
                main.StartPosition = FormStartPosition.Manual;
                main.Location = new(-30000, -30000);
                main.Show();
                try
                {
                    var left = (PanelView)Field("_leftPanel").GetValue(main)!;
                    var right = (PanelView)Field("_rightPanel").GetValue(main)!;
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                    while (left.IsInitialLoading || right.IsInitialLoading || left.ActiveHost is null || right.ActiveHost is null
                        || (bool)Field("_historyQueryPending").GetValue(main)!)
                        await Task.Delay(20, timeout.Token);
                    ((System.Windows.Forms.Timer)Field("_pathPollTimer").GetValue(main)!).Stop();
                    // Initial navigation and selection events can arrive while
                    // the first Shell query is awaiting its browser thread.
                    // Process those real requests before asserting idle behavior.
                    int initialRefreshes = 0;
                    do
                    {
                        await RefreshAsync(force: true);
                        initialRefreshes++;
                        await Task.Delay(20, timeout.Token);
                    }
                    while ((bool)Field("_historyQueryPending").GetValue(main)!
                        || (bool)Field("_historyRefreshRequested").GetValue(main)!);
                    output.WriteLine($"Initial history settled after {initialRefreshes} refreshes.");

                    // Move past the old throttle without sleeping: idle polling
                    // must keep using the snapshot even when a query is due.
                    for (int tick = 0; tick < 3; tick++)
                    {
                        Field("_nextHistoryQueryAt").SetValue(main, 0L);
                        await RefreshAsync();
                        Assert.Equal(0L, Field("_nextHistoryQueryAt").GetValue(main));
                    }
                    ObserveActivity();
                    await RefreshAsync();
                    Assert.True((long)Field("_nextHistoryQueryAt").GetValue(main)! > 0);

                    // A modal dialog disables its owner; a pending refresh must
                    // wait until the owner can accept input again.
                    main.Enabled = false;
                    ObserveActivity();
                    Field("_nextHistoryQueryAt").SetValue(main, 0L);
                    await RefreshAsync(force: true);
                    Assert.Equal(0L, Field("_nextHistoryQueryAt").GetValue(main));
                    main.Enabled = true;
                    await RefreshAsync();
                    Assert.True((long)Field("_nextHistoryQueryAt").GetValue(main)! > 0);

                    // Returning from another application can change Windows'
                    // shared history even if no folder selection changed.
                    Field("_nextHistoryQueryAt").SetValue(main, 0L);
                    typeof(MainForm).GetMethod("OnActivated", Instance)!.Invoke(main, [EventArgs.Empty]);
                    await RefreshAsync();
                    Assert.True((long)Field("_nextHistoryQueryAt").GetValue(main)! > 0);

                    Task RefreshAsync(bool force = false) =>
                        (Task)typeof(MainForm).GetMethod("RefreshHistoryStateAsync", Instance)!.Invoke(main, [force])!;
                    void ObserveActivity() => typeof(MainForm).GetMethod("OnRefreshActivityObserved", Instance)!
                        .Invoke(main, [left, EventArgs.Empty]);
                }
                finally { main.Close(); }
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previousStore);
            Assert.StartsWith(Path.GetTempPath(), folder.FullName, StringComparison.OrdinalIgnoreCase);
            folder.Delete(recursive: true);
        }

        static FieldInfo Field(string name) => typeof(MainForm).GetField(name, Instance)!;
    }

    [OptionalFact("MULTIEXPLORER_IDLE_CURSOR_DIAGNOSTIC=1")]
    [Trait("Category", "Diagnostic")]
    public async Task DiagnoseFullWindowIdleAsync()
    {
        OptionalTestEnvironment.Require("MULTIEXPLORER_IDLE_CURSOR_DIAGNOSTIC", "1");
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.FullIdleCursor.");
        string? previousStore = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, Path.Combine(folder.FullName, "operations"));
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "sample.txt"), "sample");
            await PanelInitialLoadingTests.RunOnStaAsync(async _ =>
            {
                var settings = new AppSettings
                {
                    LeftPanelTabs = [folder.FullName], RightPanelTabs = [folder.FullName],
                    LeftPanelPath = folder.FullName, RightPanelPath = folder.FullName,
                    MinimizeToTray = false, WindowWidth = 1280, WindowHeight = 720,
                    ShowWindowModifiers = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
                    ShowWindowVk = (int)Keys.F23,
                };
                using var main = new MainForm(settings, false, startupFolder: null,
                    synchronizeStartupRegistration: static () => Task.CompletedTask, saveSettings: static _ => { });
                main.StartPosition = FormStartPosition.Manual;
                Point pointer = Cursor.Position;
                main.Location = new(pointer.X - 400, pointer.Y - 300);
                main.Show();
                try
                {
                    var left = (PanelView)typeof(MainForm).GetField("_leftPanel", Instance)!.GetValue(main)!;
                    var right = (PanelView)typeof(MainForm).GetField("_rightPanel", Instance)!.GetValue(main)!;
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                    while (left.IsInitialLoading || right.IsInitialLoading || left.ActiveHost is null || right.ActiveHost is null)
                        await Task.Delay(20, timeout.Token);
                    await Task.Delay(500);
                    foreach (string phase in new[] { "normal", "without history" })
                    {
                        if (phase == "without history")
                            typeof(MainForm).GetField("_nextHistoryQueryAt", Instance)!.SetValue(main, long.MaxValue);
                        int changes = 0;
                        WinEventCallback callback = (_, _, _, objectId, _, _, _) => { if (objectId == -9) changes++; };
                        IntPtr hook = SetWinEventHook(0x800C, 0x800C, IntPtr.Zero, callback, 0, 0, 0);
                        var observed = new HashSet<IntPtr>();
                        try
                        {
                            await Task.Run(async () =>
                            {
                                var watch = System.Diagnostics.Stopwatch.StartNew();
                                while (watch.Elapsed < TimeSpan.FromSeconds(4))
                                {
                                    var info = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
                                    if (GetCursorInfo(ref info)) observed.Add(info.Cursor);
                                    await Task.Delay(1);
                                }
                            });
                            output.WriteLine($"{phase}: {changes} cursor events; shapes {string.Join(", ", observed.Select(h => h.ToString("X")))}; "
                                + $"wait {Cursors.WaitCursor.Handle:X}; app starting {Cursors.AppStarting.Handle:X}");
                        }
                        finally { UnhookWinEvent(hook); GC.KeepAlive(callback); }
                    }
                }
                finally { main.Close(); }
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previousStore);
            Assert.StartsWith(Path.GetTempPath(), folder.FullName, StringComparison.OrdinalIgnoreCase);
            folder.Delete(recursive: true);
        }
    }

    [OptionalFact("MULTIEXPLORER_IDLE_CURSOR_DIAGNOSTIC=1")]
    [Trait("Category", "Diagnostic")]
    public async Task DiagnoseIdleShellQueriesAsync()
    {
        OptionalTestEnvironment.Require("MULTIEXPLORER_IDLE_CURSOR_DIAGNOSTIC", "1");
        DirectoryInfo folder = Directory.CreateTempSubdirectory("MultiExplorer.IdleCursor.");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "sample.txt"), "sample");
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                using var host = new ExplorerHost(folder.FullName) { Dock = DockStyle.Fill };
                form.Controls.Add(host);
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                host.InitialNavigationCompleted += (_, _) => ready.TrySetResult();
                host.LaunchExplorer();
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
                var thread = (BrowserThread)typeof(ExplorerHost).GetField("_browserThread", Instance)!.GetValue(host)!;
                await Task.Delay(500);
                string phase = "idle";
                var changes = new Dictionary<string, int>();
                WinEventCallback callback = (_, _, _, objectId, _, _, _) =>
                {
                    if (objectId == -9) changes[phase] = changes.GetValueOrDefault(phase) + 1;
                };
                IntPtr hook = SetWinEventHook(0x800C, 0x800C, IntPtr.Zero, callback, 0, 0, 0);
                Assert.NotEqual(IntPtr.Zero, hook);
                try
                {
                    foreach (string query in new[] { "history", "path", "selection", "idle" })
                    {
                        phase = query;
                        for (int index = 0; index < 4; index++)
                        {
                            if (query == "history") await host.QueryHistoryAsync(default);
                            if (query == "path")
                            {
                                typeof(ExplorerHost).GetField("_nextPathRefreshTick", Instance)!.SetValue(host, 0L);
                                host.GetCurrentPathForPolling();
                            }
                            if (query == "selection") host.RequestSelectionSnapshotRefresh();
                            await thread.InvokeAsync(static () => { });
                            await Task.Delay(150);
                        }
                        output.WriteLine($"{phase}: {changes.GetValueOrDefault(phase)} cursor changes.");
                    }
                }
                finally { Assert.True(UnhookWinEvent(hook)); GC.KeepAlive(callback); }
            });
        }
        finally
        {
            Assert.StartsWith(Path.GetTempPath(), folder.FullName, StringComparison.OrdinalIgnoreCase);
            folder.Delete(recursive: true);
        }
    }

    private delegate void WinEventCallback(IntPtr hook, uint eventId, IntPtr window,
        int objectId, int childId, uint thread, uint time);

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfo
    {
        public int Size;
        public int Flags;
        public IntPtr Cursor;
        public Point Position;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorInfo(ref CursorInfo info);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module,
        WinEventCallback callback, uint processId, uint threadId, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(IntPtr hook);
}
