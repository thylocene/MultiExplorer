using System.Text;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class LogMaintenanceTests
{
    [Fact]
    public async Task ClearFile_RemovesOldEntriesAndSubsequentLoggingContinues()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.LogClear.");
        try
        {
            string path = Path.Combine(root.FullName, "nested", "app.log");
            using (StreamWriter writer = AppLog.OpenLogWriter(path))
                await writer.WriteLineAsync("Old entry with Unicode: résumé");
            using (StreamWriter writer = AppLog.OpenLogWriter(path))
                await writer.WriteLineAsync("A queued entry before clear");
            Assert.Contains("Old entry", await File.ReadAllTextAsync(path));
            using StreamWriter queued = AppLog.OpenLogWriter(path);
            await queued.WriteLineAsync("Buffered entry before clear");
            using (StreamWriter writer = AppLog.ClearLogWriter(queued, path))
            {
                await writer.FlushAsync();
                Assert.Equal(0, new FileInfo(path).Length);
                await writer.WriteLineAsync("Entry after clear");
                await writer.FlushAsync();
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                Assert.Equal("Entry after clear" + Environment.NewLine, await reader.ReadToEndAsync());
            }
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task SettingsDiagnostics_ClearActionIsAwaitedAndReportsCompletion()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int requests = 0;
            using var settings = new SettingsForm(new SettingsDialogState(ApplicationTheme.Light,
                0, 0, false, false, false, true, false, false, false), () => { },
                clearLog: token => { token.ThrowIfCancellationRequested(); requests++; return pending.Task; });
            settings.Location = new Point(-30000, -30000);
            settings.Show(owner);
            var tabs = (TabControl)settings.Controls.Find("tabSettings", true).Single();
            tabs.SelectedTab = tabs.TabPages["tabIntegration"];
            var diagnostics = (RoundedButton)settings.Controls.Find("btnDiagnostics", true).Single();
            Assert.True(diagnostics.Visible);
            var menu = (ContextMenuStrip)typeof(SettingsForm).GetField("cmsDiagnostics",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(settings)!;
            Assert.False(menu.Visible);
            var clear = (ToolStripMenuItem)menu.Items["mnuClearLog"]!;
            var status = (Label)settings.Controls.Find("lblLogStatus", true).Single();
            clear.PerformClick();
            Assert.Equal(1, requests);
            Assert.False(clear.Enabled);
            Assert.Contains("Clearing", status.Text);
            pending.SetResult();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!clear.Enabled) await Task.Delay(10, timeout.Token);
            Assert.Equal("Application log cleared.", status.Text);
        });
    }
}
