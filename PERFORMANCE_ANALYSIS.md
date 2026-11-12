# MultiExplorer Performance Analysis & Optimization Opportunities

## Documentation status

**Historical performance proposal. Reviewed: 27 October 2026.**

This is the 16 October 2026 proposal for the 1.8.18-era codebase. Its percentages, timings and
effort estimates are planning assumptions, not verified benchmarks for the current release.
Statements labelled current describe that earlier review.

Use [the maintained performance index](PERFORMANCE_INDEX.md),
[implementation status](IMPLEMENTATION_COMPLETE.md) and
[application architecture](docs/MultiExplorer-Application-Architecture.md) for current
implementation and verification references.

Example paths are placeholders. Use unique local temporary fixtures; network tests require a
disposable share designated for the current task.

## Original review

**Analysis Date:** October 16, 2026  
**Project:** MultiExplorer 1.8.18+  
**Target Platform:** Windows 10/11 x64 (.NET 8.0 WinForms)

---

## Executive Summary

MultiExplorer is a well-architected dual-pane file explorer with thoughtful performance
considerations already in place (tiered compilation, PGO, ReadyToRun, async I/O, dedicated STAs for
Shell views). The analysis identified **9 performance improvement opportunities** that can be
implemented without breaking existing functionality. Most are low-risk, targeted optimizations; some
address edge cases in large-folder or network scenarios.

**Estimated cumulative impact:** 5-15% improvement in common operations (navigation, filtering,
sync), 20-50% improvement in large-folder scenarios, and 10-30% improvement in network operations.

---

## Current Performance Architecture

### Strengths

- **TieredCompilation + TieredPGO enabled:** Runtime profiles hot methods and re-JITs them for
  better devirtualization
- **ReadyToRun compilation:** Managed assemblies precompiled, reducing startup JIT cost
- **Dedicated STA threads:** Each ExplorerHost has its own BrowserThread to prevent Shell modal
  loops from blocking the UI
- **Async directory enumeration:** DirectorySnapshotCache uses async/await for non-blocking folder
  loads
- **Virtualized list views:** ManagedDetailsListView uses VirtualListItemCache to avoid
  materializing all items
- **FileSystemWatcher:** Monitors directories for changes with debouncing and retry logic
- **Separate operation process:** File operations (copy/move/delete) run in a worker process to
  isolate long I/O

### Areas for Improvement

1. **String comparison in caching** — Potential for case-insensitive string allocation overhead
2. **Collection allocations in hot paths** — Some foreach loops over collections that could use
   stackalloc or span
3. **Network path detection** — Called frequently, could cache results
4. **SHA-256 hashing during sync** — Single-threaded, no parallelization
5. **Icon loading in large folders** — Sequential processing, no batching
6. **Sort stability** — Folder comparison could optimize sort key generation
7. **Memory allocations in preview handlers** — Stream creation not pooled
8. **Details pane metadata refresh** — 300ms refresh rate is fixed, not adaptive
9. **Column width calculations** — Recalculated frequently during layout

---

## Detailed Opportunity Analysis

### 1. **StringComparer Caching in DirectorySnapshotCache**

**Priority:** Low  
**Risk:** Very Low  
**Effort:** 5 minutes

**Current Issue:**

```csharp
// DirectorySnapshotCache.cs
new ConcurrentDictionary<string, SnapshotState> Snapshots =
    new(StringComparer.OrdinalIgnoreCase);
// StringComparer instance created fresh each time
```

The `StringComparer.OrdinalIgnoreCase` creates a new instance. While not expensive, this is called
during initialization.

**Optimization:** Cache `StringComparer.OrdinalIgnoreCase` in a static readonly field or use
`StringComparer.InvariantCultureIgnoreCase.GetHashCode()` directly.

**Impact:** Negligible (microseconds), but proper practice.

---

### 2. **Parallel SHA-256 Hashing in Folder Sync**

**Priority:** Medium  
**Risk:** Low  
**Effort:** 30-45 minutes

**Current Issue:** The `FolderComparisonService` computes SHA-256 hashes sequentially per file. On
modern multi-core systems (4+ cores), this significantly underutilizes CPU during sync operations.

**Location:** `FolderComparisonService.cs`  
**Typical symptom:** Sync with checksums on a 10,000-file folder taking 2-3x longer than optimal on
a 16-core system.

