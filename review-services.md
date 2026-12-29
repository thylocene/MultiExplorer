# Background service review — search, comparison and archive code

Read-only review of the background services listed in the task. Four defects are reported; the
code in this area is defensive (temporary-file staging, re-validation before replacement,
cancellation plumbing), so the list is deliberately short rather than padded.

---

## 1. Folder sync runs the deletions even when the copy half of the plan cannot start

**Severity: Medium** · `C:\Projects\Multiexplorer\FolderCompareDialog.cs:357-375`

```csharp
if (deletions.Length > 0
    && await _startOperation(FileOperationKind.Delete, deletions, null) is null)
{
    _status.Text = "Delete operation was not started; no copy operations were started.";
    SetBusy(false);
    return;
}

if (!await StartCopiesAsync(plan))
{
    _status.Text = "The copy operation could not start. Check the log, then compare again.";
    SetBusy(false);
    return;
}
```

**Trigger.** Sync files → set a mix of Delete and Copy actions → *Review actions…* → *Start
operations*, in a run where the copy batch cannot be started (`_startCopyBatch` returns `null`:
operation host unavailable, pane shutting down, queue refusing new work).

**Consequence.** The delete operation has already been dispatched and will run to completion, while
no copy is ever queued. The status text ("Check the log, then compare again") does not tell the user
that the deletions already happened, and the reverse ordering *is* handled explicitly one branch
above, so the asymmetry looks unintended. The delete confirmation itself warns "Deletions on network
shares may be permanent", i.e. the half-applied state is not always recoverable from the Recycle Bin.
Severity is Medium rather than High because the plan's delete and copy paths are disjoint (one action
per relative path), so nothing that was deleted was supposed to be re-created by the copies.

**Confidence: Confirmed by reading the code.** No test in `MultiExplorer.Tests` exercises a failing
`_startCopyBatch` after a successful `_startOperation`; `FolderSyncFolderSkipTests` passes stubs that
return `null` for both.

---

## 2. Hidden grid rows are dropped from the plan, so the "skipped subfolder" guard cannot fire

**Severity: Medium** · `C:\Projects\Multiexplorer\FolderCompareDialog.cs:290-298`,
`C:\Projects\Multiexplorer\FolderCompareDialog.Filters.cs:231-247`,
`C:\Projects\Multiexplorer\FolderComparisonService.cs:170-180`

```csharp
// FolderCompareDialog.cs:290 — only visible rows become selections
return _grid.Rows.Cast<DataGridViewRow>()
    .Where(static row => row.Visible && row.Tag is FolderDifference)
```

```csharp
// FolderComparisonService.cs:174 — the guard needs to see the skipped descendant
foreach (string skippedFolder in GetSkippedFolders(effectiveSelections))
{
    if (HasHiddenAncestor(skippedFolder, recursiveActions))
        throw new ArgumentException(
            "A selected folder action would include a skipped subfolder. ...");
}
```

`ApplyFolderSkipsToRows()` deliberately walks **all** rows (`FolderCompareDialog.Filters.cs:233`),
but `GetSelections()` — the only input to `BuildPlan` and `ValidatePlanAsync` — keeps only rows whose
`Visible` is `true`.

**Trigger.** With a folder row carrying a recursive action (Copy left → right / Delete right) and a
descendant row set to Skip, use *Difference* ▾ to hide the category the descendant belongs to, then
*Review actions…*.

**Consequence.** The skipped descendant is no longer part of `selections`, so the safety check in
`BuildPlan` cannot see it and the parent's recursive folder action is accepted. The subtree the user
explicitly excluded is copied or deleted along with its parent, silently.

