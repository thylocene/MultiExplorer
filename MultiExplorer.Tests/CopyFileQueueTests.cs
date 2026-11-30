extern alias OperationHost;
using Host = OperationHost::MultiExplorer;

namespace MultiExplorer.Tests;

public sealed class CopyFileQueueTests
{
    [Fact]
    public async Task SmallFilesBypassWaitingLargeFilesWithoutExceedingTheLargeLimit()
    {
        var queue = new Host.CopyFileQueue<int>(8, 1);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await queue.WriteAsync(1, true, timeout.Token);
        await queue.WriteAsync(2, true, timeout.Token);
        var active = (await queue.ReadAsync(timeout.Token))!.Value;
        Task<Host.CopyFileQueue<int>.Entry?> waiting = queue.ReadAsync(timeout.Token).AsTask();
        Assert.False(waiting.IsCompleted);
        await queue.WriteAsync(3, false, timeout.Token);
        var small = (await waiting.WaitAsync(timeout.Token))!.Value;
        Assert.Equal(3, small.Item);
        Assert.False(small.Large);
        queue.CompleteItem(small);
        Task<Host.CopyFileQueue<int>.Entry?> secondLarge = queue.ReadAsync(timeout.Token).AsTask();
        Assert.False(secondLarge.IsCompleted);
        queue.CompleteItem(active);
        var next = (await secondLarge.WaitAsync(timeout.Token))!.Value;
        Assert.Equal(2, next.Item);
        queue.Complete();
        queue.CompleteItem(next);
        Assert.Null(await queue.ReadAsync(timeout.Token));
    }

    [Fact]
    public async Task BoundedProducerResumesAfterDequeueAndCancellationReleasesWaitingReadersAndWriters()
    {
        var queue = new Host.CopyFileQueue<int>(1, 1);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await queue.WriteAsync(1, false, cancellation.Token);
        Task write = queue.WriteAsync(2, false, cancellation.Token).AsTask();
        Assert.False(write.IsCompleted);
        var first = (await queue.ReadAsync(cancellation.Token))!.Value;
        Assert.Equal(1, first.Item);
        await write.WaitAsync(cancellation.Token);
        Task blockedWrite = queue.WriteAsync(3, false, cancellation.Token).AsTask();
        Assert.False(blockedWrite.IsCompleted);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => blockedWrite);
        Assert.Equal(2, (await queue.ReadAsync(default))!.Value.Item);
        using var stopReader = new CancellationTokenSource();
        Task read = queue.ReadAsync(stopReader.Token).AsTask();
        stopReader.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
        queue.Complete();
        Assert.Null(await queue.ReadAsync(default));
    }

    [Fact]
    public void LinkedCancellationBypassesTheShellControlFilesAndCachedDeadline()
    {
        using var cancellation = new CancellationTokenSource();
        var control = new Host.ShellFileOperation.OperationControlProbe(Guid.NewGuid(),
            getTimestamp: () => 10, readCancellation: () => false, readPause: () => false,
            cancellationToken: cancellation.Token);
        Assert.False(control.IsCancellationRequested());
        cancellation.Cancel();
        Assert.True(control.IsCancellationRequested());
    }

    [Fact]
    public void MixedCopyShellFlagsDoNotAddAnUndoRecordForOnlyPartOfTheBatch()
    {
        uint flags = Host.ShellFileOperationOptions.CreateFlags(Host.FileOperationKind.Copy, false,
            replaceExistingFiles: true, allowUndo: false);
        Assert.Equal(0U, flags & (0x0040U | 0x20000000U));
        Assert.NotEqual(0U, flags & 0x0010U);
    }
}