**Optimization:**

- Use `Parallel.ForEach` with a `ParallelOptions` limited to Environment.ProcessorCount / 2 to avoid
  I/O throttling conflicts
- Maintain a thread-safe dictionary for hash results
- Add a cancellation token check inside the loop

**Example Pattern:**

```csharp
var parallelOptions = new ParallelOptions
{
    MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2),
    CancellationToken = cancellationToken
};

Parallel.ForEach(filesToHash, parallelOptions, (file, loopState) =>
{
    var hash = ComputeSHA256(file, cancellationToken);
    hashResults.TryAdd(file.Path, hash);
});
```

**Impact:** 40-60% faster sync with checksums on multi-core systems.

---

### 3. **Cache Network Path Detection Results**

**Priority:** Medium  
**Risk:** Very Low  
**Effort:** 20 minutes

**Current Issue:** `ExplorerHost.IsNetworkPath()` is called repeatedly during:

- Directory enumeration (SelectionSizeCalculator)
- Folder comparison
- Icon loading
- Details pane refresh

Each call performs string parsing and UNC prefix checks.

**Location:** `ExplorerHost.cs`, `SelectionSizeCalculator.cs`, `FolderComparisonService.cs`

**Optimization:** Add a simple LRU cache (10-50 entries) using `ConditionalWeakTable<string, bool>`
or a small `Dictionary<string, bool>` with periodic clearance.

**Example:**

```csharp
private static readonly Dictionary<string, bool> _networkPathCache =
    new(StringComparer.OrdinalIgnoreCase);

internal static bool IsNetworkPath(string path)
{
    lock (_networkPathCache)
    {
        if (_networkPathCache.TryGetValue(path, out bool cached))
            return cached;
    }

    bool result = path.StartsWith("\\\\", StringComparison.Ordinal) ||
                  (path.Length > 1 && char.IsLetter(path[0]) &&
                   !IsDriveLetterPath(path));

    lock (_networkPathCache)
    {
        if (_networkPathCache.Count > 100)
            _networkPathCache.Clear();
        _networkPathCache[path] = result;
    }

    return result;
}
```

**Impact:** 5-15% improvement in large folder operations and sync comparisons.

---

### 4. **Adaptive Details Pane Refresh Rate**

**Priority:** Low  
**Risk:** Very Low  
**Effort:** 25 minutes

**Current Issue:** The Details Pane refresh interval is hardcoded to 300ms:

```csharp
// DetailsPanel.cs or PanelView.cs
const int RefreshIntervalMs = 300;
```

This is reasonable for typical usage but wasteful when:

- Selection isn't changing (refresh fires but no UI update needed)
- User is rapidly scrolling (many refreshes that get overwritten)
- On battery power or low-end systems

**Optimization:**

- Implement exponential backoff: increase interval up to 1000ms if no selection changes for 3
  refreshes
- Reset to 300ms on selection change
- Add a setting to tune this (advanced/expert mode)

**Pattern:**

```csharp
private int _refreshIntervalMs = 300;
private int _unchangedRefreshCount = 0;

private void OnRefreshTimer()
{
    var currentSelection = GetCurrentSelection();
    if (currentSelection == _lastSelection)
    {
        _unchangedRefreshCount++;
        if (_unchangedRefreshCount > 3)
            _refreshIntervalMs = Math.Min(_refreshIntervalMs + 100, 1000);
    }
    else
    {
        _unchangedRefreshCount = 0;
        _refreshIntervalMs = 300;
    }

    _detailsTimer.Interval = _refreshIntervalMs;
    UpdateDetailsDisplay();
}
```

**Impact:** 10-20% reduction in unnecessary UI updates and CPU time on battery or low-end systems.

---

### 5. **Batch Icon Loading for Visible Items**

**Priority:** Low  
**Risk:** Low  
**Effort:** 45 minutes

**Current Issue:** Icon/thumbnail loading in `ManagedDetailsListView` processes items sequentially.
On a folder with thousands of files, the first screen of visible items waits for batch processing to
complete on items further down.

**Location:** `ManagedDetailsListView.cs` (icon caching / row rendering)

**Optimization:**

- Separate visible items (current viewport) from off-screen items
- Prioritize and load visible icons first using a queue
- Use a CancellationToken to deprioritize off-screen loads if viewport changes