**Confidence: Likely.** The asymmetry between the two row scans is certain. I could not construct the
required row combination from a *real* comparison result, because `CompareCoreAsync` adds a differing
directory to `hiddenSubtrees` (`FolderComparisonService.cs:~330`) and therefore emits no rows for its
descendants. The project treats the combination as real: `MultiExplorer.Tests\FolderSyncFolderSkipTests.cs`
(`Review_SkipFolderUpdatesHiddenDescendantsAndBlocksChildOverrides`) builds a folder row plus
descendant rows, hides rows, and then makes every row visible again *before* calling `GetSelections`,
so it does not cover this path.

---

## 3. "Archive creation failed" progress window closes itself after 700 ms; `closeImmediately: false` has no effect

**Severity: Low** · `C:\Projects\Multiexplorer\ArchiveExtractionProgressForm.cs:79-85` and `:132-146`,
caller at `C:\Projects\Multiexplorer\PanelView.Compression.cs:165-169`

```csharp
// ArchiveExtractionProgressForm.cs:79
private void timerProgress_Tick(object? sender, EventArgs e)
{
    if (_finished)
    {
        if (Environment.TickCount64 >= _closeAt) Close();
        return;
    }
...
// ArchiveExtractionProgressForm.cs:142
    btnCancel.Text = "Close";
    btnCancel.Enabled = true;
    _closeAt = Environment.TickCount64 + 700;
    if (closeImmediately) Close();
```

```csharp
// PanelView.Compression.cs:167
bool hasError = summary.StartsWith("Unable to", StringComparison.Ordinal);
window.Complete(summary, closeImmediately: !hasError);
```

**Trigger.** Right-click → *Compress to* → ZIP/7z/TAR (quick compress) on a selection where the
writer reports per-file errors, so `CreateAsync` returns a populated `OperationErrorAggregator`.

**Consequence.** `Complete` always arms `_closeAt`, so the window auto-closes ~700 ms later whatever
the caller passes; the `closeImmediately: !hasError` distinction and the re-enabled **Close** button
are dead. The summary "Archive creation failed" and the message "The original files have been kept."
flash for under a second. When the owning form is still alive, the only durable notice is a balloon
tip plus a `AppLog.Debug` entry, so a failed quick compression can pass unnoticed (no archive is
produced — `CreateCoreAsyncImpl` returns before `File.Move`, so nothing is overwritten).

**Confidence: Confirmed by reading the code.** `ArchiveExtractionProgressTests.cs:47,65` and
`ArchiveExtractCommandProgressTests.cs:85,134` only call `Complete(..., closeImmediately: true)`, so
no test asserts the lingering-window behaviour.

---

## 4. Archive preview extraction can leave a folder behind in %TEMP%

**Severity: Low** · `C:\Projects\Multiexplorer\ArchiveBrowserControl.cs:178-196` and `:307-327`

```csharp
// :185
string temporary = Path.Combine(Path.GetTempPath(), "MultiExplorer", "ArchivePreview", Guid.NewGuid().ToString("N"));
_temporaryFolders.Add(temporary);
StartOperation();
lblStatus.Text = $"Opening {item.Name}…";
await _catalog!.ExtractAsync(temporary, _folder, [item.Path], false, null, _operation!.Token, _passwords);
```

```csharp
// :319 — the one and only cleanup pass
// Files opened externally may remain locked; do not disrupt their owner.
foreach (string temporary in _temporaryFolders)
{
    try { if (Directory.Exists(temporary)) Directory.Delete(temporary, recursive: true); }
```

**Trigger.** Open an archive in a pane, double-click an entry to preview it, and close the archive
(or the application) while that extraction is still running.

**Consequence.** `Dispose` runs its single cleanup pass and finds the folder not yet created
(`ExtractAsync` creates the destination root on the worker thread), then `_lifetime.Cancel()` stops
the extraction — but any directory or committed file produced between the cleanup pass and the next
cancellation checkpoint stays under `%TEMP%\MultiExplorer\ArchivePreview\<guid>` forever. Repeating
the sequence accumulates orphaned folders; nothing else in the application sweeps that directory.

