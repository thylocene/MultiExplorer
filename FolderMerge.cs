namespace MultiExplorer;

internal static class FolderMerge
{
    internal static void ValidateRoots(string source, string destination)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        string from = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        string to = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetDirectoryName(from), Path.GetDirectoryName(to), StringComparison.OrdinalIgnoreCase)
            || Path.GetDirectoryName(from) is null)
            throw new ArgumentException("Only different folders in the same parent can be merged by renaming.");
        foreach (string path in new[] { from, to })
        {
            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.Directory) == 0 || (attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Both merge locations must be ordinary folders, rather than file or folder links.");
        }
    }

    internal static void ValidateRequest(FileOperationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.MergeSourceDirectory is not { } root) return;
        if (request.Kind != FileOperationKind.Move || request.Destination is not { } destination)
            throw new ArgumentException("A folder merge must move items to its destination.", nameof(request));
        ValidateRoots(root, destination);
        string normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (request.Sources.Length == 0 || request.Sources.Any(source => !string.Equals(
                Path.GetDirectoryName(Path.GetFullPath(source)), normalized, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Merge sources must be immediate children of the original folder.", nameof(request));
    }

    internal static void Finish(FileOperationRequest request, FileOperationState state)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(state);
        if (request.MergeSourceDirectory is not { } root || state.Aborted
            || state.Status != FileOperationStatus.Running || state.Result < 0) return;
        try
        {
            ValidateRequest(request);
            // Never delete recursively: skipped files, new arrivals and partial
            // moves must keep the original folder and its remaining contents.
            if (Directory.EnumerateFileSystemEntries(root).Any())
                throw new IOException("Some items remain in the original folder.");
            Directory.Delete(root, recursive: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or System.Security.SecurityException)
        {
            string warning = $"The original folder '{root}' was kept. {ex.Message}";
            state.Warning = string.IsNullOrWhiteSpace(state.Warning) ? warning : state.Warning + " " + warning;
        }
    }
}
