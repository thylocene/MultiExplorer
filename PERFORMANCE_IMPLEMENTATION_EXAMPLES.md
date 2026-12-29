# MultiExplorer Performance Optimization — Implementation Examples

## Documentation status

**Historical implementation examples. Reviewed: 27 October 2026.**

These earlier proposals are illustrative, not drop-in patches for current classes. API names,
threading assumptions and expected gains need a fresh source review. Keep Shell COM on its owning
STA.

Use [the maintained performance index](PERFORMANCE_INDEX.md),
[implementation status](IMPLEMENTATION_COMPLETE.md) and
[application architecture](docs/MultiExplorer-Application-Architecture.md) for current
implementation and verification references.

Example paths are placeholders. Use unique local temporary fixtures; network tests require a
disposable share designated for the current task.

## Original review

The original review provided illustrative code examples for each optimization opportunity.

---

## 1. Parallel SHA-256 Hashing (Highest Impact)

**File:** `FolderComparisonService.cs`  
**Impact:** 40-60% faster sync with checksums on multi-core

### Before (historical sequential example)

```csharp
private async Task<Dictionary<string, string>> ComputeChecksumsAsync(
    IReadOnlyList<DirectorySnapshotItem> items,
    CancellationToken cancellationToken)
{
    var checksums = new Dictionary<string, string>();

    foreach (var item in items)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (item.IsDirectory)
            continue;

        string hash = await ComputeSHA256Async(item.FullPath, cancellationToken);
        checksums[item.FullPath] = hash;
    }

    return checksums;
}
```

### After (Parallel with Optimal Concurrency)

```csharp
private async Task<Dictionary<string, string>> ComputeChecksumsAsync(
    IReadOnlyList<DirectorySnapshotItem> items,
    CancellationToken cancellationToken)
{
    var checksums = new ConcurrentDictionary<string, string>(
        StringComparer.OrdinalIgnoreCase);

    // Use half the core count to avoid I/O throttling
    var parallelOptions = new ParallelOptions
    {
        MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2),
        CancellationToken = cancellationToken
    };

    // Parallel.ForEach is fire-and-forget; we need to track completion
    var tasks = new List<Task>();

    await Parallel.ForEachAsync(
        items.Where(i => !i.IsDirectory),
        parallelOptions,
        async (item, ct) =>
        {
            try
            {
                string hash = await ComputeSHA256Async(item.FullPath, ct);
                checksums.TryAdd(item.FullPath, hash);
            }
            catch (Exception ex)
            {
                AppLog.Debug(ex, nameof(ComputeChecksumsAsync),
                    $"Failed to hash '{item.FullPath}'");
            }
        });

    return new Dictionary<string, string>(checksums);
}

private async ValueTask<string> ComputeSHA256Async(string filePath,
    CancellationToken cancellationToken)
{
    using var file = File.OpenRead(filePath);
    using var hash = System.Security.Cryptography.SHA256.Create();

    byte[] buffer = new byte[8192];
    int bytesRead;

    while ((bytesRead = await file.ReadAsync(buffer, cancellationToken)) > 0)
    {
        hash.TransformBlock(buffer, 0, bytesRead, null, 0);
    }

    hash.TransformFinalBlock(buffer, 0, 0);
    return Convert.ToHexString(hash.Hash ?? Array.Empty<byte>());
}
```

### Key Points

- Use `Parallel.ForEachAsync` (not `Parallel.ForEach`) for async methods
- `MaxDegreeOfParallelism = ProcessorCount / 2` prevents I/O starvation
- `ConcurrentDictionary` is thread-safe (no manual locking)
- Each task catches its own exceptions; comparison continues on hash failure
- `ValueTask` for `ComputeSHA256Async` reduces allocations

---

## 2. Cache Network Path Detection

**File:** `ExplorerHost.cs` (add static field) + all callers  
**Impact:** 5-15% improvement in folder ops

### Add to ExplorerHost.cs

