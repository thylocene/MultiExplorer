using System.Diagnostics;
using System.Text.Json;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class MultipleViewerWindowTests
{
    [Fact]
    public void OldSettings_DefaultToOneWindow() =>
        Assert.False(SettingsManager.Deserialize("{}").AllowMultipleViewerWindows);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WindowPreference_RoundTrips(bool enabled)
    {
        var settings = new AppSettings { FileViewer = "BuiltIn", AllowMultipleViewerWindows = enabled };
        Assert.Equal(enabled, SettingsManager.Deserialize(JsonSerializer.Serialize(settings)).AllowMultipleViewerWindows);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Dialog_PreservesPreferenceWhenChangingProviders(bool enabled) => OnUiAsync(() =>
    {
        using var form = new SettingsForm(new SettingsDialogState(ApplicationTheme.Light,
            0, 0, false, false, false, true, false, false, false,
            FileViewer: "BuiltIn", AllowMultipleViewerWindows: enabled), () => { });
        var option = (CheckBox)form.Controls.Find("chkMultipleViewerWindows", true).Single();
        Assert.True(option.Enabled);
        Assert.Equal(enabled, option.Checked);
        ((RadioButton)form.Controls.Find("rdoQuickLook", true).Single()).Checked = true;
        Assert.False(option.Enabled);
        Assert.Equal(enabled, form.AllowMultipleViewerWindows);
        ((RadioButton)form.Controls.Find("rdoBuiltInViewer", true).Single()).Checked = true;
        Assert.True(option.Enabled);
        option.Checked = !enabled;
        Assert.Equal(!enabled, form.AllowMultipleViewerWindows);
        return Task.CompletedTask;
    });

    [Fact]
    public Task OneWindow_ReusesItsWindowAndRenderer() => OnUiAsync(async () =>
    {
        using var owner = Owner();
        var sessions = new List<BundledFileViewerSession>();
        await using var manager = new BuiltInFileViewerManager(() => false, () => CreateSession(sessions));
        await manager.PrepareAsync();
        BundledFileViewerSession primary = Assert.Single(sessions);
        int? process = primary.ProcessId;
        await manager.ToggleAsync(owner, "first.txt");
        BuiltInFileViewerForm? window = primary.PreviewWindow;
        await manager.ToggleAsync(owner, "second.txt");
        Assert.Single(sessions);
        Assert.Equal(process, primary.ProcessId);
        Assert.Same(window, primary.PreviewWindow);
        Assert.EndsWith("second.txt", window!.Text);
    });

    [Fact]
    public Task MultipleWindows_CloseIndependentlyAndApplyPreferenceImmediately() => OnUiAsync(async () =>
    {
        using var owner = Owner();
        bool multiple = true;
        var sessions = new List<BundledFileViewerSession>();
        await using var manager = new BuiltInFileViewerManager(() => multiple, () => CreateSession(sessions));
        await manager.PrepareAsync();
        Assert.Single(sessions); // Enabling the setting alone starts no extra renderers.
        await manager.ToggleAsync(owner, "first.txt");
        await manager.ToggleAsync(owner, "second.txt");
        await manager.ToggleAsync(owner, "first.txt");
        Assert.Equal(3, sessions.Count);
        Assert.Equal(3, sessions.Select(session => session.ProcessId).Distinct().Count());
        Assert.All(sessions, session => Assert.NotNull(session.PreviewWindow));
        using Process extra = Process.GetProcessById(sessions[1].ProcessId!.Value);
        BuiltInFileViewerForm third = sessions[2].PreviewWindow!;
        Message escape = Message.Create(sessions[1].PreviewWindow!.PreviewHandle, 0x100, (nint)Keys.Escape, 0);
        Assert.True(sessions[1].PreviewWindow!.PreFilterMessage(ref escape));
        await WaitUntilAsync(() => extra.HasExited && !Directory.Exists(sessions[1].StateDirectory));
        Assert.NotNull(sessions[0].CurrentPreview);
        Assert.False(third.IsDisposed);
        multiple = false;
        await manager.ToggleAsync(owner, "reused.txt");
        Assert.Equal(3, sessions.Count);
        Assert.EndsWith("reused.txt", sessions[0].PreviewWindow!.Text);
        Assert.Same(third, sessions[2].PreviewWindow);
        sessions[0].PreviewWindow!.Close();
        await WaitUntilAsync(() => sessions[0].PreviewWindow is null);
        int? warmProcess = sessions[0].ProcessId;
        multiple = true;
        await manager.ToggleAsync(owner, "warm.txt");
        Assert.Equal(3, sessions.Count);
        Assert.Equal(warmProcess, sessions[0].ProcessId);
    });

    [Fact]
    public Task ApplicationShutdown_JoinsAllWindowsIncludingOneAlreadyClosing() => OnUiAsync(async () =>
    {
        using var owner = Owner();
        var sessions = new List<BundledFileViewerSession>();
        var coordinator = new ViewerShutdownCoordinator();
        var manager = new BuiltInFileViewerManager(() => true, () => CreateSession(sessions));
        await using var controller = new FilePreviewController(builtInViewer: manager, viewerShutdown: coordinator);
        await controller.ToggleAsync(owner, FileViewerMode.BuiltIn, "first.txt");
        await controller.ToggleAsync(owner, FileViewerMode.BuiltIn, "second.txt");
        await controller.ToggleAsync(owner, FileViewerMode.BuiltIn, "third.txt");
        sessions[1].PreviewWindow!.Close();
        await coordinator.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(15));
        Assert.All(sessions, session =>
        {
            Assert.Null(session.ProcessId);
            Assert.Null(session.PreviewWindow);
            Assert.False(Directory.Exists(session.StateDirectory));
        });
    });

    [Fact]
    public Task CloseAll_StopsExtraRenderersAndRetainsOnlyTheWarmRenderer() => OnUiAsync(async () =>
    {
        using var owner = Owner();
        var sessions = new List<BundledFileViewerSession>();
        await using var manager = new BuiltInFileViewerManager(() => true, () => CreateSession(sessions));
        await manager.ToggleAsync(owner, "first.txt");
        await manager.ToggleAsync(owner, "second.txt");
        manager.Close();
        await WaitUntilAsync(() => sessions.All(session => session.PreviewWindow is null)
            && sessions[1].ProcessId is null && !Directory.Exists(sessions[1].StateDirectory));
        Assert.NotNull(sessions[0].ProcessId);
        await manager.ToggleAsync(owner, "again.txt");
        Assert.Equal(2, sessions.Count);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ClosingWhileAnExtraWindowLoads_StopsItsRenderer(bool closeWindow) => OnUiAsync(async () =>
    {
        using var owner = Owner();
        var sessions = new List<BundledFileViewerSession>();
        await using var manager = new BuiltInFileViewerManager(() => true,
            () => CreateSession(sessions, sessions.Count == 0 ? "normal" : "hang"));
        await manager.ToggleAsync(owner, "first.txt");
        Task loading = manager.ToggleAsync(owner, "second.txt");
        await WaitUntilAsync(() => sessions.Count == 2 && File.Exists(Path.Combine(sessions[1].StateDirectory, "entered.txt")));
        using Process worker = Process.GetProcessById(sessions[1].ProcessId!.Value);
        Task cleanup;
        if (closeWindow)
        {
            sessions[1].PreviewWindow!.Close();
            cleanup = Task.CompletedTask;
        }
        else cleanup = manager.DisposeAsync().AsTask();
        await Task.WhenAll(loading, cleanup).WaitAsync(TimeSpan.FromSeconds(15));
        await WaitUntilAsync(() => worker.HasExited && !Directory.Exists(sessions[1].StateDirectory));
        if (closeWindow) Assert.NotNull(sessions[0].CurrentPreview);
    });

    private static BundledFileViewerSession CreateSession(List<BundledFileViewerSession> sessions, string mode = "normal")
    {
        var session = new BundledFileViewerSession(AppContext.BaseDirectory, offscreen: true, prepareMarkdown: false);
        Directory.CreateDirectory(session.StateDirectory);
        File.WriteAllText(Path.Combine(session.StateDirectory, "mode.txt"), mode);
        sessions.Add(session);
        return session;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }

    private static Form Owner()
    {
        var owner = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
            Location = new Point(-30000, -30000), AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi };
        owner.Show();
        return owner;
    }

    private static async Task OnUiAsync(Func<Task> action)
    {
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            using var context = new ApplicationContext();
            using var dispatcher = new Control();
            _ = dispatcher.Handle;
            dispatcher.BeginInvoke(async () =>
            {
                try { await action(); result.TrySetResult(); }
                catch (Exception ex) { result.TrySetException(ex); }
                finally { context.ExitThread(); }
            });
            Application.Run(context);
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await result.Task.WaitAsync(TimeSpan.FromSeconds(60));
    }
}
