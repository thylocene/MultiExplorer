extern alias OperationHost;
using System.Diagnostics;
using System.Reflection;
using Host = OperationHost::MultiExplorer;

namespace MultiExplorer.Tests;

[Collection("OperationManager")]
public sealed class OperationBrokerReuseTests
{
    [Fact]
    public void IdleLifetime_ExpiresAfterSixtySecondsAndResetsForNewWork()
    {
        var clock = new ManualClock();
        var lifetime = new Host.OperationBrokerIdleLifetime(TimeSpan.FromSeconds(60), clock);
        Assert.False(lifetime.Observe(hasWork: false));
        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.False(lifetime.Observe(hasWork: false));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(lifetime.Observe(hasWork: false));
        Assert.False(lifetime.Observe(hasWork: true));
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.False(lifetime.Observe(hasWork: true));
        Assert.False(lifetime.Observe(hasWork: false));
        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.False(lifetime.Observe(hasWork: false));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(lifetime.Observe(hasWork: false));
    }

    [Fact]
    public void IdleLifetime_ReleaseEndsTheReuseWindowOnlyWhenTheQueueIsIdle()
    {
        var clock = new ManualClock();
        var lifetime = new Host.OperationBrokerIdleLifetime(TimeSpan.FromSeconds(60), clock);
        // Work always wins: a release never abandons an operation in progress.
        Assert.False(lifetime.Observe(hasWork: true, releaseRequested: true));
        Assert.True(lifetime.Observe(hasWork: false, releaseRequested: true));
        // Withdrawing the release restores the full reuse window.
        Assert.False(lifetime.Observe(hasWork: true, releaseRequested: false));
        Assert.False(lifetime.Observe(hasWork: false, releaseRequested: false));
        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.False(lifetime.Observe(hasWork: false, releaseRequested: false));
        var persistent = new Host.OperationBrokerIdleLifetime(null, clock);
        Assert.False(persistent.Observe(hasWork: false));
        clock.Advance(TimeSpan.FromDays(1));
        Assert.False(persistent.Observe(hasWork: false));
        Assert.True(persistent.Observe(hasWork: false, releaseRequested: true));
    }

    [Fact]
    public void IdleLifetime_PreservesImmediateAndPersistentModes()
    {
        var clock = new ManualClock();
        Assert.True(new Host.OperationBrokerIdleLifetime(TimeSpan.Zero, clock).Observe(hasWork: false));
        var persistent = new Host.OperationBrokerIdleLifetime(null, clock);
        Assert.False(persistent.Observe(hasWork: false));
        clock.Advance(TimeSpan.FromDays(1));
        Assert.False(persistent.Observe(hasWork: false));
    }

