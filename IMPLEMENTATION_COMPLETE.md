# MultiExplorer implementation and verification status

**Current Debug:** 1.8.91  
**Latest Release MSI:** 1.8.91  
**Reviewed:** 2 November 2026

This report describes implementation verified against the current source and release record.
Historical percentage improvements in the earlier performance proposal remain estimates. Correctness
tests do not prove speed improvements.

Version 1.8.91 supersedes the 1.8.90 missing-shortcut guard. It follows saved `target.lnk`
destinations and monitors local shortcut records to request This PC navigation updates. Missing
local metadata does not establish that a Shell network location was deleted. All 61 focused
navigation, shortcut-recreation, breadcrumb, shared watcher and native startup checks passed.
Reading the user's local shortcut confirmed its saved UNC destination without opening the share. The
user confirmed the network location works before requesting the Release installer.

Version 1.8.89 implements bounded local content-search concurrency, event-driven Shell selection
refreshes with a ten-second local fallback, and a single drawing-cache clear/root invalidation per
theme pass. All 176 distinct focused cases passed, including search equivalence, pause/cancellation,
in-flight selection requests and dialog/theme regressions. A warm local 64 MiB fixture measured a
median 1.38 seconds with one reader versus 0.71 seconds with two using the same Debug assembly. See
the [performance update](docs/PERFORMANCE_UPDATE_2026-11-02.md) for scope and limitations. The Debug
build is provided for user testing.

Version 1.8.88 fixes confirmed Dark-mode disabled-text rendering across managed captions/buttons and
native edit/dropdown fields. The shared treatment also runs in file-operation dialogs. Controls
remain disabled, passwords remain masked, and the new rendering defers to Light/high-contrast modes.
The Sync-only checksum workaround is replaced by the shared checkbox treatment. See the
[Dark-mode review](docs/DARK_MODE_REVIEW_2026-11-02.md) for findings and verification. Release MSI
1.8.88 was built after Debug testing.

All 86 distinct focused cases passed, covering rendered text, control state, password masks,
text/RTF integrity, inherited disabling, handle recreation, theme switches and long scrolled fields.
The standard Debug build has no warnings or errors.

Version 1.8.87 routes Up/Down from the address editor to its nonactivating history popup, previews
the selected path in the editor and retains Enter/Escape to navigate/cancel. Typing clears the
history highlight. Early arrow keys and reopening ignore obsolete popup callbacks. Release MSI
1.8.87 was built after Debug testing.

All 14 focused keyboard/history/help and editor-transition checks passed. Tests exercise the actual
WinForms key-message preprocessing, scrolling to the end of history, edited-address navigation,
Escape, mouse selection, empty history and deferred popup callbacks.

Version 1.8.86 adds a This PC dropdown for Windows' top-level filesystem folders and drives, plus a
trailing chevron for the current folder's immediate subfolders. Both use the existing searchable
picker. This PC remains separate from filesystem paths, editing, history and archive drop
destinations. Release MSI 1.8.86 was built after Debug testing.

All 48 focused feature/help/scrolling/popup checks passed, including light/dark size and font
captures at 100%, 150%, 200% and 250%. The standard Debug build has no warnings or errors.

Release MSI 1.8.91 was built and signed with the existing MultiExplorer certificate on 2
November 2026. All 358 packaged files matched the fresh publish, and all 17 installer launch checks
passed. The published and embedded help include all 50 JSON settings and match the source. Release
and WiX builds have no warnings or errors. The tested Debug output is unchanged; see
[build details](BUILD_SUMMARY.txt) for the artifact and validation record.

Version 1.8.85 narrows the comparison overview column from 32 to 20 logical pixels and reduces its
left margin from 4 to 2 pixels, preserving the two tracks, viewport outline and navigation.

All eight focused overview layout/navigation checks passed across both themes and all four supported
scaling levels; the Debug build has no warnings or errors.