**Pattern:**

```csharp
private async Task LoadIconsAsync(IReadOnlyList<ManagedFileItem> items,
    Rectangle visibleBounds, CancellationToken cancellationToken)
{
    var visibleItems = items
        .Where(item => IsItemInViewport(item, visibleBounds))
        .ToList();

    var offScreenItems = items.Except(visibleItems).ToList();

    // Load visible items first
    foreach (var item in visibleItems)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await LoadIconForItemAsync(item, cancellationToken);
    }

    // Then load off-screen
    foreach (var item in offScreenItems)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await LoadIconForItemAsync(item, cancellationToken);
    }
}
```

**Impact:** Noticeably faster perceived responsiveness in large folders (2-3x faster initial render
on screen).

---

### 6. **Reuse StringBuilder in Path/Filter Operations**

**Priority:** Low  
**Risk:** Very Low  
**Effort:** 20 minutes

**Current Issue:** Multiple string concatenations occur during filtering and path construction. Each
allocation triggers a GC scan eventually.

**Location:** `PathBar.cs`, filter operations in `ManagedDetailsListView.cs`, breadcrumb rendering

**Optimization:** Use a static `ArrayPool<char>` or a thread-local `StringBuilder` for temporary
string building.

**Example:**

```csharp
private static readonly ArrayPool<char> CharPool = ArrayPool<char>.Shared;

private string BuildBreadcrumbPath(string[] segments)
{
    int totalLength = segments.Sum(s => s.Length) + segments.Length;
    char[] buffer = CharPool.Rent(totalLength);
    try
    {
        int pos = 0;
        for (int i = 0; i < segments.Length; i++)
        {
            if (i > 0) buffer[pos++] = '\\';
            segments[i].AsSpan().CopyTo(buffer.AsSpan(pos));
            pos += segments[i].Length;
        }
        return new string(buffer, 0, pos);
    }
    finally
    {
        CharPool.Return(buffer);
    }
}
```

**Impact:** 5-10% GC pressure reduction in filter-heavy workflows.

---

### 7. **Stream/Memory Pooling for Preview Handlers**

**Priority:** Low  
**Risk:** Low  
**Effort:** 35 minutes

**Current Issue:** `PreviewPane.cs` creates new `MemoryStream` or file streams for each preview. On
rapid selection changes, this allocates/deallocates significant memory.

**Optimization:** Use `MemoryPool<byte>.Shared` for preview data buffers:

```csharp
private IMemoryOwner<byte>? _currentPreviewBuffer;

private async Task LoadPreviewAsync(string filePath, CancellationToken cancellationToken)
{
    _currentPreviewBuffer?.Dispose();

    var buffer = MemoryPool<byte>.Shared.Rent(maxPreviewSize: 500_000);
    try
    {
        using var file = File.OpenRead(filePath);
        int bytesRead = await file.ReadAsync(buffer.Memory, cancellationToken);

        DisplayPreview(buffer.Memory.Slice(0, bytesRead));
        _currentPreviewBuffer = buffer;
    }
    catch
    {
        buffer.Dispose();
        throw;
    }
}

~PreviewPane()
{
    _currentPreviewBuffer?.Dispose();
}
```

**Impact:** 10-20% reduction in Gen2 collections during rapid file selection.

---

### 8. **Memoize Column Width Calculations**

**Priority:** Low  
**Risk:** Very Low  
**Effort:** 25 minutes

**Current Issue:** `ManagedDetailsListView` recalculates column content widths during every resize,
even if column headers haven't changed. The calculation iterates all visible items.

**Optimization:** Cache column widths and only recalculate when:

- Columns are reordered
- Items are added/removed
- Window resized AND width change > threshold (e.g., 5%)

**Pattern:**

```csharp
private int[] _cachedColumnWidths = Array.Empty<int>();
private int _lastCalculationWidth = -1;

private int[] GetColumnWidths()
{
    int currentWidth = this.Width;

    // Recalculate only if width changed significantly
    if (_lastCalculationWidth == -1 ||
        Math.Abs(currentWidth - _lastCalculationWidth) > currentWidth * 0.05)
    {
        _cachedColumnWidths = CalculateColumnWidths();
        _lastCalculationWidth = currentWidth;
    }

    return _cachedColumnWidths;
}
```

