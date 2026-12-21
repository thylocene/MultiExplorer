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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SettingsLogButtons_RunImmediatelyAndPreservePendingChanges(bool changeSetting)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int requests = 0;
            int openRequests = 0;
            using var settings = new SettingsForm(new SettingsDialogState(ApplicationTheme.Light,
                0, 0, false, false, false, true, false, false, false), () => { },
                clearLog: token => { token.ThrowIfCancellationRequested(); requests++; return pending.Task; },
                openLog: () => openRequests++);
            settings.Location = new Point(-30000, -30000);
            settings.Show(owner);
            var tabs = (TabControl)settings.Controls.Find("tabSettings", true).Single();
            tabs.SelectedTab = tabs.TabPages["tabIntegration"];
            var open = (RoundedButton)settings.Controls.Find("btnOpenLog", true).Single();
            var clear = (RoundedButton)settings.Controls.Find("btnClearLog", true).Single();
            var dismiss = (RoundedButton)settings.Controls.Find("btnCancel", true).Single();
            Assert.True(open.Visible);
            Assert.True(clear.Visible);
            Assert.Equal("Open application log", open.Text);
            Assert.Equal("Clear application log", clear.Text);
            Assert.Equal("Close", dismiss.Text);
            if (changeSetting)
                ((CheckBox)settings.Controls.Find("chkMinimizeToTray", true).Single()).Checked = true;
            string expectedDismissText = changeSetting ? "Cancel" : "Close";
            open.PerformClick();
            Assert.Equal(1, openRequests);
            Assert.Equal(expectedDismissText, dismiss.Text);
            var status = (Label)settings.Controls.Find("lblLogStatus", true).Single();
            clear.PerformClick();
            Assert.Equal(1, requests);
            Assert.False(clear.Enabled);
            Assert.Contains("Clearing", status.Text);
            Assert.Equal(expectedDismissText, dismiss.Text);
            clear.PerformClick();
            Assert.Equal(1, requests);
            pending.SetResult();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!clear.Enabled) await Task.Delay(10, timeout.Token);
            Assert.Equal("Application log cleared.", status.Text);
            Assert.Equal(expectedDismissText, dismiss.Text);
            Assert.Equal(DialogResult.None, settings.DialogResult);
        });
    }
}
