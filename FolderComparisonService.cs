using System.Security.Cryptography;

namespace MultiExplorer;

internal enum FolderDifferenceKind
{
    OnlyLeft,
    OnlyRight,
    LeftNewer,
    RightNewer,
    DifferentSize,
    TypeConflict,
    ReparsePoint,
    Same,
    DifferentContent,
}

internal enum FolderSyncAction
{
    Skip,
    CopyLeftToRight,
    CopyRightToLeft,
    DeleteLeft,
    DeleteRight,
}

internal enum FileTimestampOrder
{
    Similar,
    LeftNewer,
    RightNewer,
}

internal sealed record FolderItemSnapshot(
    string RelativePath,
    bool IsDirectory,
    bool IsReparsePoint,
    long Length,
    DateTime LastWriteTimeUtc,
    string? Checksum = null);

internal sealed record FolderDifference(
    string RelativePath,
    FolderDifferenceKind Kind,
    FolderItemSnapshot? Left,
    FolderItemSnapshot? Right)
{
    internal FolderSyncAction SuggestedAction => Kind switch
    {
        FolderDifferenceKind.OnlyLeft or FolderDifferenceKind.LeftNewer =>
            FolderSyncAction.CopyLeftToRight,
        FolderDifferenceKind.OnlyRight or FolderDifferenceKind.RightNewer =>
            FolderSyncAction.CopyRightToLeft,
        FolderDifferenceKind.DifferentSize or FolderDifferenceKind.DifferentContent =>
            SuggestDifferentSizeAction(),
        _ => FolderSyncAction.Skip,
    };

    private FolderSyncAction SuggestDifferentSizeAction()
    {
        if (Left is not { IsDirectory: false, IsReparsePoint: false } left
            || Right is not { IsDirectory: false, IsReparsePoint: false } right)
            return FolderSyncAction.Skip;

        return FolderComparisonService.CompareModifiedTimes(left, right) switch
        {
            FileTimestampOrder.LeftNewer => FolderSyncAction.CopyLeftToRight,
            FileTimestampOrder.RightNewer => FolderSyncAction.CopyRightToLeft,
            _ => FolderSyncAction.Skip,
        };
    }

    internal bool Allows(FolderSyncAction action) => action switch
    {
        FolderSyncAction.Skip => true,
        FolderSyncAction.CopyLeftToRight => Left is not null
            && Kind is not (FolderDifferenceKind.TypeConflict
                or FolderDifferenceKind.ReparsePoint),
        FolderSyncAction.CopyRightToLeft => Right is not null
            && Kind is not (FolderDifferenceKind.TypeConflict
                or FolderDifferenceKind.ReparsePoint),
        FolderSyncAction.DeleteLeft => Left is not null
            && Kind is not (FolderDifferenceKind.TypeConflict
                or FolderDifferenceKind.ReparsePoint),
        FolderSyncAction.DeleteRight => Right is not null
            && Kind is not (FolderDifferenceKind.TypeConflict
                or FolderDifferenceKind.ReparsePoint),
        _ => false,
    };
}

internal sealed record FolderComparisonResult(
    string LeftRoot,
    string RightRoot,
    IReadOnlyList<FolderDifference> Differences,
    IReadOnlyDictionary<string, FolderItemSnapshot> LeftItems,
    IReadOnlyDictionary<string, FolderItemSnapshot> RightItems,
    bool ComparedChecksums = false);

internal sealed record FolderSyncSelection(
    FolderDifference Difference,
    FolderSyncAction Action);

internal sealed record FolderSyncPlanItem(
    FolderSyncAction Action,
    string SourcePath,
    string? DestinationDirectory,
    string TargetPath);

internal static class FolderComparisonService
{
    internal const string OverlappingRootsMessage =
        "Choose separate folders that are not inside one another.";
    private const int MaximumEntriesPerSide = 50000;
    private const int MaximumDifferences = 10000;
    private static readonly TimeSpan TimestampTolerance = TimeSpan.FromSeconds(2);

    internal static FileTimestampOrder CompareModifiedTimes(
        FolderItemSnapshot left, FolderItemSnapshot right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        TimeSpan difference = left.LastWriteTimeUtc - right.LastWriteTimeUtc;
        if (difference > TimestampTolerance) return FileTimestampOrder.LeftNewer;
        if (difference < -TimestampTolerance) return FileTimestampOrder.RightNewer;
        return FileTimestampOrder.Similar;
    }

