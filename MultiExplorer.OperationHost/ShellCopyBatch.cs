using System.Runtime.InteropServices;

namespace MultiExplorer;

/// <summary>One bounded batch of special items, using the existing Shell policy on its own STA.</summary>
internal sealed class ShellCopyBatch(
    FileOperationRequest originalRequest,
    IReadOnlyList<CopyCandidate> items,
    IReadOnlyDictionary<CopyCandidate, string> names,
    nint ownerWindow = default)
{
    internal IReadOnlyList<CopyCandidate> Items => items;
    internal nint OwnerWindow => ownerWindow;

    internal async Task<FileOperationState> ExecuteAsync(Action<FileOperationState> publishState,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(publishState);
        ArgumentNullException.ThrowIfNull(originalRequest);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(names);
        ArgumentOutOfRangeException.ThrowIfZero(items.Count);
        cancellationToken.ThrowIfCancellationRequested();
        // This method may also be called from a UI test or caller. All staging,
        // native Shell work, committing and cleanup belong on the worker STA.
        var completion = new TaskCompletionSource<FileOperationState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            int initialized = OleInitialize(IntPtr.Zero);
            ShellCopyStaging? staging = null;
            FileOperationState? result = null;
            Exception? failure = null;
            try
            {
                Marshal.ThrowExceptionForHR(initialized);
                cancellationToken.ThrowIfCancellationRequested();
                staging = ShellCopyStaging.Create(items, names, cancellationToken);
                var request = new FileOperationRequest
                {
                    Id = originalRequest.Id, Kind = FileOperationKind.Copy,
                    Sources = staging.Copies.Select(static item => item.Source).ToArray(),
                    CopyItems = staging.Copies.Select(static item => new FileOperationCopyItem(item.Source, item.Destination)).ToArray(),
                    Destination = staging.Copies[0].Destination, CreatedUtc = originalRequest.CreatedUtc,
                    Theme = originalRequest.Theme, WindowPlacement = originalRequest.WindowPlacement,
                    SmoothScrollingEnabled = originalRequest.SmoothScrollingEnabled,
                };
                var metrics = new FileOperationSourceMetrics(
                    (int)Math.Min(int.MaxValue, items.Sum(static item => item.ItemCount)),
                    (ulong)items.Sum(static item => item.Bytes), IsComplete: true);
                var plan = new CopyPlan(metrics, 0, []) { ReviewedItems = staging.Copies };
                result = ShellFileOperation.Execute(request,
                    showNativeProgressDialog: false, ownerWindow: OwnerWindow, copyPlan: plan,
                    conflictChoice: CopyConflictChoice.ChoosePerFile,
                    publishState: publishState, cancellationToken: cancellationToken,
                    allowUndo: false, assignedNames: staging.Names);
                if (result.Status == FileOperationStatus.Completed)
                    staging.Commit(new(originalRequest.Id, cancellationToken: cancellationToken), cancellationToken);
            }
            catch (Exception error) { failure = error; }
            finally
            {
                staging?.Dispose();
                if (result is not null && staging?.Warning is { } warning)
                    result.Warning = string.IsNullOrWhiteSpace(result.Warning) ? warning : result.Warning + " " + warning;
                if (initialized >= 0) OleUninitialize();
            }
            if (failure is OperationCanceledException && cancellationToken.IsCancellationRequested)
                completion.TrySetCanceled(cancellationToken);
            else if (failure is not null) completion.TrySetException(failure);
            else completion.TrySetResult(result!);
        }) { IsBackground = true, Name = "MultiExplorer.CopySpecialItems" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return await completion.Task.ConfigureAwait(false);
    }

    [DllImport("ole32.dll")] private static extern int OleInitialize(IntPtr reserved);
    [DllImport("ole32.dll")] private static extern void OleUninitialize();
}
