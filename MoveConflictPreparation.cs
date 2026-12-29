using System.Diagnostics;

namespace MultiExplorer;

internal static class MoveConflictPreparation
{
    internal static Task<bool> NeedsReviewAsync(FileOperationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.Run(() =>
        {
            foreach (FileOperationCopyItem item in request.GetCopyItems())
            {
                cancellationToken.ThrowIfCancellationRequested();
                string target = Path.Combine(item.Destination, Path.GetFileName(Path.TrimEndingDirectorySeparator(item.Source)));
                if (!string.Equals(Path.TrimEndingDirectorySeparator(item.Source), target, StringComparison.OrdinalIgnoreCase)
                    && Path.Exists(target)) return true;
            }
            return false;
        }, cancellationToken);
    }

    internal static void FinishMergedDirectories(FileOperationRequest request, CopyPlan? plan,
        CopyConflictChoice choice, FileOperationState state)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(state);
        if (request.Kind != FileOperationKind.Move || plan is null
            || choice is not (CopyConflictChoice.Skip or CopyConflictChoice.ChoosePerFile)
            || state.Aborted || state.Result < 0 || state.Status != FileOperationStatus.Running) return;

        foreach (string source in plan.MergedSourceDirectories)
        {
            try
            {
                // Only the ordinary merge directories found during review are
                // eligible. Non-recursive deletion protects skipped/new files.
                if (!Directory.Exists(source)
                    || (File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0
                    || Directory.EnumerateFileSystemEntries(source).Any()) continue;
                Directory.Delete(source, recursive: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or System.Security.SecurityException)
            {
                Debug.WriteLine($"Keeping a source merge directory after moving: {source}. {ex}");
                const string warning = "Some source folders were kept after moving their selected contents.";
                if (state.Warning?.Contains(warning, StringComparison.Ordinal) != true)
                    state.Warning = string.IsNullOrWhiteSpace(state.Warning) ? warning : state.Warning + " " + warning;
            }
        }
    }
}