Version 1.8.84 adds a whole-file overview to the text/binary comparison window. Separate left/right
change tracks and a viewport outline support clicking, dragging and keyboard navigation across the
full comparison, including binary pages. Bounded map data is generated during background comparison
and refreshed after draft edits, undo/redo and file switches.

All 73 focused comparison/merge/overview checks passed, including light/dark layouts at all four
supported scaling levels and navigation across binary pages. The Debug build has no warnings or
errors.

Version 1.8.83 implements the three measured performance opportunities: reuse directory-enumeration
metadata for Sync, skip equal binary blocks, and reduce browsing/filter row allocations through
bounded display-string sharing and stable index sorting. Live validation, checksums and existing
sorting/selection semantics are retained. See the
[performance review](docs/PERFORMANCE_REVIEW_2026-11-02.md) and build summary for evidence and
limits.

Final validation passed 57 focused service/row-order checks and 58 related UI checks, with zero
build warnings or errors. The broader UI suite also exposes a busy-browser close delay and
deferred-context filter-disposal failures, both reproduced in unchanged 1.8.82. Those issues remain
open and are recorded separately from the 115 passing focused checks.

The [application review](docs/APPLICATION_REVIEW_2026-10-30.md) retains the original 1.8.78 findings
and measurements and records the subsequent 1.8.79 remediation. Findings 1–4 are addressed: merge
commit validation and recovery, archive entry revalidation, bounded/coalesced network probes and
theme-test cleanup ordering. Finding 5 and intermittent native-focus observations remain separate
investigations.

The 1.8.82 update removes the navigation-collapse experiment at the user's request. The original
navigation viewport and View-menu show/hide behavior are restored. Earlier review fixes and the main
left/right pane collapse controls are retained. All 30 focused layout, visibility, tab-setting and
resize checks passed; the Debug build has zero warnings and errors.

## Source-backed implementation

| Area               | Current behavior                                                                                                                  | Main source                                                                                                                                                    |
| ------------------ | --------------------------------------------------------------------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| SHA-256 comparison | Bounded `Parallel.ForEachAsync` readers, asynchronous hashing, metadata checks before/after reads and selected-file revalidation  | [FolderComparisonService.cs](FolderComparisonService.cs)                                                                                                       |
| Folder data        | Shared, asynchronous nonrecursive snapshots with cancellation and coalesced refresh                                               | [DirectorySnapshotCache.cs](DirectorySnapshotCache.cs)                                                                                                         |
| Native browsing    | Dedicated browser STA and queued native operations rather than synchronous cross-thread UI polling                                | [ExplorerHost.cs](ExplorerHost.cs), [BrowserThread.cs](BrowserThread.cs)                                                                                       |
| UI polling         | Recent activity uses 300 ms; idle polling uses 2000 ms                                                                            | [MainForm.cs](MainForm.cs)                                                                                                                                     |
| Fast copying       | Bounded local/network pipeline with conflict choices, progress, pause and cancellation; unsupported work uses the Shell           | [FastFileOperation.cs](MultiExplorer.OperationHost/FastFileOperation.cs), [CopyPreflight.cs](CopyPreflight.cs)                                                 |
| Fast moves         | Opted-in eligible same-drive renames without Windows Undo                                                                         | [FastLocalMove.cs](MultiExplorer.OperationHost/FastLocalMove.cs)                                                                                               |
| Permanent deletion | Eligible large local operations, including supported NTFS read-only regular files without changing surviving hard-link attributes | [FastPermanentDelete.cs](MultiExplorer.OperationHost/FastPermanentDelete.cs), [NativePermanentDelete.cs](MultiExplorer.OperationHost/NativePermanentDelete.cs) |
| Sync batches       | One source/destination-aware copy request and existing-file decision across subfolders and both directions                        | [FolderCompareDialog.cs](FolderCompareDialog.cs), [OperationManager.cs](OperationManager.cs)                                                                   |
| IPC compatibility  | `Operations\v3` queue and directory-derived broker mutex isolate destination-aware requests and folder-merge cleanup              | [OperationContracts.cs](OperationContracts.cs)                                                                                                                 |
| Rendering          | Managed Details, optional DirectX rows, DPI-scaled metrics and native Shell fallback                                              | [ManagedDetailsListView.cs](ManagedDetailsListView.cs), [Direct3DPaneRenderer.cs](Direct3DPaneRenderer.cs)                                                     |
| Packaging          | Self-contained Release, ReadyToRun for application/runtime assemblies and an excluded Windows SDK projection                      | [MultiExplorer.csproj](MultiExplorer.csproj), [Directory.Build.props](Directory.Build.props)                                                                   |

