# MultiExplorer Application Architecture

**Application version:** 1.8.121 Debug and Release MSI  
**Updated:** 10 November 2026  
**Target:** Windows 10/11 x64  
**Implementation:** C# / .NET 8 / WinForms  
**Main application framework:** `net8.0-windows10.0.18362.0`

This document describes the current application structure, thread and process boundaries, Windows
Shell integration, keyboard navigation, command availability, file operations, persistence, and
release packaging. The implementation is the source of truth; the source map below links to the main
entry points.

The [companion PDF](MultiExplorer-Application-Architecture.pdf) is an exported snapshot. Regenerate
it from this maintained Markdown and its diagrams with
[Generate-ArchitectureDocument.py](../tools/Generate-ArchitectureDocument.py). The PDF is also
copied to the project root. The standalone [overview DOT source](application-architecture.dot) and
[other Graphviz sources](architecture/) remain earlier snapshots and are not used by the current PDF
generator.

## 1. Runtime component view

```mermaid
flowchart TB
    subgraph App["MultiExplorer.exe"]
        Program["Program: startup and activation"]
        Main["MainForm: WinForms UI STA"]
        Panels["Two PanelView controls"]
        Native["ExplorerHost / BrowserThread per tab"]
        Managed["Managed Details and filter results"]
        Cache["DirectorySnapshotCache"]
        Manager["OperationManager"]
        Preview["PreviewPane"]
        Program --> Main
        Main --> Panels
        Main --> Manager
        Panels --> Native
        Panels --> Managed
        Managed --> Cache
        Panels --> Preview
    end
    subgraph Broker["MultiExplorer.OperationHost.exe"]
        BrokerUI["OperationBrokerContext / progress UI STA"]
        Workers["FileOperationRunner: preflight and engine selection"]
        Fast["Bounded fast filesystem workers"]
        STA["OLE-initialized Shell worker STA"]
        Workers --> Fast
        Workers --> STA
        BrokerUI --> Workers
    end
    Store["Operations/v3: request, state and control files"]
    Shell["Windows Shell, file system and registry"]
    PreviewServer["Windows preview handler local server"]
    Manager -.-> Store
    BrokerUI -.-> Store
    Workers -.-> Store
    Native --> Shell
    STA --> Shell
    Fast --> Shell
    Preview --> PreviewServer
```

| Executable or external component      | Responsibility                                                                                                |
| ------------------------------------- | ------------------------------------------------------------------------------------------------------------- |
| `MultiExplorer.exe`                   | Main window, two panes, tabs, managed views, settings, tray behavior, selection and operation coordination.   |
| `MultiExplorer.OperationHost.exe`     | Shared broker and progress window; async preflight, bounded fast workers and a Shell STA for fallback.        |
| Windows Shell                         | Native folder views, context menus, metadata, file associations, clipboard formats and Shell file operations. |
| Preview handler local server          | Registered `IPreviewHandler` implementation, normally hosted by Windows outside the main process.             |
| QuickLook, when installed and running | Optional preview integration.                                                                                 |

A normal operation launch starts OperationHost with `--broker --exit-when-idle`. A mutex allows an
existing broker to collect the request while a redundant broker launch exits. Multiple concurrent
operations share that broker process, with independent runners. Fast operations use bounded
filesystem workers; Shell fallback uses an OLE-initialized STA. The older `--request` entry point
remains available for a single request, but is not the normal application path.

The broker isolates file operations from the main UI process. Its worker threads do not provide
process isolation from one another: a broker process failure can affect all operations it is
hosting. The separate ShareHost project is a diagnostic component and is excluded from the normal
application payload.

## 2. Startup, activation and application lifetime

`Program` is the application entry point. Release startup can relaunch through the installed sparse
package identity, unless identity relaunch is explicitly disabled. Debug startup bypasses this
relaunch. The process application user model ID is configured before top-level windows are created.

Start-pin activation is decoded before normal window startup. File activation uses `FileLaunch`;
folder activation is passed to the main window or persisted for the existing instance before the
restore broadcast is sent.

| Lifetime mechanism    | Release                           | Debug                                   |
| --------------------- | --------------------------------- | --------------------------------------- |
| Single-instance mutex | `MultiExplorer.SingleInstance.v1` | `MultiExplorer.SingleInstance.Debug.v1` |
| Restore message       | `MultiExplorer.ShowInstance.v1`   | `MultiExplorer.ShowInstance.Debug.v1`   |

This separation permits a Debug application to run alongside the installed Release application. A
second interactive instance restores the existing instance. A duplicate `--startup` launch exits
silently.

The UI startup path loads `AppSettings`, applies the saved theme, enables `PerMonitorV2` DPI
awareness and creates `MainForm`. The main form restores window geometry, pane widths and collapse
state, tabs and active tab indices, folder paths, view preferences and preview layout.

Initial Shell navigation is deferred until the window can paint its loading overlays. Native pane
startup is sequenced: readiness of the first pane permits the second native pane to start. Both
managed file lists prepare immediately after the first paint, while the second native browser
remains deferred. Prepared local rows are displayed immediately beside reserved navigation space,
using each pane's last measured file-view insets scaled for the current DPI. Both rows and the
loading overlay use actual native bounds as soon as they exist; native frame/view creation posts an
early layout update so neither covers the tree. First-list presentation is measured separately from
full browser readiness; folder/archive activation remains queued until that pane's startup
completes. Initial rows use GDI; the selected DirectX renderer starts after native pane startup so
its device and surface initialization cannot delay first-list display. Navigation-tree expansion and
selection continue asynchronously after native navigation; they do not delay showing ready file
lists or starting the second browser. Polling and the startup timeout cannot activate a deferred
browser. Initial presentation has a 30-second timeout so the main window is not held indefinitely
waiting for a native view. A startup-to-tray launch defers pane initialization until the user opens
the window.

