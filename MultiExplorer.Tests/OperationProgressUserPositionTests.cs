extern alias OperationHost;
using System.Drawing;
using System.Windows.Forms;
using Host = OperationHost::MultiExplorer;

namespace MultiExplorer.Tests;

[Collection("OperationManager")]
public sealed class OperationProgressUserPositionTests
{
    private const uint WmEnterSizeMove = 0x0231;
    private const uint WmExitSizeMove = 0x0232;

    [Fact]
    public Task MovedProgressWindow_KeepsPositionWhenOperationsAreAddedAndCompletedAsync() => OnStaAsync(() =>
    {
        using var progress = new Host.OperationProgressForm();
        _ = progress.Handle;
        Host.OperationWindowPlacement placement = CreatePlacement();
        Host.FileOperationState first = CreateState();
        progress.UpdateOperations([first], placement);
        Point original = progress.Location;

        Point moved = MoveLikeUser(progress, new Size(-120, -80));
        Assert.NotEqual(original, moved);

        Host.FileOperationState second = CreateState();
        Host.OperationWindowPlacement secondPlacement = CreatePlacement();
        progress.UpdateOperations([first, second], secondPlacement);
        Assert.Equal(moved, progress.Location);

        // The first operation completes and its row is removed.
        progress.UpdateOperations([second], secondPlacement);
        Assert.Equal(moved, progress.Location);

        // A further copy is started while the window is still showing.
        Host.FileOperationState third = CreateState();
        progress.UpdateOperations([second, third], CreatePlacement());
        Assert.Equal(moved, progress.Location);

        // Every operation finishes, then a new one starts.
        progress.UpdateOperations([], null);
        Assert.False(progress.Visible);
        progress.UpdateOperations([CreateState()], CreatePlacement());
        Assert.Equal(moved, progress.Location);
    });

    [Fact]
    public Task UnmovedProgressWindow_StillCentresOnTheMainWindowAsync() => OnStaAsync(() =>
    {
        using var progress = new Host.OperationProgressForm();
        _ = progress.Handle;
        Host.OperationWindowPlacement placement = CreatePlacement();
        Host.FileOperationState first = CreateState();
        progress.UpdateOperations([first], placement);
        progress.UpdateOperations([first, CreateState()], placement);

        Assert.True(placement.TryCalculateLocation(progress.Width, progress.Height, out int x, out int y));
        Assert.Equal(new Point(x, y), progress.Location);
    });

    private static Point MoveLikeUser(Form form, Size offset)
    {
        NativeMethods.SendMessageI(form.Handle, WmEnterSizeMove, IntPtr.Zero, IntPtr.Zero);
        form.Location += offset;
        NativeMethods.SendMessageI(form.Handle, WmExitSizeMove, IntPtr.Zero, IntPtr.Zero);
        return form.Location;
    }

    private static Host.OperationWindowPlacement CreatePlacement()
    {
        Rectangle workArea = Screen.PrimaryScreen!.WorkingArea;
        return new Host.OperationWindowPlacement
        {
            AnchorLeft = workArea.Left, AnchorTop = workArea.Top,
            AnchorWidth = workArea.Width, AnchorHeight = workArea.Height,
            WorkAreaLeft = workArea.Left, WorkAreaTop = workArea.Top,
            WorkAreaWidth = workArea.Width, WorkAreaHeight = workArea.Height,
        };
    }

    private static Host.FileOperationState CreateState() => new()
    {
        Id = Guid.NewGuid(), Kind = Host.FileOperationKind.Copy,
        Status = Host.FileOperationStatus.Running, Phase = Host.FileOperationPhase.Transferring,
        CreatedUtc = DateTime.UtcNow, TotalItems = 10, ItemCountIsComplete = true,
    };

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
