using System.Globalization;

namespace MultiExplorer;

internal sealed partial class ManagedDetailsListView
{
    internal const int MaximumPreparedDirectories = 12;
    internal const int MaximumPreparedDirectoryItems = 400_000;
    private readonly object _preparedDirectoryGate = new();
    private readonly LinkedList<PreparedDirectoryRows> _preparedDirectories = new();
    private PreparedDirectoryRows? _preparedRows;
    private readonly LinkedList<(string Path, IDisposable Watch)> _recentFolderWatches = [];
    private readonly Dictionary<string, int> _retainedFolderSizes = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _navigationPreparationCancellation;
    private Task? _navigationPreparationTask;
    private string? _navigationPreparationPath;

    internal void PrepareNavigation(string path)
    {
        if (_ownedResourcesDisposed || !Path.IsPathFullyQualified(path) || ExplorerHost.IsNetworkPath(path)) return;
        if (string.Equals(path, _navigationPreparationPath, StringComparison.OrdinalIgnoreCase)
            && _navigationPreparationTask is { IsCompleted: false }) return;
        _navigationPreparationCancellation?.Cancel();
        _navigationPreparationCancellation?.Dispose();
        var cancellation = new CancellationTokenSource();
        _navigationPreparationCancellation = cancellation;
        _navigationPreparationPath = path;
        // Preparing a request must not replace the still-displayed folder's watch.
        try { RetainLocalFolderWatch(path); }
        catch (Exception error) when (error is ArgumentException or IOException
            or UnauthorizedAccessException or NotSupportedException)
        {
            AppLog.Debug(error, nameof(PrepareNavigation), "Could not monitor the requested folder before navigation.");
        }
        ColumnDefinition[] columns = _visibleColumns.ToArray();
        DisplaySortState sort = CaptureSortState();
        _navigationPreparationTask = PrepareNavigationAsync(path, _showHiddenItems,
            _showFileExtensions, columns, sort, cancellation.Token);
    }