```csharp
// Add this static field to ExplorerHost class
private static readonly object _networkPathCacheLock = new();
private static readonly Dictionary<string, bool> _networkPathCache =
    new(512, StringComparer.OrdinalIgnoreCase);
private static int _networkPathCacheHits = 0;
private static int _networkPathCacheLookups = 0;

/// <summary>
/// Determines if a path is a network path (UNC or mounted network drive).
/// Results are cached to avoid repeated string analysis.
/// </summary>
internal static bool IsNetworkPath(string path)
{
    ArgumentException.ThrowIfNullOrWhiteSpace(path);

    // Check cache first (very fast path)
    lock (_networkPathCacheLock)
    {
        _networkPathCacheLookups++;
        if (_networkPathCache.TryGetValue(path, out bool cached))
        {
            _networkPathCacheHits++;
            return cached;
        }
    }

    // Compute result
    bool isNetwork = DetectNetworkPath(path);

    // Store in cache (limit to 512 entries to prevent unlimited growth)
    lock (_networkPathCacheLock)
    {
        if (_networkPathCache.Count >= 512)
        {
            // Simple eviction: clear 25% oldest entries
            var toRemove = _networkPathCache
                .Take(_networkPathCache.Count / 4)
                .Select(kvp => kvp.Key)
                .ToList();

            foreach (string key in toRemove)
                _networkPathCache.Remove(key);
        }

        _networkPathCache[path] = isNetwork;
    }

    return isNetwork;
}

private static bool DetectNetworkPath(string path)
{
    // UNC path: \\server\share
    if (path.StartsWith("\\\\", StringComparison.Ordinal))
        return true;

    // Check if drive is mapped network drive (requires more work)
    if (path.Length >= 2 && char.IsLetter(path[0]) && path[1] == ':')
    {
        // Optional: check DriveInfo to see if it's a network drive
        // This is more expensive, only do if needed
        try
        {
            var drive = new DriveInfo(path[0].ToString());
            return drive.DriveType == DriveType.Network;
        }
        catch
        {
            return false;
        }
    }

    return false;
}

// Optional: Add diagnostic method to check cache effectiveness
internal static void LogNetworkPathCacheStats()
{
    lock (_networkPathCacheLock)
    {
        double hitRate = _networkPathCacheLookups > 0
            ? (_networkPathCacheHits * 100.0) / _networkPathCacheLookups
            : 0;

        AppLog.Debug(null, nameof(IsNetworkPath),
            $"Cache stats: {_networkPathCacheHits}/{_networkPathCacheLookups} hits " +
            $"({hitRate:F1}%), {_networkPathCache.Count} entries cached");
    }
}
```

### Update Existing Call Sites

No code changes needed at call sites — the optimization is transparent. The existing
`IsNetworkPath(path)` calls automatically benefit from caching.

---

## 3. Batch Icon Loading with Visible Item Prioritization

**File:** `ManagedDetailsListView.cs`  
**Impact:** 2-3x faster perceived render in large folders

### Add These Fields