    internal static async Task<FolderComparisonResult> CompareAsync(
        string leftRoot, string rightRoot, CancellationToken cancellationToken = default,
        bool compareChecksums = false)
    {
        (string left, string right) = NormalizeRoots(leftRoot, rightRoot);
        return await Task.Run(() => CompareCoreAsync(left, right, compareChecksums, cancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    internal static IReadOnlyList<(FolderItemSnapshot Left, FolderItemSnapshot Right)>
        GetMatchingFiles(FolderComparisonResult comparison, int maximumCount)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumCount);

        var differences = comparison.Differences
            .Select(static difference => difference.RelativePath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return comparison.LeftItems.Values
            .Where(item => !item.IsDirectory && !item.IsReparsePoint
                && !differences.Contains(item.RelativePath)
                && comparison.RightItems.TryGetValue(item.RelativePath,
                    out FolderItemSnapshot? right)
                && right is { IsDirectory: false, IsReparsePoint: false })
            .OrderBy(static item => item.RelativePath,
                StringComparer.OrdinalIgnoreCase)
            .Take(maximumCount)
            .Select(item => (item, comparison.RightItems[item.RelativePath]))
            .ToArray();
    }

    internal static IReadOnlyList<FolderSyncPlanItem> BuildPlan(
        FolderComparisonResult comparison,
        IEnumerable<FolderSyncSelection> selections)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        ArgumentNullException.ThrowIfNull(selections);

        IReadOnlyList<FolderSyncSelection> effectiveSelections = ApplyFolderSkips(selections);
        HashSet<string> recursiveActions = effectiveSelections
            .Where(static selection => selection.Action != FolderSyncAction.Skip
                && IsFolder(selection.Difference))
            .Select(static selection => NormalizeRelativePath(selection.Difference.RelativePath))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string skippedFolder in GetSkippedFolders(effectiveSelections))
        {
            if (HasHiddenAncestor(skippedFolder, recursiveActions))
                throw new ArgumentException(
                    "A selected folder action would include a skipped subfolder. "
                    + "Skip that parent folder action or compare its contents separately.", nameof(selections));
        }

        var allowedItems = GetItemsForActions(comparison).ToHashSet();
        var plan = new List<FolderSyncPlanItem>();
        foreach (FolderSyncSelection selection in effectiveSelections)
        {
            ArgumentNullException.ThrowIfNull(selection);
            if (selection.Action == FolderSyncAction.Skip) continue;
            if (!allowedItems.Contains(selection.Difference)
                || !selection.Difference.Allows(selection.Action))
                throw new ArgumentException("The comparison does not allow a selected action.",
                    nameof(selections));

            bool sourceIsLeft = selection.Action is FolderSyncAction.CopyLeftToRight
                or FolderSyncAction.DeleteLeft;
            string sourceRoot = sourceIsLeft ? comparison.LeftRoot : comparison.RightRoot;
            string otherRoot = sourceIsLeft ? comparison.RightRoot : comparison.LeftRoot;
            string sourcePath = CombineUnderRoot(sourceRoot,
                selection.Difference.RelativePath);
            string targetPath = selection.Action is FolderSyncAction.DeleteLeft
                or FolderSyncAction.DeleteRight
                ? sourcePath
                : CombineUnderRoot(otherRoot, selection.Difference.RelativePath);
            string? destinationDirectory = selection.Action is FolderSyncAction.CopyLeftToRight
                or FolderSyncAction.CopyRightToLeft
                ? Path.GetDirectoryName(targetPath)
                : null;
            plan.Add(new FolderSyncPlanItem(selection.Action, sourcePath,
                destinationDirectory, targetPath));
        }
        return plan;
    }

    internal static IReadOnlyList<FolderSyncSelection> ApplyFolderSkips(
        IEnumerable<FolderSyncSelection> selections)
    {
        ArgumentNullException.ThrowIfNull(selections);
        FolderSyncSelection[] items = selections.ToArray();
        foreach (FolderSyncSelection selection in items)
        {
            ArgumentNullException.ThrowIfNull(selection);
            ArgumentNullException.ThrowIfNull(selection.Difference);
        }
        HashSet<string> skippedFolders = GetSkippedFolders(items);
        if (skippedFolders.Count == 0) return items;
        for (int index = 0; index < items.Length; index++)
        {
            FolderSyncSelection selection = items[index];
            if (selection.Action != FolderSyncAction.Skip
                && HasHiddenAncestor(NormalizeRelativePath(selection.Difference.RelativePath), skippedFolders))
                items[index] = selection with { Action = FolderSyncAction.Skip };
        }
        return items;
    }