    [Fact]
    public async Task PublishedRequestWakesOnlyItsReadyQueueAndCanWithdrawReadiness()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.BrokerWake.Tests.").FullName;
        string? previous = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        try
        {
            string first = Directory.CreateDirectory(Path.Combine(root, "first")).FullName;
            string second = Directory.CreateDirectory(Path.Combine(root, "second")).FullName;
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, first);
            var request = new FileOperationRequest { Id = Guid.NewGuid() };
            var arrived = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var wakeup = new OperationBrokerWakeup(() =>
                arrived.TrySetResult(File.Exists(Path.Combine(first, request.Id.ToString("N") + ".request.json"))));
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, second);
            Assert.False(OperationBrokerWakeup.TryNotify());
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, first);
            FileOperationStore.WriteRequest(request);
            Assert.True(await arrived.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            wakeup.StopAccepting();
            Assert.False(OperationBrokerWakeup.TryNotify());
            wakeup.StartAccepting();
            Assert.True(OperationBrokerWakeup.TryNotify());
            wakeup.Dispose();
            Assert.False(OperationBrokerWakeup.TryNotify());
        }
        finally
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previous);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public Task RequestArrivingDuringAReadIsNotLostByJoiningTheActivePoll() =>
        PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            string root = Directory.CreateTempSubdirectory("MultiExplorer.BrokerWakeRace.Tests.").FullName;
            string? previous = Environment.GetEnvironmentVariable(Host.FileOperationStore.DirectoryOverrideEnvironmentVariable);
            try
            {
                Environment.SetEnvironmentVariable(Host.FileOperationStore.DirectoryOverrideEnvironmentVariable, root);
                var first = new Host.FileOperationRequest { Id = Guid.NewGuid(), CreatedUtc = DateTime.UtcNow };
                Host.FileOperationStore.WriteRequest(first);
                Host.FileOperationStore.WriteState(new() { Id = first.Id, Status = Host.FileOperationStatus.Completed });
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var release = new ManualResetEventSlim();
                Host.FileOperationState? ReadState(string path)
                {
                    entered.TrySetResult();
                    if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Read was not released.");
                    return Host.FileOperationStore.TryReadState(path);
                }
                using var broker = new Host.OperationBrokerContext(false,
                    new Host.OperationBrokerPoller(readState: ReadState));
                Task polling = broker.RefreshAsync();
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                var second = new Host.FileOperationRequest { Id = Guid.NewGuid(), CreatedUtc = DateTime.UtcNow };
                // Expired requests are acknowledged as failures without file work
                // or an interactive error prompt, making discovery observable.
                second.CreatedUtc = DateTime.UtcNow.AddMinutes(-1);
                try
                {
                    Host.FileOperationStore.WriteRequest(second);
                    FieldInfo pending = typeof(Host.OperationBrokerContext).GetField("_refreshAgain",
                        BindingFlags.Instance | BindingFlags.NonPublic)!;
                    using var wakeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    while (pending.GetValue(broker) is not true) await Task.Delay(5, wakeTimeout.Token);
                }
                finally { release.Set(); }
                await polling.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(Host.FileOperationStatus.Failed,
                    Host.FileOperationStore.TryReadState(Host.FileOperationStore.StatePath(second.Id))!.Status);
            }
            finally
            {
                Environment.SetEnvironmentVariable(Host.FileOperationStore.DirectoryOverrideEnvironmentVariable, previous);
                Directory.Delete(root, recursive: true);
            }
        });

    [Fact]
    public async Task ReuseProcess_AcceptsAnotherJobWithoutRelaunchAndExitsAfterIdleAsync()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.BrokerReuse.Process.").FullName;
        string? previous = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        Process? broker = null;
        try
        {
            string queue = Directory.CreateDirectory(Path.Combine(root, "queue")).FullName;
            string destination = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, queue);
            async Task<FileOperationRequest> SubmitAsync(string name)
            {
                string path = Path.Combine(root, name);
                await File.WriteAllTextAsync(path, "reuse test " + name);
                var request = new FileOperationRequest { Id = Guid.NewGuid(), Kind = FileOperationKind.Copy,
                    Sources = [path], Destination = destination, UseFastLocalCopy = true, CreatedUtc = DateTime.UtcNow };
                FileOperationStore.WriteRequest(request);
                return request;
            }
            async Task WaitAsync(FileOperationRequest request)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                FileOperationState? state;
                do
                {
                    state = FileOperationStore.TryReadState(FileOperationStore.StatePath(request.Id));
                    if (state?.IsTerminal != true) await Task.Delay(10, timeout.Token);
                } while (state?.IsTerminal != true);
                Assert.Equal(FileOperationStatus.Completed, state.Status);
                Assert.Equal(broker!.Id, state.HostProcessId);
                string name = Path.GetFileName(request.Sources[0]);
                Assert.Equal("reuse test " + name, await File.ReadAllTextAsync(Path.Combine(destination, name)));
            }
            FileOperationRequest first = await SubmitAsync("first.txt");
            var start = new ProcessStartInfo(OperationHostTestPaths.Executable)
            { UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "--broker", "--reuse" } };
            start.Environment[FileOperationStore.DirectoryOverrideEnvironmentVariable] = queue;
            broker = Process.Start(start);
            Assert.NotNull(broker);
            await WaitAsync(first);
            await Task.Delay(300);
            Assert.False(broker.HasExited);
            FileOperationRequest second = await SubmitAsync("second.txt");
            await WaitAsync(second);
            Assert.False(broker.HasExited);
            using var idleTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(70));
            var idle = Stopwatch.StartNew();
            await broker.WaitForExitAsync(idleTimeout.Token);
            Assert.Equal(0, broker.ExitCode);
            Assert.True(idle.Elapsed >= TimeSpan.FromSeconds(58), "The reuse window ended before sixty idle seconds.");
        }
        finally
        {
            if (broker is { HasExited: false })
            {
                broker.Kill(entireProcessTree: true);
                await broker.WaitForExitAsync();
            }
            broker?.Dispose();
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previous);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ExitingInstanceWithdrawsItsReservationBeforeHandingOverOwnership()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.BrokerHandover.Order.").FullName;
        string? previous = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, root);
            FileOperationStore.CancelBrokerRelease();
            bool withdrawnBeforeHandover = false;

            // The callback stands in for releasing the single-instance mutex:
            // whatever it observes is what the next instance would observe.
            Program.ReleaseMainWindowOwnership(
                () => withdrawnBeforeHandover = FileOperationStore.IsBrokerReleaseRequested());

            Assert.True(withdrawnBeforeHandover,
                "Another instance could take ownership before the reservation was withdrawn.");
            Assert.True(FileOperationStore.IsBrokerReleaseRequested());
        }
        finally
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previous);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ReleaseMarkerIsReportedByThePollAndWithdrawnByANewRequest()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.BrokerReleaseMarker.").FullName;
        string? previous = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, root);
            var poller = new Host.OperationBrokerPoller();
            Assert.False(FileOperationStore.IsBrokerReleaseRequested());
            Assert.False(poller.Read(new HashSet<Guid>(), default).ReleaseRequested);

            FileOperationStore.RequestBrokerRelease();
            Assert.True(FileOperationStore.IsBrokerReleaseRequested());
            Assert.True(poller.Read(new HashSet<Guid>(), default).ReleaseRequested);

            // A newly published operation keeps the host resident even when an
            // earlier session left its release behind.
            FileOperationStore.WriteRequest(new() { Id = Guid.NewGuid(), CreatedUtc = DateTime.UtcNow });
            Assert.False(FileOperationStore.IsBrokerReleaseRequested());
            Host.OperationBrokerSnapshot pending = poller.Read(new HashSet<Guid>(), default);
            Assert.False(pending.ReleaseRequested);
            Assert.True(pending.HasPendingRequests);

            FileOperationStore.RequestBrokerRelease();
            FileOperationStore.CancelBrokerRelease();
            Assert.False(FileOperationStore.IsBrokerReleaseRequested());
        }
        finally
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previous);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ReleasedBrokerExitsWithoutWaitingForTheReuseWindowAsync()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.BrokerRelease.Process.").FullName;
        string? previous = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        Process? broker = null;
        try
        {
            string queue = Directory.CreateDirectory(Path.Combine(root, "queue")).FullName;
            string destination = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, queue);
            string source = Path.Combine(root, "released.txt");
            await File.WriteAllTextAsync(source, "release test");
            var request = new FileOperationRequest { Id = Guid.NewGuid(), Kind = FileOperationKind.Copy,
                Sources = [source], Destination = destination, UseFastLocalCopy = true, CreatedUtc = DateTime.UtcNow };
            FileOperationStore.WriteRequest(request);
            var start = new ProcessStartInfo(OperationHostTestPaths.Executable)
            { UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "--broker", "--reuse" } };
            start.Environment[FileOperationStore.DirectoryOverrideEnvironmentVariable] = queue;
            broker = Process.Start(start);
            Assert.NotNull(broker);
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
            {
                FileOperationState? state;
                do
                {
                    state = FileOperationStore.TryReadState(FileOperationStore.StatePath(request.Id));
                    if (state?.IsTerminal != true) await Task.Delay(10, timeout.Token);
                } while (state?.IsTerminal != true);
                Assert.Equal(FileOperationStatus.Completed, state.Status);
            }
            await Task.Delay(300);
            Assert.False(broker.HasExited, "The reuse window ended before the application exited.");

            // The application exiting withdraws its reservation; the idle host
            // must not hold the remainder of its sixty-second reuse window.
            var released = Stopwatch.StartNew();
            FileOperationStore.RequestBrokerRelease();
            using (var exitTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
                await broker.WaitForExitAsync(exitTimeout.Token);
            Assert.Equal(0, broker.ExitCode);
            Assert.True(released.Elapsed < TimeSpan.FromSeconds(15),
                $"The released host took {released.Elapsed} to exit.");
            Assert.False(File.Exists(FileOperationStore.BrokerReleasePath));
        }
        finally
        {
            if (broker is { HasExited: false })
            {
                broker.Kill(entireProcessTree: true);
                await broker.WaitForExitAsync();
            }
            broker?.Dispose();
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previous);
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewLauncherHandlesIdleExitOrCrashedBrokerAsync(bool crash)
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.BrokerHandover.Tests.").FullName;
        string? previous = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        var helpers = new List<Process>();
        try
        {
            string queue = Directory.CreateDirectory(Path.Combine(root, "queue")).FullName;
            string target = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, queue);
            async Task<FileOperationRequest> SubmitAsync(string name)
            {
                string source = Path.Combine(root, name);
                await File.WriteAllTextAsync(source, name);
                var request = new FileOperationRequest { Id = Guid.NewGuid(), Kind = FileOperationKind.Copy,
                    Sources = [source], Destination = target, UseFastLocalCopy = true, CreatedUtc = DateTime.UtcNow };
                FileOperationStore.WriteRequest(request);
                return request;
            }
            Process Launch(string mode)
            {
                var info = new ProcessStartInfo(OperationHostTestPaths.Executable)
                { UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "--broker", mode } };
                info.Environment[FileOperationStore.DirectoryOverrideEnvironmentVariable] = queue;
                Process process = Process.Start(info) ?? throw new InvalidOperationException("Helper did not start.");
                helpers.Add(process);
                return process;
            }
            async Task WaitAsync(FileOperationRequest request)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                FileOperationState? state;
                do
                {
                    state = FileOperationStore.TryReadState(FileOperationStore.StatePath(request.Id));
                    if (state?.IsTerminal != true) await Task.Delay(5, timeout.Token);
                } while (state?.IsTerminal != true);
                Assert.Equal(FileOperationStatus.Completed, state.Status);
            }
            FileOperationRequest first = await SubmitAsync("first.txt");
            Process initial = Launch(crash ? "--reuse" : "--exit-when-idle");
            await WaitAsync(first);
            if (crash)
            {
                initial.Kill(entireProcessTree: true);
                await initial.WaitForExitAsync();
            }
            // Submit while the first broker may be deciding whether to exit.
            FileOperationRequest second = await SubmitAsync("second.txt");
            Launch("--exit-when-idle");
            await WaitAsync(second);
            Assert.Equal("first.txt", await File.ReadAllTextAsync(Path.Combine(target, "first.txt")));
            Assert.Equal("second.txt", await File.ReadAllTextAsync(Path.Combine(target, "second.txt")));
        }
        finally
        {
            foreach (Process helper in helpers)
            {
                if (!helper.HasExited)
                {
                    helper.Kill(entireProcessTree: true);
                    await helper.WaitForExitAsync();
                }
                helper.Dispose();
            }
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previous);
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        internal void Advance(TimeSpan duration) => _timestamp += duration.Ticks;
    }
}
