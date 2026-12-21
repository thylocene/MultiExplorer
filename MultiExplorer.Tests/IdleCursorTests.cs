using System.Reflection;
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
}