    private static HashSet<string> GetSkippedFolders(IEnumerable<FolderSyncSelection> selections) =>
        selections.Where(static selection => selection.Action == FolderSyncAction.Skip
                && IsFolder(selection.Difference))
            .Select(static selection => NormalizeRelativePath(selection.Difference.RelativePath))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static bool IsFolder(FolderDifference difference) =>
        difference.Left?.IsDirectory == true || difference.Right?.IsDirectory == true;

    private static string NormalizeRelativePath(string path) =>
        Path.TrimEndingDirectorySeparator(path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar));

    internal static IEnumerable<FolderDifference> GetItemsForActions(FolderComparisonResult comparison)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        return comparison.Differences.Concat(GetMatchingFiles(comparison, int.MaxValue)
            .Select(pair => new FolderDifference(pair.Left.RelativePath,
                FolderDifferenceKind.Same, pair.Left, pair.Right)));
    }

    internal static string GetFilePath(string root, string relativePath) => CombineUnderRoot(root, relativePath);

    internal static Task<FolderComparisonResult> RefreshFilePairAsync(FolderComparisonResult comparison,
        string relativePath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        return Task.Run(async () =>
        {
            ValidateAncestorDirectories(comparison.LeftRoot, relativePath);
            ValidateAncestorDirectories(comparison.RightRoot, relativePath);
            var left = new Dictionary<string, FolderItemSnapshot>(comparison.LeftItems, StringComparer.OrdinalIgnoreCase);
            var right = new Dictionary<string, FolderItemSnapshot>(comparison.RightItems, StringComparer.OrdinalIgnoreCase);
            string leftPath = CombineUnderRoot(comparison.LeftRoot, relativePath);
            string rightPath = CombineUnderRoot(comparison.RightRoot, relativePath);
            FolderItemSnapshot leftItem = ReadSnapshot(leftPath, relativePath)
                ?? throw new IOException("The left file was removed. Compare the folders again.");
            FolderItemSnapshot rightItem = ReadSnapshot(rightPath, relativePath)
                ?? throw new IOException("The right file was removed. Compare the folders again.");
            if (leftItem.IsDirectory || rightItem.IsDirectory || leftItem.IsReparsePoint || rightItem.IsReparsePoint)
                throw new IOException("The file type changed. Compare the folders again.");
            leftItem = leftItem with { Checksum = await ReadChecksumAsync(leftPath, leftItem, cancellationToken).ConfigureAwait(false) };
            rightItem = rightItem with { Checksum = await ReadChecksumAsync(rightPath, rightItem, cancellationToken).ConfigureAwait(false) };
            left[relativePath] = leftItem;
            right[relativePath] = rightItem;
            List<FolderDifference> differences = comparison.Differences.Where(difference =>
                !difference.RelativePath.Equals(relativePath, StringComparison.OrdinalIgnoreCase)).ToList();
            FolderDifferenceKind? kind = Classify(leftItem, rightItem, compareChecksums: true);
            if (kind is not null) differences.Add(new(relativePath, kind.Value, leftItem, rightItem));
            return comparison with { Differences = differences, LeftItems = left, RightItems = right };
        }, cancellationToken);
    }

    internal static async Task ValidatePlanAsync(
        FolderComparisonResult comparison,
        IReadOnlyList<FolderSyncSelection> selections,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        ArgumentNullException.ThrowIfNull(selections);
        // Matching files are actionable too, but every selection must still
        // belong to this comparison before its paths are validated.
        IReadOnlyList<FolderSyncSelection> effectiveSelections = ApplyFolderSkips(selections);
        BuildPlan(comparison, effectiveSelections);
        await Task.Run(async () =>
        {
            foreach (FolderSyncSelection selection in effectiveSelections)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (selection.Action == FolderSyncAction.Skip) continue;
                FolderDifference difference = selection.Difference;
                ValidateAncestorDirectories(comparison.LeftRoot,
                    difference.RelativePath);
                ValidateAncestorDirectories(comparison.RightRoot,
                    difference.RelativePath);
                string leftPath = CombineUnderRoot(comparison.LeftRoot,
                    difference.RelativePath);
                string rightPath = CombineUnderRoot(comparison.RightRoot,
                    difference.RelativePath);
                if (!SnapshotsMatch(difference.Left, ReadSnapshot(leftPath,
                        difference.RelativePath))
                    || !SnapshotsMatch(difference.Right, ReadSnapshot(rightPath,
                        difference.RelativePath)))
                    throw new InvalidOperationException(
                        $"'{difference.RelativePath}' changed since the comparison. Compare again before applying changes.");
                await ValidateChecksumAsync(leftPath, difference.Left, cancellationToken).ConfigureAwait(false);
                await ValidateChecksumAsync(rightPath, difference.Right, cancellationToken).ConfigureAwait(false);
                if (difference.Left?.IsDirectory == true)
                    ValidateDirectoryContents(leftPath, difference.RelativePath,
                        comparison.LeftItems, cancellationToken);
                if (difference.Right?.IsDirectory == true)
                    ValidateDirectoryContents(rightPath, difference.RelativePath,
                        comparison.RightItems, cancellationToken);
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<FolderComparisonResult> CompareCoreAsync(
        string leftRoot, string rightRoot, bool compareChecksums, CancellationToken cancellationToken)
    {
        EnsureDirectoryWithoutReparsePoint(leftRoot);
        EnsureDirectoryWithoutReparsePoint(rightRoot);
        Dictionary<string, FolderItemSnapshot> left = Scan(leftRoot, cancellationToken);
        Dictionary<string, FolderItemSnapshot> right = Scan(rightRoot, cancellationToken);
        var differences = new List<FolderDifference>();
        var hiddenSubtrees = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visiblePaths = new List<string>();
        var itemsNeedingChecksums = new List<(string Root, FolderItemSnapshot Snapshot,
            Dictionary<string, FolderItemSnapshot> Items)>();
        
        foreach (string relativePath in left.Keys.Concat(right.Keys)
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (HasHiddenAncestor(relativePath, hiddenSubtrees))
                continue;

            left.TryGetValue(relativePath, out FolderItemSnapshot? leftItem);
            right.TryGetValue(relativePath, out FolderItemSnapshot? rightItem);
            visiblePaths.Add(relativePath);

            // A missing/conflicting directory occupies one row. Its children
            // remain in the metadata snapshot for validation, but their contents
            // must not be read for checksums that will never be displayed.
            if ((leftItem?.IsDirectory == true || rightItem?.IsDirectory == true)
                && Classify(leftItem, rightItem, compareChecksums: false) is not null)
                hiddenSubtrees.Add(relativePath);

            if (compareChecksums && leftItem is { IsDirectory: false, IsReparsePoint: false })
                itemsNeedingChecksums.Add((leftRoot, leftItem, left));
            
            if (compareChecksums && rightItem is { IsDirectory: false, IsReparsePoint: false })
                itemsNeedingChecksums.Add((rightRoot, rightItem, right));
        }

        // A failed or cancelled read aborts the comparison; incomplete hashes
        // must never be presented as matching files or actionable results.
        if (itemsNeedingChecksums.Count > 0)
        {
            await ComputeChecksumsInParallelAsync(itemsNeedingChecksums, cancellationToken).ConfigureAwait(false);
        }

        foreach (string relativePath in visiblePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();

            left.TryGetValue(relativePath, out FolderItemSnapshot? leftItem);
            right.TryGetValue(relativePath, out FolderItemSnapshot? rightItem);
            
            FolderDifferenceKind? kind = Classify(leftItem, rightItem, compareChecksums);
            if (kind is null) continue;

            differences.Add(new FolderDifference(relativePath, kind.Value,
                leftItem, rightItem));
            if (differences.Count > MaximumDifferences)
                throw new IOException(
                    $"More than {MaximumDifferences:N0} differences were found. Compare a smaller folder.");
        }

        return new FolderComparisonResult(leftRoot, rightRoot, differences,
            left, right, compareChecksums);
    }

    /// <summary>
    /// Computes hashes in parallel and publishes them only after every read succeeds.
    /// </summary>
    private static async Task ComputeChecksumsInParallelAsync(
        List<(string Root, FolderItemSnapshot Snapshot, Dictionary<string, FolderItemSnapshot> Items)> items,
        CancellationToken cancellationToken)
    {
        // Use half the core count to avoid I/O starvation
        int maxDegree = Math.Max(1, Environment.ProcessorCount / 2);
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = maxDegree,
            CancellationToken = cancellationToken
        };

        var checksums = new string[items.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, items.Count), parallelOptions, async (index, ct) =>
        {
            var item = items[index];
            string fullPath = CombineUnderRoot(item.Root, item.Snapshot.RelativePath);
            checksums[index] = await ReadChecksumAsync(fullPath, item.Snapshot, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);

        // Update the dictionaries on one thread, after parallel readers finish.
        for (int index = 0; index < items.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = items[index];
            item.Items[item.Snapshot.RelativePath] = item.Snapshot with { Checksum = checksums[index] };
        }
    }

    private static async Task<string> ReadChecksumAsync(string path,
        FolderItemSnapshot expected, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!SnapshotsMatch(expected, ReadSnapshot(path, expected.RelativePath)))
            throw new IOException($"'{path}' changed while comparing. Compare again.");

        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        if (!SnapshotsMatch(expected, ReadSnapshot(path, expected.RelativePath)))
            throw new IOException($"'{path}' changed while comparing. Compare again.");
        return Convert.ToHexString(hash);
    }

    private static async Task ValidateChecksumAsync(string path,
        FolderItemSnapshot? expected, CancellationToken cancellationToken)
    {
        if (expected?.Checksum is not { } checksum) return;
        string current = await ReadChecksumAsync(path, expected, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(current, checksum, StringComparison.Ordinal))
            throw new InvalidOperationException(
                $"'{expected.RelativePath}' changed since the comparison. Compare again before applying changes.");
    }

    private static bool HasHiddenAncestor(
        string relativePath, HashSet<string> hiddenSubtrees)
    {
        for (string? parent = Path.GetDirectoryName(relativePath);
             !string.IsNullOrEmpty(parent);
             parent = Path.GetDirectoryName(parent))
        {
            if (hiddenSubtrees.Contains(parent)) return true;
        }
        return false;
    }

    private static FolderDifferenceKind? Classify(
        FolderItemSnapshot? left, FolderItemSnapshot? right, bool compareChecksums)
    {
        if (left?.IsReparsePoint == true || right?.IsReparsePoint == true)
            return FolderDifferenceKind.ReparsePoint;
        if (left is null) return FolderDifferenceKind.OnlyRight;
        if (right is null) return FolderDifferenceKind.OnlyLeft;
        if (left.IsDirectory != right.IsDirectory)
            return FolderDifferenceKind.TypeConflict;
        if (left.IsDirectory) return null;
        if (left.Length != right.Length)
            return FolderDifferenceKind.DifferentSize;
        if (compareChecksums)
        {
            if (left.Checksum is null || right.Checksum is null)
                throw new IOException($"The checksum for '{left.RelativePath}' is missing. Compare again.");
            return left.Checksum == right.Checksum ? null : FolderDifferenceKind.DifferentContent;
        }
        return CompareModifiedTimes(left, right) switch
        {
            FileTimestampOrder.LeftNewer => FolderDifferenceKind.LeftNewer,
            FileTimestampOrder.RightNewer => FolderDifferenceKind.RightNewer,
            _ => null,
        };
    }

    private static Dictionary<string, FolderItemSnapshot> Scan(
        string root, CancellationToken cancellationToken)
    {
        var items = new Dictionary<string, FolderItemSnapshot>(
            StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>();
        pending.Push(root);
        var options = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.None,
            IgnoreInaccessible = false,
            RecurseSubdirectories = false,
            ReturnSpecialDirectories = false,
        };
        while (pending.TryPop(out string? directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (FileSystemInfo entry in new DirectoryInfo(directory)
                         .EnumerateFileSystemInfos("*", options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string path = entry.FullName;
                string relativePath = Path.GetRelativePath(root, path);
                // Enumeration already carries this metadata. Keep ReadSnapshot's
                // independent live queries for checksum and pre-operation guards.
                FileAttributes attributes = entry.Attributes;
                bool isDirectory = (attributes & FileAttributes.Directory) != 0;
                bool isReparsePoint = (attributes & FileAttributes.ReparsePoint) != 0;
                var snapshot = new FolderItemSnapshot(relativePath, isDirectory, isReparsePoint,
                    isDirectory || isReparsePoint ? 0 : ((FileInfo)entry).Length,
                    isDirectory || isReparsePoint ? DateTime.MinValue : entry.LastWriteTimeUtc);
                items.Add(relativePath, snapshot);
                if (items.Count > MaximumEntriesPerSide)
                    throw new IOException(
                        $"'{root}' contains more than {MaximumEntriesPerSide:N0} items. Compare a smaller folder.");
                if (snapshot.IsDirectory && !snapshot.IsReparsePoint)
                    pending.Push(path);
            }
        }
        return items;
    }

    private static FolderItemSnapshot? ReadSnapshot(string path, string relativePath)
    {
        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            bool isDirectory = attributes.HasFlag(FileAttributes.Directory);
            bool isReparsePoint = attributes.HasFlag(FileAttributes.ReparsePoint);
            return new FolderItemSnapshot(relativePath, isDirectory,
                isReparsePoint,
                isDirectory || isReparsePoint ? 0 : new FileInfo(path).Length,
                isDirectory || isReparsePoint
                    ? DateTime.MinValue : File.GetLastWriteTimeUtc(path));
        }
        catch (Exception ex) when (ex is FileNotFoundException
                                   or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static bool SnapshotsMatch(
        FolderItemSnapshot? expected, FolderItemSnapshot? current) =>
        expected is null ? current is null
            : current is not null
              && expected.IsDirectory == current.IsDirectory
              && expected.IsReparsePoint == current.IsReparsePoint
              && (expected.IsDirectory || expected.Length == current.Length
                  && expected.LastWriteTimeUtc == current.LastWriteTimeUtc);

    private static void ValidateDirectoryContents(
        string directory, string relativePath,
        IReadOnlyDictionary<string, FolderItemSnapshot> originalItems,
        CancellationToken cancellationToken)
    {
        Dictionary<string, FolderItemSnapshot> currentItems = Scan(directory,
            cancellationToken);
        string prefix = relativePath + Path.DirectorySeparatorChar;
        int expectedCount = 0;
        foreach ((string path, FolderItemSnapshot expected) in originalItems)
        {
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;
            expectedCount++;
            string childPath = path[prefix.Length..];
            if (!currentItems.TryGetValue(childPath, out FolderItemSnapshot? current)
                || !SnapshotsMatch(expected, current))
                throw new InvalidOperationException(
                    $"'{relativePath}' changed since the comparison. Compare again before applying changes.");
        }
        if (expectedCount != currentItems.Count)
            throw new InvalidOperationException(
                $"'{relativePath}' changed since the comparison. Compare again before applying changes.");
    }

    private static void ValidateAncestorDirectories(string root, string relativePath)
    {
        EnsureDirectoryWithoutReparsePoint(root);
        string? parent = Path.GetDirectoryName(relativePath);
        if (string.IsNullOrEmpty(parent)) return;
        string current = root;
        foreach (string part in parent.Split(Path.DirectorySeparatorChar,
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            EnsureDirectoryWithoutReparsePoint(current);
        }
    }

    private static void EnsureDirectoryWithoutReparsePoint(string path)
    {
        FileAttributes attributes = File.GetAttributes(path);
        if (!attributes.HasFlag(FileAttributes.Directory)
            || attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException(
                $"'{path}' must be a normal folder to compare or synchronize it.");
    }

    private static (string Left, string Right) NormalizeRoots(
        string leftRoot, string rightRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leftRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(rightRoot);
        string left = Path.TrimEndingDirectorySeparator(Path.GetFullPath(leftRoot));
        string right = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rightRoot));
        if (RootsOverlap(left, right))
            throw new ArgumentException(OverlappingRootsMessage);
        return (left, right);
    }

    internal static bool AreRootsOverlapping(string leftRoot, string rightRoot)
    {
        if (string.IsNullOrWhiteSpace(leftRoot)
            || string.IsNullOrWhiteSpace(rightRoot))
            return false;

        try
        {
            string leftInput = leftRoot.Trim();
            string rightInput = rightRoot.Trim();
            if (!Path.IsPathFullyQualified(leftInput)
                || !Path.IsPathFullyQualified(rightInput))
                return false;
            string left = Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(leftInput));
            string right = Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(rightInput));
            return RootsOverlap(left, right);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException
                                   or PathTooLongException)
        {
            // Textbox contents may be incomplete while a path is being edited.
            return false;
        }
    }

    private static bool RootsOverlap(string left, string right) =>
        IsSameOrChild(left, right) || IsSameOrChild(right, left);

    private static bool IsSameOrChild(string candidate, string parent) =>
        candidate.Equals(parent, StringComparison.OrdinalIgnoreCase)
        || candidate.StartsWith(
            Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    private static string CombineUnderRoot(string root, string relativePath)
    {
        string path = Path.GetFullPath(Path.Combine(root, relativePath));
        if (!IsSameOrChild(path, root)
            || path.Equals(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"'{relativePath}' is outside the compared folder.");
        return path;
    }
}
