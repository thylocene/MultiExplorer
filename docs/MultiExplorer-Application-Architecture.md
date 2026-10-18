# MultiExplorer Application Architecture

**Application version:** 1.8.12  
**Updated:** 6 October 2026  
**Target:** Windows 10/11 x64  
**Implementation:** C# / .NET 8 / WinForms  
**Main application framework:** `net8.0-windows10.0.18362.0`

This document describes the current application structure, thread and process
boundaries, Windows Shell integration, keyboard navigation, command availability,
file operations, persistence, and release packaging. The implementation is the
source of truth; the source map below links to the main entry points.

The [companion PDF](MultiExplorer-Application-Architecture.pdf) is generated from
this Markdown document, including its four current diagrams, by
[Generate-ArchitectureDocument.py](../tools/Generate-ArchitectureDocument.py).
The PDF is also copied to the project root. The standalone
[overview DOT source](application-architecture.dot) and
[other Graphviz sources](architecture/) remain earlier snapshots and are not used
by the current PDF generator.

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
        Workers["One Shell operation STA thread per request"]
        BrokerUI --> Workers
    end
    Store["Operations directory: request, state and control files"]
    Shell["Windows Shell, file system and registry"]
    PreviewServer["Windows preview handler local server"]
    Manager -.-> Store
    BrokerUI -.-> Store
    Workers -.-> Store
    Native --> Shell
    Workers --> Shell
    Preview --> PreviewServer
```

| Executable or external component | Responsibility |
|---|---|
| `MultiExplorer.exe` | Main window, two panes, tabs, managed views, settings, tray behavior, selection and operation coordination. |
| `MultiExplorer.OperationHost.exe` | Shared file-operation broker with a progress window and a separate STA worker thread for each accepted request. |
| Windows Shell | Native folder views, context menus, metadata, file associations, clipboard formats and Shell file operations. |
| Preview handler local server | Registered `IPreviewHandler` implementation, normally hosted by Windows outside the main process. |
| QuickLook, when installed and running | Optional preview integration. |

A normal operation launch starts OperationHost with `--broker --exit-when-idle`.
A mutex allows an existing broker to collect the request while a redundant broker
launch exits. Multiple concurrent operations share that broker process, with
separate worker threads. The older `--request` entry point remains available for
a single request, but is not the normal application path.

The broker isolates file operations from the main UI process. Its worker threads
do not provide process isolation from one another: a broker process failure can
affect all operations it is hosting. The separate ShareHost project is a diagnostic
component and is excluded from the normal application payload.

## 2. Startup, activation and application lifetime

`Program` is the application entry point. Release startup can relaunch through
the installed sparse package identity, unless identity relaunch is explicitly
disabled. Debug startup bypasses this relaunch. The process application user model
ID is configured before top-level windows are created.

Start-pin activation is decoded before normal window startup. File activation
uses `FileLaunch`; folder activation is passed to the main window or persisted
for the existing instance before the restore broadcast is sent.

| Lifetime mechanism | Release | Debug |
|---|---|---|
| Single-instance mutex | `MultiExplorer.SingleInstance.v1` | `MultiExplorer.SingleInstance.Debug.v1` |
| Restore message | `MultiExplorer.ShowInstance.v1` | `MultiExplorer.ShowInstance.Debug.v1` |

This separation permits a Debug application to run alongside the installed
Release application. A second interactive instance restores the existing
instance. A duplicate `--startup` launch exits silently.

The UI startup path loads `AppSettings`, applies the saved theme, enables
`PerMonitorV2` DPI awareness and creates `MainForm`. The main form restores
window geometry, pane widths and collapse state, tabs and active tab indices,
folder paths, view preferences and preview layout.

Initial Shell navigation is deferred until the window can paint its loading
overlays. Native pane startup is sequenced: readiness of the first pane permits
the second native pane to start. Managed loading can proceed independently.
Initial presentation has a 30-second timeout so the main window is not held
indefinitely waiting for a native view. A startup-to-tray launch defers pane
initialization until the user opens the window.

`MainForm` owns the tray icon and exit policy. Settings can make closing the
window minimize it to the tray. Active file operations are considered when
deciding whether to cancel, wait, or exit after completion.

## 3. Main window and pane ownership

`MainForm` owns two independent `PanelView` controls, a `SplitterBar`, the
refresh timer and `OperationManager`. Each pane retains its own tabs, history,
current location, selection presentation and optional side panels. Collapsing a
pane preserves that state.

| Component | Responsibility |
|---|---|
| `TabBar` | Add, select, close, reorder and move tabs between panes; keyboard tab targeting and activation. |
| `PathBar` | Breadcrumb navigation, direct path editing, folder menus, history and filter text. |
| `CommandBar` | Application and pane commands, view settings and menus. |
| `ExplorerCommandBand` | Managed folder command band used in both light and dark themes. |
| `KeyboardToolStrip` | Shared toolbar focus traversal, accessible toolbar role and visible keyboard focus. |
| `ManagedDetailsListView` | Managed Details presentation, including columns, sorting, grouping, selection and inline rename. |
| `PanelView.FilterListView` | Managed results for the active pane's type-to-filter view. |
| `DetailsPanel` | Selection metadata and Shell icon. |
| `PreviewPane` | Text preview or a registered preview handler. |
| `ExplorerHost` | Per-tab native Shell view and cached Shell state. |
| `PaneCommandState` | Derived availability of pane commands from location, loading, selection and clipboard state. |

The visible view is the selection authority. Filter results supply selection while
filtering, managed Details supplies selection while that view is active, and the
native Shell snapshot supplies it otherwise. Hidden native selection must not
enable commands or become the target of a visible managed selection's actions.

Opening the current location in the other pane navigates that pane. Copy or move
commands transfer selected items. Folder comparison and synchronization are
separate, explicit workflows with a reviewed action plan.

## 4. Shell hosting, apartments and refresh

Every tab owns an `ExplorerHost`. Each host creates a `BrowserThread`, an
OLE-initialized STA with a native child window and its own Win32 message loop.
`IExplorerBrowser` and its Shell view are created in that apartment.

```mermaid
sequenceDiagram
    participant UI as WinForms UI STA
    participant Host as ExplorerHost
    participant STA as BrowserThread STA
    participant Shell as IExplorerBrowser / Shell view
    UI->>Host: Navigate, resize or invoke a command
    Host->>STA: Post, or Invoke when a result is needed
    STA->>Shell: Apartment-owned COM call
    Shell-->>STA: Navigation or selection notification
    STA->>Host: Update cached view and selection state
    Host-->>UI: Marshalled notification
    UI->>Host: Read cached command selection snapshot
    UI->>UI: Refresh controls and command availability
