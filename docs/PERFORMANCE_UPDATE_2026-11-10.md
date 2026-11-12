# Application performance update — 10 November 2026

**Baseline:** Debug 1.8.118  
**Updated build:** Debug 1.8.119  
**Runtime for both:** .NET 8.0.33, Windows x64

This pass reviewed startup, shared folder loading, filtering, rendering, search, comparison,
archives and file operations. The implemented changes reduce repeated work in shared directory
scans and refreshes, file-change dispatch and search. They do not change file-operation policies.

## Controlled component measurements

The same component workloads run against the saved baseline application assembly and the final
application assembly in separate test-host processes. Both use the same dependencies and runtime.
Timed loops have one warm-up and seven samples; the table reports their medians. Test data and
diagnostics use uniquely named local system-temporary folders. No network share is involved.

| Workload | Before | After |
| --- | ---: | ---: |
| Scan 5,002 local directory entries | 11.705 ms | 6.691 ms |
| Match 100,000 names, literal `report` | 13.803 ms | 3.369 ms |
| Match 100,000 names, wildcard/AND/exclusion expression | 41.158 ms | 14.903 ms |
| Match 100,000 names, exclusion only | 30.860 ms | 10.060 ms |
| Match 100,000 names, empty expression | 9.407 ms | 0.823 ms |
| 100,000 search-counter cycles, four updates each | 50.444 ms | 21.701 ms |
| Reuse unchanged 50,000-row Date modified order | 112.165 ms | <0.01 ms |
| Reuse unchanged 50,000-row Size order | 72.286 ms | <0.01 ms |
| Reuse unchanged 50,000-row Type order | 63.007 ms | <0.01 ms |

The metadata-order measurements isolate reuse of an already prepared, sorted array. They exclude
enumeration, initial sorting, UI binding and painting. The scan uses actual local files; its timing
excludes fixture creation and native Shell enumeration. Filename matching uses existing strings;
the counter loop excludes filesystem work. These are warm Debug component measurements, not whole
application startup times, disk throughput or a uniform application-wide speedup.

| Managed allocation per timed workload | Before | After |
| --- | ---: | ---: |
| Scan 5,002 entries | 2,587,696 bytes | 2,107,448 bytes |
| Match 100,000 literal names | 25,600,000 bytes | 0 bytes |
| Match 100,000 wildcard/AND/exclusion names | 30,400,000 bytes | 0 bytes |
| Match 100,000 names, exclusion only | 19,200,000 bytes | 0 bytes |
| Match 100,000 names, empty expression | 16,000,000 bytes | 0 bytes |
| 100,000 search-counter cycles | 100,800,000 bytes | 0 bytes |
| Reuse unchanged 50,000-row metadata order | 13,272,384 bytes | 40 bytes |

Allocations use the executing thread's counter. Setup and input/result validation are outside the
timed loop. The 40-byte cached-order result includes the reflection argument array in the harness.
Search counters still allocate immutable snapshots when progress is published; the median allocation
sample did not include a progress report. The zero values apply to the measured loops,
not to a complete search. Ordinary search results, previews and stored hits remain available.

## Folder-change bursts

Two successive rounds each invoke 2,000 notifications through the actual managed list callback.
A native window probe counts registered messages and posts a queue barrier after each round.

| Observation | Before | After |
| --- | ---: | ---: |
| Registered dispatch messages, round one | 2,001 | 4 |
| Registered dispatch messages, round two | 2,001 | 2 |
| Time to drain, round one | 1,756.481 ms | 2.969 ms |
| Time to drain, round two | 1,703.912 ms | 2.945 ms |

Both builds subsequently display the newly written files and retain the original selected/focused
row. The drain timings exclude the normal 250 ms scan debounce and final folder presentation.
Only two rounds were sampled; message counts are specific to this controlled burst and window.

An earlier exploratory 20,000-notification run on the baseline exceeded the UI harness timeout.
It is retained in the diagnostic folder but excluded from the comparison tables. The final verified
before/after runs both use the same 2,000-notification workload.

## Implementation and correctness

- [DirectorySnapshotCache](../DirectorySnapshotCache.cs) transforms enumeration metadata directly,
  avoiding a FileInfo/DirectoryInfo object for each entry. The fixture verifies every path, name,
  local modified/creation timestamp, attribute and length, including hidden/system files, Unicode
  and directories. Scans remain nonrecursive; cancellation also applies to empty directories.
