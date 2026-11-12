# MultiExplorer application review — 30 October 2026

**Original reviewed version:** 1.8.78  
**Update:** Findings 1–4 were subsequently addressed in 1.8.79 Debug at the user's request. See
[fixes and validation](#fixes-in-1879-debug).

The original findings, artifacts and measurements below describe the 1.8.78 review and are retained
as historical evidence. The remediation section supersedes their pending-fix status. Finding 5 and
the intermittent native-focus observations remain outside this fix request.

The highest-priority finding is a reproduced concurrent-save overwrite in text merging. Selected
archive extraction also has a reproduced stale-catalog problem. Network timeouts limit the caller's
wait but leave underlying probes running. A separate browser shutdown concern needs a reachable
application reproduction before it can be called a confirmed application bug.

## Scope and evidence

The inventory contains 340 C# files, including 141 test files; test discovery lists 2,039 cases.
Review concentrated on save/restore integrity, archive creation and extraction, filesystem
operations, directory caching, filtering and renaming, cancellation, native browser lifetime,
previews, resume handling and performance-sensitive comparison paths. This was a targeted review of
these areas, not a claim that every source line or every Windows integration has been verified.

Existing Debug tests were run without rebuilding. Their application DLL matches the standard Debug
output by SHA-256:

```text
2BCC703F76FAE76CF56A101033C4F7E3F5E892FB7622D93713409E93A06EEF99
```

Isolated reproductions and timing measurements called the published Release application assembly,
whose SHA-256 is:

```text
29A20B352D70B936EDE6EB482BE2A688E2FB153AB01EE7A2D1C3F36E3A598AC3
```

All fixtures and diagnostics used unique local system-temp folders. No live network share was
accessed, no user files were used as fixtures, and no application code was changed. The network
diagnostic injected a blocking delegate rather than accessing its placeholder UNC path.

## Findings in priority order

### 1. High: a concurrent atomic save can be silently overwritten by a merge save

**Status: reproduced, 3 lost external edits in 4 timed trials; 1 trial correctly refused the save.**

Source: [TextMergeFileService.cs](../TextMergeFileService.cs), `SaveAsync`, `ReplaceAsync`,
`OpenRead` and `RestoreAsync`.

The destination handles allow `FileShare.Delete`. The final checksum therefore validates the file
referenced by an open handle, while `File.Replace` subsequently replaces the file currently at that
pathname. Another program can atomically replace the destination between these operations. The guard
then refers to the old file, and the merge can overwrite the other program's new file while
reporting success.

The local reproduction used two approximately 2 MB text files and a separate atomic writer. It
waited for the staged merge file to be written, then replaced the destination using `File.Replace`.
In three trials, the external replacement succeeded and its contents were subsequently replaced by
the merge. No application hooks or modified production methods were used.

The trials deliberately targeted the commit window; their failure rate is not an estimate of how
often this happens during ordinary use.

The existing backup contains the destination bytes captured before that external save. It does not
recover the overwritten external version. Restore uses the same commit helper and therefore shares
the code-level exposure; restore was not separately raced in this review.

**Proposed work:** make destination identity and the commit part of one coordinated operation, or
retain and validate the displaced destination so an intervening version can be detected and
recovered. Another checksum immediately before replacement still leaves a race. Simply removing
delete sharing would also prevent the application's own replacement. Add deterministic regression
coverage for an atomic external save between validation and commit, for both Save and Restore.

Until this is resolved, avoid editing the destination in another program while saving or restoring a
merge.

### 2. Medium: selected extraction can use the wrong entry after archive replacement

**Status: reproduced with a same-size ZIP replacement and a preserved modified time.**

Source: [ArchiveCatalog.cs](../ArchiveCatalog.cs), `Load`, `ExtractAsync` and the non-solid archive
branch that indexes `archiveEntries[item.EntryIndex]`.

The catalog records archive length, modified time and each entry's ordinal. Extraction rejects a
length or timestamp change, but otherwise reopens the archive and trusts the saved ordinal without
checking that the current entry still has the selected name.

The reproduction opened a ZIP containing `a.txt = 111` followed by `b.txt = 222`. It then replaced
that ZIP with one containing the same files in reverse order, preserving its 200-byte length and
modified time. Extracting only `a.txt` wrote `222` into `a.txt`, without rejecting the stale
catalog. This requires preserved metadata; an ordinary change with a new timestamp is already
rejected.

**Proposed work:** validate the reopened archive's normalized entry names and relevant attributes
against the catalog before extracting selected entries. Reject a stale catalog or rebuild and
revalidate the selection. Preserve the existing path, link and reparse-point safeguards. Add a
same-size, same-timestamp replacement test with reordered entries.

### 3. Medium: timed-out network probes can accumulate background work

**Status: outstanding work reproduced using an injected blocking probe; live-provider impact remains
unmeasured.**

Source: [NetworkPathAvailability.cs](../NetworkPathAvailability.cs), `CheckAsync`, and
[ExplorerHost.cs](../ExplorerHost.cs), network navigation and monitoring callers.

`Task.Run(directoryExists)` is awaited with a timeout. The timeout completes the caller's wait but
cannot stop an already-running synchronous provider call. There is no shared concurrency limit or
coalescing in this helper. Repeated requests or several affected tabs can leave multiple probes
queued or blocked after their callers have returned.

Twelve successive calls with an injected synchronous blocker and a 25 ms timeout all returned false
while all twelve underlying calls remained outstanding. Releasing the fixture's gate allowed all
twelve to finish. The application normally uses a two-second timeout and five-second monitoring
interval, and stops normal monitoring after repeated failures; the diagnostic deliberately
compressed timing to demonstrate the ownership issue.

**Proposed work:** consider bounded shared probe admission, per-path coalescing and retry backoff,
while preserving the UI timeout. Cancellation of an await must not be presented as cancellation of
the Windows provider call. Validate on a newly designated disposable share before drawing network
performance conclusions. This finding does not establish the cause of the reported hibernation
freeze.

### 4. Medium: a dialog test completes before restoring its shared theme

**Status: confirmed test-helper ordering defect; three palette assertions failed in the broad run.**

Source: [RenameConflictDialogTests.cs](../MultiExplorer.Tests/RenameConflictDialogTests.cs),
`Dialog_UsesReadableButtonsAndContainedText`.

The test signals `finished.TrySetResult()` inside the STA thread's `try` block, before the dialog's
`using` disposal and before `finally` restores `ThemeManager.Current`. The async test awaits only
that completion, not the thread's exit. The next case can therefore set its own theme while the
previous case is still cleaning up and restoring the process-wide theme. Collection serialization
does not protect cleanup that continues after a test has reported completion.

The broad run had three foreground-color mismatches, in both light and dark directions. This
ordering provides a concrete test-state race that must be resolved before using these failures as
evidence of a production dialog-color defect. Other helpers that correctly await a separate thread
exit signal provide an existing pattern to follow.

A fresh-process rerun of all eight cases again produced three palette mismatches, with a different
set of dark cases failing. This is consistent with overlapping shared-state cleanup.

**Proposed work:** restore shared state and complete disposal before signaling test completion, and
await the STA thread's exit on success and failure. Keep theme-mutating tests serialized. No test
code was changed during this findings-first review.

### 5. Low: synchronous browser invocation has a shutdown interleaving to harden

**Status: source-level concern only; application reachability and a hang have not been reproduced.**

Source: [BrowserThread.cs](../BrowserThread.cs), `Invoke`, `InvokeAsync`, `Post`, `ShutdownAsync`
and the final queue drain; [ExplorerHost.cs](../ExplorerHost.cs), forced parent-destruction cleanup.

`Invoke` checks `_disposed`, queues work and waits indefinitely without taking `_workGate`.
`ShutdownAsync` uses that gate when marking the instance stopped and queuing teardown; asynchronous
invocation and posting also use it. At the class level, an invocation that passes the check before
shutdown and queues after the final drain can have no worker left to signal its completion.

The remaining synchronous application caller is a specialized forced-window-destruction path.
Ordinary user close paths already prepare asynchronously. A general concurrent class interleaving is
not enough to establish a reachable user-facing failure here.

**Proposed work:** first establish whether the forced-destruction path can overlap a separate
shutdown initiator. If it can, coordinate synchronous admission with shutdown and complete or reject
every admitted waiter. Preserve COM message pumping and owning-STA destruction; replacing this with
a plain UI-thread wait would reintroduce known deadlock risks.

## Regression testing

The complete discovered suite was not run. Selected tests cover core services and local UI and
lifecycle behavior; results below are limited to those selections.

Across the two baseline selections, 1,040 unique test IDs were exercised. Using the latest outcome
for each ID after focused reruns gives 1,036 passed and 4 failed. Those four remaining failures are
three dialog palette assertions and one native-focus timeout. The suite is not fully green.

| Run                                                          | Result                          | Interpretation                                                                                    |
| ------------------------------------------------------------ | ------------------------------- | ------------------------------------------------------------------------------------------------- |
| Core service baseline                                        | 529 cases: 525 passed, 4 failed | The four failures were archive fallback access-denied errors under sandbox restrictions.          |
| Archive verification in normal Windows user context          | 7 passed                        | Includes all four earlier failures and three related cases; no archive creation failure remained. |
| Local UI and lifecycle selection                             | 511 cases: 506 passed, 5 failed | Two navigation/filter timeouts and three palette mismatches; details below.                       |
| Fresh-process UI verification in normal Windows user context | 11 cases: 7 passed, 4 failed    | Filter re-entry passed; three palette assertions and the other native-focus mode failed.          |

Core coverage includes text merge, binary comparison, folder comparison, cache generation and
cancellation, archive formats/passwords/drag data, rename and merge services, conflict review,
settings, file search, copy preflight and startup policies. The UI selection also exercises
supported DPI scales where covered by existing tests. Normal-user verification distinguishes
environmental access restrictions from application failures; the original failed run is retained.

The two UI timeouts were `FilterReentryTests.TabRenamesInAScrolledFilter_AllowRepeatedNewQueries`
(waiting for results after leaving a long rename sequence and entering another filter) and
`KeyboardNavigationTests.NativePane_TabCrossesBrowserThreadAndLeavesFileView(managedDetails: True)`
(waiting for native focus). The other three failures were palette assertions in
`RenameConflictDialogTests`. Finding 4 identifies a test-cleanup race relevant to those assertions.
These UI failures are recorded separately from confirmed production defects; focused fresh-process
verification passed the filter re-entry case and the previously failing managed-Details focus case.
The native-focus case with managed Details disabled then timed out at the same native-focus wait.
This leaves intermittent native focus unresolved; the rerun does not establish that the filter issue
is fixed or identify its cause. Three palette assertions also failed again, including different
dark-mode cases. Further native-focus investigation should capture activation and window-thread
state rather than treating a single successful rerun as proof of correctness.

The isolated race and stale-archive diagnostics intentionally demonstrate failures of expected
behavior. They are separate from passing regression tests and must not be described as fixes.

## Performance measurements

Measurements used the Release application assembly in a separate diagnostic host, on Windows
10.0.26200 x64 with 16 logical processors. The diagnostic host selected installed .NET 8.0.32; the
shipped self-contained 1.8.78 installer contains .NET 8.0.31. These timings consequently are not a
measurement of the exact shipped process/runtime combination.

Each case was warmed once and repeated in the same process. Five measured samples were used for
binary cases and uncached directory snapshots, seven for text comparison and fifteen for cache hits.
“P95” below is the nearest-rank sample percentile; with five or seven observations it is the slowest
measured sample. Data was local, synthetic and likely warm in the Windows filesystem cache.

| Workload                                                   | Median    | Sample P95 | Median allocated bytes |
| ---------------------------------------------------------- | --------- | ---------- | ---------------------- |
| Binary comparison, identical 16 MiB per side               | 50.47 ms  | 57.33 ms   | 264                    |
| Binary comparison, identical 128 MiB per side              | 412.37 ms | 481.81 ms  | 264                    |
| Binary comparison, 3 differing positions, 128 MiB per side | 454.54 ms | 482.27 ms  | 344                    |
| Binary comparison, fragmented differences, 16 MiB per side | 57.40 ms  | 76.20 ms   | 6,292,160              |
| Text comparison, 1 changed line among 10,000               | 0.98 ms   | 1.97 ms    | 703,008                |
| Text comparison, 1 changed line among 20,000               | 1.44 ms   | 17.16 ms   | 1,405,176              |
| Directory snapshot, 5,000 files, managed cache invalidated | 35.15 ms  | 49.15 ms   | 2,948,120              |
| Directory snapshot, 5,000 files, managed cache hit         | 0.0035 ms | 0.0125 ms  | 712                    |

Allocation totals use process-wide `GC.GetTotalAllocatedBytes` deltas and include diagnostic wrapper
overhead and any concurrent managed work. Binary input buffers were allocated before timing, so the
small comparison allocation does not include the two file buffers. At the 128 MiB per-file limit,
those buffers alone occupy 256 MiB. The diagnostic process peaked at approximately 540 MiB across
several successive workloads; that is not a measurement of steady-state application memory.

An identical-buffer `Span.SequenceEqual` baseline took 25.54 ms for 128 MiB. It produces only an
equality answer, whereas the current algorithm counts differing positions and constructs navigation
regions. The gap suggests investigating vectorized equal-block skipping or an identical-file fast
path; it does not establish a drop-in equivalent or an application-wide speedup. The binary scan is
already off the UI thread and polls cancellation.

These checks do not measure disk-to-window comparison time, copy throughput, antivirus effects,
reboot-cold startup, actual hibernation recovery, real network providers, or long-session handle and
memory growth. Historical percentage improvements remain unverified.

## Safeguards checked and remaining boundaries

- Settings writes already use staged atomic replacement; non-atomic settings saving was not a
  supported finding.
- Cache refreshes are coalesced and generation-checked, with retention limits for unused snapshots.
- Search buffering and regex content have explicit bounds; previews use selection generations and
  cancellation to reject stale results.
- Archive extraction validates paths and reparse points and ordinarily rejects changed metadata.
  These safeguards do not cover finding 2's preserved-metadata case.
- Fast overwrite copies stage the replacement, and progress publication is owned by a monitor
  awaited before final completion. No competing progress-publisher bug was established.
- The application project's NuGet audit, including transitive packages, returned no vulnerable
  package entries from the configured sources. The initial sandbox attempt failed TLS
  authentication; repeating the read-only check in normal Windows user context succeeded. This
  package check does not audit the bundled native 7-Zip executable or the self-contained runtime.
- The review did not reproduce the user's real Windows hibernation freeze. Resume regression tests
  simulate lifecycle paths; they cannot establish behavior of every Shell extension or driver. A
  hang dump captured during a real recurrence would be the next useful evidence.
- Live network integration, clipboard-mutating tests, destructive user-data operations and the
  dedicated visible GPU stress reproduction were excluded. No claim is made about those paths.
- No new MSI was built. Existing Debug and Release artifacts remain the previously built 1.8.78.

## Documentation maintenance

The README now links this review, qualifies the merge change-detection guarantee and advises
reopening externally replaced archives before extraction. Implementation status and the performance
index were advanced to the reviewed version, including `Operations\v3`. Architecture packaging
references were aligned with the current release. The stale Debug readiness notice was replaced, and
the original performance report was labeled as historical estimates. Historical release/build
records and decision entries retain their original versions and dates.

## Diagnostic artifacts

The unique local diagnostic directory contains the test filters, TRX files, console logs,
reproduction source and JSON results:

```text
C:\Users\piscda\AppData\Local\Temp\MultiExplorer-Audit-2965f878687a46f19e9e6afa1e964820
```

Key evidence is `tests/core-baseline.trx`, `tests/archive-user-context.trx`,
`tests/ui-lifecycle.trx`, `merge-race-replace/merge-race.json`, `archive-stale/archive-stale.json`,
`network-probes/network-probes.json` and `performance/performance.json`. The diagnostic C# project
is under `harness`; it references the Release assembly and does not rebuild or patch application
code.

The dependency check is recorded in `package-vulnerability-user-context.json`. Focused UI
verification is recorded in `tests/ui-recheck-user-context.trx`; `test-summary.json` aggregates
outcomes by test ID, preserving cases that share the same display name.

Recommended implementation order is finding 1, finding 2, then bounded network probe ownership.
Repair the test-cleanup ordering before relying on palette regression results. Keep finding 5 as a
source-level investigation until application reachability is established.

## Fixes in 1.8.79 Debug

Following the review, the user requested fixes for findings 1, 2, 3 and 4. The standard Debug
application was rebuilt as 1.8.79. Finding 5 and the intermittent native-focus observations were not
changed by this request. The latest MSI remains 1.8.78.

1. **Merge Save and Restore:** atomic replacement retains the destination actually displaced in a
   unique sibling `.recovery` file. Its hash is validated after commit. An intervening external save
   is reported as a conflict and triggers atomic recovery. Recovery retains every displaced version,
   including additional writes racing recovery, and ignores cancellation once commit has happened.
   Attempts are bounded; if recovery is blocked or writers continue racing it, the error identifies
   the retained copies for manual review. Normal successful saves remove the redundant sibling copy
   and retain the usual persistent backup. Replacement failures that leave a recovery file also
   identify it in the error. This detects and recovers a commit-time conflict; it is not a
   filesystem compare-and-swap guarantee or a guarantee that another editor cannot write afterward.
2. **Indexed archive extraction:** before creating destination directories or replacing any file,
   selected ordinals are checked against the reopened archive's normalized names, kinds, lengths,
   timestamps and link/split metadata. A stale catalog is rejected with the existing reopen
   instruction. Solid and TAR streaming retain their existing path-based extraction.
3. **Network availability:** a shared scheduler coalesces the same path and probe, admits at most
   four underlying calls, and creates no extra waiting queue when capacity is exhausted. Waiter
   timeout/cancellation leaves ownership with the scheduler until the synchronous call finishes. One
   canceled waiter does not cancel another. Exhausted capacity returns unavailable; Windows provider
   calls themselves still cannot be forcibly canceled. Server-root bypass is preserved.
4. **Theme test cleanup:** the async test awaits a separate STA cleanup signal on both success and
   failure, so disposal and restoration of the shared theme finish before the next case begins.

### Fix validation

- Final standard Debug build: zero warnings and zero errors, ProductVersion 1.8.79.
- Final focused related run: 125 passed, zero failed.
- Earlier focused and repeated palette/recovery runs also passed: 123/123 and 9/9.
- These runs contain 125 distinct test IDs; all eight dialog cases passed in three separate runs.
- Coverage includes deterministic atomic external saves during both Save and Restore, a second
  external save racing recovery, blocked recovery retaining the external bytes, four intervening
  saves plus cancellation after commit, normal encoding/BOM/newline and backup restoration, an
  oversized concurrent replacement retained for manual recovery, metadata-preserving
  reordered/renamed ZIP replacements, supported archive formats/passwords, shared/canceled/timed-out
  probes, global scheduler backpressure and the viewer Save/Restore flow.
- Network tests used injected local blockers, not a live share. No network throughput or real
  hibernation recovery result is inferred. The complete application suite was not rerun.

Standard testing executable:

```text
C:\Projects\MultiExplorer\bin\Debug\net8.0-windows10.0.18362.0\MultiExplorer.exe
```

Fix diagnostics, source backups, build logs and TRX results:

```text
C:\Users\piscda\AppData\Local\Temp\MultiExplorer-ReviewFixes-3d7840fb3e4d4661bf0d7e229da89baa
```