`MainForm` owns the tray icon and exit policy. Settings can make closing the window minimize it to
the tray. Active file operations are considered when deciding whether to cancel, wait, or exit after
completion.

## 3. Main window and pane ownership

`MainForm` owns two independent `PanelView` controls, a `SplitterBar`, the refresh timer and
`OperationManager`. Each pane retains its own tabs, history, current location, selection
presentation and optional side panels. Collapsing a pane preserves that state.

| Component                  | Responsibility                                                                                    |
| -------------------------- | ------------------------------------------------------------------------------------------------- |
| `TabBar`                   | Add, select, close, reorder and move tabs between panes; keyboard tab targeting and activation.   |
| `PathBar`                  | Breadcrumb navigation, This PC and subfolder menus, direct path editing, history and filter text. |
| `CommandBar`               | Application and pane commands, view settings and menus.                                           |
| `ExplorerCommandBand`      | Managed folder command band used in both light and dark themes.                                   |
| `KeyboardToolStrip`        | Shared toolbar focus traversal, accessible toolbar role and visible keyboard focus.               |
| `ManagedDetailsListView`   | Managed Details presentation, including columns, sorting, grouping, selection and inline rename.  |
| `PanelView.FilterListView` | Managed results for the active pane's type-to-filter view.                                        |
| `DetailsPanel`             | Selection metadata and Shell icon.                                                                |
| `PreviewPane`              | Text preview or a registered preview handler.                                                     |
| `ExplorerHost`             | Per-tab native Shell view and cached Shell state.                                                 |
| `PaneCommandState`         | Derived availability of pane commands from location, loading, selection and clipboard state.      |

The visible view is the selection authority. Filter results supply selection while filtering,
managed Details supplies selection while that view is active, and the native Shell snapshot supplies
it otherwise. Hidden native selection must not enable commands or become the target of a visible
managed selection's actions.

Opening the current location in the other pane navigates that pane. Copy or move commands transfer
selected items. Folder comparison and synchronization are separate, explicit workflows with a
reviewed action plan.

## 4. Shell hosting, apartments and refresh

Every tab owns an `ExplorerHost`. Each host creates a `BrowserThread`, an OLE-initialized STA with a
native child window and its own Win32 message loop. `IExplorerBrowser` and its Shell view are
created in that apartment.

```mermaid
sequenceDiagram
    participant UI as WinForms UI STA
    participant Host as ExplorerHost
    participant STA as BrowserThread STA
    participant Shell as IExplorerBrowser / Shell view
    UI->>Host: Navigate, resize or invoke a command
    Host->>STA: Post commands or await InvokeAsync
    STA->>Shell: Apartment-owned COM call
    Shell-->>STA: Navigation or selection notification
    STA->>Host: Update cached view and selection state
    Host-->>UI: Marshalled notification
    UI->>Host: Read cached command selection snapshot
    UI->>UI: Refresh controls and command availability
```

A native Shell operation can enter a nested modal loop. Keeping Shell views on their own STAs lets
the WinForms thread continue painting and responding. `BrowserThread.Post` queues nonblocking work,
including layout updates. UI command/selection queries use cached snapshots, and asynchronous
queries await `InvokeAsync`. Native COM interfaces remain owned by their apartment; managed
callbacks are marshalled to the UI. Browser recreation waits asynchronously for the preceding view
to shut down. Tab closing and normal application exit prepare native browsers before disposing their
parent windows, since parent HWND destruction can itself wait on a busy child. Forced, unprepared
window destruction retains synchronous COM cleanup to preserve the native lifetime.

`ExplorerHost` caches a `ShellSelectionSnapshot` containing the folder path, total item count,
actual selected count, selected filesystem paths and selection capabilities. The native STA reads
`IFolderView2` and selected `IShellItem` attributes, intersecting capabilities across the selected
items. Reading this snapshot for toolbar updates does not require a synchronous Shell call.

Actual selection is distinct from a focused item used as a preview fallback. Previewing a focused
item must not make selection-dependent commands available when nothing is selected. Snapshots are
matched to the active location to avoid using an old folder's selection during navigation.

The main refresh timer is adaptive: 300 ms during recent activity and 2 seconds when idle, using a
1.5-second activity window. Event notifications provide timely updates; polling also reconciles
cached view, selection and status information. Shell view state uses the application's Shell
property bag, while application settings persist managed layout and per-pane preferences.

## 5. Keyboard accessibility and command availability

### 5.1 Focus routing

`KeyboardToolStrip` is the base of both command bars. Tab and Shift+Tab traverse visible, enabled,
selectable toolbar items, including overflow handling, then continue through the form's focus order.
Toolbar items have accessible names, and the selected keyboard target receives a focus indication.

`PanelView` defines the order of its managed controls and bridges tab navigation to and from the
native Shell view through `TabNavigationRequested`, `ShellTabNavigationEventArgs` and
`FocusFromTab`. When managed Details covers the native file view, `TabNavigationOnly` keeps the
visible native navigation tree reachable without sending focus into the covered file list.

| Key or control              | Behavior                                                                |
| --------------------------- | ----------------------------------------------------------------------- |
| Tab / Shift+Tab             | Move forward or backward through applicable controls and toolbar items. |
| Alt+1                       | Select and focus the left pane.                                         |
| Alt+2                       | Select and focus the right pane.                                        |
| Tab bar arrows / Home / End | Move the keyboard target between tabs and the add-tab control.          |
| Tab bar Enter / Space       | Activate the targeted tab or add-tab control.                           |
| Tab bar Delete              | Close the targeted tab where permitted.                                 |
| Splitter arrow keys         | Adjust the split.                                                       |
| Splitter Enter / Space      | Toggle the left / right pane collapse state respectively.               |

`MainForm.GetApplicationShortcut` recognizes Alt+1 and Alt+2 from both managed input and native
`WM_KEYDOWN` / `WM_SYSKEYDOWN` routing. Pane-focus requests are handled before loading guards,
allowing a pane to be selected while its folder is still loading.