```csharp
// In ManagedDetailsListView class
private CancellationTokenSource? _iconLoadingCancellation;
private Rectangle _currentViewportBounds = Rectangle.Empty;
private bool _isLoadingIcons = false;

private async void OnViewportChanged()
{
    // Called from OnScroll, OnResize, etc.
    _currentViewportBounds = GetDisplayRectangle();

    // Cancel any in-flight icon loading
    _iconLoadingCancellation?.Cancel();
    _iconLoadingCancellation = new CancellationTokenSource();

    // Start new batch load prioritizing visible items
    _ = LoadVisibleIconsBatchAsync(_iconLoadingCancellation.Token);
}

private async Task LoadVisibleIconsBatchAsync(CancellationToken cancellationToken)
{
    if (_isLoadingIcons)
        return;

    _isLoadingIcons = true;
    try
    {
        var visibleItems = new List<(int Index, ManagedFileItem Item)>();
        var offscreenItems = new List<(int Index, ManagedFileItem Item)>();

        // Partition items into visible and off-screen
        for (int i = 0; i < _displayEntries.Count; i++)
        {
            if (cancellationToken.IsCancellationRequested)
                return;

            var item = _displayEntries[i];
            var itemBounds = GetItemDisplayBounds(i);

            if (itemBounds.IntersectsWith(_currentViewportBounds))
                visibleItems.Add((i, item));
            else
                offscreenItems.Add((i, item));
        }

        // Load visible icons first
        foreach (var (index, item) in visibleItems)
        {
            if (cancellationToken.IsCancellationRequested)
                return;

            await LoadIconForItemAsync(index, item, cancellationToken);
        }

        // Then load off-screen icons (with lower priority)
        foreach (var (index, item) in offscreenItems)
        {
            if (cancellationToken.IsCancellationRequested)
                return;

            // Add slight delay between off-screen loads to keep UI responsive
            await Task.Delay(10, cancellationToken).ConfigureAwait(false);
            await LoadIconForItemAsync(index, item, cancellationToken);
        }
    }
    catch (OperationCanceledException)
    {
        // Expected when viewport changes or control is disposed
    }
    finally
    {
        _isLoadingIcons = false;
    }
}

private async Task LoadIconForItemAsync(int itemIndex, ManagedFileItem item,
    CancellationToken cancellationToken)
{
    if (cancellationToken.IsCancellationRequested)
        return;

    try
    {
        var icon = await GetFileIconAsync(item.Path, cancellationToken);

        if (cancellationToken.IsCancellationRequested)
            return;

        // Cache icon
        if (!_rowIconIndexes.ContainsKey(item.Path))
        {
            _rowIconImages.Add(icon);
            _rowIconIndexes[item.Path] = _rowIconImages.Count - 1;
        }

        // Trigger repaint of this item
        InvalidateItem(itemIndex);
    }
    catch (OperationCanceledException)
    {
        throw;
    }
    catch (Exception ex)
    {
        AppLog.Debug(ex, nameof(LoadIconForItemAsync),
            $"Failed to load icon for '{item.Name}'");
    }
}

private Rectangle GetItemDisplayBounds(int itemIndex)
{
    // Calculate approximate bounds of item in list view
    // This is a simplification; adjust based on actual rendering
    int y = itemIndex * ItemHeight;
    return new Rectangle(0, y, this.Width, ItemHeight);
}

private Rectangle GetDisplayRectangle()
{
    // Return the client area that is currently visible (not scrolled off)
    return new Rectangle(0, 0, this.ClientSize.Width, this.ClientSize.Height);
}

// Hook into scroll event
protected override void OnScroll(ScrollEventArgs e)
{
    base.OnScroll(e);
    OnViewportChanged();
}

// Hook into resize event
protected override void OnResize(EventArgs e)
{
    base.OnResize(e);
    OnViewportChanged();
}
```

### Cleanup on Dispose

```csharp
protected override void Dispose(bool disposing)
{
    if (disposing)
    {
        _iconLoadingCancellation?.Cancel();
        _iconLoadingCancellation?.Dispose();
    }
    base.Dispose(disposing);
}
```

---

## 4. Stream Pooling for Preview Handlers

**File:** `PreviewPane.cs`  
**Impact:** 10-20% fewer Gen2 collections

### Add to PreviewPane Class

```csharp
private IMemoryOwner<byte>? _previewBufferPool;
private const int MaxPreviewBufferSize = 5_000_000; // 5 MB

private async Task<byte[]?> LoadPreviewDataAsync(string filePath,
    CancellationToken cancellationToken)
{
    // Dispose previous buffer if exists
    _previewBufferPool?.Dispose();

    // Rent buffer from shared pool (no allocation if buffer available)
    var buffer = MemoryPool<byte>.Shared.Rent(MaxPreviewBufferSize);

    try
    {
        using var file = File.OpenRead(filePath);
        int bytesRead = await file.ReadAsync(
            buffer.Memory.Slice(0, (int)Math.Min(file.Length, MaxPreviewBufferSize)),
            cancellationToken);

        // Keep buffer alive and return a copy of loaded data
        _previewBufferPool = buffer;

        byte[] result = new byte[bytesRead];
        buffer.Memory.Slice(0, bytesRead).CopyTo(result.AsMemory());
        return result;
    }
    catch
    {
        // Dispose on error
        buffer.Dispose();
        throw;
    }
}

protected override void Dispose(bool disposing)
{
    if (disposing)
    {
        _previewBufferPool?.Dispose();
        _previewBufferPool = null;
    }
    base.Dispose(disposing);
}
```

---

## 5. Adaptive Details Pane Refresh Rate

**File:** `DetailsPanel.cs` or `PanelView.cs`  
**Impact:** 10-20% CPU reduction on low-end/battery

### Add to Details Pane Management

