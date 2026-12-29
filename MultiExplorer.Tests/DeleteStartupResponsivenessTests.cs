using System.Diagnostics;
using System.Reflection;
using Xunit.Abstractions;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class DeleteStartupResponsivenessTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("MultiExplorer.DeleteStartup.").FullName;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnrelatedBusyShellDoesNotDelayDeletePreparation(bool directory)
    {
        string target = Path.Combine(_root, directory ? "selected-folder" : "selected.txt");
        if (directory) Directory.CreateDirectory(target);
        else await File.WriteAllTextAsync(target, "preserve the fixture");
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            using var host = new ExplorerHost(_root) { Dock = DockStyle.Fill };
            owner.Controls.Add(host);
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            host.InitialNavigationCompleted += (_, _) => ready.TrySetResult();
            host.LaunchExplorer();
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
            var thread = (BrowserThread)typeof(ExplorerHost).GetField("_browserThread",
                BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release = new ManualResetEventSlim();
            thread.Post(() =>
            {
                entered.TrySetResult();
                if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("The test did not release the Shell fixture.");
            });
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var timer = Stopwatch.StartNew();
            Task<bool> preparing = host.NavigateAwayFromDeletionTargetsAsync([target]);
            try
            {
                Task finished = await Task.WhenAny(preparing, Task.Delay(500));
                output.WriteLine($"Delete preparation completed={preparing.IsCompleted}; elapsed={timer.Elapsed.TotalMilliseconds:F2} ms while the unrelated Shell remained blocked.");
                Assert.Same(preparing, finished);
                Assert.True(await preparing);
                Assert.Equal(_root, host.GetCurrentPath());
            }
            finally
            {
                release.Set();
                await preparing.WaitAsync(TimeSpan.FromSeconds(5));
                await host.PrepareForDisposalAsync().WaitAsync(TimeSpan.FromSeconds(10));
            }
        });
        Assert.True(Path.Exists(target));
    }

    [Fact]
    public async Task ViewedDeletionTargetStillNavigatesToItsSurvivingParent()
    {
        string folder = Directory.CreateDirectory(Path.Combine(_root, "viewed")).FullName;
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            using var host = new ExplorerHost(folder) { Dock = DockStyle.Fill };
            owner.Controls.Add(host);
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            host.InitialNavigationCompleted += (_, _) => ready.TrySetResult();
            host.LaunchExplorer();
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
            try
            {
                Assert.True(await host.NavigateAwayFromDeletionTargetsAsync([folder]).WaitAsync(TimeSpan.FromSeconds(12)));
                Assert.True(ExplorerHost.PathsReferToSameFolder(_root, host.GetCurrentPath()));
            }
            finally { await host.PrepareForDisposalAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
        });
        Assert.True(Directory.Exists(folder));
    }

    public void Dispose()
    {
        string parent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
        if (!string.Equals(Path.GetDirectoryName(_root), parent, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Unexpected fixture directory.");
        Directory.Delete(_root, recursive: true);
    }
}
