# MultiExplorer performance documentation

**Reviewed release:** 1.8.138 Debug

**Reviewed:** 16 November 2026

## Current references

The [1.8.138 Debug update](docs/DEBUG_TESTING_1.8.138.txt) restores framework
enumeration for faster preparation of new copies, with repeated measurements
for new copies and merges, and adds the larger centred viewer loading ring.

The [16 November Debug trial](docs/DEBUG_TESTING_1.8.137.txt) records background
broker polling, incremental prepared rows/sorts, direct copy metadata and graph
allocation changes, plus the viewer loading spinner. It includes measured gains,
the copy-preparation latency/allocation tradeoff and the qualified test results.

The [10 November copy tuning](docs/COPY_TUNING_2026-11-10.md) records 36 verified local transfer
runs, retained worker limits and before/after Debug measurements for copy preparation in 1.8.120.

The [10 November application performance pass](docs/PERFORMANCE_UPDATE_2026-11-10.md) compares
Debug 1.8.118 and 1.8.119 for shared directory scans, unchanged metadata sorts, notification bursts,
filename predicates and search counters. It records component measurements and application-wide
regression checks, with process startup and disk-throughput limits stated separately.

The [9 November performance review](docs/PERFORMANCE_REVIEW_2026-11-09.md) records the earlier
selection, content-search, hit-storage, metadata-sort and copy-eligibility improvements.

The [2 November performance review](docs/PERFORMANCE_REVIEW_2026-11-02.md) identifies the 1.8.82
baseline and the three opportunities implemented in 1.8.83: enumeration metadata for Sync,
equal-block binary comparison and reduced row-preparation allocations. The original measurements
remain historical baseline results; implementation validation is recorded in the build summary.

The [30 October application review](docs/APPLICATION_REVIEW_2026-10-30.md) contains the original
1.8.78 reproductions and warm measurements, plus the subsequent 1.8.79 fixes and focused results.
The measurements were not rerun and are not new 1.8.79 performance claims.

| Document                                                                   | Purpose                                                                      |
| -------------------------------------------------------------------------- | ---------------------------------------------------------------------------- |
| [README](README.md)                                                        | Features, supported workflows, build output and startup-measurement guidance |
| [Application architecture](docs/MultiExplorer-Application-Architecture.md) | Current processes, threads, fast engines, snapshots and operation IPC        |
| [Implementation status](IMPLEMENTATION_COMPLETE.md)                        | Source-backed implementation and the boundaries of existing validation       |
| [Build details](BUILD_SUMMARY.txt)                                         | Latest build configuration, package validation and artifact path             |
| [Release notes](release_notes.txt)                                         | User-visible change history                                                  |
| [Durable decisions](docs/DECISIONS.md)                                     | Design choices and release conventions                                       |

## Current implementation

- SHA-256 comparison uses bounded asynchronous parallel readers. Results are applied after readers
  finish; changed or unreadable files stop comparison.
- Managed folder views and filtering share asynchronous directory snapshots. Shell COM remains on
  its owning browser STA.
- Sync enumeration reuses supplied metadata while checksum/pre-operation validation retains live
  queries. Equal binary blocks are skipped with cancellation and change regions preserved.
- Managed display ordering sorts lightweight indexes with stable ties. Preparation shares bounded
  type/size strings per pass, and filtering formats only visible display columns.
- Availability probes share outstanding calls for the same path and are limited to four underlying
  calls process-wide. A caller's timeout or cancellation does not free a slot until the synchronous
  provider call ends. Excess distinct probes return unavailable without building a waiting queue.
- Main-window polling adapts between 300 ms for recent activity and 2000 ms when idle. This is
  separate from operation-state and broker timers.
- Eligible copies use a bounded fast pipeline when enabled. Opted-in same-drive moves and eligible
  large permanent deletions have separate fast engines. Unsupported work retains Shell fallback.
- Sync copies use one request with explicit destinations across subfolders and both directions.
  Existing-file choices cover the complete copy batch.