**Confidence: Likely.** The ordering (add path → cleanup pass → extraction continues briefly) is
confirmed by reading; whether a given run leaves a directory or a whole file behind depends on where
cancellation is observed. `ArchiveLifetimeTests.cs` covers cancellation of the browser's operations
but not the preview temp-folder cleanup.

---

## Scope notes

**Examined in full:** `FileSearchService.cs`, `FileSearchDialog.cs`, `FileSearchQuery.cs`,
`FileSearchDates.cs`, `SearchHitArchive.cs`, `SearchDatesPanel.cs`, `FolderComparisonService.cs`,
`FileComparisonService.cs`, `FolderCompareDialog.cs` + `.Events/.Filters/.Grid/.TextMerge/.Designer`,
`TextCompareDialog.cs` (+ Designer disposal), `ArchiveCreationService.cs`,
`ArchiveCreationProgressReader.cs`, `ArchiveCreationUiProgress.cs`, `ArchiveCreationOptions.cs`,
`ArchiveCreationPreferences.cs`, `ArchiveWriterWorkingDirectory.cs`, `ArchiveOperationManager.cs`,
`ArchiveCatalog.cs` + `.Tar/.Drop`, `ArchiveBrowserControl.cs` + `.DragDrop/.Designer`,
`ArchiveListView.cs`, `ArchiveExtractionCommand.cs`, `ArchiveExtractionProgressForm.cs`,
`ArchiveExtractDialog.cs` + Designer, `ArchiveCreateDialog.cs`, `ArchivePasswordSession.cs`,
`ArchiveErrorNotifier.cs`, `ArchiveLoadingProgress.cs`, `ArchiveCompressionMenu.cs`,
`MainForm.ArchiveOperations.cs`, `MainForm.ArchiveDragDrop.cs`, `ExplorerHost.ArchiveDragDrop.cs`.
Read as callers (outside the stated scope, used only to judge reachability):
`PanelView.Archives.cs`, `PanelView.Compression.cs`, `NativeFileCopy.CommitReplacement`,
`ManagedDetailsListView.SelectAllItems`, `MainForm.cs:970-1010`.

**Checked and found sound (no finding raised):**
- Archive creation never promotes a partial archive: output is staged as `.MultiExplorer-<guid>.tmp`
  next to the destination, `File.Move(temporary, destination, overwrite)` runs only after a zero exit
  code, and both the temp and list files are removed in `finally`
  (`ArchiveCreationService.cs:177-284`). Collected-entry errors and writer warnings abandon the run.
- Archive extraction stages each file, verifies its length, re-checks for reparse points, then
  commits with `File.Replace` semantics; the temp file is deleted on every error path
  (`ArchiveCatalog.cs:255-293`).
- Hit-spill files (`SearchHitArchive`) use `FileOptions.DeleteOnClose` and are disposed on every
  non-matching/cancelled path (`FileSearchService.cs:333-372`, `:403-418`).
- Cancellation plumbing in `FileSearchDialog`, `FolderCompareDialog`, `ArchiveBrowserControl`,
  `ArchiveExtractionCommand` and `TextCompareDialog`: each cancels its workers on `FormClosing`/
  `Dispose`, and all `async void` handlers in scope wrap their bodies in `try/catch`.
- `ArchiveBrowserControl.ChangeSelection` uses `lvEntries.Items[index]` on a virtual-mode
  `ListView`; this materializes a throwaway `ListViewItem` per row via `RetrieveVirtualItem` but does
  not throw, so it is a performance cost only (excluded by the review rules).

**Deliberately not reviewed:** files outside the stated scope (panel/shell/Explorer host internals,
viewer and operation-host projects, theming, installer), the `MultiExplorer.Tests` project itself
except where consulted for existing coverage, and `*.Designer.cs` layout/theming code except where a
property mattered to a finding (`VirtualMode`, `trkLevel` bounds, event wiring).

**Not verified at runtime:** nothing was built or executed, so all timing-dependent claims (findings
3 and 4) rest on reading the code.
