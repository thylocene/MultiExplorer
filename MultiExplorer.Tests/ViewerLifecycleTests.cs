using System.Diagnostics;
using System.Text.Json;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class ViewerLifecycleTests
{
    [Theory]
    [InlineData("hang")]
    [InlineData("malformed")]
    [InlineData("disconnect")]
    public async Task BrokenRenderer_IsStoppedAndNextPreviewStartsAFreshProcess(string mode)
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.ViewerLifecycle.Tests.").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "mode.txt"), mode);
            await OnUiAsync(async () =>
            {
                using var owner = Owner();
                await using var viewer = new BundledFileViewerSession(AppContext.BaseDirectory, root, true,
                    requestTimeout: TimeSpan.FromMilliseconds(500));
                await viewer.PrepareAsync();
                using Process failed = Process.GetProcessById(viewer.ProcessId!.Value);
                await Assert.ThrowsAnyAsync<IOException>(() => viewer.ToggleAsync(owner, Path.Combine(root, "sample.txt")));
                Assert.Null(viewer.ProcessId);
                Assert.True(failed.HasExited);
                await viewer.ToggleAsync(owner, Path.Combine(root, "sample.txt"));
                Assert.NotNull(viewer.CurrentPreview);
                Assert.NotEqual(failed.Id, viewer.ProcessId);
            });
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Disposal_CancelsAnInFlightPreviewAndRepeatedCallsJoinCleanup()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.ViewerLifecycle.Tests.").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "mode.txt"), "hang");
            await OnUiAsync(async () =>
            {
                using var owner = Owner();
                await using var viewer = new BundledFileViewerSession(AppContext.BaseDirectory, root, true);
                await viewer.PrepareAsync();
                using Process worker = Process.GetProcessById(viewer.ProcessId!.Value);
                Task preview = viewer.ToggleAsync(owner, Path.Combine(root, "sample.txt"));
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while (!File.Exists(Path.Combine(root, "entered.txt"))) await Task.Delay(10, timeout.Token);
                Task first = viewer.DisposeAsync().AsTask();
                Task second = viewer.DisposeAsync().AsTask();
                await Task.WhenAll(preview, first, second).WaitAsync(TimeSpan.FromSeconds(10));
                Assert.True(worker.HasExited);
                Assert.Null(viewer.ProcessId);
                Assert.Null(viewer.PreviewWindow);
            });
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task UnsupportedFormat_KeepsHealthyRendererAvailable()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.ViewerLifecycle.Tests.").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "mode.txt"), "format-error");
            await OnUiAsync(async () =>
            {
                using var owner = Owner();
                await using var viewer = new BundledFileViewerSession(AppContext.BaseDirectory, root, true);
                await viewer.PrepareAsync();
                int? original = viewer.ProcessId;
                await Assert.ThrowsAnyAsync<IOException>(() => viewer.ToggleAsync(owner, Path.Combine(root, "unsupported.txt")));
                await viewer.ToggleAsync(owner, Path.Combine(root, "supported.txt"));
                Assert.Equal(original, viewer.ProcessId);
                Assert.NotNull(viewer.CurrentPreview);
            });
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task ShutdownCoordinator_JoinsAnAlreadyClosingViewer()
    {
        var coordinator = new ViewerShutdownCoordinator();
        var viewer = new DelayedDisposalViewer();
        var controller = new FilePreviewController(builtInViewer: viewer, viewerShutdown: coordinator);
        controller.Dispose();
        Task shutdown = coordinator.ShutdownAsync();
        Assert.False(shutdown.IsCompleted);
        Assert.Equal(1, viewer.DisposalCalls);
        viewer.Complete.TrySetResult();
        await shutdown;
        await controller.DisposeAsync();
        Assert.Equal(1, viewer.DisposalCalls);
    }

    [Fact]
    public Task HelpViewer_RegistersForAwaitedApplicationShutdown() => OnUiAsync(async () =>
    {
        var coordinator = new ViewerShutdownCoordinator();
        var viewer = new DelayedDisposalViewer();
        using var pane = new PanelView(null, viewerShutdown: coordinator, helpViewer: viewer);
        pane.Dispose();
        Task shutdown = coordinator.ShutdownAsync();
        try
        {
            Assert.False(shutdown.IsCompleted);
            Assert.Equal(1, viewer.DisposalCalls);
        }
        finally { viewer.Complete.TrySetResult(); }
        await shutdown.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, viewer.DisposalCalls);
    });

    [Fact]
    public async Task NormalApplicationExit_RemovesOfficeSnapshotsAndCachedPdfs()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.ViewerExit.Tests.").FullName;
        try
        {
            await OfficePreviewFixtures.WriteAsync(Path.Combine(root, "source.docx"), "docx");
            var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "MultiExplorer.ViewerHost.exe"))
            { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            foreach (string argument in new[] { "--exit-test", root, "--engine", Path.Combine(AppContext.BaseDirectory, "BuiltInViewer", "OfficeRenderer") })
                start.ArgumentList.Add(argument);
            using Process child = Process.Start(start)!;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                await child.WaitForExitAsync(timeout.Token);
                Assert.Equal(0, child.ExitCode);
                using var result = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(root, "completed.json")));
                Assert.True(result.RootElement.GetProperty("WorkspaceDeleted").GetBoolean());
                Assert.True(result.RootElement.GetProperty("PreviewDeleted").GetBoolean());
            }
            finally { if (!child.HasExited) { child.Kill(entireProcessTree: true); await child.WaitForExitAsync(); } }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ControllerDisposal_CancelsAndJoinsInitialQuickLookWork(bool cooperateWithCancellation) => OnUiAsync(async () =>
    {
        using var owner = Owner();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken received = default;
        bool finished = false;
        var controller = new FilePreviewController(async (_, token) =>
        {
            received = token;
            entered.TrySetResult();
            try
            {
                if (cooperateWithCancellation) await Task.Delay(Timeout.Infinite, token);
                else await release.Task;
            }
            finally { finished = true; }
            return null;
        }, new ImmediateViewer());
        Task opening = controller.ToggleAsync(owner, FileViewerMode.QuickLook, "sample.txt");
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task disposal = controller.DisposeAsync().AsTask();
        Task repeated = controller.DisposeAsync().AsTask();
        try
        {
            Assert.True(received.CanBeCanceled);
            Assert.True(received.IsCancellationRequested);
            if (!cooperateWithCancellation)
            {
                Assert.False(disposal.IsCompleted);
                Assert.False(repeated.IsCompleted);
            }
        }
        finally { release.TrySetResult(); }
        await Task.WhenAll(opening, disposal, repeated).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(finished);
    });

    private sealed class ImmediateViewer : IBuiltInFileViewer
    {
        public Task ToggleAsync(Control owner, string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void ApplyTheme() { }
        public void Close() { }
        public void Dispose() { }
    }

    private static Form Owner()
    {
        var form = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
            Location = new Point(-30000, -30000), AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi };
        form.Show(); return form;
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

    private sealed class DelayedDisposalViewer : IBuiltInFileViewer
    {
        internal TaskCompletionSource Complete { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int DisposalCalls { get; private set; }
        public Task ToggleAsync(Control owner, string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void ApplyTheme() { }
        public void Close() { }
        public void Dispose() => _ = DisposeAsync();
        public async ValueTask DisposeAsync() { DisposalCalls++; await Complete.Task; }
    }
}

