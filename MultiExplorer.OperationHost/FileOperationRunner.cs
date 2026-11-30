using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Windows.Forms;

namespace MultiExplorer;

internal static class FileOperationRunner
{
    // The caller runs on the broker UI thread. Enumeration runs on a bounded
    // pool; the Shell still gets its own STA for its synchronous COM callbacks.
    internal static async Task<FileOperationState> ExecuteAsync(FileOperationRequest request,
        bool showNativeProgressDialog, IWin32Window? ownerWindow)
    {
        ArgumentNullException.ThrowIfNull(request);
        SmoothWheelMessageFilter.Enabled = request.SmoothScrollingEnabled;
        CopyPlan? plan = null;
        CopyConflictChoice choice = CopyConflictChoice.Ask;
        var state = new FileOperationState
        {
            Id = request.Id, Kind = request.Kind, Status = FileOperationStatus.Running,
            TotalItems = request.Sources.Length,
            Phase = FileOperationPhase.Scanning, HostProcessId = Environment.ProcessId,
            CreatedUtc = request.CreatedUtc, UpdatedUtc = DateTime.UtcNow,
        };
        FileOperationPresentation.ApplyRequestContext(state, request);
        string stage = "Check files and folders before copying";
        try
        {
            if (request.Kind == FileOperationKind.Move && request.UseFastLocalMove)
            {
                stage = "Check files and folders before a fast same-drive move";
                FastLocalMove? move = await FastLocalMove.TryCreateAsync(request, state);
                if (move is not null)
                {
                    stage = "Move files and folders on the same drive";
                    await move.MoveAsync(state);
                    return state;
                }
            }
            if (request.Kind == FileOperationKind.DeletePermanently)
            {
                stage = "Check files and folders before permanent deletion";
                FastPermanentDelete? delete = await FastPermanentDelete.TryCreateAsync(request, state);
                if (delete is not null)
                {
                    stage = "Permanently delete files and folders";
                    await delete.DeleteAsync(state);
                    return state;
                }
            }
            if (request.Kind == FileOperationKind.Copy)
            {
                FileOperationStore.WriteState(state);
                string? missingDestination = await Task.Run(() => request.GetCopyItems()
                    .Select(static item => item.Destination).Distinct(StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault(static destination => !Directory.Exists(destination)));
                if (missingDestination is not null)
                {
                    stage = "Resolve destination Shell item";
                    throw new DirectoryNotFoundException($"The destination does not exist: {missingDestination}");
                }
                using var cancellation = new CancellationTokenSource();
                using var timer = new System.Windows.Forms.Timer { Interval = 125 };
                timer.Tick += (_, _) =>
                {
                    if (FileOperationStore.IsCancellationRequested(request.Id)) cancellation.Cancel();
                };
                timer.Start();
                long scanStarted = Stopwatch.GetTimestamp();
                plan = await CopyPreflight.ScanAsync(request, progress =>
                {
                    state.ScannedFiles = progress.Files;
                    state.ScannedFolders = progress.Folders;
                    state.Conflicts = progress.Conflicts;
                    state.CurrentItem = progress.CurrentPath;
                    state.UpdatedUtc = DateTime.UtcNow;
                    FileOperationStore.WriteState(state);
                }, cancellation.Token);
                state.CopyPreparationMilliseconds = Stopwatch.GetElapsedTime(scanStarted).TotalMilliseconds;
                cancellation.Token.ThrowIfCancellationRequested();
                if (FileOperationStore.IsCancellationRequested(request.Id))
                    throw new OperationCanceledException();
                if (plan.Conflicts > 0)
                {
                    state.Phase = FileOperationPhase.AwaitingDecision;
                    state.UpdatedUtc = DateTime.UtcNow;
                    FileOperationStore.WriteState(state);
                    using (var dialog = new CopyConflictDialog(plan.Conflicts))
                    {
                        ShowDecisionDialog(dialog, request, ownerWindow, cancellation.Token);
                        choice = dialog.Choice;
                    }
                    state.ConflictChoice = choice;
                    if (choice == CopyConflictChoice.ChoosePerFile)
                    {
                        using var review = new CopyConflictReviewDialog(plan);
                        ShowDecisionDialog(review, request, ownerWindow, cancellation.Token);
                        plan = review.SelectedPlan;
                    }
                }
                timer.Stop();
            }
            if (plan is not null && await Task.Run(() => FastFileOperation.CanExecute(request, plan)))
            {
                stage = "Copy files using fast copying";
                await FastFileOperation.CopyAsync(request, plan, choice, state,
                    ownerWindow: ownerWindow?.Handle ?? IntPtr.Zero);
                return state;
            }
            long shellStarted = Stopwatch.GetTimestamp();
            FileOperationState result = await ExecuteShellAsync(request, showNativeProgressDialog,
                ownerWindow?.Handle ?? IntPtr.Zero, plan, choice, state);
            if (request.Kind == FileOperationKind.Copy)
            {
                result.CopyTransferMilliseconds = Stopwatch.GetElapsedTime(shellStarted).TotalMilliseconds;
                result.ShellCopyItems = result.CompletedItems;
                FileOperationStore.WriteState(result);
            }
            return result;
        }
        catch (Exception ex)
        {
            bool cancelled = ex is OperationCanceledException;
            state.Status = cancelled ? FileOperationStatus.Cancelled : FileOperationStatus.Failed;
            state.Aborted = cancelled;
            state.Result = cancelled ? unchecked((int)0x80004004) : ex.HResult;
            state.Error = cancelled ? null : ex.Message;
            state.FailureStage = cancelled ? null : stage;
            state.FailureExceptionType = cancelled ? null : ex.GetType().FullName;
            state.UpdatedUtc = DateTime.UtcNow;
            FileOperationStore.WriteState(state);
            return state;
        }
    }

    internal static void ShowDecisionDialog(Form dialog, FileOperationRequest request,
        IWin32Window? ownerWindow, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        // Use the live Form owner so WinForms tracks the popup across handle
        // changes. Match its topmost band before showing either decision dialog.
        dialog.TopMost = ownerWindow is Form { TopMost: true };
        // Registration belongs only to this modal window. ShowDialog can destroy
        // its handle on return, so it must be unregistered before the next dialog.
        _ = dialog.Handle;
        using CancellationTokenRegistration registration = cancellationToken.Register(() =>
            dialog.BeginInvoke((MethodInvoker)(() => dialog.Close())));
        dialog.Shown += (_, _) =>
        {
            if (request.WindowPlacement is { } placement
                && placement.TryCalculateLocation(dialog.Width, dialog.Height, out int x, out int y))
                dialog.Location = new(x, y);
        };
        DialogResult result = ownerWindow is null
            ? dialog.ShowDialog() : dialog.ShowDialog(ownerWindow);
        cancellationToken.ThrowIfCancellationRequested();
        if (result != DialogResult.OK) throw new OperationCanceledException();
    }

    private static Task<FileOperationState> ExecuteShellAsync(FileOperationRequest request,
        bool showNativeProgressDialog, IntPtr ownerWindow, CopyPlan? plan, CopyConflictChoice choice,
        FileOperationState preparedState)
    {
        var completion = new TaskCompletionSource<FileOperationState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            int oleResult = OleInitialize(IntPtr.Zero);
            try
            {
                if (oleResult < 0) Marshal.ThrowExceptionForHR(oleResult);
                completion.SetResult(ShellFileOperation.Execute(request,
                    showNativeProgressDialog, ownerWindow, plan, choice, preparedState));
            }
            catch (Exception ex) { completion.SetException(ex); }
            finally { if (oleResult >= 0) OleUninitialize(); }
        }) { IsBackground = false, Name = $"MultiExplorer.Operation.{request.Id:N}" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    [DllImport("ole32.dll")] private static extern int OleInitialize(IntPtr reserved);
    [DllImport("ole32.dll")] private static extern void OleUninitialize();
}