    private async Task PrepareNavigationAsync(string path, bool hidden, bool extensions,
        ColumnDefinition[] columns, DisplaySortState sort, CancellationToken cancellationToken)
    {
        try
        {
            DirectorySnapshot snapshot = await _snapshotLoader(path, cancellationToken).ConfigureAwait(false);
            await Task.Run(() =>
            {
                PreparedDirectoryRows prepared = PrepareDirectoryRows(snapshot, hidden, extensions, columns, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (!prepared.TryGetCachedOrder(sort, out _)) prepared.GetDisplayOrder([], sort, new Dictionary<string, int>());
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        { /* A newer navigation request superseded this preparation. */ }
        catch (Exception error)
        {
            AppLog.Debug(error, nameof(PrepareNavigation), "The requested folder will be read through the normal navigation path.");
        }
    }

    internal bool IsLoadingDirectory(string path) =>
        _navigationPresentation.IsLoadingDirectory(path);

    private bool TryBindPreparedDirectory(DirectorySnapshot snapshot, bool hidden,
        bool extensions, IReadOnlyList<ColumnDefinition> columns, CancellationToken cancellationToken)
    {
        if (Disposing || !_navigationPresentation.CanAccept(snapshot.Path, cancellationToken)) return false;
        // Cached rows carry no calculated folder sizes; load them normally.
        if (_calculatedFolderSizes.Count > 0) return false;
        _retainedFolderSizes[snapshot.Path] = snapshot.Items.Count;
        TrimRetainedWatches();
        PreparedDirectoryRows? cached;
        lock (_preparedDirectoryGate)
            cached = _preparedDirectories.FirstOrDefault(candidate =>
                ReferenceEquals(candidate.Snapshot, snapshot)
                && candidate.MatchesConfiguration(snapshot, hidden, extensions, columns,
                    CultureInfo.CurrentCulture.Name));
        if (cached is null || !cached.TryGetCachedOrder(CaptureSortState(), out ManagedFileItem[] rows))
            return false;
        // Retain metadata ties from the last visit. A same-folder refresh can
        // reuse them only while that order is still the one on screen.
        if (_sortColumnId != "Name" && string.Equals(_navigationPresentation.DisplayedPath, snapshot.Path,
                StringComparison.OrdinalIgnoreCase) && !ReferenceEquals(_displayEntries, rows)) return false;
        lock (_preparedDirectoryGate)
        {
            _preparedDirectories.Remove(cached);
            _preparedDirectories.AddFirst(cached);
        }
        _preparedRows = cached;
        _entries = cached.Entries;
        BindDisplayEntries(CollectSelectedPaths(), rows);
        ApplyResponsiveColumnWidths();
        CompleteLoad(snapshot.Path, cancellationToken, success: true);
        return true;
    }

    private void ReleaseFolderWatches()
    {
        if (_folderWatchSubscription is { } active
            && !_recentFolderWatches.Any(item => ReferenceEquals(item.Watch, active))) active.Dispose();
        foreach (var item in _recentFolderWatches) item.Watch.Dispose();
        _recentFolderWatches.Clear();
        _retainedFolderSizes.Clear();
        _folderWatchSubscription = null;
        _watchedFolderPath = null;
    }

    private IDisposable RetainLocalFolderWatch(string path)
    {
        var node = _recentFolderWatches.First;
        while (node is not null && !string.Equals(node.Value.Path, path,
            StringComparison.OrdinalIgnoreCase)) node = node.Next;
        if (node is not null)
        {
            _recentFolderWatches.Remove(node);
            _recentFolderWatches.AddFirst(node);
            return node.Value.Watch;
        }
        IDisposable watch = CreateFolderWatch(path);
        _recentFolderWatches.AddFirst((path, watch));
        while (_recentFolderWatches.Count > MaximumPreparedDirectories)
        {
            var oldest = _recentFolderWatches.Last!;
            // The active folder remains monitored if several requests are
            // prepared before the browser accepts a navigation.
            if (ReferenceEquals(oldest.Value.Watch, _folderWatchSubscription)) oldest = oldest.Previous!;
            oldest.Value.Watch.Dispose();
            _retainedFolderSizes.Remove(oldest.Value.Path);
            _recentFolderWatches.Remove(oldest);
        }
        return watch;
    }

    private void TrimRetainedWatches()
    {
        long inactiveItems = _recentFolderWatches.Where(item =>
                !string.Equals(item.Path, _folderPath, StringComparison.OrdinalIgnoreCase))
            .Sum(item => (long)_retainedFolderSizes.GetValueOrDefault(item.Path));
        while (inactiveItems > MaximumPreparedDirectoryItems && _recentFolderWatches.Count > 1)
        {
            var node = _recentFolderWatches.Last!;
            if (string.Equals(node.Value.Path, _folderPath, StringComparison.OrdinalIgnoreCase)) node = node.Previous!;
            inactiveItems -= _retainedFolderSizes.GetValueOrDefault(node.Value.Path);
            _retainedFolderSizes.Remove(node.Value.Path);
            node.Value.Watch.Dispose();
            _recentFolderWatches.Remove(node);
        }
    }

    private IDisposable CreateFolderWatch(string path) => DirectorySnapshotCache.Watch(path, () =>
    {
        if (string.Equals(_folderPath, path, StringComparison.OrdinalIgnoreCase)) OnFolderSnapshotChanged();
    });

    private void CancelNavigationPreparation()
    {
        _navigationPreparationCancellation?.Cancel();
        _navigationPreparationCancellation?.Dispose();
        _navigationPreparationCancellation = null;
        _navigationPreparationPath = null;
        _navigationPreparationTask = null;
    }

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
        if (prepared is null && snapshot.ChangedItems is { Count: > 0 and <= 256 }
            && columns.All(static column => column.PropertyKey is null))
        {
            PreparedDirectoryRows? previous = candidates.FirstOrDefault(candidate =>
                candidate.Snapshot.Identity == snapshot.IncrementalBaseIdentity
                && candidate.MatchesConfiguration(snapshot, hidden, extensions, columns, culture));
            if (previous is not null)
                prepared = previous.ApplyChanges(snapshot, hidden, extensions, columns, culture, cancellationToken);
        }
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
        IReadOnlyList<ManagedFileItem> previous, DisplaySortState state, PreparedDirectoryRows? prepared,
        IReadOnlyDictionary<string, int> sortPriority)
    {
        ManagedFileItem[] rows = prepared is null || !ReferenceEquals(source, prepared.Entries)
            ? BuildDisplayEntries(source, previous, state, sortPriority) : prepared.GetDisplayOrder(previous, state, sortPriority);
        return state.GroupColumn is { } group && rows.Length >= VirtualizationThreshold
            ? AddVirtualGroupHeaders(rows, group) : rows;
    }

    private sealed class PreparedDirectoryRows(DirectorySnapshot snapshot, bool hidden, bool extensions,
        ColumnDefinition[] columns, string culture, List<ManagedFileItem> entries)
    {
        private readonly object _sortGate = new();
        private DisplaySortState? _cachedSort;
        private ManagedFileItem[]? _cachedOrder;
        private ManagedFileItem[]? _incrementalBaseOrder;
        private DisplaySortState? _incrementalBaseSort;
        private Dictionary<string, ManagedFileItem?>? _changedEntries;
        internal DirectorySnapshot Snapshot { get; } = snapshot;
        internal List<ManagedFileItem> Entries { get; } = entries;
        internal ColumnWidthMeasurement? ColumnWidths { get; set; }

        internal bool TryGetCachedOrder(DisplaySortState state, out ManagedFileItem[] rows)
        {
            lock (_sortGate)
            {
                if (state.GroupColumn is null
                    && _cachedSort == state && _cachedOrder is { } order)
                {
                    rows = order;
                    return true;
                }
            }
            rows = [];
            return false;
        }

        internal bool MatchesConfiguration(DirectorySnapshot current, bool showHidden, bool showExtensions,
            IReadOnlyList<ColumnDefinition> visibleColumns, string currentCulture) =>
            hidden == showHidden && extensions == showExtensions && culture == currentCulture
            && string.Equals(Snapshot.Path, current.Path, StringComparison.OrdinalIgnoreCase)
            && columns.SequenceEqual(visibleColumns);

        internal PreparedDirectoryRows ApplyChanges(DirectorySnapshot current, bool showHidden, bool showExtensions,
            IReadOnlyList<ColumnDefinition> visibleColumns, string currentCulture, CancellationToken cancellationToken)
        {
            var changed = new Dictionary<string, ManagedFileItem?>(StringComparer.OrdinalIgnoreCase);
            var cache = new RowDisplayValueCache();
            foreach ((string path, DirectorySnapshotItem? item) in current.ChangedItems!)
            {
                cancellationToken.ThrowIfCancellationRequested();
                changed[path] = item is { } value && (showHidden || (value.Attributes & FileAttributes.Hidden) == 0)
                    ? CreateEntry(value, showExtensions, [], cache) : null;
            }
            var updated = new List<ManagedFileItem>(Entries.Count + changed.Count);
            var applied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ManagedFileItem item in Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!changed.TryGetValue(item.FullPath, out ManagedFileItem? replacement)) updated.Add(item);
                else
                {
                    applied.Add(item.FullPath);
                    if (replacement is { } value) updated.Add(value);
                }
            }
            foreach ((string path, ManagedFileItem? item) in changed)
                if (!applied.Contains(path) && item is { } value) updated.Add(value);
            var prepared = new PreparedDirectoryRows(current, showHidden, showExtensions,
                visibleColumns.ToArray(), currentCulture, updated) { _changedEntries = changed };
            lock (_sortGate)
            {
                prepared._incrementalBaseOrder = _cachedOrder;
                prepared._incrementalBaseSort = _cachedSort;
            }
            return prepared;
        }

        internal bool Matches(DirectorySnapshot current, bool showHidden, bool showExtensions,
            IReadOnlyList<ColumnDefinition> visibleColumns, string currentCulture, CancellationToken cancellationToken)
        {
            if (!MatchesConfiguration(current, showHidden, showExtensions, visibleColumns, currentCulture)
                || Snapshot.Items.Count != current.Items.Count)
                return false;
            if (ReferenceEquals(Snapshot, current)) return true;
            for (int index = 0; index < current.Items.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Snapshot.Items[index] != current.Items[index]) return false;
            }
            return true;
        }

        internal ManagedFileItem[] GetDisplayOrder(IReadOnlyList<ManagedFileItem> previous, DisplaySortState state,
            IReadOnlyDictionary<string, int> sortPriority)
        {
            // Name sorting is independent of the previous order. Metadata ties
            // can reuse an order only when it is still the one displayed by the
            // caller. A different previous order must resolve its ties again.
            // Group labels can change with the date, so never retain those sorts.
            // Also never cache when sort priority is active (non-empty).
            bool reusable = state.GroupColumn is null && sortPriority.Count == 0;
            lock (_sortGate)
            {
                if (reusable && _cachedSort == state && _cachedOrder is { } cached
                    && (state.SortColumnId == "Name" || ReferenceEquals(previous, cached)))
                    return cached;
            }
            ManagedFileItem[] sorted;
            lock (_sortGate)
            {
                sorted = reusable && _incrementalBaseOrder is { } basis && _incrementalBaseSort == state
                    && _changedEntries is { } changes
                    && (state.SortColumnId == "Name" || ReferenceEquals(previous, basis))
                        ? MergeChangedOrder(basis, changes, state, Entries.Count)
                        : BuildDisplayEntries(Entries, previous, state, sortPriority);
                // Do not retain a chain of previous sorted arrays across refreshes.
                _incrementalBaseOrder = null;
                _incrementalBaseSort = null;
                _changedEntries = null;
            }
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

        private static ManagedFileItem[] MergeChangedOrder(ManagedFileItem[] basis,
            Dictionary<string, ManagedFileItem?> changes, DisplaySortState state, int count)
        {
            var ranks = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < basis.Length; index++)
                if (changes.ContainsKey(basis[index].FullPath)) ranks.TryAdd(basis[index].FullPath, index);
            var replacements = changes.Values.Where(static item => item.HasValue)
                .Select(static item => item!.Value).ToArray();
            Array.Sort(replacements, (left, right) => CompareIncremental(left,
                ranks.GetValueOrDefault(left.FullPath, int.MaxValue), right,
                ranks.GetValueOrDefault(right.FullPath, int.MaxValue), state));
            var result = new ManagedFileItem[count];
            int output = 0, replacement = 0;
            for (int index = 0; index < basis.Length; index++)
            {
                ManagedFileItem item = basis[index];
                if (changes.ContainsKey(item.FullPath)) continue;
                while (replacement < replacements.Length && CompareIncremental(
                           replacements[replacement], ranks.GetValueOrDefault(replacements[replacement].FullPath, int.MaxValue),
                           item, index, state) < 0)
                    result[output++] = replacements[replacement++];
                result[output++] = item;
            }
            while (replacement < replacements.Length) result[output++] = replacements[replacement++];
            return result;
        }

        private static int CompareIncremental(ManagedFileItem left, int leftRank,
            ManagedFileItem right, int rightRank, DisplaySortState state)
        {
            if ((state.SortColumnId != "Name" || !state.SortFoldersWithFilesByName)
                && left.IsDirectory != right.IsDirectory) return left.IsDirectory ? -1 : 1;
            int comparison = CompareEntries(in state, in left, in right);
            if (comparison != 0) return comparison;
            if (state.SortColumnId != "Name" && (comparison = leftRank.CompareTo(rightRank)) != 0)
                return comparison;
            if (left.IsDirectory != right.IsDirectory) return left.IsDirectory ? -1 : 1;
            return StringComparer.OrdinalIgnoreCase.Compare(left.OriginalOrderName, right.OriginalOrderName);
        }
    }

    private sealed record ColumnWidthMeasurement(int Dpi, int Leading, int RowCount,
        Font Font, string[] Columns, int[] Widths);
}