- [Prepared rows](../ManagedDetailsListView.Loading.cs) reuse ungrouped metadata order only while
  the caller still displays the cached array. A different previous order resolves ties again.
  Existing invalidation for changed metadata, visibility, columns, culture and extensions remains.
  Grouped sorts continue recalculating their date-dependent labels.
- [Managed Details](../ManagedDetailsListView.cs) coalesces watcher work before posting to the UI,
  and resets that state when its handle is destroyed. Existing asynchronous loading and UI dispatch
  retain their original scheduling and ownership checks.
- [Row binding](../ManagedDetailsListView.Rename.cs) skips appearance comparisons for the same
  immutable array after checking the native row count and layout configuration. Inline-rename
  preservation, selection, focus, scrolling and normal layout rebuilds retain their existing rules.
- [Filename matching](../FileSearchQuery.cs) uses loops over the same parsed Boolean groups and
  wildcard/literal predicates, eliminating the per-name captured LINQ predicates.
- [Search counters](../FileSearchService.cs) mutate only under their existing lock and publish
  separate immutable statistics snapshots at the established reporting cadence. Concurrent updates
  and final totals are verified, including retained earlier snapshots.

Four retained assertions expose the baseline behavior: three unchanged metadata-order reuse checks
and cancellation of an empty scan. The final performance harness contains eleven cases. Functional
equality is checked independently of the timing values; there are no performance time thresholds.

An additional asynchronous-context change and a cleanup guard were investigated while tracing
native ListView cleanup failures. Neither is included in the final build. Original load scheduling
and disposal are restored, and temporary diagnostics are removed. The retained changes cover scans,
sort reuse, notification dispatch and search.

## Final validation and unresolved UI failure

The standard Debug build succeeds with no warnings or errors. All eleven retained performance cases
pass. The previously failing filter-cleanup case also passes in the focused run, for 12/12 checks in
`final-performance-and-cleanup.trx`.

The final broader run passes **556/557** cases. The remaining failure is
`FilterReentryTests.PreviousMergeCleanup_CannotRemoveItemsFromANewFilterSession`: its filter/session
assertions complete, then disposing ManagedDetailsListView throws ArgumentOutOfRangeException from
WinForms ListView.Unhook. It has both passed and failed in focused runs. The final complete UI suite
is not green, and this pass does not establish that the cleanup failure is fixed.

The saved 1.8.118 assembly passes 557/557 in the same broader selection. A similar Unhook failure was
recorded against an older unchanged baseline in the
[2 November review](PERFORMANCE_REVIEW_2026-11-02.md#pre-existing-ui-failures-separated-from-this-work).
That historical evidence does not determine the cause of the current failure. Earlier candidate
runs and diagnostics remain available; they are not substituted for final validation.

The final records are `final-performance-and-cleanup.trx` and `final-regression.trx`. Both test and
standard Debug application assemblies match. App/helper versions are 1.8.119, loose Help and release
notes match source, and repository Markdown checks pass. This is a Debug test build with an unresolved
UI cleanup issue; no installer is built.

## Reviewed policies retained

- Startup keeps native browser initialization serialized to protect shared Shell image-list state.
  Both managed panes can prepare their data while the native views initialize. No process-startup
  percentage is claimed from the component measurements.
- Rendering keeps the bounded GPU text-layout and row-icon caches, virtual rows, DPI handling and
  GDI fallback. This pass does not change the rendering preference.
- Comparison retains enumeration metadata, equal-block binary skipping, bounded checksums and all
  concurrent-change validation before writes.
- Archives retain indexed child lookup, ancestor-based selection membership and checked extraction.
- Transfers retain existing worker limits, staging, conflict review, compression preservation,
  cancellation and Shell fallback. The removed optical-recovery experiment stays removed.
- Settings and log persistence retain their existing atomicity and lifetime behavior.

## Reproduction records

The checked-in [test harness](../MultiExplorer.Tests/ApplicationPerformanceTests.cs) emits timings
and allocations through xUnit output. The baseline record is `before-verified.trx`; the final
candidate record is `final-performance-and-cleanup.trx`. `baseline.trx` records the pre-change
responsiveness checks. Other candidate records describe earlier experiments and are historical.

Source backups, the baseline assembly, the candidate assembly and the exact harness are retained at:

```text
C:\Users\piscda\AppData\Local\Temp\MultiExplorer.Responsiveness.3ab2cf42e3c74190a8d14d79e4e6aa7d
```

See [build details](../BUILD_SUMMARY.txt) for the final regression count and standard Debug path.
No installer was requested or built for this pass.