```

A native Shell operation can enter a nested modal loop. Keeping Shell views on
their own STAs lets the WinForms thread continue painting and responding.
`BrowserThread.Post` queues nonblocking work, including layout updates.
`Invoke` supplies the existing synchronous bridge when a caller needs a result
and executes directly when already on the browser thread. Native COM interfaces
remain owned by their apartment; managed callbacks are marshalled to the UI.

`ExplorerHost` caches a `ShellSelectionSnapshot` containing the folder path,
total item count, actual selected count, selected filesystem paths and selection
capabilities. The native STA reads `IFolderView2` and selected `IShellItem`
attributes, intersecting capabilities across the selected items. Reading this
snapshot for toolbar updates does not require a synchronous Shell call.

Actual selection is distinct from a focused item used as a preview fallback.
Previewing a focused item must not make selection-dependent commands available
when nothing is selected. Snapshots are matched to the active location to avoid
using an old folder's selection during navigation.

The main refresh timer is adaptive: 300 ms during recent activity and 2 seconds
when idle, using a 1.5-second activity window. Event notifications provide timely
updates; polling also reconciles cached view, selection and status information.
Shell view state uses the application's Shell property bag, while application
settings persist managed layout and per-pane preferences.

## 5. Keyboard accessibility and command availability

### 5.1 Focus routing

`KeyboardToolStrip` is the base of both command bars. Tab and Shift+Tab traverse
visible, enabled, selectable toolbar items, including overflow handling, then
continue through the form's focus order. Toolbar items have accessible names,
and the selected keyboard target receives a focus indication.

`PanelView` defines the order of its managed controls and bridges tab navigation
to and from the native Shell view through `TabNavigationRequested`,
`ShellTabNavigationEventArgs` and `FocusFromTab`. When managed Details covers the
native file view, `TabNavigationOnly` keeps the visible native navigation tree
reachable without sending focus into the covered file list.

| Key or control | Behavior |
|---|---|
| Tab / Shift+Tab | Move forward or backward through applicable controls and toolbar items. |
| Alt+1 | Select and focus the left pane. |
| Alt+2 | Select and focus the right pane. |
| Tab bar arrows / Home / End | Move the keyboard target between tabs and the add-tab control. |
| Tab bar Enter / Space | Activate the targeted tab or add-tab control. |
| Tab bar Delete | Close the targeted tab where permitted. |
| Splitter arrow keys | Adjust the split. |
| Splitter Enter / Space | Toggle the left / right pane collapse state respectively. |

`MainForm.GetApplicationShortcut` recognizes Alt+1 and Alt+2 from both managed
input and native `WM_KEYDOWN` / `WM_SYSKEYDOWN` routing. Pane-focus requests are
handled before loading guards, allowing a pane to be selected while its folder
is still loading.

`MainForm.FocusPane` expands a collapsed target pane, keeps its current selection
and filter, and asks `PanelView.FocusPaneContent` to choose an appropriate focus
target: loading toolbar, filter results, unavailable-folder surface, managed
Details or native file view. It respects the main form's visible and enabled
state so it does not steal focus from modal UI.

The path bar's clear control is keyboard reachable, address-editor focus exit is
deferred to allow related controls to receive focus, and the managed text preview
can receive keyboard focus.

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

`PaneCommandState` combines readiness, location type, parent availability,
selection and clipboard formats. Both command bars map their items to
`CommandBar.Cmd` values and update `Enabled` from this shared policy.
The folder band's Open command uses the same selection state.

| Command | Availability rule |
|---|---|
| Open | Pane ready and at least one item selected. |
| Cut / Copy | Ready selection with Move / Copy capability respectively. |
| Copy paths | Ready selection containing filesystem paths. |
| Rename | Exactly one selected item with Rename capability, and pane ready. |
| Delete | Ready selection with Delete capability and filesystem paths. |
| Properties | Ready selection with Properties capability. |
| New folder | Ready filesystem folder. |
| Paste | Ready filesystem folder and a supported file clipboard format. |
| Select all | Pane ready and total items exceed selected items. |
| Select none | Pane ready and at least one selected item. |
| Invert selection | Pane ready and the folder contains items. |
| Up | Current location has a navigable parent. |
| Refresh / Open in other pane | A current location exists, including an unavailable location that may be retried. |
| Compare folders | Pane ready in a filesystem folder. |
| Shell view modes and display toggles | Pane ready. |
| General application commands | Remain available unless another existing UI condition disables them. |

Readiness excludes initial loading and network locations being checked or marked
unavailable. Filesystem classification handles fully qualified local paths and
complete UNC share paths, including incomplete-UNC edge cases. Command enablement
does not guarantee filesystem permissions or the eventual success of a Shell
operation; execution still handles errors and Shell restrictions.

Availability refreshes after selection, navigation, filtering, loading and network
transitions, view changes, clipboard changes and normal refresh polling.
Virtual-list selection range notifications are coalesced before updating controls.

`FileClipboard` uses `IsClipboardFormatAvailable` for `CF_HDROP`, Shell IDList
Array, FileGroupDescriptorW and FileGroupDescriptor. This detects supported file
data without opening the clipboard or materializing delayed data.
Each pane registers a clipboard format listener when its window handle is created,
removes it on handle destruction, and responds to `WM_CLIPBOARDUPDATE`.

`ThemeManager` renders disabled icons at 35% alpha, mutes text and arrows, and
suppresses disabled hover/pressed decoration in both themes. Disabled items are
also skipped by keyboard toolbar navigation. This policy governs toolbar
availability; command execution and other entry points retain their own guards.

## 6. Managed views, filtering and network folders

### 6.1 Directory snapshots and managed Details

`DirectorySnapshotCache` shares immutable, nonrecursive directory metadata
between managed Details, filtering and item counting. Entries are keyed by
normalized, case-insensitive paths. Subscribers share directory watchers and
coalesced scans; obsolete results are discarded, and the final subscriber's
release disposes the watcher. The maximum snapshot age is 45 seconds.

Managed Details supports virtual rows, conditional grouping, checkbox selection,
inline rename and Shell-derived columns. Full paths identify items across
refreshes. Column ordering is persisted per pane, with Name pinned in place.
Column resizing/reordering and feedback are handled by the managed list and its
header helpers. View settings control sorting and whether folders remain ahead
of files or interleave when sorting by name.

### 6.2 Type-to-filter and visible selection

Filter text uses a 180 ms debounce and cancellation/generation checks to prevent
superseded results from replacing newer input. Filtering uses the shared directory
snapshot and follows the active view's columns and sort settings.

Filtered selection is used for copy, cut, copy-path and open actions. For actions
that require the native view, the selected path is reconciled with the Shell
before the filter is cleared and the command proceeds. Operation-specific policy
clears filters for relevant rename, move and delete actions while permitting copy
to retain the current results.

Space supports QuickLook for the relevant selection. Ctrl+Space exits filter
mode and invokes QuickLook through the existing integration.

### 6.3 Network availability

`NetworkPathAvailability` checks remote folder availability off the UI thread
with a two-second timeout. A timed-out native filesystem probe can continue in
the background, but its late result is ignored by the current navigation flow.

Checking and unavailable states display managed feedback instead of blocking the
main window. F5 provides a retry path. Automatic item counting and recursive
selected-folder size calculation are avoided on network locations. Explicit
filtering, comparison or an enabled managed network view can still enumerate a
remote folder.

WSL UNC browsing is currently unsupported by the pane UI. The operation worker
retains specialized WSL copy support; this does not imply full WSL folder-view
support.

## 7. File-operation broker and durable IPC

`OperationManager` coordinates application copy, move, recycle-delete and
permanent-delete requests. It validates input, handles configured delete
confirmation and asks panes to navigate away from deletion targets where needed.
It writes the durable request before starting the broker.

```mermaid
sequenceDiagram
    participant UI as OperationManager
    participant Files as Operations directory
    participant Broker as OperationBrokerContext
    participant Worker as Operation STA
    participant Progress as OperationProgressForm
    UI->>Files: Write request JSON
    UI->>Broker: Launch --broker --exit-when-idle
    Broker->>Files: Discover request and create initial state
    Broker->>Worker: Start dedicated STA thread
    Worker->>Files: Publish state and progress
    Broker->>Progress: Show after display delay, or on error
    UI->>Files: Poll state every 500 ms
    UI->>Files: Create pause or cancel marker
    Worker->>Files: Observe control at cooperative checkpoints
    Worker->>Files: Write terminal state
    Broker->>Progress: Update or remove operation row
    Broker->>Broker: Exit when idle