- Operation requests use the versioned `Operations\v3` queue so an older helper cannot ignore a
  batch's additional destination fields or folder-merge cleanup.
- Sync includes text comparison and selective merging with backup restoration, plus read-only binary
  comparison. The application review retains original save-integrity findings and their remediation.
- Release is a separate-file, self-contained ReadyToRun publish. The Windows SDK projection is
  excluded from ReadyToRun; this saves size without proving a startup speed benefit.

The source and release records establish these behaviors. They do not establish a percentage speedup
on arbitrary folders, disks, networks or machines.

## Historical proposals

The following documents retain the 16 October 2026 performance review. Their percentages, sample
timings, effort estimates and illustrative code are historical planning material. They are not
current benchmark results or drop-in patches.

| Document                                                          | Historical subject                                    |
| ----------------------------------------------------------------- | ----------------------------------------------------- |
| [Original summary](PERFORMANCE_REPORT.txt)                        | Nine optimization opportunities and estimated impacts |
| [Detailed analysis](PERFORMANCE_ANALYSIS.md)                      | Reasoning and proposed implementation priorities      |
| [Quick reference](PERFORMANCE_QUICK_REFERENCE.md)                 | Original checklist and estimated effort               |
| [Implementation examples](PERFORMANCE_IMPLEMENTATION_EXAMPLES.md) | Illustrative before/after code                        |
| [Rendering-risk analysis](PERFORMANCE_ARTIFACT_ANALYSIS.md)       | Design expectations about refresh behavior            |

Inspect current source before using a proposal. Code names, threading ownership and lifecycle rules
have changed since that review.

## What has been validated

The 1.8.78 review ran selected service and local UI/lifecycle tests and isolated Release-assembly
diagnostics. It confirmed a merge-save race and stale archive selection, and demonstrated
outstanding network probes after timeouts. See the [review](docs/APPLICATION_REVIEW_2026-10-30.md)
for exact counts, environmental retries and untested boundaries.

Warm measurements included approximately 35 ms to rebuild a 5,000-file managed snapshot, 0.0035 ms
for a cache hit, 1.44 ms for a sparse 20,000-line text comparison and 412 ms to compare identical
128 MiB binary buffers. These exclude input-buffer allocation and disk-to-window time. The Release
assembly ran in a diagnostic .NET 8.0.32 host; the MSI ships .NET 8.0.31. Sample counts, variability
and allocation caveats are recorded in the review.

The historical 1.8.59 release record includes 169 related functional checks, a published helper
smoke check for destination-aware copy batches, payload comparison for 358 packaged files and 17
installer launch checks. See [build details](BUILD_SUMMARY.txt) for the recorded results.

The release checks are correctness and packaging checks. They are not measurements of startup
latency, CPU savings, throughput or garbage-collection improvements.

## Measuring startup

1. Use the same Release build, saved folders, settings and launch route.
2. Fully exit the application, including its tray instance. Restoring a running window does not
   measure process startup.
3. Record new-binary validation, first launch after Windows restart and later warm launches
   separately.
4. Measure visible window, first usable file list and complete native browser readiness separately.
5. Compare repeated runs under equivalent conditions and capture a startup trace before attributing
   a delay to JIT, package activation, Shell work or disk I/O.
6. To assess the SDK projection exclusion, change only that setting between otherwise equivalent
   Release publishes. Payload size alone is not timing data.

## Measuring file operations

Use uniquely named local temporary folders with known contents and sizes. Record operation kind,
engine, conflict choice, file count, byte total, elapsed time and filesystem. Check final contents
as well as elapsed time.

Network integration work needs a disposable share explicitly designated for the current task.
Placeholder paths in historical examples are not permission to probe or write a real share.

Use the standard Debug output for functional work. Run performance comparisons with controlled
Release builds; keep diagnostics and test data under a unique system temporary folder.

## Documentation checks

Run the maintained Markdown check from the project root:

```powershell
npx --yes markdownlint-cli2@0.24.0
```

The project configuration excludes generated output and scratch data. Prose wraps at 100 characters;
source code and table rows keep their natural width.