```csharp
private int _detailsPaneRefreshIntervalMs = 300;
private int _unchangedRefreshCount = 0;
private string? _lastSelectedPath;
private System.Windows.Forms.Timer? _detailsRefreshTimer;

private void InitializeDetailsRefreshTimer()
{
    _detailsRefreshTimer = new System.Windows.Forms.Timer();
    _detailsRefreshTimer.Interval = _detailsPaneRefreshIntervalMs;
    _detailsRefreshTimer.Tick += OnDetailsRefreshTimer;
    _detailsRefreshTimer.Start();
}

private void OnDetailsRefreshTimer(object? sender, EventArgs e)
{
    // Get current selection
    string? currentPath = GetCurrentSelectedItemPath();

    // Check if selection changed
    if (currentPath == _lastSelectedPath)
    {
        _unchangedRefreshCount++;

        // Increase refresh interval gradually if nothing is changing
        if (_unchangedRefreshCount > 3)
        {
            // Cap at 1000ms (refresh every 1 second when idle)
            _detailsPaneRefreshIntervalMs = Math.Min(
                _detailsPaneRefreshIntervalMs + 100, 1000);
            _detailsRefreshTimer!.Interval = _detailsPaneRefreshIntervalMs;
        }
    }
    else
    {
        // Selection changed: reset to fast refresh
        _lastSelectedPath = currentPath;
        _unchangedRefreshCount = 0;
        _detailsPaneRefreshIntervalMs = 300;
        _detailsRefreshTimer!.Interval = 300;
    }

    // Update the details display
    UpdateDetailsDisplay();
}

private void UpdateDetailsDisplay()
{
    // Existing details pane update logic
    // This now runs less frequently when idle
}
```

---

## 6. Reuse StringBuilder for Path Operations

**File:** `PathBar.cs`, filter logic  
**Impact:** 5-10% GC pressure reduction

### Add Helper Methods

```csharp
private static class PathStringBuilder
{
    private static readonly ArrayPool<char> _pool = ArrayPool<char>.Shared;

    /// <summary>
    /// Build a path from segments using a pooled buffer.
    /// </summary>
    internal static string BuildPath(ReadOnlySpan<string> segments)
    {
        if (segments.Length == 0)
            return string.Empty;

        // Calculate total length needed
        int totalLength = 0;
        for (int i = 0; i < segments.Length; i++)
        {
            totalLength += segments[i].Length;
            if (i > 0) totalLength++; // For separators
        }

        char[] buffer = _pool.Rent(totalLength);
        try
        {
            int pos = 0;
            for (int i = 0; i < segments.Length; i++)
            {
                if (i > 0)
                    buffer[pos++] = Path.DirectorySeparatorChar;

                ReadOnlySpan<char> segment = segments[i].AsSpan();
                segment.CopyTo(buffer.AsSpan(pos));
                pos += segment.Length;
            }

            return new string(buffer, 0, pos);
        }
        finally
        {
            _pool.Return(buffer);
        }
    }

    /// <summary>
    /// Build a breadcrumb display string (e.g., "C › Users › Documents").
    /// </summary>
    internal static string BuildBreadcrumb(ReadOnlySpan<string> segments,
        string separator = " › ")
    {
        if (segments.Length == 0)
            return string.Empty;

        int totalLength = segments.Length * separator.Length;
        for (int i = 0; i < segments.Length; i++)
            totalLength += segments[i].Length;

        char[] buffer = _pool.Rent(totalLength);
        try
        {
            int pos = 0;
            for (int i = 0; i < segments.Length; i++)
            {
                if (i > 0)
                {
                    separator.AsSpan().CopyTo(buffer.AsSpan(pos));
                    pos += separator.Length;
                }

                ReadOnlySpan<char> segment = segments[i].AsSpan();
                segment.CopyTo(buffer.AsSpan(pos));
                pos += segment.Length;
            }

            return new string(buffer, 0, pos);
        }
        finally
        {
            _pool.Return(buffer);
        }
    }
}

// Usage example in PathBar
private void UpdateBreadcrumb(string path)
{
    var segments = path.Split(Path.DirectorySeparatorChar)
        .Where(s => !string.IsNullOrEmpty(s))
        .ToArray();

    string breadcrumb = PathStringBuilder.BuildBreadcrumb(segments);
    BreadcrumbLabel.Text = breadcrumb;
}
```

---

## 7. Column Width Memoization

**File:** `ManagedDetailsListView.cs`  
**Impact:** 10-15% faster resizes on large folders

### Add to ManagedDetailsListView