`MainForm.FocusPane` expands a collapsed target pane, keeps its current selection and filter, and
asks `PanelView.FocusPaneContent` to choose an appropriate focus target: loading toolbar, filter
results, unavailable-folder surface, managed Details or native file view. It respects the main
form's visible and enabled state so it does not steal focus from modal UI.

The path bar's clear control is keyboard reachable, address-editor focus exit is deferred to allow
related controls to receive focus, and the managed text preview can receive keyboard focus.

### 5.2 Context-aware toolbars

```mermaid
flowchart LR
    Native["Cached native selection and capabilities"] --> Refresh["PanelView.RefreshCommandAvailability"]
    Visible["Visible managed or filtered selection"] --> Refresh
    Location["Location, loading and network state"] --> Refresh
    Clipboard["FileClipboard / WM_CLIPBOARDUPDATE"] --> Refresh
    Refresh --> State["PaneCommandState"]
    State --> Bar["CommandBar item Enabled values"]
    State --> Band["ExplorerCommandBand item Enabled values"]
    Bar --> Theme["ThemeManager: disabled text, icons and arrows"]
    Band --> Theme
```

`PaneCommandState` combines readiness, location type, parent availability, selection and clipboard
formats. Both command bars map their items to `CommandBar.Cmd` values and update `Enabled` from this
shared policy. The folder band's Open command uses the same selection state.

| Command                              | Availability rule                                                                 |
| ------------------------------------ | --------------------------------------------------------------------------------- |
| Open                                 | Pane ready and at least one item selected.                                        |
| Cut / Copy                           | Ready selection with Move / Copy capability respectively.                         |
| Copy paths                           | Ready selection containing filesystem paths.                                      |
| Rename                               | Exactly one selected item with Rename capability, and pane ready.                 |
| Delete                               | Ready selection with Delete capability and filesystem paths.                      |
| Properties                           | Ready selection with Properties capability.                                       |
| New folder                           | Ready filesystem folder.                                                          |
| Paste                                | Ready filesystem folder and a supported file clipboard format.                    |
| Select all                           | Pane ready and total items exceed selected items.                                 |
| Select none                          | Pane ready and at least one selected item.                                        |
| Invert selection                     | Pane ready and the folder contains items.                                         |
| Up                                   | Current location has a navigable parent.                                          |
| Refresh / Open in other pane         | A current location exists, including an unavailable location that may be retried. |
| Compare folders                      | Pane ready in a filesystem folder.                                                |
| Shell view modes and display toggles | Pane ready.                                                                       |
| General application commands         | Remain available unless another existing UI condition disables them.              |

Readiness excludes initial loading and network locations being checked or marked unavailable.
Filesystem classification handles fully qualified local paths and complete UNC share paths,
including incomplete-UNC edge cases. Command enablement does not guarantee filesystem permissions or
the eventual success of a Shell operation; execution still handles errors and Shell restrictions.

Availability refreshes after selection, navigation, filtering, loading and network transitions, view
changes, clipboard changes and normal refresh polling. Virtual-list selection range notifications
are coalesced before updating controls.

`FileClipboard` uses `IsClipboardFormatAvailable` for `CF_HDROP`, Shell IDList Array,
FileGroupDescriptorW and FileGroupDescriptor. This detects supported file data without opening the
clipboard or materializing delayed data. Each pane registers a clipboard format listener when its
window handle is created, removes it on handle destruction, and responds to `WM_CLIPBOARDUPDATE`.

`ThemeManager` renders disabled icons at 35% alpha, mutes text and arrows, and suppresses disabled
hover/pressed decoration in both themes. Disabled items are also skipped by keyboard toolbar
navigation. This policy governs toolbar availability; command execution and other entry points
retain their own guards.

## 6. Managed views, filtering and network folders

### 6.1 Directory snapshots and managed Details

`DirectorySnapshotCache` shares immutable, nonrecursive directory metadata between managed Details,
filtering and item counting. Entries are keyed by normalized, case-insensitive paths. Subscribers
share directory watchers and coalesced scans; obsolete results are discarded, and the final
subscriber's release disposes the watcher. The maximum snapshot age is 45 seconds.

Snapshot scans transform enumeration metadata directly, avoiding a FileInfo or DirectoryInfo for
each entry. Managed Details coalesces watcher events before posting to its UI handle. Existing
asynchronous loading, cancellation and UI dispatch remain in place.

Row preparation shares type and formatted-size strings in a pass-local cache capped at 256 values
per kind. Filtering formats visible columns directly instead of constructing a second complete
managed row. Display sorting orders lightweight indexes stably, preserving culture-aware Name/Type
comparers, grouping, folder placement and previous metadata-sort ties. Prepared-directory caches and
their snapshot/column/culture invalidation remain in place.

Prepared ungrouped metadata sorts also retain their last order, reusing it only while the caller
still displays that exact array. A different previous order must resolve ties again. Grouped sorts
recalculate date-dependent labels. Identical sorted arrays bypass repeated row-appearance checks
after validating the current column, checkbox, grouping and row-size configuration.

Managed Details supports virtual rows, conditional grouping, checkbox selection, inline rename and
Shell-derived columns. Full paths identify items across refreshes. Column ordering is persisted per
pane, with Name pinned in place. Column resizing/reordering and feedback are handled by the managed
list and its header helpers. View settings control sorting and whether folders remain ahead of files
or interleave when sorting by name.

On navigation to an ancestor, retain the corresponding child folder as a pending Details selection.
Apply it once after the destination rows have successfully loaded, before DirectoryLoadCompleted.
Keep the selection and focused row by path through later refreshes. Consume the request so later
user selections win, discard it on a different navigation or tab activation, and leave keyboard
focus in whichever control the user has chosen.