```

The default IPC directory is
`%LOCALAPPDATA%\MultiExplorer\Operations`. `MULTIEXPLORER_OPERATION_DIR`
overrides it for isolated tests and diagnostics. The broker mutex incorporates
a hash of this directory, separating independent operation stores.

| File | Owner and purpose |
|---|---|
| `{id}.request.json` | UI-written request: operation ID and kind, source paths, destination, placement and creation time. |
| `{id}.state.json` | Broker/worker-written acknowledgement, status, progress and result. |
| `{id}.pause` | Presence requests cooperative pause; removal requests resume. |
| `{id}.cancel` | Presence requests cooperative cancellation. |

The UI tracks a newly written request as queued in memory. The broker owns
creation of the initial durable state; this avoids competing writers at
acknowledgement time. An unacknowledged request expires after 30 seconds.

The broker's UI STA scans on a 125 ms timer. Each request runs on a foreground
STA thread initialized for OLE. The shared progress form creates its window handle
early so installer shutdown can reach the broker even before progress is visible.

Progress display is delayed for one second from worker start. Fast successful
operations can complete without showing a row or progress window; errors become
visible promptly. Worker progress writes are throttled to about 150 ms, and
control checks to about 75 ms. Pause and cancel are cooperative and cannot
interrupt every blocking Shell call immediately.

State includes queued, running, paused, cancelling and terminal completed, failed
or cancelled outcomes. It records item/work/byte progress, process ID, timestamps,
error details, HRESULT, warnings and failure stage. `FileOperationMetrics`
measures source item and byte totals where needed; `FileOperationPresentation`
derives display information from operation state.

Normal work uses `IFileOperation`. Specialized WSL copying uses
`WslFileOperation` and `StreamlessFileCopy`, including the `CopyFile2` path
that avoids alternate stream handling where required.

`FileOperationStore` uses atomic writes and retries file-sharing conflicts.
The UI discovers existing operations at startup and detects exited workers.
Transient request/control files are removed after completion; retained state
supports reconciliation. Cleanup runs periodically and removes stale artifacts
after the one-day retention window.

## 8. Appearance, previews and Windows integration

### 8.1 Theme and native UI boundaries

`ThemeManager` owns managed colors, renderers, menus and disabled command
appearance. `ExplorerCommandBand` provides a managed command surface over the
legacy native folder band in both light and dark themes. Settings exposes
appearance preferences; the More menu provides Settings, logs, Help, About and
Exit.

Native theme changes can recreate Shell hosts so their windows use the correct
theme. Native Shell context menus retain their extension behavior:
`ShellContextCommandBar`, `NativeMenuIconSet` and `DarkShellMenuRenderer`
supply presentation while owner-drawn Shell extension messages are delegated
through `IContextMenu2` / `IContextMenu3`.

### 8.2 Preview hosting

`PreviewPane` uses a bounded asynchronous text read and a read-only
`RichTextBox` for plain `.txt` files. Other supported files use registered
Shell preview handlers.

`ShellPreviewHandlerFactory` resolves extension/ProgID registration and
activates handlers with `CLSCTX_LOCAL_SERVER`. The application retains a COM
proxy and session resources, while the handler runs in its local server,
normally Windows' preview host. Initialization can use a stream, file or Shell
item depending on the handler.

Selection generations and cancellation prevent late previews from overwriting
the current selection. Hiding or releasing a preview tears down its session.
Failure produces a fallback instead of repeatedly attempting the same failed
preview. `ExplorerPaneVisibility` suppresses duplicate native preview UI.

### 8.3 Optional and explicit integrations

| Component | Integration |
|---|---|
| `FileLaunch` | Opens files through their association, using the containing folder as the working directory. |
| `QuickLook` integration | Sends preview requests to the optional running QuickLook application over its per-user named pipe. |
| `QuickAccessService` / `ShellNewMenu` | Shell Quick Access and New-item integration, with warming deferred until after initial presentation. |
| `ShortcutCreationService` / shortcut wizard | Windows shortcuts, hard links and symbolic links, with collision-safe naming. |
| `ShareDialog` / `FileSharingService` | File/path clipboard sharing and MAPI email composition on a worker STA. |
| `StartPinService` / `NativeFolderStartPinService` / `StartTileIconService` | Start integration, activation and tile assets using package identity where available. |
| `ExplorerWindowLauncher` | Optional opening in Windows File Explorer when a tab is dropped outside the application. |
| `FolderComparisonService` / comparison dialog | User-initiated comparison and a reviewed synchronization plan. |

Folder comparison uses size and modified time with a two-second tolerance;
it does not hash file contents. It rejects overlapping roots, fails scans that
cannot be read, and limits each side to 50,000 entries and results to 10,000
differences. Reparse points can be shown but are excluded from planned actions.
The user reviews the plan, paths are revalidated, and approved file changes pass
through `OperationManager` and the configured delete policy.

Shell launch cancellation or access denial is not automatically retried through
another launch mechanism.

## 9. Settings, persistence and external access

| Storage or mechanism | Contents |
|---|---|
| `%APPDATA%\MultiExplorer\settings.json` | Application preferences, tabs, paths, window/pane geometry, column order and view settings. |
| `%LOCALAPPDATA%\MultiExplorer\app.log` | Application diagnostics. |
| `%LOCALAPPDATA%\MultiExplorer\Operations\` | Durable file-operation requests, state and control markers. |
| `%LOCALAPPDATA%\MultiExplorer\pending-folder-activation.txt` | Folder activation passed to an existing instance. |
| Shell property bag | Native folder-view preferences associated with MultiExplorer. |
| Task Scheduler: `\MultiExplorer Start with Windows` | Optional current-user logon launch. |
| Sparse identity package and Start assets | Application identity, activation registration and generated pin imagery. |

`SettingsManager` writes settings atomically and uses defaults when settings
cannot be loaded. Shared application-data path handling provides environment and
temporary-directory fallbacks when the normal local application-data location is
unavailable. Startup registration removes the obsolete Run-key entry.

The application has no cloud service dependency or application telemetry path.
User-directed actions can access network shares, invoke email clients, open
associated applications and use Shell extensions; those integrations determine
their own external access.

## 10. Build, versioning and MSI architecture

[Directory.Build.props](../Directory.Build.props) shares displayed version
`1.8.12` and self-contained runtime version `8.0.31` across the application and
installer. Release output is x64 and self-contained. The application publishes
separate files with ReadyToRun enabled, composite ReadyToRun disabled, and
single-file bundling/compression disabled. The Windows SDK projection is excluded
from ReadyToRun, and tiered compilation/PGO remain enabled.

[Directory.Build.targets](../Directory.Build.targets) removes unused runtime
diagnostic payloads. Installer harvesting filters unused non-English satellite
resources. Help is deployed as HTML with embedded recovery content.

The [installer project](../MultiExplorer.Installer/MultiExplorer.Installer.wixproj)
uses WiX 4.0.5 and builds a per-user MSI. The upgrade family uses
`{C1965219-E757-47A2-AA69-F84F693B94DC}`; each rebuild generates a new ProductCode.
Upgrade sequencing removes the old product after installation execution.
The package permits downgrades, with the authored detection/UI handling existing
versions. Installer close-application handling reaches the main/tray application
and the operation broker.

[Build-Installer.ps1](../Build-Installer.ps1) coordinates the release pipeline:

1. Validate inputs and clean the intended publish directories.
2. Publish the application and OperationHost with consistent product and binary versions.
3. Build the sparse identity MSIX and visual assets.
4. Generate harvested WiX files and release-note content, then rebuild the MSI.
5. Validate packaged payloads against the current publish output.
6. Sign using the existing MultiExplorer certificate, timestamp where available,
   and create the versioned MSI copy.

The sparse identity package registers identity and activation while using the
MSI-installed external application location. Its version is distinct from the
displayed three-part product version.

Binary FileVersion encodes UTC build days since 2000 and a two-second time
component ahead of the product major/minor components. Identity version uses
product major/minor followed by the build day/time components. This permits a
later rebuild of the same displayed product version to carry newer binaries and
identity registration.

For the most recent 1.8.12 package, the binary FileVersion is
`9775.4282.1.8` and identity version is `1.8.9775.4282`. The rebuilt MSI payload
was extracted and all 346 packaged files matched the publish output by SHA-256.
The MSI was signed with the existing self-signed MultiExplorer certificate and
timestamped. Certificate trust still depends on the local certificate stores.

The build script normally uses administrative extraction for payload validation.
Where that is unavailable, cabinet extraction and file-by-file hash comparison
provide an alternative check. Passing `-SkipMsiValidation` alone does not verify
the package.

Workspace delivery conventions are:

- After a code fix or feature, build Debug first for user testing, using the
  standard output directory without a custom output location.
- Build an MSI only when requested after testing; an MSI-only request uses Release
  without an additional Debug build.
- Set `DOTNET_CLI_TELEMETRY_OPTOUT=1` before every .NET CLI invocation and run
  PowerShell without profiles.
- Reuse the existing self-signed signing certificate.

Standard artifact locations:

```text
C:\Projects\MultiExplorer\bin\Debug\net8.0-windows10.0.18362.0\MultiExplorer.exe
C:\Projects\MultiExplorer\MultiExplorer.Installer\bin\Release\en-US\MultiExplorer-Setup-1.8.12.msi
```

## 11. Source map and verification boundaries

| Area | Main source files |
|---|---|
| Startup and composition | [Program.cs](../Program.cs), [MainForm.cs](../MainForm.cs), [PackageIdentityLauncher.cs](../PackageIdentityLauncher.cs) |
| Pane coordination | [PanelView.cs](../PanelView.cs), [TabBar.cs](../TabBar.cs), [PathBar.cs](../PathBar.cs), [SplitterBar.cs](../SplitterBar.cs) |
| Native hosting | [ExplorerHost.cs](../ExplorerHost.cs), [BrowserThread.cs](../BrowserThread.cs), [NativeMethods.cs](../NativeMethods.cs) |
| Keyboard and toolbar state | [KeyboardToolStrip.cs](../KeyboardToolStrip.cs), [CommandBar.cs](../CommandBar.cs), [ExplorerCommandBand.cs](../ExplorerCommandBand.cs), [PaneCommandState.cs](../PaneCommandState.cs), [FileClipboard.cs](../FileClipboard.cs) |
| Managed data and views | [DirectorySnapshotCache.cs](../DirectorySnapshotCache.cs), [ManagedDetailsListView.cs](../ManagedDetailsListView.cs), [filter implementation in PanelView.cs](../PanelView.cs), [NetworkPathAvailability.cs](../NetworkPathAvailability.cs) |
| File-operation coordination | [OperationManager.cs](../OperationManager.cs), [OperationContracts.cs](../OperationContracts.cs), [OperationMetrics.cs](../OperationMetrics.cs) |
| Broker and progress | [OperationHost Program.cs](../MultiExplorer.OperationHost/Program.cs), [OperationBrokerContext.cs](../MultiExplorer.OperationHost/OperationBrokerContext.cs), [OperationProgressForm.cs](../MultiExplorer.OperationHost/OperationProgressForm.cs), [ShellFileOperation.cs](../MultiExplorer.OperationHost/ShellFileOperation.cs) |
| Theme and preview | [ThemeManager.cs](../ThemeManager.cs), [PreviewPane.cs](../PreviewPane.cs), [ShellPreviewHandlerFactory.cs](../ShellPreviewHandlerFactory.cs) |
| Settings and launch | [AppSettings.cs](../AppSettings.cs), [SettingsManager.cs](../SettingsManager.cs), [FileLaunch.cs](../FileLaunch.cs) |
| Comparison and sharing | [FolderComparisonService.cs](../FolderComparisonService.cs), [FileSharingService.cs](../FileSharingService.cs) |
| Release pipeline | [Build-Installer.ps1](../Build-Installer.ps1), [installer project](../MultiExplorer.Installer/MultiExplorer.Installer.wixproj), [identity build](../MultiExplorer.Identity/Build-IdentityPackage.ps1), [release notes](../release_notes.txt) |

The test suite includes focused coverage for keyboard navigation, pane shortcuts,
toolbar availability, startup/loading, layout, directory snapshots, network
availability, filtering, operations, previews and file launch. Useful entry points
include [KeyboardNavigationTests](../MultiExplorer.Tests/KeyboardNavigationTests.cs),
[PaneFocusShortcutTests](../MultiExplorer.Tests/PaneFocusShortcutTests.cs),
[ToolbarAvailabilityTests](../MultiExplorer.Tests/ToolbarAvailabilityTests.cs),
[DirectorySnapshotCacheTests](../MultiExplorer.Tests/DirectorySnapshotCacheTests.cs),
[OperationHostTests](../MultiExplorer.Tests/OperationHostTests.cs) and
[PreviewPaneHandlerTests](../MultiExplorer.Tests/PreviewPaneHandlerTests.cs).

Native Shell focus and activation tests require an interactive Windows desktop.
They complement manual checks of tab order, disabled commands, overflow menus,
pane switching, registered preview handlers and Shell extensions. New forms and
dialogs must remain usable at 100%, 150%, 200% and 250% scaling and across monitor
DPI changes. They should use 96 x 96 design dimensions, DPI autoscaling, responsive
layouts and the project's `RoundedButton` control.

## 12. Maintenance constraints

Preserve these boundaries when extending the application:

- Keep Shell COM calls on their owning STA; do not turn UI layout or toolbar
  refresh into blocking cross-apartment work.
- Derive command targets and availability from the visible selection. Preserve
  the distinction between actual selection and preview focus.
- Keep native selection snapshots, clipboard listeners and managed view events
  synchronized with navigation and handle lifetime.
- Preserve cancellation/generation checks for asynchronous enumeration and
  preview work, and keep remote filesystem probes off the UI thread.
- Maintain durable request/state ownership and cooperative operation control.
  Do not assume that a separate worker thread is a separate process.
- Keep UI accessibility, focus indication and DPI behavior consistent across
  managed and native surfaces.
- Update this document and its embedded diagrams when ownership, threading or
  IPC changes. Run `python tools/Generate-ArchitectureDocument.py` to regenerate
  both PDF copies from this source. The generator requires ReportLab, PyMuPDF
  and Graphviz; standalone legacy Graphviz exports are maintained separately.
