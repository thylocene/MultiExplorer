namespace MultiExplorer;

/// <summary>Identifies affected views using paths only, without probing a share
/// or enumerating folders on the UI thread.</summary>
internal static class FileOperationRefreshPolicy
{
    internal static bool ShouldRefreshFolder(FileOperationRequest request, string? currentFolder)
    {
        ArgumentNullException.ThrowIfNull(request);
        string? folder = Normalize(currentFolder);
        if (folder is null || request.Sources.Length == 0) return false;

        if (request.MergeSourceDirectory is { } mergeSource
            && SamePath(folder, Path.GetDirectoryName(Normalize(mergeSource)))) return true;

        if (request.Kind == FileOperationKind.Copy)
        {
            foreach (FileOperationCopyItem item in request.GetCopyItems())
            {
                string? copyDestination = Normalize(item.Destination);
                string? copySource = Normalize(item.Source);
                string name = copySource is null ? string.Empty : Path.GetFileName(copySource);
                if (copyDestination is not null && (SamePath(folder, copyDestination)
                    || name.Length > 0 && IsWithin(folder, Path.Combine(copyDestination, name)))) return true;
            }
            return false;
        }

        bool changesSource = request.Kind is FileOperationKind.Move
            or FileOperationKind.Delete or FileOperationKind.DeletePermanently;
        string? destination = request.Kind is FileOperationKind.Copy or FileOperationKind.Move
            ? Normalize(request.Destination) : null;
        if (destination is not null && SamePath(folder, destination)) return true;

        foreach (string path in request.Sources)
        {
            string? source = Normalize(path);
            if (source is null) continue;
            if (changesSource && (SamePath(folder, Path.GetDirectoryName(source))
                || IsWithin(folder, source)))
                return true;

            // A pane may be inside a destination folder being merged into.
            // Unrelated siblings inside the destination need no refresh.
            string name = Path.GetFileName(source);
            if (destination is not null && name.Length > 0
                && IsWithin(folder, Path.Combine(destination, name)))
                return true;
        }
        return false;
    }

    private static bool SamePath(string first, string? second) =>
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    private static bool IsWithin(string path, string folder) => SamePath(path, folder)
        || path.StartsWith(Path.EndsInDirectorySeparator(folder)
            ? folder : folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        path = path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) path = @"\\" + path[8..];
        else if (path.StartsWith(@"\\?\", StringComparison.Ordinal) && path.Length > 6 && path[5] == ':') path = path[4..];
        if (!Path.IsPathFullyQualified(path)) return null;
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            AppLog.Debug(ex, nameof(FileOperationRefreshPolicy), "Could not compare an operation folder path.");
            return null;
        }
    }
}