Inline rename edits the existing native row, including owner-data virtual rows. Binding waits for
the editor to close. An isolated rename updates one row without moving it or changing the scroll
position. Preserve that display order through follow-up snapshots until an explicit refresh, sort,
grouping change or navigation. Keep the cached sort order intact so these commands apply the new
name's placement. Layout changes or concurrent folder changes still use the normal binding path.

With DirectX enabled, keep the row renderer active during inline rename. The native name editor
stays above the GPU child window, and the scene omits only the edited Name text. Switching all rows
to GDI during editing changes text metrics and visibly shifts other fields. Grouped views continue
to use standard drawing.

The native name editor's Tab and Shift+Tab keys are handled before WinForms dialog navigation.
Commit the current name, retain the next or previous displayed path, and open that path's editor
after the snapshot contains the completed rename. Unchanged names also advance; failures reopen the
current item with the entered text. Enter/Escape finish the sequence, and reaching either end
finishes without wrapping. Pending editor transitions suppress file commands and stop if focus
leaves the list or navigation changes.

Both rename editors use an injected FileRenameService. Filesystem work runs asynchronously, while
dialogs stay owned by the main form. Folder-name conflicts request confirmation before dispatching a
move of the source folder's immediate contents into the existing destination. The request carries
MergeSourceDirectory so the helper removes that directory only after a successful move and only when
empty. Remaining items keep the source and produce a warning. File conflicts show information
without dispatching a file operation. Native rename commits wait for the asynchronous decision;
confirmed merges stop native Details Tab continuation. Filtered merges retain the query and continue
Tab to the next available item. Defer removal of merged source rows until the active filtered editor
closes; keep selection by path and avoid reapplying the query on operation completion. Dialog
controls and DPI layouts live in the Designer file.

### 6.2 Type-to-filter and visible selection

Filter text uses an 80 ms debounce and cancellation/generation checks to prevent superseded results
from replacing newer input. Filtering uses the shared directory snapshot and follows the active
view's columns and sort settings.

Snapshot and native-column loading do not capture an ambient synchronization context. After each
background operation, filter preparation and publication use the live panel's UI handle. Validate
the request and its sort settings in the same UI callback that binds results; if sorting changed,
finish the new ordering on a worker before publishing. Keep equivalent column definitions stable and
release cancellation sources only when their owning requests finish. Debug builds log filter request
starts, loaded snapshot sizes, displayed result counts and abandoned requests.

Filtered selection is used for copy, cut, copy-path and open actions. For actions that require the
native view, the selected path is reconciled with the Shell before the filter is cleared and the
command proceeds. Operation-specific policy clears filters for relevant move and delete actions
while permitting copy to retain the current results.

Filtered F2 renaming uses a reusable text editor declared in PanelView.Designer.cs. Tab and
Shift+Tab commit and edit the next or previous displayed result. File I/O runs off the UI thread;
completion updates only that result's data and invalidates its row. Retain the query, row order and
results, including renamed entries that no longer match, until the filter is reapplied. Capture the
target path before committing, stop continuation on focus loss or a changed view, and cancel pending
work when the editor closes or the panel is disposed.

Filtered selection and hover changes invalidate the full visible width of affected rows, including
the empty area after the columns. Virtual selection-range notifications use the same invalidation.
The last displayed subitem also paints the trailing background during partial repaints, which can
arrive without a DrawItem callback. Keep the virtual data and scroll position intact.

Closing filtering resets merge tracking and advances its session generation. Discard cleanup
callbacks from an earlier session even if the next filter has the same text and host. Before
removing virtual rows, clear native selection and focus against their old indexes, then restore
surviving paths after the change.

Space supports QuickLook for the relevant selection. Ctrl+Space exits filter mode and invokes
QuickLook through the existing integration.

### 6.3 Network availability

`NetworkPathAvailability` checks remote folder availability off the UI thread with a two-second
timeout. A timed-out native filesystem probe can continue in the background, but its late result is
ignored by the current navigation flow.

Checking and unavailable states display managed feedback instead of blocking the main window. F5
provides a retry path. Automatic item counting and recursive selected-folder size calculation are
avoided on network locations. Explicit filtering, comparison or an enabled managed network view can
still enumerate a remote folder.

WSL UNC browsing is currently unsupported by the pane UI. The operation worker retains specialized
WSL copy support; this does not imply full WSL folder-view support.

## 7. File-operation broker and durable IPC

`OperationManager` coordinates application copy, move, recycle-delete and permanent-delete requests.
It validates input, handles configured delete confirmation and asks panes to navigate away from
deletion targets where needed. It writes the durable request before starting the broker.

```mermaid
sequenceDiagram
    participant UI as OperationManager
    participant Files as Operations/v3 directory
    participant Broker as OperationBrokerContext
    participant Worker as Operation STA
    participant Progress as OperationProgressForm
    UI->>Files: Write request JSON
    UI->>Broker: Launch --broker --exit-when-idle
    Broker->>Files: Discover request and create initial state
    Broker->>Worker: Start async runner; choose fast workers or Shell STA
    Worker->>Files: Publish state and progress
    Broker->>Progress: Show after display delay, or on error
    UI->>Files: Poll state every 500 ms
    UI->>Files: Create pause or cancel marker
    Worker->>Files: Observe control at cooperative checkpoints
    Worker->>Files: Write terminal state
    Broker->>Progress: Update or remove operation row
    Broker->>Broker: Exit when idle
```

The default IPC directory is `%LOCALAPPDATA%\MultiExplorer\Operations\v3`.
`MULTIEXPLORER_OPERATION_DIR` overrides it for isolated tests and diagnostics. The broker mutex
incorporates a hash of this directory, separating independent operation stores. The v3 subdirectory
prevents older helpers from consuming requests whose additional destination fields or folder-merge
cleanup they would ignore.

