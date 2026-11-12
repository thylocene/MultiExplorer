namespace MultiExplorer;

internal static class CopyNameAllocator
{
    /// <summary>
    /// Reserve numbered names for keep-both choices. Large selections read each
    /// target directory once; small selections only probe their candidate names.
    /// Native rename-on-collision / CopyFile2 fail-if-exists still protect races.
    /// </summary>
    internal static Dictionary<CopyCandidate, string> Allocate(IReadOnlyList<CopyCandidate> items,
        Func<bool> cancellationRequested)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(cancellationRequested);
        var names = new Dictionary<CopyCandidate, string>();
        if (!items.Any(item => item.KeepBoth)) return names;
        StringComparer comparer = items.Any(item => WslCopyPolicy.IsWslDestination(item.Destination))
            ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        foreach (var group in items.GroupBy(item => item.Destination, comparer))
        {
            CopyCandidate[] duplicates = group.Where(item => item.KeepBoth).ToArray();
            if (duplicates.Length == 0) continue;
            var reserved = group.Select(item => Path.GetFileName(Path.TrimEndingDirectorySeparator(item.Source)))
                .ToHashSet(comparer);
            bool enumerated = duplicates.Length > 32;
            if (enumerated)
            {
                foreach (string path in Directory.EnumerateFileSystemEntries(group.Key))
                {
                    CheckCancellation();
                    reserved.Add(Path.GetFileName(path));
                }
            }
            // Reservations only grow during this destination's allocation pass.
            // Keep the next suffix for each original name instead of scanning
            // from two again for every equally named source.
            var nextFileNumbers = new Dictionary<string, long>(comparer);
            var nextDirectoryNumbers = new Dictionary<string, long>(comparer);
            foreach (CopyCandidate item in duplicates)
            {
                string original = Path.GetFileName(Path.TrimEndingDirectorySeparator(item.Source));
                string extension = item.IsDirectory ? string.Empty : Path.GetExtension(original);
                string stem = original[..(original.Length - extension.Length)];
                Dictionary<string, long> nextNumbers = item.IsDirectory ? nextDirectoryNumbers : nextFileNumbers;
                for (long number = nextNumbers.GetValueOrDefault(original, 2L); ; number++)
                {
                    CheckCancellation();
                    string name = $"{stem} ({number}){extension}";
                    if (reserved.Contains(name) || !enumerated && Path.Exists(Path.Combine(group.Key, name))) continue;
                    reserved.Add(name);
                    names.Add(item, name);
                    nextNumbers[original] = number + 1;
                    break;
                }
            }
        }
        return names;

        void CheckCancellation()
        {
            if (cancellationRequested()) throw new OperationCanceledException();
        }
    }
}