Hash concurrency is `Math.Max(1, Environment.ProcessorCount / 2)`. Parallel readers finish before
comparison dictionaries are updated. An unreadable or changed file stops the comparison rather than
producing a partial valid plan.

Main-window polling intervals are distinct from the 125 ms broker scan and 500 ms application
operation-state poll.

## Current review and release validation

Version 1.8.82's MSI build recorded zero warnings and errors and verified all 358 packaged files
against the fresh publish. All 17 installer launch-condition checks passed. The MSI uses the
existing self-signed MultiExplorer certificate, without an online timestamp. Signature verification
reports the expected untrusted root, with no digest mismatch. The existing Debug output is
unchanged.

The [review report](docs/APPLICATION_REVIEW_2026-10-30.md) records the original 1.8.78 review's
exact test counts, isolated failure reproductions and limits; the whole discovered suite was not
run.

The subsequent 1.8.79 Debug build contains the four review fixes and their regression coverage.
Build details and focused results are recorded in the review and build summary. These fixes are
included in the 1.8.82 Release installer, together with removal of the navigation-collapse
experiment.

## Historical 1.8.59 validation

- 100 related copy, preflight, conflict, profile, refresh and queue checks passed.
- 69 comparison, Sync dialog, filtering and theme checks passed.
- Broker integration covered Replace, Skip, per-file review and cancellation with fast copying
  enabled and disabled.
- Identical filenames in three destination folders and copies in both directions retained their
  intended paths after one conflict decision.
- The self-contained published helper passed a destination-aware batch smoke check with one
  replacement decision.
- All 358 packaged files matched the fresh publish, and all 17 installer launch-condition checks
  passed.
- The MSI was signed with the existing MultiExplorer certificate and its signature integrity was
  verified.

The latest artifact location and verification hash are recorded in
[BUILD_SUMMARY.txt](BUILD_SUMMARY.txt). These are release-specific functional results, not a
throughput or first-start benchmark.

## Debug output

```text
C:\Projects\MultiExplorer\bin\Debug\net8.0-windows10.0.18362.0\MultiExplorer.exe
```

Keep the helper and supporting files beside the executable. Build Debug first for testing
application changes. A new MSI requires an explicit request after testing; an MSI-only request
builds Release without rebuilding Debug.

## Performance claims that still need measurement

- The historical 40–60% sync estimate is not a verified guarantee.
- The earlier preview-pooling, allocation and icon-loading proposals are not evidence of measured GC
  or rendering improvements in the current code.
- Excluding `Microsoft.Windows.SDK.NET.dll` from ReadyToRun reduces precompiled payload size. It can
  add JIT work when its methods are used, but no controlled cold-start comparison currently
  attributes the first-launch delay to it.
- Historical warm-cache bundled/separate-file timings are not reboot-cold startup measurements.

See [the performance index](PERFORMANCE_INDEX.md) for measurement conditions and the
[architecture reference](docs/MultiExplorer-Application-Architecture.md) for current ownership,
threading and lifecycle rules.

## Compatibility and test-data boundaries

Preserve snapshot validation, cancellation, Shell STA ownership, user conflict choices and
destination paths. Never retry an entire operation through another engine after partial fast work.

Use unique local system temporary folders for diagnostics and fixtures. Network integration requires
a disposable share designated for the current task.