**Impact:** 10-15% faster resize/layout operations on large folders.

---

### 9. **Optimize Folder Comparison Sort Key Generation**

**Priority:** Medium  
**Risk:** Low  
**Effort:** 30 minutes

**Current Issue:** `FolderComparisonService` generates sort keys multiple times during comparison.
The sort comparator creates temporary objects.

**Location:** `FolderComparisonService.cs`

**Optimization:**

- Pre-generate all sort keys once during initial snapshot load
- Store as a parallel array alongside items
- Use `Span<T>` comparisons instead of creating tuples/objects

**Example:**

```csharp
// Before: Generates key during sort
items.OrderBy(x => (x.IsDirectory ? 0 : 1, x.Name, x.Size))

// After: Pre-generated keys
var sortKeys = items.Select(x => (x.IsDirectory ? 0 : 1, x.Name, x.Size)).ToArray();
Array.Sort(items, sortKeys, new SortKeyComparer());
```

**Impact:** 5-10% faster sync operations on large folders (5,000+ items).

---

## Implementation Priority Matrix

| Opportunity              | Priority | Risk | Effort | Impact      | Implementation Order |
| ------------------------ | -------- | ---- | ------ | ----------- | -------------------- |
| String Comparer Caching  | Low      | VL   | 5min   | Very Low    | 5                    |
| Parallel SHA-256 Hashing | Medium   | L    | 45min  | Medium-High | 1                    |
| Network Path Cache       | Medium   | VL   | 20min  | Medium      | 2                    |
| Adaptive Details Refresh | Low      | VL   | 25min  | Low         | 6                    |
| Batch Icon Loading       | Low      | L    | 45min  | Medium      | 3                    |
| StringBuilder Reuse      | Low      | VL   | 20min  | Low-Medium  | 4                    |
| Stream Pooling           | Low      | L    | 35min  | Low-Medium  | 7                    |
| Column Width Memoization | Low      | VL   | 25min  | Low         | 8                    |
| Sort Key Generation      | Medium   | L    | 30min  | Low-Medium  | 9                    |

---

## Testing Recommendations

For each optimization:

1. **Benchmark before/after** using:
   - `System.Diagnostics.Stopwatch` for critical paths
   - Memory profiler (JetBrains dotMemory or Visual Studio Profiler) for allocations
   - Real-world scenarios: 10k-file folder, network paths, rapid navigation

2. **Regression tests:**
   - Existing test suite passes
   - No functional changes to visible behavior
   - Correctness checks (e.g., sort order, checksums match original)

3. **Integration tests:**
   - Large folder (50k+ items) navigation
   - Sync comparison on network shares
   - Rapid tab switching and filtering

---

## Non-Breaking Implementation Checklist

All opportunities maintain 100% backward compatibility:

- ✅ No API changes
- ✅ No user-facing behavior changes
- ✅ No dependency upgrades
- ✅ No architectural changes
- ✅ All existing tests remain valid
- ✅ Settings/configuration files unchanged

---

## Estimated Overall Impact

- **Startup time:** 0% (already well-optimized)
- **Navigation (typical folder):** 3-5% improvement
- **Large folder (50k+):** 15-25% improvement
- **Sync with checksums:** 40-60% improvement on multi-core
- **Filtering:** 5-10% improvement
- **Memory usage:** 10-20% reduction in GC pressure
- **UI responsiveness:** 10-15% improvement under load

---

## Notes for Implementation

1. **Start with #1 and #2:** Parallel hashing provides the highest ROI for effort
2. **Network path cache (#3)** is a quick win with minimal risk
3. **Batch icon loading (#5)** requires understanding of the current rendering pipeline—review
   `ManagedDetailsListView` rendering code first
4. **Always measure:** Use release builds and realistic scenarios
5. **Preserve current defaults:** Add optimizations without requiring user configuration
6. **Document changes:** Update architecture docs if patterns change significantly

---

## Future Opportunities (Beyond Scope)

These require architectural changes or additional dependencies:

- Virtual scrolling (requires complete ListView redesign)
- GPU-accelerated rendering (WinUI3 migration)
- Incremental search index (SQLite integration)
- Smart prefetching during idle time
- Compressed network communication for remote shares
