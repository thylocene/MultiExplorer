using System.Globalization;

namespace MultiExplorer;

internal sealed partial class ManagedDetailsListView
{
    internal const int MaximumPreparedDirectories = 2;
    internal const int MaximumPreparedDirectoryItems = 200_000;
    private readonly object _preparedDirectoryGate = new();
    private readonly LinkedList<PreparedDirectoryRows> _preparedDirectories = new();
    private PreparedDirectoryRows? _preparedRows;

    /// <summary>Shares repeated strings only within one preparation pass.</summary>
    internal sealed class RowDisplayValueCache
    {
        private const int MaximumValues = 256;
        private readonly Dictionary<string, string> _types = new(StringComparer.Ordinal);
        private readonly Dictionary<long, string> _sizes = new();

        internal string GetType(bool directory, string extension)
        {
            ArgumentNullException.ThrowIfNull(extension);
            if (directory) return "Folder";
            if (_types.TryGetValue(extension, out string? type)) return type;
            string label = extension.TrimStart('.').ToUpperInvariant();
            type = label.Length == 0 ? "File" : $"{label} file";
            if (_types.Count < MaximumValues) _types.Add(extension, type);
            return type;
        }

        internal string GetSize(long length)
        {
            if (_sizes.TryGetValue(length, out string? size)) return size;
            size = FormatFileSize(length);
            if (_sizes.Count < MaximumValues) _sizes.Add(length, size);
            return size;
        }
    }

    private PreparedDirectoryRows PrepareDirectoryRows(DirectorySnapshot snapshot, bool hidden,
        bool extensions, IReadOnlyList<ColumnDefinition> columns, CancellationToken cancellationToken)
    {
        // Keep the normal scan/watch lifecycle: reuse requires a current snapshot
        // with identical metadata, even after leaving a folder and coming back.
        PreparedDirectoryRows[] candidates;
        lock (_preparedDirectoryGate) candidates = _preparedDirectories.ToArray();
        string culture = CultureInfo.CurrentCulture.Name;
        PreparedDirectoryRows? prepared = candidates.FirstOrDefault(candidate =>
            candidate.Matches(snapshot, hidden, extensions, columns, culture, cancellationToken));
        prepared ??= new(snapshot, hidden, extensions, columns.ToArray(), culture,
            BuildEntries(snapshot, hidden, extensions, columns, cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();

        lock (_preparedDirectoryGate)
        {
            if (_ownedResourcesDisposed) return prepared;
            for (var node = _preparedDirectories.First; node is not null;)
            {
                var next = node.Next;
                if (string.Equals(node.Value.Snapshot.Path, snapshot.Path, StringComparison.OrdinalIgnoreCase))
                    _preparedDirectories.Remove(node);
                node = next;
            }
            // Shell property columns may depend on data beyond the snapshot.
            if (snapshot.Items.Count <= MaximumPreparedDirectoryItems
                && columns.All(static column => column.PropertyKey is null))
                _preparedDirectories.AddFirst(prepared);
            int retained = _preparedDirectories.Sum(static item => item.Snapshot.Items.Count);
            while (_preparedDirectories.Count > MaximumPreparedDirectories
                || retained > MaximumPreparedDirectoryItems)
            {
                retained -= _preparedDirectories.Last!.Value.Snapshot.Items.Count;
                _preparedDirectories.RemoveLast();
            }
        }
        return prepared;
    }

    private static ManagedFileItem[] PrepareDisplayOrder(IReadOnlyList<ManagedFileItem> source,
        IReadOnlyList<ManagedFileItem> previous, DisplaySortState state, PreparedDirectoryRows? prepared)
    {
        if (prepared is null || !ReferenceEquals(source, prepared.Entries))
            return BuildDisplayEntries(source, previous, state);
        return prepared.GetDisplayOrder(previous, state);
    }

    private sealed class PreparedDirectoryRows(DirectorySnapshot snapshot, bool hidden, bool extensions,
        ColumnDefinition[] columns, string culture, List<ManagedFileItem> entries)
    {
        private readonly object _sortGate = new();
        private DisplaySortState? _cachedSort;
        private ManagedFileItem[]? _cachedOrder;
        internal DirectorySnapshot Snapshot { get; } = snapshot;
        internal List<ManagedFileItem> Entries { get; } = entries;

        internal bool Matches(DirectorySnapshot current, bool showHidden, bool showExtensions,
            IReadOnlyList<ColumnDefinition> visibleColumns, string currentCulture, CancellationToken cancellationToken)
        {
            if (hidden != showHidden || extensions != showExtensions || culture != currentCulture
                || !string.Equals(Snapshot.Path, current.Path, StringComparison.OrdinalIgnoreCase)
                || Snapshot.Items.Count != current.Items.Count || !columns.SequenceEqual(visibleColumns))
                return false;
            if (ReferenceEquals(Snapshot, current)) return true;
            for (int index = 0; index < current.Items.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Snapshot.Items[index] != current.Items[index]) return false;
            }
            return true;
        }

        internal ManagedFileItem[] GetDisplayOrder(IReadOnlyList<ManagedFileItem> previous, DisplaySortState state)
        {
            // Name sorting is independent of the previous order. Metadata ties
            // can reuse an order only when it is still the one displayed by the
            // caller. A different previous order must resolve its ties again.
            // Group labels can change with the date, so never retain those sorts.
            bool reusable = state.GroupColumn is null;
            lock (_sortGate)
                if (reusable && _cachedSort == state && _cachedOrder is { } cached
                    && (state.SortColumnId == "Name" || ReferenceEquals(previous, cached)))
                    return cached;
            ManagedFileItem[] sorted = BuildDisplayEntries(Entries, previous, state);
            if (reusable)
            {
                lock (_sortGate)
                {
                    _cachedSort = state;
                    _cachedOrder = sorted;
                }
            }
            return sorted;
        }
    }
}