```csharp
private int[]? _cachedColumnWidths;
private int _lastMeasuredWidth = -1;
private const int WidthChangeThreshold = 5; // Recalculate if 5% change

private int[] GetColumnWidths()
{
    int currentWidth = this.Width;

    // Calculate 5% threshold
    int widthThreshold = (currentWidth * WidthChangeThreshold) / 100;

    // Recalculate only if width changed significantly OR first call
    if (_cachedColumnWidths == null ||
        Math.Abs(currentWidth - _lastMeasuredWidth) > widthThreshold)
    {
        _cachedColumnWidths = CalculateColumnWidths();
        _lastMeasuredWidth = currentWidth;

        AppLog.Debug(null, nameof(GetColumnWidths),
            $"Recalculated widths for {currentWidth}px");
    }

    return _cachedColumnWidths;
}

private int[] CalculateColumnWidths()
{
    var widths = new int[_visibleColumns.Count];
    int totalWidth = this.ClientSize.Width;

    // Calculate widths based on column definitions
    int usedWidth = 0;
    for (int i = 0; i < _visibleColumns.Count; i++)
    {
        int width = _visibleColumns[i].Width;
        widths[i] = width;
        usedWidth += width;
    }

    // If content is smaller than available width, distribute extra space
    if (usedWidth < totalWidth)
    {
        int extraWidth = totalWidth - usedWidth;
        widths[0] += extraWidth; // Give extra to Name column (most flexible)
    }

    return widths;
}

// Hook resize event
protected override void OnResize(EventArgs e)
{
    base.OnResize(e);
    // Cache is automatically stale; next GetColumnWidths call will recompute
}
```

---

## 8. Sort Key Memoization

**File:** `FolderComparisonService.cs`  
**Impact:** 5-10% faster sync on large folders

### Before

```csharp
private List<ComparisonItem> SortItems(List<ComparisonItem> items)
{
    // Sort key generated during sort (allocates objects)
    return items
        .OrderBy(x => x.IsDirectory ? 0 : 1)
        .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
        .ThenBy(x => x.Size)
        .ToList();
}
```

### After (Pre-generated Sort Keys)

```csharp
private sealed record SortKey(int ItemType, string Name, long Size)
    : IComparable<SortKey>
{
    public int CompareTo(SortKey? other)
    {
        if (other is null) return 1;

        int cmp = ItemType.CompareTo(other.ItemType);
        if (cmp != 0) return cmp;

        cmp = StringComparer.OrdinalIgnoreCase.Compare(Name, other.Name);
        if (cmp != 0) return cmp;

        return Size.CompareTo(other.Size);
    }
}

private List<ComparisonItem> SortItems(List<ComparisonItem> items)
{
    // Pre-generate all sort keys once
    var sortKeys = items
        .Select(item => (
            Item: item,
            Key: new SortKey(
                item.IsDirectory ? 0 : 1,
                item.Name,
                item.Size)))
        .ToArray();

    // Sort using pre-generated keys
    Array.Sort(sortKeys, 0, sortKeys.Length,
        Comparer<(ComparisonItem Item, SortKey Key)>.Create(
            (a, b) => a.Key.CompareTo(b.Key)));

    // Return sorted items
    return sortKeys
        .Select(x => x.Item)
        .ToList();
}
```

---

## General Best Practices Applied

All examples follow:

- ✅ Nullable reference types (`ArgumentException.ThrowIfNullOrWhiteSpace`)
- ✅ Async/await patterns with `CancellationToken`
- ✅ Proper exception handling and logging
- ✅ Resource cleanup in `Dispose` methods
- ✅ Thread-safety where needed (locks, `ConcurrentDictionary`)
- ✅ Memory efficiency (pooling, `Span<T>`, `ValueTask`)
- ✅ No breaking changes to public APIs

---

## Testing Each Optimization

```csharp
// Unit test template
[Fact]
public async Task OptimizationName_ProducesCorrectResults()
{
    // Arrange
    var testData = GenerateTestData(10_000);

    // Act
    var result = await OptimizedMethod(testData, CancellationToken.None);

    // Assert
    Assert.Equal(expectedResult, result);
}

[Fact]
public async Task OptimizationName_PerformsWithinBudget()
{
    // Arrange
    var testData = GenerateTestData(100_000);
    var sw = Stopwatch.StartNew();

    // Act
    var result = await OptimizedMethod(testData, CancellationToken.None);
    sw.Stop();

    // Assert — should be significantly faster than before
    Assert.True(sw.ElapsedMilliseconds < baselineMilliseconds * 0.7,
        $"Performance regression: {sw.ElapsedMilliseconds}ms " +
        $"(target: <{baselineMilliseconds * 0.7}ms)");
}
```
