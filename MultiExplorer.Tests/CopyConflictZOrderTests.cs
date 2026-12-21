extern alias OperationHost;
using System.Drawing;
using System.Windows.Forms;
using Host = OperationHost::MultiExplorer;

namespace MultiExplorer.Tests;

[Collection("OperationManager")]
public sealed class CopyConflictZOrderTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public Task ReplacementPromptStaysAboveMainWindowOnAnotherUiThread(int progressState, bool perFileReview) =>
        PanelInitialLoadingTests.RunOnStaAsync(async main =>
        {
            IntPtr mainWindow = main.Handle;
            await PanelInitialLoadingTests.RunOnStaAsync(dispatcher =>
            {
                using var progress = new Host.OperationProgressForm { Location = new(-30000, -30000) };
                var placement = new Host.OperationWindowPlacement
                {
                    OwnerWindowHandle = mainWindow.ToInt64(), OwnerProcessId = Environment.ProcessId,
                };
                var state = new Host.FileOperationState
                {
                    Id = Guid.NewGuid(), Status = Host.FileOperationStatus.Running,
                    Kind = Host.FileOperationKind.Copy, Phase = Host.FileOperationPhase.AwaitingDecision,
                    CreatedUtc = DateTime.UtcNow, Conflicts = 4,
                };
                if (progressState > 0) progress.UpdateOperations([state], placement);
                if (progressState == 2) progress.WindowState = FormWindowState.Minimized;
                using Form dialog = perFileReview
                    ? new CopyConflictReviewDialog(CopyConflictReviewTests.MakePlan(4))
                    : new CopyConflictDialog(4);
                using var unrelated = new Form
                {
                    Location = new(-30000, -30000), StartPosition = FormStartPosition.Manual,
                    ShowInTaskbar = false,
                };
                Exception? failure = null;
                int refreshes = 0;
                using var timer = new System.Windows.Forms.Timer { Interval = 175 };
                timer.Tick += (_, _) =>
                {
                    if (!dialog.Visible) return;
                    try
                    {
                        refreshes++;
                        progress.UpdateOperations([state], placement);
                        Assert.Same(progress, dialog.Owner);
                        Assert.False(dialog.TopMost);
                        if (refreshes == 2)
                        {
                            // A main window on another STA remains usable while
                            // the operation host is waiting for a decision.
                            Assert.True(IsWindowEnabled(mainWindow));
                            Raise(mainWindow);
                        }
                        else
                        {
                            AssertAbove(dialog.Handle, mainWindow);
                            if (refreshes == 3)
                            {
                                unrelated.Show();
                                Raise(unrelated.Handle);
                            }
                            if (refreshes >= 4) AssertAbove(unrelated.Handle, dialog.Handle);
                        }
                    }
                    catch (Exception ex) { failure = ex; }
                    if (failure is not null || refreshes >= 5)
                    {
                        timer.Stop();
                        dialog.DialogResult = DialogResult.Cancel;
                        dialog.Close();
                    }
                };
                timer.Start();
                Assert.Throws<OperationCanceledException>(() => Host.FileOperationRunner.ShowDecisionDialog(
                    dialog, new Host.FileOperationRequest { WindowPlacement = placement }, progress, default));
                if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
                Assert.Equal(5, refreshes);
                progress.UpdateOperations([], null);
                return Task.CompletedTask;
            });
        });

    private static void Raise(IntPtr window) =>
        Assert.True(SetWindowPos(window, IntPtr.Zero, 0, 0, 0, 0, 0x0013));

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter,
        int x, int y, int width, int height, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(IntPtr window);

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
                        Assert.False(dialog.TopMost);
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
                Assert.False(progress.TopMost);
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
