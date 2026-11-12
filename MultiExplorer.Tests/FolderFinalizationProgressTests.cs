extern alias OperationHost;
using System.Reflection;
using Host = OperationHost::MultiExplorer;

namespace MultiExplorer.Tests;

public sealed class FolderFinalizationProgressTests
{
    [Theory]
    [InlineData(1f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    [InlineData(2.5f)]
    public Task FinishingFolders_ShowsRemainingFoldersAndFolderRateAtSupportedScalesAsync(float scale) => OnStaAsync(() =>
    {
        using var row = new Host.OperationProgressRow(Guid.NewGuid()) { Width = 674 };
        row.Scale(new SizeF(scale, scale));
        var state = new Host.FileOperationState
        {
            Kind = Host.FileOperationKind.Copy, Status = Host.FileOperationStatus.Running,
            UsedFastCopy = true, Phase = Host.FileOperationPhase.Transferring,
            ItemCountIsComplete = true, TotalItems = 10, CompletedItems = 6,
            TotalBytes = 1_000_000, BytesCompleted = 1_000_000,
            TotalWork = 1_000_010, WorkCompleted = 1_000_006,
            SourceDisplayName = "Source", DestinationDisplayName = "Destination",
        };
        row.UpdateState(state);
        Assert.Equal("Bytes", Get<object>(row, "_measurementKind").ToString());
        var graph = row.Controls.OfType<Host.OperationPerformanceGraph>().Single();
        Get<Host.OperationGraphHistory>(graph, "_history").Add(1_000_000, 33);
        state.Phase = Host.FileOperationPhase.Finalizing;
        row.UpdateState(state);

        Label percentage = Get<Label>(row, "_percentage");
        Assert.Equal("Finishing folders…", percentage.Text);
        Assert.True(percentage.Width >= TextRenderer.MeasureText(percentage.Text, percentage.Font).Width);
        Assert.Equal("Folders remaining: 4", Get<Label>(row, "_itemsRemaining").Text);
        Assert.Equal("Items", Get<object>(row, "_measurementKind").ToString());
        Assert.True(Get<Host.OperationGraphHistory>(graph, "_history").IsEmpty);
        Assert.True(Get<Control>(row, "_pause").Enabled);
        Assert.True(Get<Control>(row, "_cancel").Enabled);
        Assert.False(Get<Control>(row, "_preparationProgress").Visible);

        var average = Get<Host.OperationRateAverage>(row, "_rateAverage");
        average.Reset();
        average.AddSample(Environment.TickCount64 - 1_000, state.CompletedItems);
        state.CompletedItems = 8;
        state.WorkCompleted = 1_000_008;
        row.UpdateState(state);
        Assert.Equal("Folders remaining: 2", Get<Label>(row, "_itemsRemaining").Text);
        Assert.EndsWith("folders/s", Get<string>(graph, "_rateText"));
        Assert.DoesNotContain("B/s", Get<string>(graph, "_rateText"));
        using (var form = new Host.OperationProgressForm())
        {
            form.UpdateOperations([state], null);
            Assert.Equal("Finishing folders…", form.Text);
        }
        state.Status = Host.FileOperationStatus.Paused;
        row.UpdateState(state);
        Assert.Equal("Resume operation", Get<Control>(row, "_pause").AccessibleName);
    });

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
