# MultiExplorer performance review — 2 November 2026

**Reviewed application:** 1.8.82 Release  
**Implementation update:** Opportunities 1–3 are implemented in 1.8.83 Debug; see
[implementation and validation](#implementation-and-validation-in-1883).  
**Scope:** speed across browsing, filtering, Sync and comparison, with startup, rendering, copying
and archive paths reviewed for existing safeguards and follow-up measurement.

The best measured opportunities are Sync metadata enumeration, block-based binary comparison, and
reducing repeated row preparation. The original analysis made no application changes and used
isolated diagnostic prototypes. The original findings below are retained as the 1.8.82 baseline; the
later implementation and its limits are recorded at the end of this report.

## Method and limits

- The harness references the existing published Release assembly, without rebuilding the app.
- Final measurements ran in a normal Windows user process. Earlier restricted-process timings are
  retained separately and are excluded from the tables below.
- The diagnostic host used .NET 8.0.32 on 16 logical processors. The MSI ships .NET 8.0.31; these
  results require confirmation in the final packaged application after implementation.
- Data was synthetic, local and warm in the Windows filesystem cache. No network share or existing
  user file was used as test data. Fixture creation is outside the measured intervals.
- Each case had one warm-up followed by seven measured runs, except the scanner refinement used five
  and cache hits used fifteen. Raw samples and maximums are retained.
- Component measurements exclude window creation, disk-to-window comparison time and complete
  operation workflows. They establish opportunities, not an application-wide speedup.
- No reboot-cold startup, live network throughput, HDD, sustained storage, hibernation or
  long-session leak benchmark was performed. The existing application remained running.

The reviewed application DLL SHA-256 is:

```text
5D28301F8FEB6D05DB4C484310BF7BD9B72612BDF304D31A08E27ED2B3B2724E
```

## 1. First priority: reuse directory-enumeration metadata in Sync

Source: [FolderComparisonService.cs](../FolderComparisonService.cs), `Scan` and `ReadSnapshot`.

The scanner enumerates path strings, then separately reads attributes, length and modified time for
each entry. These calls add substantial overhead for directories containing many small files. The
comparison scans the left and right roots sequentially. The same scanner is also used for
directory-content validation before applying actions.

An isolated candidate uses `DirectoryInfo.EnumerateFileSystemInfos` and the metadata carried by each
enumerated entry. It builds the same dictionary, relative paths, folder/reparse flags, lengths and
UTC timestamps. Both scanners produced identical snapshots for the stable 5,000-file fixture.

| Five-run refinement, one folder        |    Median |   Maximum |
| -------------------------------------- | --------: | --------: |
| Existing Sync scanner                  | 946.20 ms | 994.94 ms |
| Enumeration-based diagnostic candidate |  12.24 ms |  16.21 ms |

A separate seven-run pass measured the existing scanner at 1,032.37 ms. The candidate allocated
about 3.21 MB per run versus 2.97 MB for the current scanner: this trades a modest allocation
increase for much less metadata-query time in this fixture.

**Proposed change:** retain metadata from enumeration, preserving the existing entry limits,
cancellation, inaccessible-entry errors and reparse-point rules. Continue independent live
validation before applying Sync changes. Keep all checksum and concurrent-change guards.

**Required validation:** nested and empty folders, hidden/system entries, disappearing files, access
failures, reparse points, entry limits and cancellation. Confirm metadata equivalence on mixed
fixtures and changed-file rejection before an operation. Network behavior requires a newly
designated disposable share. The prototype does not yet implement every production safeguard.

## 2. Second priority: skip equal blocks during binary comparison

Source: [FileComparisonService.cs](../FileComparisonService.cs), `CompareBytes` and
`BinaryComparisonResult.DifferenceMask`.

The current comparer visits every 16-byte display row and examines every byte. An isolated candidate
tests 4 KiB blocks with `Span.SequenceEqual`, skips equal blocks, and runs the existing row-mask
logic inside differing blocks. It still returns the differing-byte count and the same change-region
start rows.

| Same-process refinement, 128 MiB per side | Existing median | Candidate median |
| ----------------------------------------- | --------------: | ---------------: |
| Identical buffers                         |       199.50 ms |         17.61 ms |
| Three changed bytes                       |       202.30 ms |         16.49 ms |

The prototype matched the current byte counts and change-region indexes in 150 deterministic
randomized cases covering equal buffers, sparse changes, dense changes and unequal lengths. These
parity checks support the algorithm; they do not replace production regression tests.

**Proposed change:** use block equality checks while preserving result structure, unequal-length
handling and cancellation. Keep the 128 MiB limit and stable file reads. Byte-array allocation and
disk reading remain separate costs; two maximum-size inputs still require roughly 256 MiB.

**Required validation:** exact masks and region boundaries at block edges, partial final blocks,
empty/unequal files, fully differing data, cancellation and change navigation. Measure dense
differences too: the demonstrated benefit is for identical or mostly matching inputs.

## 3. Third priority: reduce repeated browsing/filter row preparation

Sources: [ManagedDetailsListView.cs](../ManagedDetailsListView.cs), `BuildEntries` and
`BuildDisplayEntries`; [ManagedDetailsListView.Loading.cs](../ManagedDetailsListView.Loading.cs);
[PanelView.cs](../PanelView.cs), `BuildFilterItems` and `PopulateFilterListAsync`.

| Warm synthetic 20,000-file snapshot           |   Median | Managed bytes allocated per run |
| --------------------------------------------- | -------: | ------------------------------: |
| Build managed browsing rows                   | 28.48 ms |                       8,001,840 |
| Order those already prepared rows for display | 33.44 ms |                       5,042,120 |
| Build a broad filter matching all rows        | 85.02 ms |                      21,389,504 |
| Build a narrow filter matching 21 rows        |  1.39 ms |                          24,112 |

Row preparation formats metadata and sorts the input; display preparation sorts again. Broad
filtering creates another set of formatted display values. This is noticeable work and allocation
for repeated queries or revisiting a large directory.

The application already caches two prepared directories per managed view, caches deterministic Name
display order, and reuses prepared filter results when narrowing a query. Those benefits must be
retained. The broad-filter measurement calls the full preparation method; it does not describe every
keystroke in an already narrowed query.

**Proposed change:** avoid ordering intermediate rows when a later display sort will establish the
final order, and reuse immutable formatted row data where cache invalidation permits it. Consider
lazy display formatting for nonvisible rows after the simpler ordering change is measured.

**Reliability detail:** the intermediate Name ordering is ordinal, while managed display Name
ordering is culture-aware. Simply skipping the final sort changes behavior. Preserve the final
comparer, folder placement, stable metadata-sort ties and grouping semantics. Shell property columns
must retain their stricter refresh rules.

**Required validation:** sorting and grouping, all supported cultures and columns, filtering and
re-entry, rename/Tab/Shift+Tab, merges, focus, selection, scroll position, filesystem changes,
DirectX/GDI rendering and DPI. Bound caches by item count and release retired rows.

## 4. Checksum work needs a reliability-preserving design

With eight files totaling 64 MiB present only on the left, comparison took 1.38 ms using metadata
and 16.50 ms with checksums enabled. The result was the same eight one-sided entries. The current
implementation also hashes paired files whose sizes already differ.

These hashes have a second purpose: `ValidateChecksumAsync` uses captured checksums to detect
content changes before applying actions. Skipping them blindly would weaken that protection,
particularly when another writer preserves a file's length and modified time.

Keep this behind the first three improvements. Any deferred or selective hashing proposal must
define equivalent comparison-to-operation validation first. Hash concurrency is currently tied to
processor count; storage-aware tuning needs separate local and network measurements.

## Existing behavior worth retaining

- Directory snapshots are already inexpensive on warm local data: 5,000 files rebuilt in 4.97 ms; a
  cache hit was approximately 0.0013 ms. The more expensive Sync scanner is a separate path.
- A one-change comparison of 20,000 text lines took 0.79 ms median. This sparse-text algorithm is a
  lower priority than the measured scanner and binary costs.
- List views are virtualized. Direct3D scene construction uses visible rows, and text layouts and
  icons are cached. Column fitting samples at most approximately 1,000 rows per column.
- Both file lists prepare while native browser initialization is serialized. The decision log
  records shared Shell-state reasons for this ordering. Startup Direct3D creation is deferred.
- On this 16-logical-processor machine, the local copy pipeline already allows sixteen file workers,
  four large transfers and two directory workers. The historical local NVMe benchmark informed these
  limits. Raising them requires workload measurements rather than an assumed CPU benefit.
- Archive creation already uses the native writer for ZIP/7z and supports explicit compression
  levels. Archive throughput and complete copy/delete workflows were not rebenchmarked here.

An observation of the existing process over 295 seconds recorded 15.75 seconds of CPU time,
approximately 0.33% of total capacity across 16 logical processors, and about 392 MiB working set at
the end. The app remained responsive. This was not a controlled idle interval. Thread/handle counts
changed during observation; leak diagnosis requires controlled repeated lifecycle tests.

## Startup and follow-up order

First implement and measure the three ranked changes individually, starting with Sync metadata. Run
focused correctness checks and provide the standard Debug build for testing before packaging.
Confirm Release workflow timings after the implementation; component ratios are not release
promises.

Startup needs a separate trace from a fully exited application. Measure launch to first paint, first
usable rows, native navigation readiness and both panes ready, using identical settings and folders.
Separate new-binary, reboot-cold and warm launches. Existing `StartupTiming` milestones support test
instrumentation; normal launches do not currently emit those measurements.

Do not attribute startup delay to the excluded Windows SDK ReadyToRun projection without a
controlled comparison. Keep serialized Shell initialization and the current first-list behavior
unless a measured alternative passes the existing navigation and startup regressions.

## Reproduction artifacts

The diagnostic source, Release harness, logs, fixtures, raw samples and context-separated results
are retained here:

```text
C:\Users\piscda\AppData\Local\Temp\MultiExplorer-SpeedReview-2026-11-02-1347fc80a4744ef29d67297962a53d66
```

Primary results are `fixtures\measurements.json` and `fixtures\refinement.json`; both contain final
normal-user measurements. Files ending in `restricted-context.json` retain the earlier diagnostic
context. The harness project is `harness\SpeedReview.csproj`; application version and hash are
recorded in `baseline.json`. Background applications remained running throughout collection.

## Implementation and validation in 1.8.83

The three selected opportunities are implemented:

- Sync uses enumerated metadata. Live metadata queries, captured checksums, cancellation,
  inaccessible-directory errors, entry limits and reparse-point exclusions remain in place.
- Binary comparison skips equal blocks and retains byte masks, region boundaries, unequal lengths
  and cancellation. New deterministic tests compare complete masks/counts/regions with an
  independent byte reference across 180 randomized cases and explicit block boundaries.
- Managed preparation no longer sorts intermediate rows. Each row retains its original source name
  so the final culture-aware sort can preserve the former ordinal tie order, including after rename.
  Stable index sorting avoids another full-row key buffer. A bounded, pass-local cache shares type
  and size strings, and filters format visible columns directly.

Final before/after runs used identical local fixtures, one warm-up and seven measured samples per
case, with no UI tests running. The unchanged 1.8.82 published assembly was compared with the
optimized 1.8.83 Release build in separate .NET 8.0.32 diagnostic processes.

| Component                                              | 1.8.82 median | 1.8.83 median |
| ------------------------------------------------------ | ------------: | ------------: |
| Sync scan, 5,000 files                                 |   1,218.44 ms |      14.50 ms |
| Binary comparison, identical 128 MiB inputs            |     228.48 ms |      18.29 ms |
| Binary comparison, three changed bytes, 128 MiB inputs |     252.61 ms |      17.33 ms |
| Prepare 20,000 managed rows                            |      25.77 ms |      10.36 ms |
| Sort those managed rows for display                    |      38.09 ms |      51.62 ms |
| Build a broad 20,000-item filter                       |      66.19 ms |      54.67 ms |

The display-sort stage now receives unsorted input. Its standalone time increased; the initial sort
was removed rather than moved into an unmeasured stage. The combined stage medians are approximately
64 ms before and 62 ms after, which is a small browsing-time change in this fixture. The clearer
benefit is allocation: row preparation fell from 8.00 MB to 3.46 MB, display sorting from 5.04 MB to
3.60 MB, and broad filtering from 20.91 MB to 11.85 MB, about 43% less for the filter.

These are component results. The old assembly is published ReadyToRun; the new optimized Release
assembly was built for diagnostics and has not been packaged. The host runtime differs from the
pinned MSI runtime. Matching published builds and user workflows still need measurement before
claiming application-wide speedups. Startup and copy/archive throughput are outside these changes.

The final Debug build passed 57 focused service and row-order checks with no failures. All 58
related UI checks also passed, covering large-folder responsiveness, cache bounds, sorting,
selection rendering and rename navigation. The 115 checks are distinct from the broader UI failures
below; counts and limitations are recorded in the build summary and TRX files.

### Pre-existing UI failures separated from this work

The broader UI run also exposed two issues which were reproduced using the unchanged 1.8.82
published assembly:

- Closing while a native browser worker is deliberately busy for 800 ms blocked the baseline UI for
  853.95 ms; the regression expects less than 250 ms. This behavior predates these optimizations.
- Renaming in a filter, reopening it under an injected deferred synchronization context and
  disposing the panel can throw from WinForms `ListView.Unhook`. The baseline filter produced
  correct results before the disposal exception. Three UI cases exercise this cleanup issue.

These failures remain open. Speculative disposal/handle changes did not resolve them and were
removed; application disposal and handle-lifecycle code are unchanged. They are documented
separately from the selected performance changes, rather than treating the complete UI suite as
green.

Final source backups, builds, samples and baseline reproductions are retained here:

```text
C:\Users\piscda\AppData\Local\Temp\MultiExplorer-SpeedFixes-410c27ebe2764f22a142ce567a83ac7f
```

Use `paired-before-final.json`, `paired-after-final.json` and `final-comparison.json` for the
component results. The unchanged-version reproductions are
`exit-baseline-fixture\exit-baseline.json` and
`deferred-filter-baseline-fixture\filter-baseline.json`. Source backups are under `before`.
