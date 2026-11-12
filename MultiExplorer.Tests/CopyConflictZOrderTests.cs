extern alias OperationHost;
using System.Drawing;
using System.Windows.Forms;
using Host = OperationHost::MultiExplorer;

namespace MultiExplorer.Tests;

[Collection("OperationManager")]
public sealed class CopyConflictZOrderTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DecisionDialog_StaysAboveProgressDuringRefreshAndFocusChangesAsync(
        bool progressWasVisible, bool perFileReview)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var progress = new Host.OperationProgressForm();
                _ = progress.Handle;
                var state = new Host.FileOperationState
                {
                    Id = Guid.NewGuid(), Status = Host.FileOperationStatus.Running,
                    Phase = Host.FileOperationPhase.AwaitingDecision, Kind = Host.FileOperationKind.Copy,
                    CreatedUtc = DateTime.UtcNow, Conflicts = 4,
                };
                if (progressWasVisible) progress.UpdateOperations([state], null);
                using Form dialog = perFileReview
                    ? new CopyConflictReviewDialog(CopyConflictReviewTests.MakePlan(4))
                    : new CopyConflictDialog(4);
                using var otherWindow = new Form
                {
                    Text = "Focus change test", AutoScaleDimensions = new SizeF(96, 96),
                    AutoScaleMode = AutoScaleMode.Dpi, StartPosition = FormStartPosition.Manual,
                    Location = new Point(1000, 40), ShowInTaskbar = false,
                };
                Exception? failure = null;
                int refreshes = 0;
                using var timer = new System.Windows.Forms.Timer { Interval = 100 };
                timer.Tick += (_, _) =>
                {
                    if (!dialog.Visible) return;
                    try
                    {
                        refreshes++;
                        if (refreshes == 2)
                        {
                            otherWindow.Show();
                            otherWindow.Activate();
                        }
                        // Include a second operation to exercise progress resizing
                        // as well as the normal periodic refresh.
                        progress.UpdateOperations([state, new Host.FileOperationState
                        {
                            Id = new Guid("236567a2-b928-4410-a376-b7df026aa6a8"),
                            Status = Host.FileOperationStatus.Running,
                            Phase = Host.FileOperationPhase.Transferring,
                        }], null);
                        Assert.Same(progress, dialog.Owner);
                        Assert.True(dialog.TopMost);
                        Assert.Equal(progressWasVisible, progress.Visible);
                        if (progress.Visible) AssertAbove(dialog.Handle, progress.Handle);
                    }
                    catch (Exception ex) { failure = ex; }
                    if (failure is not null || refreshes >= 4)
                    {
                        timer.Stop();
                        dialog.DialogResult = DialogResult.Cancel;
                        dialog.Close();
                    }
                };
                timer.Start();
                Assert.Throws<OperationCanceledException>(() => Host.FileOperationRunner.ShowDecisionDialog(
                    dialog, new Host.FileOperationRequest(), progress, default));
                if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
                Assert.Equal(4, refreshes);
                state.Phase = Host.FileOperationPhase.Transferring;
                progress.UpdateOperations([state], null);
                Assert.True(progress.Visible);
                Assert.True(progress.TopMost);
                completion.SetResult();
            }
            catch (Exception ex) { completion.SetException(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task;
    }

    private static void AssertAbove(IntPtr dialog, IntPtr progress)
    {
        var seen = new HashSet<IntPtr>();
        IntPtr above = NativeMethods.GetWindow(progress, 3); // GW_HWNDPREV
        while (above != IntPtr.Zero && seen.Add(above))
        {
            if (above == dialog) return;
            above = NativeMethods.GetWindow(above, 3);
        }
        Assert.Fail("The progress window was raised above its decision dialog.");
    }
}