| File                | Owner and purpose                                                                                                                |
| ------------------- | -------------------------------------------------------------------------------------------------------------------------------- |
| `{id}.request.json` | UI-written ID, kind, sources, destination or explicit `CopyItems` pairs, engine preferences, placement, theme and creation time. |
| `{id}.state.json`   | Broker/worker-written acknowledgement, status, progress and result.                                                              |
| `{id}.pause`        | Presence requests cooperative pause; removal requests resume.                                                                    |
| `{id}.cancel`       | Presence requests cooperative cancellation.                                                                                      |

The UI tracks a newly written request as queued in memory. The broker owns creation of the initial
durable state; this avoids competing writers at acknowledgement time. An unacknowledged request
expires after 30 seconds.

The broker UI STA scans on a 125 ms timer. `FileOperationRunner` offloads filesystem preflight,
obtains copy decisions on the broker UI thread, and uses the eligible fast engine or an
OLE-initialized Shell worker STA. The shared progress form creates its window handle early so
installer shutdown can reach the broker even before progress is visible.

Progress display is delayed for one second from worker start. Fast successful operations can
complete without showing a row or progress window; errors become visible promptly. Worker progress
writes are throttled to about 150 ms, and control checks to about 75 ms. Pause and cancel are
cooperative and cannot interrupt every blocking Shell call immediately.

State includes queued, running, paused, cancelling and terminal completed, failed or cancelled
outcomes. It records item/work/byte progress, process ID, timestamps, error details, HRESULT,
warnings and failure stage. `FileOperationMetrics` measures source item and byte totals where
needed; `FileOperationPresentation` derives display information from operation state.

Supported copies use `FastFileOperation` when fast copying is enabled. `FastLocalMove` handles
eligible same-drive moves when opted in, and `FastPermanentDelete` handles eligible large local
permanent deletions. Read-only regular files on supported NTFS volumes can be deleted without
changing surviving hard links' attributes. Shell fallback retains `IFileOperation`; there is no
whole-operation retry after partial fast work. Specialized WSL copying uses `WslFileOperation` and
`StreamlessFileCopy`, including the `CopyFile2` path that avoids alternate stream handling where
required.

Keep both allocation retains the next suffix per original name and file/folder kind only within one
destination and operation. Existing and planned reservations still determine the lowest free name.
Stream-policy checks avoid source-path lookup for files whose destination already preserves
streams; directories and streamless destinations retain source-capability checks. Transfer limits,
native copying, cancellation and atomic replacement are unchanged by this preparation tuning.

`FileOperationStore` uses atomic writes and retries file-sharing conflicts. The UI discovers
existing operations at startup and detects exited workers. Transient request/control files are
removed after completion; retained state supports reconciliation. Cleanup runs periodically and
removes stale artifacts after the one-day retention window.

## 8. Appearance, previews and Windows integration

### 8.1 Theme and native UI boundaries

`ThemeManager` owns managed colors, renderers, menus and disabled command appearance. Each managed
theme pass clears shared GDI resources once, walks the control tree without clearing them
recursively, and invalidates the root once at completion. Native theming retains thread ownership
checks and Shell exclusions. `ExplorerCommandBand` provides a managed command surface over the
legacy native folder band in both light and dark themes. Settings exposes appearance preferences;
the More menu provides Settings, logs, Help, About and Exit.

Native theme changes can recreate Shell hosts so their windows use the correct theme. Native Shell
context menus retain their extension behavior: `ShellContextCommandBar`, `NativeMenuIconSet` and
`DarkShellMenuRenderer` supply presentation while owner-drawn Shell extension messages are delegated
through `IContextMenu2` / `IContextMenu3`.

### 8.2 Preview hosting

`PreviewPane` uses a bounded asynchronous text read and a read-only `RichTextBox` for plain `.txt`
files. Other supported files use registered Shell preview handlers.

`ShellPreviewHandlerFactory` resolves extension/ProgID registration and activates handlers with
`CLSCTX_LOCAL_SERVER`. The application retains a COM proxy and session resources, while the handler
runs in its local server, normally Windows' preview host. Initialization can use a stream, file or
Shell item depending on the handler.

Selection generations and cancellation prevent late previews from overwriting the current selection.
Hiding or releasing a preview tears down its session. Failure produces a fallback instead of
repeatedly attempting the same failed preview. `ExplorerPaneVisibility` suppresses duplicate native
preview UI.

### 8.3 Optional and explicit integrations

| Component                                                                  | Integration                                                                                               |
| -------------------------------------------------------------------------- | --------------------------------------------------------------------------------------------------------- |
| `FileLaunch`                                                               | Opens files through their association, using the containing folder as the working directory.              |
| `QuickLook` integration                                                    | Sends preview requests to the optional running QuickLook application over its per-user named pipe.        |
| `QuickAccessService` / `ShellNewMenu`                                      | Shell Quick Access and New-item integration, with warming deferred until after initial presentation.      |
| `ShortcutCreationService` / shortcut wizard                                | Windows shortcuts, hard links and symbolic links, with collision-safe naming.                             |
| `ShareDialog` / `FileSharingService`                                       | File/path clipboard sharing and MAPI email composition on a worker STA.                                   |
| `StartPinService` / `NativeFolderStartPinService` / `StartTileIconService` | Start integration, activation and tile assets using package identity where available.                     |
| `ExplorerWindowLauncher`                                                   | Optional opening in Windows File Explorer when a tab is dropped outside the application.                  |
| `FolderComparisonService` / comparison dialog                              | User-initiated comparison and a reviewed synchronization plan.                                            |
| `TextDiffService` / `TextMergeFileService` / `TextCompareDialog`           | Built-in line comparison, destination drafts, staged saves and guarded backup restoration in Sync files.  |
| `FileComparisonService` / binary comparison viewer                         | Text/hex mode selection, bounded binary snapshots, byte-difference regions and paged hex/ASCII rendering. |

