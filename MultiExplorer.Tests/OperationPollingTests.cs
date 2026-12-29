namespace MultiExplorer.Tests;

[Collection("OperationManager")]
public sealed class OperationPollingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SlowStateReadsKeepUiResponsiveAndPublishCompletionOnTheOwnerThread(bool suspendedContext)
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.BackgroundPolling.").FullName;
        string? previous = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, root);
        try
        {
            Guid id = Guid.NewGuid();
            var request = new FileOperationRequest { Id = id, Kind = FileOperationKind.Copy, Sources = ["source.txt"], Destination = root };
            FileOperationStore.WriteRequest(request);
            FileOperationStore.WriteState(new()
            {
                Id = id, Kind = request.Kind, Status = FileOperationStatus.Running,
                HostProcessId = Environment.ProcessId, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
            });
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                int uiThread = Environment.CurrentManagedThreadId;
                int readerThread = 0, active = 0, peak = 0, calls = 0;
                using var release = new ManualResetEventSlim();
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                FileOperationState? Read(string path)
                {
                    calls++;
                    readerThread = Environment.CurrentManagedThreadId;
                    peak = Math.Max(peak, Interlocked.Increment(ref active));
                    try
                    {
                        entered.TrySetResult();
                        if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Test did not release state reader.");
                        return FileOperationStore.TryReadState(path);
                    }
                    finally { Interlocked.Decrement(ref active); }
                }
                var suspended = new SuspendedContext();
                SynchronizationContext? original = SynchronizationContext.Current;
                if (suspendedContext) SynchronizationContext.SetSynchronizationContext(suspended);
                OperationManager manager;
                Task refresh;
                try
                {
                    manager = new OperationManager(() => null, stateReader: Read, eventOwner: owner);
                    refresh = manager.RefreshStatesAsync();
                }
                finally { SynchronizationContext.SetSynchronizationContext(original); }
                using (manager)
                {
                    try
                    {
                        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                        Assert.False(manager.InitialDiscoveryComplete);
                        Assert.NotEqual(uiThread, readerThread);
                        for (int index = 0; index < 20; index++) Assert.Same(refresh, manager.RefreshStatesAsync());
                        var pulse = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                        owner.BeginInvoke((Action)(() => pulse.TrySetResult(Environment.CurrentManagedThreadId)));
                        Assert.Equal(uiThread, await pulse.Task.WaitAsync(TimeSpan.FromSeconds(5)));
                    }
                    finally { release.Set(); }
                    await refresh.WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.True(manager.InitialDiscoveryComplete);
                    Assert.Equal(1, peak);
                    Assert.Equal(1, manager.ActiveCount);
                    int completionThread = 0, idleThread = 0;
                    manager.OperationFinished += (_, state) =>
                    {
                        Assert.Equal(FileOperationStatus.Completed, state.Status);
                        completionThread = Environment.CurrentManagedThreadId;
                    };
                    manager.OperationsBecameIdle += (_, _) => idleThread = Environment.CurrentManagedThreadId;
                    FileOperationStore.WriteState(new() { Id = id, Kind = request.Kind, Status = FileOperationStatus.Completed });
                    await manager.RefreshStatesAsync().WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.Equal(uiThread, completionThread);
                    Assert.Equal(uiThread, idleThread);
                    Assert.Equal(0, manager.ActiveCount);
                    int finalCalls = calls;
                    await manager.RefreshStatesAsync();
                    Assert.Equal(finalCalls, calls);
                    Assert.Equal(0, suspended.Posts);
                }
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previous);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DisposingDuringAReadPreventsLateUiCallbacks()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.PollingDisposal.").FullName;
        string? previous = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, root);
        try
        {
            FileOperationStore.WriteState(new()
            {
                Id = Guid.NewGuid(), Kind = FileOperationKind.Copy, Status = FileOperationStatus.Running,
                HostProcessId = Environment.ProcessId, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
            });
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                using var release = new ManualResetEventSlim();
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var manager = new OperationManager(() => null, stateReader: path =>
                {
                    entered.TrySetResult();
                    if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Test did not release state reader.");
                    return FileOperationStore.TryReadState(path);
                }, eventOwner: owner);
                int callbacks = 0;
                manager.OperationsChanged += (_, _) => callbacks++;
                Task refresh = manager.RefreshStatesAsync();
                try
                {
                    await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    manager.Dispose();
                }
                finally { release.Set(); }
                try { await refresh.WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (OperationCanceledException) { }
                Assert.Equal(0, callbacks);
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previous);
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecycledHostProcessIdDoesNotKeepAnAbandonedOperationActive(bool recycled)
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.PollingHostIdentity.").FullName;
        string? previous = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, root);
        try
        {
            Guid id = Guid.NewGuid();
            // A live host always wrote its status after starting. A status that
            // predates the process holding that id means the id was recycled.
            DateTime updatedUtc = recycled
                ? System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime().AddMinutes(-1)
                : DateTime.UtcNow;
            FileOperationStore.WriteState(new()
            {
                Id = id, Kind = FileOperationKind.Copy, Status = FileOperationStatus.Running,
                HostProcessId = Environment.ProcessId,
                CreatedUtc = updatedUtc, UpdatedUtc = updatedUtc,
            });
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                using var manager = new OperationManager(() => null, eventOwner: owner);
                await manager.RefreshStatesAsync().WaitAsync(TimeSpan.FromSeconds(10));
                FileOperationState? stored = FileOperationStore.TryReadState(FileOperationStore.StatePath(id));
                Assert.NotNull(stored);
                Assert.Equal(recycled ? FileOperationStatus.Failed : FileOperationStatus.Running, stored.Status);
                Assert.Equal(recycled ? 0 : 1, manager.ActiveCount);
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previous);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RemovedRequestsAreNotResurrectedByAReadAlreadyInProgress()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.PollingOwnership.").FullName;
        string? previous = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, root);
        try
        {
            Guid id = Guid.NewGuid();
            FileOperationStore.WriteState(new()
            {
                Id = id, Kind = FileOperationKind.Copy, Status = FileOperationStatus.Running,
                HostProcessId = Environment.ProcessId, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
            });
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                using var release = new ManualResetEventSlim();
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                int reads = 0;
                using var manager = new OperationManager(() => null, stateReader: path =>
                {
                    FileOperationState? state = FileOperationStore.TryReadState(path);
                    if (Interlocked.Increment(ref reads) == 2)
                    {
                        entered.TrySetResult();
                        if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Test did not release state reader.");
                    }
                    return state;
                }, eventOwner: owner);
                Task refresh = manager.RefreshStatesAsync();
                try
                {
                    await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                    var states = (Dictionary<Guid, FileOperationState>)typeof(OperationManager).GetField("_states", fields)!.GetValue(manager)!;
                    object gate = typeof(OperationManager).GetField("_gate", fields)!.GetValue(manager)!;
                    lock (gate) states.Remove(id);
                }
                finally { release.Set(); }
                await refresh.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(0, manager.ActiveCount);
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previous);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task TemporarilyMissingOwnerHandleDefersRatherThanLosesUiPublication()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.PollingHandle.").FullName;
        string? previous = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, root);
        try
        {
            FileOperationStore.WriteState(new()
            {
                Id = Guid.NewGuid(), Kind = FileOperationKind.Copy, Status = FileOperationStatus.Running,
                HostProcessId = Environment.ProcessId, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
            });
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                using var dispatcher = new RecreatedOwner();
                form.Controls.Add(dispatcher);
                _ = dispatcher.Handle;
                using var release = new ManualResetEventSlim();
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var manager = new OperationManager(() => null, stateReader: path =>
                {
                    entered.TrySetResult();
                    if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Test did not release state reader.");
                    return FileOperationStore.TryReadState(path);
                }, eventOwner: dispatcher);
                int uiThread = Environment.CurrentManagedThreadId, publishedThread = 0;
                manager.OperationsChanged += (_, _) => publishedThread = Environment.CurrentManagedThreadId;
                Task refresh = manager.RefreshStatesAsync();
                try
                {
                    await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    dispatcher.DropHandle();
                    Assert.False(dispatcher.IsHandleCreated);
                    release.Set();
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    while (!manager.InitialDiscoveryComplete) await Task.Delay(10, timeout.Token);
                    await Task.Delay(100, timeout.Token);
                    Assert.False(refresh.IsCompleted);
                    Assert.Equal(0, publishedThread);
                    dispatcher.RestoreHandle();
                    await refresh.WaitAsync(timeout.Token);
                    Assert.Equal(uiThread, publishedThread);
                }
                finally { release.Set(); }
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previous);
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class RecreatedOwner : Control
    {
        internal void DropHandle() => DestroyHandle();
        internal void RestoreHandle() => CreateHandle();
    }

    private sealed class SuspendedContext : SynchronizationContext
    {
        internal int Posts;
        public override void Post(SendOrPostCallback callback, object? state) => Interlocked.Increment(ref Posts);
    }
}
