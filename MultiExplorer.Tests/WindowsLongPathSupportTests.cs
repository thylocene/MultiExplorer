using System.Diagnostics;
using System.Reflection;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class WindowsLongPathSupportTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ConfigurationLaunchRequiresElevationAndHasOnlyTheFixedCommand(bool enabled)
    {
        const string executable = @"C:\Program Files\MultiExplorer\MultiExplorer.exe";
        string command = enabled ? WindowsLongPathSupport.EnableArgument : WindowsLongPathSupport.DisableArgument;
        ProcessStartInfo start = WindowsLongPathSupport.CreateConfigurationStartInfo(executable, enabled);
        Assert.Equal(executable, start.FileName);
        Assert.True(start.UseShellExecute);
        Assert.Equal("runas", start.Verb);
        Assert.Equal(ProcessWindowStyle.Hidden, start.WindowStyle);
        Assert.Equal([command], start.ArgumentList);
        Assert.True(WindowsLongPathSupport.TryGetConfigurationCommand([command], out bool requestedState));
        Assert.Equal(enabled, requestedState);
        Assert.False(WindowsLongPathSupport.TryGetConfigurationCommand([], out _));
        Assert.False(WindowsLongPathSupport.TryGetConfigurationCommand([command, @"C:\folder"], out _));
        Assert.False(WindowsLongPathSupport.TryGetConfigurationCommand([@"C:\folder"], out _));
        Assert.Throws<ArgumentException>(() => WindowsLongPathSupport.CreateConfigurationStartInfo("relative.exe", enabled));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task SettingsToggleEnablesAndDisablesAndRestoresStateWhenApprovalIsDeclined(bool initial, bool success)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            var requests = new List<bool>();
            using var form = new SettingsForm(State(initial), () => { }, (enabled, token) =>
            {
                token.ThrowIfCancellationRequested();
                requests.Add(enabled);
                return Task.FromResult(success);
            });
            form.Show(owner);
            var toggle = (CheckBox)form.Controls.Find("chkWindowsLongPaths", true).Single();
            var status = (Label)form.Controls.Find("lblWindowsLongPaths", true).Single();
            var dismiss = (RoundedButton)form.Controls.Find("btnCancel", true).Single();
            Assert.Equal("Close", dismiss.Text);
            Assert.True(toggle.Enabled);
            Assert.Equal(initial, toggle.Checked);
            Click(toggle);
            Assert.Equal([!initial], requests);
            Assert.True(toggle.Enabled);
            Assert.Equal(success ? !initial : initial, toggle.Checked);
            Assert.Equal("Close", dismiss.Text);
            if (success)
            {
                Assert.Contains("Restart MultiExplorer", status.Text);
                Click(toggle);
                Assert.Equal([!initial, initial], requests);
                Assert.Equal(initial, toggle.Checked);
            }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task UnknownWindowsStateCanBeExplicitlyEnabled()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            bool? requestedState = null;
            using var form = new SettingsForm(State(enabled: null), () => { }, (enabled, token) =>
            {
                token.ThrowIfCancellationRequested();
                requestedState = enabled;
                return Task.FromResult(true);
            });
            form.Show(owner);
            var toggle = (CheckBox)form.Controls.Find("chkWindowsLongPaths", true).Single();
            Assert.True(toggle.Enabled);
            Assert.Equal(CheckState.Indeterminate, toggle.CheckState);
            Click(toggle);
            Assert.Equal(true, requestedState);
            Assert.Equal(CheckState.Checked, toggle.CheckState);
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AutomationToggleUsesTheSameRequestAndKeepsTheConfirmedStateWhilePending(bool initial, bool success)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var requests = new List<bool>();
            using var form = new SettingsForm(State(initial), () => { }, (enabled, token) =>
            {
                requests.Add(enabled);
                return pending.Task.WaitAsync(token);
            });
            form.Show(owner);
            var toggle = (CheckBox)form.Controls.Find("chkWindowsLongPaths", true).Single();
            MethodInfo automationToggle = toggle.AccessibilityObject.GetType()
                .GetMethod("Toggle", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Assert.NotNull(automationToggle);
            automationToggle.Invoke(toggle.AccessibilityObject, null);
            Assert.Equal([!initial], requests);
            Assert.False(toggle.Enabled);
            Assert.Equal(initial, toggle.Checked);
            pending.SetResult(success);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!toggle.Enabled) await Task.Delay(10, timeout.Token);
            Assert.Equal(success ? !initial : initial, toggle.Checked);
            Assert.Equal([!initial], requests);
            toggle.AccessibilityObject.DoDefaultAction();
            Assert.Equal(2, requests.Count);
            Assert.Equal(!(success ? !initial : initial), requests[^1]);
        });
    }

    [Fact]
    public async Task DefaultProviderLeavesTheWindowsToggleAvailable()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            using var form = new SettingsForm(State(enabled: false), () => { });
            form.Show(owner);
            var toggle = (CheckBox)form.Controls.Find("chkWindowsLongPaths", true).Single();
            Assert.True(toggle.Enabled);
            Assert.False(toggle.Checked);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task ClosingSettingsCancelsThePendingRequestAndCanDisposeAgain()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken requestToken = default;
            using var form = new SettingsForm(State(enabled: false), () => { }, async (enabled, token) =>
            {
                requestToken = token;
                return await pending.Task.WaitAsync(token);
            });
            form.Show(owner);
            var toggle = (CheckBox)form.Controls.Find("chkWindowsLongPaths", true).Single();
            Click(toggle);
            Assert.False(toggle.Enabled);
            Assert.False(toggle.Checked);
            form.Close();
            Assert.True(requestToken.IsCancellationRequested);
            await Task.Delay(20);
            form.Dispose();
        });
    }

    [Fact]
    public async Task ApplicationDirectorySnapshotsReadUnicodeNamesBeyondTheLegacyPathLimit()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.LongPaths.");
        string deep = root.FullName;
        while (deep.Length < 350) deep = Path.Combine(deep, new string('d', 55));
        try
        {
            await Task.Run(() => Directory.CreateDirectory(deep));
            string name = "文書 café " + new string('f', 160) + ".txt";
            string path = Path.Combine(deep, name);
            await File.WriteAllTextAsync(path, "long-path contents");
            Assert.True(path.Length > 260);
            DirectorySnapshot snapshot = await DirectorySnapshotCache.GetAsync(deep);
            DirectorySnapshotItem file = Assert.Single(snapshot.Items);
            Assert.Equal(name, file.Name);
            Assert.Equal(path, file.FullPath);
            Assert.Equal("long-path contents", await File.ReadAllTextAsync(file.FullPath));
        }
        finally
        {
            DirectorySnapshotCache.Invalidate(deep);
            Assert.StartsWith(Path.GetTempPath(), root.FullName, StringComparison.OrdinalIgnoreCase);
            root.Delete(recursive: true);
        }
    }

    private static void Click(CheckBox toggle) => typeof(CheckBox)
        .GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(toggle, [EventArgs.Empty]);

    private static SettingsDialogState State(bool? enabled) => new(ApplicationTheme.Light,
        0, 0, false, true, false, true, false, false, false, WindowsLongPathsEnabled: enabled);
}