Folder comparison defaults to size and modified time with a two-second tolerance. Optional SHA-256
comparison hashes ordinary files represented by result rows with bounded `Parallel.ForEachAsync`.
Selected hashes are checked again before applying a plan. Overlapping roots, unreadable scans and
limits stop comparison: 50,000 entries per side and 10,000 differences. Reparse points can be shown
but cannot be selected for sync.

Sync scans use metadata returned by directory enumeration rather than opening each entry again for
each metadata field. Checksum reads and pre-operation guards continue to query live metadata. Binary
comparison skips equal 4 KiB blocks and retains individual row masks, missing-byte counts, region
boundaries and cancellation checks for differing data.

The viewer's `DifferenceOverviewControl` shows separate left/right change tracks and the current
viewport across the complete aligned comparison. `DifferenceOverviewData` is bounded to 2,048
buckets; binary ranges are accumulated during comparison, and text ranges are prepared alongside the
background line diff. Click/drag and keyboard navigation use global rows, switching binary pages as
needed. Draft changes and file switches replace the map without rereading files to paint it.

The Difference menu lists populated categories and counts. Hidden rows retain their actions while
bulk changes and review use only shown entries. Skipping a folder also sets every descendant row to
Skip, including hidden rows, and prevents a descendant action from bypassing the folder exclusion.
The plan builder and pre-operation validation apply the same rule; recursive ancestor actions that
would include an excluded folder are rejected. Outside clicks, Escape and Enter dismiss the menu;
its input observers are scoped to its visible lifetime. Enter does not toggle a category or accept
sync.

After review and snapshot validation, all selected copies are submitted as one destination-aware
request through `OperationManager.StartCopyBatch`. One preflight and existing-file decision covers
subfolders and both directions. Replace, Skip, per-file review and cancellation retain each
destination. Deletions keep their separate confirmation and request.

Shell launch cancellation or access denial is not automatically retried through another launch
mechanism.

### 8.4 Search and archive operations

`FileSearchDialog` and `FileSearchService` provide asynchronous filename, content and date filtering
with cancellation and local search history. A bounded 256-candidate channel feeds up to two local
Boolean/literal content readers, limited by processor availability. Regex and network searches use
one reader. Consumers share locked result/statistics updates and retain per-file hit storage,
pause/cancellation and encoding behavior.

Filename predicates use direct loops over parsed inclusion/exclusion groups. Search counters mutate
only under the existing statistics lock; immutable SearchStatistics objects are created for progress
reports and completion instead of for every file/counter update. Published snapshots remain stable
while workers continue, and reporting retains its 100 ms / 1,000-result batching policy.

Shell selection events and navigation request an immediate coalesced snapshot on the browser STA.
Local idle polling requests a fallback only ten seconds after the last completed snapshot. A
generation counter preserves one follow-up if input arrives during a query. Network folders retain
their event-driven refresh policy; UI preview/status readers use cached snapshots.

Network-location navigation reads the local `target.lnk` using `IPersistFile` and `IShellLinkW` with
`SLGP_RAWPATH`, without resolving or probing the destination. The saved target enters the normal
network availability path. This PC breadcrumb entries use the same target mapping. Missing local
records retain Shell handling and never generate a deletion notification. A shared local directory
watch subscription coalesces network-location changes and posts nonblocking This PC/root update
notifications on the owning browser STA; disposal cancels pending work and releases the
subscription.

Archive creation uses the bundled writer. Quick compression shows the shared modeless progress
window immediately, with the current item, destination, elapsed time and cancellation. ZIP/7z
percentages come from UTF-8 writer output; TAR progress counts processed entries. Preparation and
finalization use an activity indicator. Updates are coalesced on the UI timer, and pane disposal
cancels creation. Archive drags carry a versioned metadata payload identifying the source view and
selected archive entries. Managed and filtered lists, native file and navigation views, and physical
breadcrumb segments route the drop through the owning MainForm to its source archive tab. Extraction
starts after the drop, uses the existing catalogue and password session, and runs file I/O off the
UI thread. An owned modeless ArchiveExtractionProgressForm shows the current item,
source/destination, item counts, elapsed time and cancellation. Coalesce worker reports on its UI
timer. Active-file notifications use a separate optional interface so ordinary progress callbacks
retain their completed-item contract. A request observer dispatches bounded destination refreshes
through MainForm, independently of the source view's lifetime. Always refresh at completion,
including cancellation or failure, while preserving the displayed folder and filter. Post native
refreshes without waiting on their STAs.

The source view owns cancellation and one conflict decision for all existing files. No archive
content is extracted while hovering. Breadcrumbs reject virtual archive segments and pan at their
edges to expose hidden ancestors.

`ArchiveBrowserControl` provides read-only browsing and extraction; temporary opening of archived
files does not edit the archive. Password sessions end when the archive tab closes. See
[application Help](../MultiExplorer.Help.html) for supported formats, search syntax and user-facing
options.

## 9. Settings, persistence and external access

