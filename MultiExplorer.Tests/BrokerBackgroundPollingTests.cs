extern alias OperationHost;
using Host = OperationHost::MultiExplorer;

namespace MultiExplorer.Tests;

[Collection("OperationManager")]
public sealed class BrokerBackgroundPollingTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("MultiExplorer.BrokerPolling.").FullName;
    private readonly string? _previous = Environment.GetEnvironmentVariable(Host.FileOperationStore.DirectoryOverrideEnvironmentVariable);

    public BrokerBackgroundPollingTests() => Environment.SetEnvironmentVariable(
        Host.FileOperationStore.DirectoryOverrideEnvironmentVariable, _root);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SlowQueueReadsDoNotBlockUiAndJoinOnePoll(bool disposeDuringRead)
    {
        Host.FileOperationRequest request = Request();
        Host.FileOperationStore.WriteRequest(request);
        Host.FileOperationStore.WriteState(new() { Id = request.Id, Status = Host.FileOperationStatus.Completed });
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            int uiThread = Environment.CurrentManagedThreadId, readerThread = 0, reads = 0;
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release = new ManualResetEventSlim();
            Host.FileOperationRequest Read(string path)
            {
                readerThread = Environment.CurrentManagedThreadId;
                Interlocked.Increment(ref reads);
                entered.TrySetResult();
                if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Reader was not released.");
                return Host.FileOperationStore.ReadRequest(path);
            }
            using var broker = new Host.OperationBrokerContext(false, new Host.OperationBrokerPoller(Read));
            Task refresh = broker.RefreshAsync();
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.NotEqual(uiThread, readerThread);
                for (int index = 0; index < 20; index++) Assert.Same(refresh, broker.RefreshAsync());
                var pulse = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                owner.BeginInvoke((Action)(() => pulse.TrySetResult(Environment.CurrentManagedThreadId)));
                Assert.Equal(uiThread, await pulse.Task.WaitAsync(TimeSpan.FromSeconds(5)));
                if (disposeDuringRead) broker.Dispose();
            }
            finally { release.Set(); }
            if (disposeDuringRead)
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => refresh.WaitAsync(TimeSpan.FromSeconds(5)));
            else await refresh.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, reads);
        });
    }

    [Fact]
    public Task CompletionDuringStateReadWaitsForAFinalStatePoll() => PanelInitialLoadingTests.RunOnStaAsync(async owner =>
    {
        Host.FileOperationRequest request = Request();
        Host.FileOperationStore.WriteRequest(request);
        Host.FileOperationStore.WriteState(new() { Id = request.Id, Status = Host.FileOperationStatus.Running });
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var workerFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        int reads = 0;
        Host.FileOperationState? ReadState(string path)
        {
            Host.FileOperationState? state = Host.FileOperationStore.TryReadState(path);
            if (Interlocked.Increment(ref reads) == 1)
            {
                entered.TrySetResult();
                if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("State reader was not released.");
            }
            return state;
        }
        using var broker = new Host.OperationBrokerContext(false, new Host.OperationBrokerPoller(readState: ReadState));
        const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        ((System.Windows.Forms.Timer)typeof(Host.OperationBrokerContext).GetField("_refreshTimer", fields)!.GetValue(broker)!).Stop();
        var active = (System.Collections.IDictionary)typeof(Host.OperationBrokerContext)
            .GetField("_activeOperations", fields)!.GetValue(broker)!;
        Type workerType = typeof(Host.OperationBrokerContext).GetNestedType("OperationWorker", System.Reflection.BindingFlags.NonPublic)!;
        active.Add(request.Id, Activator.CreateInstance(workerType, request, workerFinished.Task, System.Diagnostics.Stopwatch.GetTimestamp())!);
        Task refresh = broker.RefreshAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Host.FileOperationStore.WriteState(new() { Id = request.Id, Status = Host.FileOperationStatus.Completed });
            workerFinished.SetResult();
        }
        finally { release.Set(); }
        await refresh.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(active);
        await broker.RefreshAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(active);
        Assert.Equal(Host.FileOperationStatus.Completed,
            Host.FileOperationStore.TryReadState(Host.FileOperationStore.StatePath(request.Id))!.Status);
    });

    [Fact]
    public void ActiveRequestsAreNotDeserializedAgain()
    {
        Host.FileOperationRequest request = Request();
        Host.FileOperationStore.WriteRequest(request);
        Host.FileOperationStore.WriteState(new() { Id = request.Id, Status = Host.FileOperationStatus.Running });
        var poller = new Host.OperationBrokerPoller(_ => throw new InvalidOperationException("Active request was reopened."));
        Host.OperationBrokerSnapshot result = poller.Read(new HashSet<Guid> { request.Id }, default);
        Assert.Empty(result.NewRequests);
        Assert.Equal(Host.FileOperationStatus.Running, result.States[request.Id]!.Status);
        Assert.True(result.HasPendingRequests);
    }

    [Fact]
    public void CancellationBeforeAcknowledgementDoesNotLoseTheRequest()
    {
        Host.FileOperationRequest request = Request();
        Host.FileOperationStore.WriteRequest(request);
        using var cancellation = new CancellationTokenSource();
        var poller = new Host.OperationBrokerPoller(path =>
        {
            Host.FileOperationRequest value = Host.FileOperationStore.ReadRequest(path);
            cancellation.Cancel();
            return value;
        });
        Assert.ThrowsAny<OperationCanceledException>(() => poller.Read(new HashSet<Guid>(), cancellation.Token));
        Assert.True(File.Exists(Host.FileOperationStore.RequestPath(request.Id)));
        Assert.False(File.Exists(Host.FileOperationStore.StatePath(request.Id)));
    }

    private Host.FileOperationRequest Request() => new()
    {
        Id = Guid.NewGuid(), Kind = Host.FileOperationKind.Copy,
        Sources = [Path.Combine(_root, "source.txt")], Destination = _root, CreatedUtc = DateTime.UtcNow,
    };

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(Host.FileOperationStore.DirectoryOverrideEnvironmentVariable, _previous);
        Directory.Delete(_root, recursive: true);
    }
}
