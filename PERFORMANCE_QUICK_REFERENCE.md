# MultiExplorer Performance Optimization Quick Reference

## Documentation status

**Historical optimization checklist. Reviewed: 27 October 2026.**

This checklist belongs to the 16 October 2026 proposal. Its priorities and percentages are
estimates. Several suggestions are already implemented differently; inspect current source before
planning work.

Use [the maintained performance index](PERFORMANCE_INDEX.md),
[implementation status](IMPLEMENTATION_COMPLETE.md) and
[application architecture](docs/MultiExplorer-Application-Architecture.md) for current
implementation and verification references.

Example paths are placeholders. Use unique local temporary fixtures; network tests require a
disposable share designated for the current task.

## Original review

## Top 3 Quick Wins (Implement First)

### 1. Parallel SHA-256 Hashing in Sync

**File:** `FolderComparisonService.cs`  
**Change:** Add `Parallel.ForEach` for hash computation  
**Impact:** 40-60% faster sync with checksums on multi-core  
**Effort:** 45 minutes  
**Risk:** Low

```csharp
// Add to FolderComparisonService
var parallelOptions = new ParallelOptions
{
    MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2),
    CancellationToken = cancellationToken
};

Parallel.ForEach(filesToHash, parallelOptions, file =>
{
    var hash = ComputeSHA256(file, cancellationToken);
    hashResults.TryAdd(file.Path, hash);
});
```

---

### 2. Cache Network Path Detection

**File:** `ExplorerHost.cs`  
**Change:** Add LRU cache for `IsNetworkPath()` calls  
**Impact:** 5-15% improvement in folder ops and sync  
**Effort:** 20 minutes  
**Risk:** Very Low

**Current calls (found in):**

- `SelectionSizeCalculator.cs` line ~45
- `FolderComparisonService.cs` (multiple)
- `ManagedDetailsListView.cs` (icon loading)

---

### 3. Batch Icon Loading for Visible Items

**File:** `ManagedDetailsListView.cs`  
**Change:** Prioritize visible icons, load off-screen asynchronously  
**Impact:** 2-3x faster perceived response in large folders  
**Effort:** 45 minutes  
**Risk:** Low

**Key methods to modify:**

- Item rendering pipeline
- Icon cache loading
- Scroll viewport tracking

---

## Medium-Priority Items

### 4. Sort Key Memoization in Folder Comparison

**File:** `FolderComparisonService.cs`  
**Impact:** 5-10% faster sync on large folders (5k+)  
**Effort:** 30 minutes

### 5. Adaptive Details Pane Refresh

**File:** `DetailsPanel.cs` or `PanelView.cs`  
**Impact:** 10-20% CPU reduction on battery/low-end systems  
**Effort:** 25 minutes

### 6. Stream Pooling for Preview Handlers

**File:** `PreviewPane.cs`  
**Impact:** 10-20% fewer Gen2 collections  
**Effort:** 35 minutes

---

## Low-Priority Polishing

### 7. Column Width Memoization

**File:** `ManagedDetailsListView.cs`  
**Impact:** 10-15% faster resizes on large folders  
**Effort:** 25 minutes

### 8. StringBuilder Reuse in Path Operations

**File:** `PathBar.cs`, filter logic  
**Impact:** 5-10% GC pressure reduction  
**Effort:** 20 minutes

### 9. String Comparer Static Caching

**File:** `DirectorySnapshotCache.cs`  
**Impact:** Negligible (microseconds)  
**Effort:** 5 minutes

---

## Verification Checklist

After each optimization:

- [ ] Existing test suite passes
- [ ] No functional behavior changes
- [ ] Benchmark with release build (not debug)
- [ ] Test on large folder (50k+ items)
- [ ] Measure memory before/after (dotMemory or profiler)
- [ ] Verify on network paths
- [ ] Rapid nav/filter stress test

---

## Measurement Tools

**Command-line performance testing:**

```powershell
# Measure startup time
Measure-Command { & 'C:\path\to\MultiExplorer.exe' }

# Memory profiling
dotnet-trace collect --providers "Microsoft-Windows-DotNETRuntime:EventKeywords=0x4c14fccbd,Microsoft-Windows-DotNETRuntimePrivate:EventKeywords=0x4000b8e0" --duration 00:00:10 MultiExplorer.exe
```

**In-code measurement:**

```csharp
var sw = Stopwatch.StartNew();
// operation here
sw.Stop();
AppLog.Debug($"Operation took {sw.ElapsedMilliseconds}ms");
```

---

## Backward Compatibility

✅ **All changes are non-breaking:**

- No API changes
- No user-facing behavior changes
- No dependency upgrades
- Settings/config files unchanged
- Existing tests remain valid

---

## Expected Overall Impact

- Sync with checksums: **+40-60%** faster
- Large folder navigation: **+15-25%** faster
- Filtering: **+5-10%** faster
- GC pressure: **-10-20%** (fewer allocations)
- UI responsiveness under load: **+10-15%**

---

## Implementation Notes

1. **Start with optimization #1** (parallel hashing) — highest ROI
2. **Always use release builds** for benchmarking
3. **Test network paths specifically** — they're slower by design
4. **Preserve defaults** — don't add configuration unless necessary
5. **Document in architecture** if patterns change significantly

---

## Code Review Checklist

For each PR adding an optimization:

- [ ] Benchmark provided (before/after)
- [ ] Test coverage added/updated
- [ ] No performance regressions in other areas
- [ ] Thread-safety verified (if async/parallel)
- [ ] CancellationToken handling correct
- [ ] Exception handling appropriate
- [ ] Documentation updated (if architecture changes)