| Storage or mechanism                                         | Contents                                                                                    |
| ------------------------------------------------------------ | ------------------------------------------------------------------------------------------- |
| `%APPDATA%\MultiExplorer\settings.json`                      | Application preferences, tabs, paths, window/pane geometry, column order and view settings. |
| `%LOCALAPPDATA%\MultiExplorer\app.log`                       | Application diagnostics.                                                                    |
| `%LOCALAPPDATA%\MultiExplorer\Operations\v3\`                | Durable file-operation requests, state and control markers.                                 |
| `%LOCALAPPDATA%\MultiExplorer\pending-folder-activation.txt` | Folder activation passed to an existing instance.                                           |
| Shell property bag                                           | Native folder-view preferences associated with MultiExplorer.                               |
| Task Scheduler: `\MultiExplorer Start with Windows`          | Optional current-user logon launch.                                                         |
| Sparse identity package and Start assets                     | Application identity, activation registration and generated pin imagery.                    |

`SettingsManager` writes settings atomically and uses defaults when settings cannot be loaded.
Shared application-data path handling provides environment and temporary-directory fallbacks when
the normal local application-data location is unavailable. Startup registration removes the obsolete
Run-key entry.

The application has no cloud service dependency or application telemetry path. User-directed actions
can access network shares, invoke email clients, open associated applications and use Shell
extensions; those integrations determine their own external access.

## 10. Build, versioning and MSI architecture

[Directory.Build.props](../Directory.Build.props) shares displayed version `1.8.123` and
self-contained runtime version `8.0.31` across the application and installer. Release output is x64
and self-contained. The application publishes separate files with ReadyToRun enabled, composite
ReadyToRun disabled, and single-file bundling/compression disabled. The Windows SDK projection is
excluded from ReadyToRun, and tiered compilation/PGO remain enabled. The size saving does not
establish a cold-start speed benefit: methods used from that projection can require JIT work in a
new process. Historical warm-cache packaging timings do not isolate this exclusion's startup cost.

[Directory.Build.targets](../Directory.Build.targets) removes unused runtime diagnostic payloads.
Installer harvesting filters unused non-English satellite resources. Help is deployed as HTML with
embedded recovery content.

The private x64 viewer retains every preview plug-in and the complete reduced English Office
runtime. [ViewerPayload.targets](../MultiExplorer.ViewerHost/ViewerPayload.targets) excludes unused
x86/ARM64 plug-in libraries and vendor symbols, and removes stale excluded files after application,
helper and test builds and publishing. QuickLook's matching source remains installed. Complete
LibreOffice source archives are kept in the source tree and supplied in a separate versioned ZIP
beside the MSI; `OfficeRenderer/SOURCE.txt` and the vendor provenance record explain availability.
The installer manifest rejects a stale publish containing excluded viewer files.

The [installer project](../MultiExplorer.Installer/MultiExplorer.Installer.wixproj) uses WiX 4.0.5
and builds a per-user MSI. The upgrade family uses `{C1965219-E757-47A2-AA69-F84F693B94DC}`; each
rebuild generates a new ProductCode. Upgrade sequencing removes the old product after installation
execution. The package permits downgrades, with the authored detection/UI handling existing
versions. Installer close-application handling reaches the main/tray application and the operation
broker.

[Build-Installer.ps1](../Build-Installer.ps1) coordinates the release pipeline:

1. Validate inputs and clean the intended publish directories.
2. Publish the application and OperationHost with consistent product and binary versions.
3. Build the sparse identity MSIX and visual assets.
4. Build and hash-verify the Office-source companion, generate harvested WiX files and release-note
   content, then rebuild the MSI. Direct installer-project builds also produce the source companion.
5. Validate packaged payloads against the current publish output.
6. Sign using the existing MultiExplorer certificate, timestamp where available, and create the
   versioned MSI copy.

Distribute `MultiExplorer-Office-Sources-<version>.zip` at the same download location as the MSI,
without an additional charge, or include both on offline distribution media. The source ZIP keeps
the original compressed vendor archives, licences, provenance and the Office renderer's build
inputs. Packaging checks the pinned vendor hashes and hashes every ZIP entry against its source.

The sparse identity package registers identity and activation while using the MSI-installed external
application location. Its version is distinct from the displayed three-part product version.

Binary FileVersion encodes UTC build days since 2000 and a two-second time component ahead of the
product major/minor components. Identity version uses product major/minor followed by the build
day/time components. This permits a later rebuild of the same displayed product version to carry
newer binaries and identity registration.

The 1.8.91 release record reports binary FileVersion `9802.14774.1.8` and 358 packaged files matched
to the fresh publish by SHA-256. The Release and WiX builds recorded no warnings or errors. The MSI
was signed with the existing self-signed MultiExplorer certificate. Signature verification reports
the expected untrusted root, with no digest mismatch. All 17 installer launch-condition checks
passed. The existing Debug output is unchanged. This offline build did not request an online
timestamp. See [build details](../BUILD_SUMMARY.txt) for the delivered artifact and hash.

The build script normally uses administrative extraction for payload validation. Where that is
unavailable, cabinet extraction and file-by-file hash comparison provide an alternative check.
Passing `-SkipMsiValidation` alone does not verify the package.

Workspace delivery conventions are:

- After a code fix or feature, build Debug first for user testing, using the standard output
  directory without a custom output location.
- Build an MSI only when requested after testing; an MSI-only request uses Release without an
  additional Debug build.
- Set `DOTNET_CLI_TELEMETRY_OPTOUT=1` before every .NET CLI invocation and run PowerShell without
  profiles.
- Reuse the existing self-signed signing certificate.

Standard artifact locations:

```text
C:\Projects\MultiExplorer\bin\Debug\net8.0-windows10.0.18362.0\MultiExplorer.exe
C:\Projects\MultiExplorer\MultiExplorer.Installer\bin\Release\en-US\MultiExplorer-Setup-1.8.91.msi
```

## 11. Source map and verification boundaries

The [30 October 2026 review](APPLICATION_REVIEW_2026-10-30.md) retains the original 1.8.78 evidence
and records the subsequent 1.8.79 fixes for findings 1–4. Merge Save and Restore validate the
destination actually displaced at commit and preserve concurrent versions during bounded atomic
recovery. Indexed extraction validates selected entry identities before writing. Network
availability coalesces outstanding probes and admits at most four underlying calls, with no extra
waiting queue; a timeout ends the caller's wait, not the provider call. Theme tests await STA
cleanup before completing. The browser shutdown concern and intermittent native-focus observations
remain separate investigations. The [performance update](PERFORMANCE_UPDATE_2026-11-02.md) records
the 1.8.89 changes, focused checks and warm local search measurement; it does not establish startup
or application-wide speed gains.

| Area                            | Main source files                                                                                                                                                                                                                                                                                                                                                                                        |
| ------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Startup and composition         | [Program.cs](../Program.cs), [MainForm.cs](../MainForm.cs), [PackageIdentityLauncher.cs](../PackageIdentityLauncher.cs)                                                                                                                                                                                                                                                                                  |
| Pane coordination               | [PanelView.cs](../PanelView.cs), [TabBar.cs](../TabBar.cs), [PathBar.cs](../PathBar.cs), [SplitterBar.cs](../SplitterBar.cs)                                                                                                                                                                                                                                                                             |
| Native hosting                  | [ExplorerHost.cs](../ExplorerHost.cs), [BrowserThread.cs](../BrowserThread.cs), [NativeMethods.cs](../NativeMethods.cs)                                                                                                                                                                                                                                                                                  |
| Keyboard and toolbar state      | [KeyboardToolStrip.cs](../KeyboardToolStrip.cs), [CommandBar.cs](../CommandBar.cs), [ExplorerCommandBand.cs](../ExplorerCommandBand.cs), [PaneCommandState.cs](../PaneCommandState.cs), [FileClipboard.cs](../FileClipboard.cs)                                                                                                                                                                          |
| Managed data and views          | [DirectorySnapshotCache.cs](../DirectorySnapshotCache.cs), [ManagedDetailsListView.cs](../ManagedDetailsListView.cs), [filter implementation in PanelView.cs](../PanelView.cs), [NetworkPathAvailability.cs](../NetworkPathAvailability.cs)                                                                                                                                                              |
| File-operation coordination     | [OperationManager.cs](../OperationManager.cs), [OperationContracts.cs](../OperationContracts.cs), [OperationMetrics.cs](../OperationMetrics.cs)                                                                                                                                                                                                                                                          |
| Copy preparation and fast paths | [CopyPreflight.cs](../CopyPreflight.cs), [CopyPathProfile.cs](../CopyPathProfile.cs), [FileOperationRunner.cs](../MultiExplorer.OperationHost/FileOperationRunner.cs), [FastFileOperation.cs](../MultiExplorer.OperationHost/FastFileOperation.cs), [FastLocalMove.cs](../MultiExplorer.OperationHost/FastLocalMove.cs), [FastPermanentDelete.cs](../MultiExplorer.OperationHost/FastPermanentDelete.cs) |
| Broker and progress             | [OperationHost Program.cs](../MultiExplorer.OperationHost/Program.cs), [OperationBrokerContext.cs](../MultiExplorer.OperationHost/OperationBrokerContext.cs), [OperationProgressForm.cs](../MultiExplorer.OperationHost/OperationProgressForm.cs), [ShellFileOperation.cs](../MultiExplorer.OperationHost/ShellFileOperation.cs)                                                                         |
| Theme and preview               | [ThemeManager.cs](../ThemeManager.cs), [PreviewPane.cs](../PreviewPane.cs), [ShellPreviewHandlerFactory.cs](../ShellPreviewHandlerFactory.cs)                                                                                                                                                                                                                                                            |
| Settings and launch             | [AppSettings.cs](../AppSettings.cs), [SettingsManager.cs](../SettingsManager.cs), [FileLaunch.cs](../FileLaunch.cs)                                                                                                                                                                                                                                                                                      |
| Comparison and sharing          | [FolderComparisonService.cs](../FolderComparisonService.cs), [FileSharingService.cs](../FileSharingService.cs)                                                                                                                                                                                                                                                                                           |
| Release pipeline                | [Build-Installer.ps1](../Build-Installer.ps1), [installer project](../MultiExplorer.Installer/MultiExplorer.Installer.wixproj), [identity build](../MultiExplorer.Identity/Build-IdentityPackage.ps1), [release notes](../release_notes.txt)                                                                                                                                                             |

The test suite includes focused coverage for keyboard navigation, pane shortcuts, toolbar
availability, startup/loading, layout, directory snapshots, network availability, filtering,
operations, previews and file launch. Useful entry points include
[KeyboardNavigationTests](../MultiExplorer.Tests/KeyboardNavigationTests.cs),
[PaneFocusShortcutTests](../MultiExplorer.Tests/PaneFocusShortcutTests.cs),
[ToolbarAvailabilityTests](../MultiExplorer.Tests/ToolbarAvailabilityTests.cs),
[DirectorySnapshotCacheTests](../MultiExplorer.Tests/DirectorySnapshotCacheTests.cs),
[OperationHostTests](../MultiExplorer.Tests/OperationHostTests.cs) and
[PreviewPaneHandlerTests](../MultiExplorer.Tests/PreviewPaneHandlerTests.cs).

Native Shell focus and activation tests require an interactive Windows desktop. They complement
manual checks of tab order, disabled commands, overflow menus, pane switching, registered preview
handlers and Shell extensions. New forms and dialogs must remain usable at 100%, 150%, 200% and 250%
scaling and across monitor DPI changes. They should use 96 x 96 design dimensions, DPI autoscaling,
responsive layouts and the project's `RoundedButton` control.

## 12. Maintenance constraints

Preserve these boundaries when extending the application:

- Keep Shell COM calls on their owning STA; do not turn UI layout or toolbar refresh into blocking
  cross-apartment work.
- Derive command targets and availability from the visible selection. Preserve the distinction
  between actual selection and preview focus.
- Keep native selection snapshots, clipboard listeners and managed view events synchronized with
  navigation and handle lifetime.
- Preserve cancellation/generation checks for asynchronous enumeration and preview work, and keep
  remote filesystem probes off the UI thread.
- Maintain durable request/state ownership and cooperative operation control. Do not assume that a
  separate worker thread is a separate process.
- Keep UI accessibility, focus indication and DPI behavior consistent across managed and native
  surfaces.
- Update this document and its embedded diagrams when ownership, threading or IPC changes. Run
  `python tools/Generate-ArchitectureDocument.py` to regenerate both PDF copies from this source.
  The generator requires ReportLab, PyMuPDF and Graphviz; standalone legacy Graphviz exports are
  maintained separately.
