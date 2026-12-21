extern alias OperationHost;
using System.Reflection;
using Host = OperationHost::MultiExplorer;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class OperationRateAccuracyTests
{
    [Fact]
    public Task WorkerTimestampsAvoidShortIntervalsCausedByDelayedPollingAsync() => OnStaAsync(() =>
    {
        long now = 1_000;
        using var row = new Host.OperationProgressRow(Guid.NewGuid(), () => now);
        Host.FileOperationState state = CreateCopyState(now);
        row.UpdateState(state);
        now = 1_500;
        row.UpdateState(state); // Same worker snapshot, read again later.
        now = 2_300;
        state.ProgressTimestampMilliseconds = 2_000;
        state.BytesCompleted = 1_000;
        row.UpdateState(state);

        Assert.Equal(1_000 / 1.3, Get<double>(Graph(row), "_targetValue"), precision: 8);
    });

    [Fact]
    public Task RemainingTimeUsesMeasuredRateBeforeAnimationCatchesUpAsync() => OnStaAsync(() =>
    {
        long now = 1_000;
        using var row = new Host.OperationProgressRow(Guid.NewGuid(), () => now);
        Host.FileOperationState state = CreateCopyState(now);
        row.UpdateState(state);
        now = state.ProgressTimestampMilliseconds = 3_000;
        state.BytesCompleted = 2_000;
        row.UpdateState(state);

        Assert.Equal(0, Graph(row).DisplayedRate);
        Assert.Equal(1_000, Get<double>(Graph(row), "_targetValue"));
        Assert.Equal("Time remaining: About 18 seconds", Get<Label>(row, "_timeRemaining").Text);
    });

    [Fact]
    public Task RemainingTimeSmoothsAShortBurstOverALongerWindowAsync() => OnStaAsync(() =>
    {
        long now = 1_000;
        using var row = new Host.OperationProgressRow(Guid.NewGuid(), () => now);
        Host.FileOperationState state = CreateCopyState(now);
        state.TotalBytes = 100_000;
        row.UpdateState(state);

        // Steady progress for four seconds followed by a one-second burst.
        // A short rate window would report "About 7 seconds" here because it
        // only sees the burst, while the longer remaining-time window keeps
        // the estimate stable.
        long[] timestamps = [2_000, 3_000, 4_000, 5_000, 6_000];
        ulong[] completed = [1_000, 2_000, 3_000, 4_000, 25_000];
        for (int index = 0; index < timestamps.Length; index++)
        {
            now = state.ProgressTimestampMilliseconds = timestamps[index];
            state.BytesCompleted = completed[index];
            row.UpdateState(state);
        }

        Assert.Equal("Time remaining: About 15 seconds",
            Get<Label>(row, "_timeRemaining").Text);
    });

    [Fact]
    public Task UnchangedSnapshotEventuallyShowsZeroSpeedAndNoCountdownAsync() => OnStaAsync(() =>
    {
        long now = 1_000;
        using var row = new Host.OperationProgressRow(Guid.NewGuid(), () => now);
        Host.FileOperationState state = CreateCopyState(now);
        row.UpdateState(state);
        now = state.ProgressTimestampMilliseconds = 2_000;
        state.BytesCompleted = 1_000;
        row.UpdateState(state);
        now = 4_001;
        row.UpdateState(state);

        Assert.Equal(0, Get<double>(Graph(row), "_targetValue"));
        Assert.Equal("Time remaining: Calculating…", Get<Label>(row, "_timeRemaining").Text);
    });

    [Fact]
    public Task RevisedShellWorkDoesNotAppearAsATransferBurstAsync() => OnStaAsync(() =>
    {
        long now = 1_000;
        using var row = new Host.OperationProgressRow(Guid.NewGuid(), () => now);
        Host.FileOperationState state = CreateCopyState(now);
        state.ByteProgressIsEstimated = true;
        state.TotalWork = 20_000;
        row.UpdateState(state);
        now = state.ProgressTimestampMilliseconds = 2_000;
        state.BytesCompleted = 1_000;
        row.UpdateState(state);
        Assert.Equal(1_000, Get<double>(Graph(row), "_targetValue"));

        now = state.ProgressTimestampMilliseconds = 3_000;
        state.TotalWork = 40_000;
        state.BytesCompleted = 8_000;
        row.UpdateState(state);
        Assert.Equal("Speed: Calculating…", Get<string>(Graph(row), "_rateText"));
        Assert.Equal("Time remaining: Calculating…", Get<Label>(row, "_timeRemaining").Text);
    });

    [Fact]
    public Task PausingDoesNotReduceTheRateAfterResumingAsync() => OnStaAsync(() =>
    {
        long now = 1_000;
        using var row = new Host.OperationProgressRow(Guid.NewGuid(), () => now);
        Host.FileOperationState state = CreateCopyState(now);
        row.UpdateState(state);
        now = state.ProgressTimestampMilliseconds = 2_000;
        state.BytesCompleted = 1_000;
        row.UpdateState(state);
        now = state.ProgressTimestampMilliseconds = 2_500;
        state.Status = Host.FileOperationStatus.Paused;
        row.UpdateState(state);
        now = state.ProgressTimestampMilliseconds = 102_000;
        state.Status = Host.FileOperationStatus.Running;
        row.UpdateState(state);
        now = state.ProgressTimestampMilliseconds = 103_000;
        state.BytesCompleted = 2_000;
        row.UpdateState(state);

        Assert.Equal(1_000, Get<double>(Graph(row), "_targetValue"));
        Assert.Equal("Time remaining: About 18 seconds", Get<Label>(row, "_timeRemaining").Text);
    });

    [Theory]
    [InlineData(1F)]
    [InlineData(1.5F)]
    [InlineData(2F)]
    [InlineData(2.5F)]
    public Task EstimatedByteProgressIsLabelledAndFitsAtSupportedScalesAsync(float scale) => OnStaAsync(() =>
    {
        long now = 1_000;
        using var row = new Host.OperationProgressRow(Guid.NewGuid(), () => now) { Width = 674 };
        row.Scale(new SizeF(scale, scale));
        Host.FileOperationState state = CreateCopyState(now);
        state.ByteProgressIsEstimated = true;
        row.UpdateState(state);
        now = state.ProgressTimestampMilliseconds = 2_000;
        state.BytesCompleted = 1_000;
        row.UpdateState(state);

        Host.OperationPerformanceGraph graph = Graph(row);
        string caption = Get<string>(graph, "_rateText");
        Assert.StartsWith("Speed: About ", caption);
        Assert.Contains("(about ", Get<Label>(row, "_itemsRemaining").Text);
        Assert.True(TextRenderer.MeasureText(caption, graph.Font).Width <= graph.Width);
        using var bitmap = new Bitmap(row.Width, row.Height);
        row.DrawToBitmap(bitmap, row.ClientRectangle);

        state.ByteProgressIsEstimated = false;
        row.UpdateState(state);
        now = state.ProgressTimestampMilliseconds = 3_000;
        state.BytesCompleted = 2_000;
        row.UpdateState(state);
        Assert.StartsWith("Speed: ", Get<string>(graph, "_rateText"));
        Assert.DoesNotContain("About", Get<string>(graph, "_rateText"));
        Assert.DoesNotContain("(about ", Get<Label>(row, "_itemsRemaining").Text);
    });

    private static Host.FileOperationState CreateCopyState(long timestamp) => new()
    {
        Kind = Host.FileOperationKind.Copy, Status = Host.FileOperationStatus.Running,
        Phase = Host.FileOperationPhase.Transferring, TotalBytes = 20_000,
        TotalItems = 1, ItemCountIsComplete = true, ByteProgressIsEstimated = false,
        ProgressTimestampMilliseconds = timestamp,
    };

    private static Host.OperationPerformanceGraph Graph(Host.OperationProgressRow row) =>
        row.Controls.OfType<Host.OperationPerformanceGraph>().Single();

    private static T Get<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;

    private static Task OnStaAsync(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completion.SetResult(); }
            catch (Exception ex) { completion.SetException(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }
}
