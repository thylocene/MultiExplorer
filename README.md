# MultiExplorer
A dual-pane Windows file explorer built on the native Windows Shell (`IExplorerBrowser` COM interface), written in C# .NET 8.0 WinForms.
**Author:** David Piscopo
**License:** [CC0 1.0 Universal Public Domain Dedication](https://creativecommons.org/publicdomain/zero/1.0/). No restrictions, no attribution required. 
**Platform:** Windows 10 / Windows 11 (x64)
---
## Features
### Dual-pane layout
Two independent explorer panels sit side-by-side, separated by a draggable splitter. Each panel is backed by a native Windows Shell view, preserving File Explorer navigation, shell extensions, thumbnails, file icons, and context menus.
Each panel can be **collapsed** to a thin bar using the arrow buttons on the splitter, giving the remaining panel the full window width. Clicking the arrow again restores the previous split.
### Tabs
Each pane supports multiple tabs. Tabs can be:
- **Added**: click the **+** button at the end of the tab bar.
- **Closed**: click the **×** on any tab (a pane always keeps at least one tab open).
- **Switched**: click any tab label.
- **Reordered within a pane**: drag a tab along its current tab bar and drop it at the insertion marker. Its folder view stays open and the preview says "Reorder tabs in current pane". Dropping below the tab bar in the same pane moves it to the end.
- **Duplicated within a pane**: hold **Ctrl** while dropping a dragged tab anywhere in its own pane to duplicate that folder tab at the end, just as Ctrl+T does. The floating preview says "Duplicate in current pane".
- **Moved or copied into the other pane**: drop a tab on the other pane to move it there, or hold **Ctrl** to copy it while keeping the source tab. Drop on its tab bar to choose the position, or elsewhere in the pane to append it. The floating preview describes the action. If the moved tab was the source pane's only tab, that pane opens a new tab at `C:\`.
- **Opened in Windows File Explorer**: enable the option in MultiExplorer Settings, then drag a tab outside the MultiExplorer window and release it. The floating preview appears outside MultiExplorer and says "Open in File Explorer". File Explorer opens on the screen where you release it, then the MultiExplorer tab closes. A pane's last tab cannot be dropped on the desktop: only the blocked cursor appears, with no floating preview. It can still be moved into the other pane.
Hovering a tab shows a tooltip with the full folder path. All open tab paths are saved and restored between sessions.
### Sync files between panes
Press **Ctrl+S** or open **View → Sync files...** in either pane to compare the two active folders,
including their subfolders. The comparison lists items found on only one side,
files with different sizes, files with newer modified times, and file/folder
conflicts. Missing folders appear as one row that includes their contents.
The **Action** column initially copies missing items and files newer by more than
two seconds toward the other side. Items without a clear copy direction and
matching files start at **Skip**. You can change an action even when the two files
match. **Copy all left → right** and **Copy all right → left** set all eligible
rows to that direction, including matches; rows without a source on that side,
links and file/folder conflicts are set to **Skip**. **Skip all** clears the choices.
These buttons change the action list; operations start after you review it.
Drag a column header's right edge to resize it independently, including Action
and the checksum columns. Widths stay as adjusted while the dialog remains open,
including after comparing again or toggling checksums.
**Review actions...** shows the full source and destination path of every selected
change before starting the normal background file-operation window. Delete actions
receive an additional confirmation. Compare again if either folder changes before
applying the plan.
The scan starts only when you open the comparison window, including for network
shares. By default it compares file size and modified time with a two-second
tolerance. Enable **Compare file contents using SHA-256 checksums**, then click
**Compare again**, to compare contents. The results show full SHA-256 values in
**Left checksum** and **Right checksum** columns; scroll horizontally if needed.
Every ordinary file shown in the results is hashed, including files found on
only one side or with different sizes. Folders, links and missing files show a
dash. The checksum columns are hidden when the option is off.
Matching contents count as a match even if
timestamps differ. Checksums are also rechecked for selected hashed files before
operations start. Reading file contents can take longer, especially on network
shares. Symbolic links and other reparse points are shown but
cannot be synchronized. For safety, the scan stops rather than presenting partial
results if a folder cannot be read or a comparison limit is reached.
### Create shortcuts and links
Right-click one file or folder and choose **Create shortcut...**. The dialog fills
in the selected item's path and a suggested name. Choose a Windows shortcut
(`.lnk`), a hard link, or a symbolic link, then place it in the current folder,
its parent, the Desktop, or the other browser pane. Existing names receive a
numbered suffix so they are not replaced. Hard links work for files on the same
volume; symbolic links may require Windows Developer Mode or permission.
The status bar at the bottom of each pane shows separate totals for the active tab's visible files and folders. Its right side shows the number of selected files and folders plus their combined size, including the contents of selected folders, using decimal storage units (1 KB = 1,000 bytes). Local counts refresh when folder contents change; network locations are deliberately not enumerated.
### Breadcrumb path bar
The path bar beneath the tab bar renders the current folder path as clickable breadcrumb segments separated by **›** chevrons.
- **Click a segment**: navigate directly to that ancestor folder.
- **Click a chevron**: open a dropdown menu listing the immediate sub-folders of the folder to its left.
- **Click empty path-bar space or press F4**: edit the path manually. The dropdown lists recently visited paths for that pane, with the most recent first.
- **Click blank space, press F4, or press Enter**: switch to a plain text editor for typing or pasting any path. Environment variables (e.g. `%USERPROFILE%`) are expanded on Enter. UNC paths (e.g. `\\server\share`) are supported. Press **Escape** to cancel.
### Toolbar (command bar)
| Button | Shortcut | Action |
|--------|----------|--------|
| New folder | Ctrl+Shift+N | Create a new folder and immediately start renaming it |
| Cut | Ctrl+X | Cut selected item(s) |
| Copy | Ctrl+C | Copy selected item(s) |
| Copy as path | Ctrl+Shift+C | Copy the full paths of all selected files and folders, one per line |
| Paste | Ctrl+V | Paste from clipboard |
| Rename | F2 | Rename the selected item |
| Delete | Del | Delete the selected item(s) |
| View ▾ | — | Change view mode and toggle panes (see below) |
| ↑ (Go up) | — | Navigate to the parent folder |
| ⇄ (Open in other pane) | — | Open the active pane's current folder in the opposite pane |
| **… ▾** | — | Explorer options, appearance, hotkey, auto-start, logs, Help, About, Exit |
### Application appearance
MultiExplorer provides complete light and dark application modes. To change the appearance from either pane:
1. Click **… ▾** at the far right of the toolbar.
2. Open **Set appearance**.
3. Choose **Light** or **Dark**.
The selected mode applies to the entire application, including:
- Both panes and every open tab.
- Toolbars, menus, status bars, path bars, and the splitter.
- Dialogs, filtering results, details, and preview panes.
- Embedded Windows Explorer folder views, navigation trees, scrollbars, and selection highlighting.
The change takes effect without restarting MultiExplorer. The embedded Explorer views briefly reload so Windows can apply the new native theme correctly; their current folders and selected items are preserved where possible.
The selected mode is stored as `ApplicationTheme` in `%APPDATA%\MultiExplorer\settings.json` and is restored on the next launch. Light mode is used by default for a new installation.
For testing or screenshot automation, the persisted selection can be overridden for one launch from the command line:
```powershell
MultiExplorer.exe --theme=light
MultiExplorer.exe --theme=dark
```
The command-line override is not saved and does not change the mode selected in the settings file.
### Type-to-filter
Start typing any printable character while the file list has focus to instantly filter the current folder's contents. There is no need to press a dedicated key — typing begins filtering immediately.
A yellow **Contains:** bar appears at the bottom of the panel showing the current filter text, and a results list overlays the shell view:
- Results show **Name**, **Type**, **Size**, and **Date modified** columns. Folders are listed first (alphabetically), followed by files (alphabetically).
- Results have a theme-aware hover treatment and keep normal selection feedback without repainting the full list.
- **Double-click or Enter**: navigate into the matched folder, or open the matched file with its default application. When a file opens, that same item becomes selected in the underlying Explorer view as the filter closes.
- **Right-click**: shows the full Windows shell context menu for the item (copy, delete, properties, open with, etc.).
- **Drag and drop**: drag filtered files and folders to another pane or Windows Explorer. Drop files onto a folder result to target that folder, or onto a file result or empty area to target the open folder. Hold **Ctrl** to copy or **Shift** to move.
- **Ctrl+Delete**: move selected filtered results to the Recycle Bin; **Ctrl+Shift+Delete**: permanently delete them.
- A completed rename, move, or delete clears the filter. Copying leaves the filter open.
- **Backspace**: removes the last character from the filter.
- **Escape** or click **×**: clears the filter and returns focus to the shell view.
- Typing continues to refine the filter while the results list is open.
### View modes
Accessible from the **View** dropdown on the toolbar:
| Mode | Description |
|------|-------------|
| Details | The default responsive Details view, with application-owned columns for name, date, type, and size; right-click a header to choose from the Windows Shell’s full catalogue of column-capable properties |
| List | Compact multi-column list |
| Tiles | Large icon with two lines of metadata |
| Large icons | 96 px thumbnails |
| Medium icons | 48 px thumbnails |
| Small icons | Small icons in a grid |
| Content | Wide rows with extended metadata |
Drag a column header left or right to change its position in Details view or
filtered results. Name and its icons stay anchored as the first column; the
other columns can move after it. Each pane remembers its column order across restarts.
While dragging, a light blue copy of the header follows the pointer and the other
columns move aside. Press Escape to cancel and restore the original order.
MultiExplorer retains the selected view mode and icon size separately for each
folder. Navigating away and returning restores that folder's previous view; folders
without a saved preference use the normal Windows Shell default.
In Details view, MultiExplorer can optionally draw the rows of both panes' main
file lists with DirectX 11 (GPU-accelerated rows). Enable it in
**Settings → Appearance** via **Use DirectX rendering for the file list
(GPU-accelerated rows)**; it is off by default and takes effect as soon as the
settings are saved. Column headers, scrollbars, selection, and context menus are
unaffected, and MultiExplorer falls back to standard drawing automatically if the
graphics device is unavailable or fails.
### Show submenu (under View)
These display options apply only to the active tab. Each tab retains its own choices for the lifetime of the current MultiExplorer instance; changing them does not alter another tab, the other pane, or Windows File Explorer:
- **Navigation pane**: left-side folder tree
- **Compact view**: reduced row height in Details mode
- **Item check boxes**: selection checkboxes on every item
- **File name extensions**: show/hide file extensions
- **Hidden items**: show/hide hidden and system files
The row directly below MultiExplorer's command bar is the **Explorer command band**. Windows supplies the native band in Light mode. In Dark mode, MultiExplorer covers the legacy mixed-colour DirectUI surface with a theme-matched command band that retains its common Organize, Open, New folder, View, and Help actions.
### Panes
Two optional content panes can be toggled from the **View** dropdown:
#### Details pane (bottom)
Shows metadata for the currently selected item: shell icon, file name, type description, file size (formatted as B / KB / MB / GB), and last-modified date. Updated every 300 ms as the selection changes.
#### Preview pane (right)
Shows `.txt` files in an app-owned text viewer that follows the light or dark theme, loading up to 500,000 characters. Other supported file types use their registered shell `IPreviewHandler` COM extension in a separate Windows preview-host process. Closing the pane releases the preview and stops pending text loads. The embedded Explorer's own preview pane is disabled so the preview icon controls a single pane. Unsupported or failed previews show an unavailable message.
### QuickLook integration
When [QuickLook](https://github.com/QL-Win/QuickLook) is installed, pressing **Space** sends the currently selected file to QuickLook for an instant preview in a floating window. Enable or disable this from **View → QuickLook preview (Space)**. The setting is saved across sessions.
MultiExplorer communicates with a running QuickLook instance through its named pipe. If QuickLook is not installed, not running, or its pipe is unavailable, MultiExplorer reports the specific condition without starting a separate third-party process.
### Global window hotkey
A global hotkey toggles MultiExplorer between its main window and the system tray from any application. When the window is visible, pressing the hotkey hides it to the tray. Press it again while it is in the tray to restore and activate the window.
**Default hotkey: Win + Shift + E**
Change the hotkey any time via **… → Set hotkey**. The dialog lets you pick any combination of Win / Ctrl / Alt / Shift plus a letter (A–Z) or function key (F1–F12). The choice is saved to `settings.json` and re-registered at the next launch.
If the configured hotkey is claimed by another application, MultiExplorer silently falls back to **Ctrl+Alt+M**. If that is also unavailable, a note is written to the log and the tray icon can still restore the window.
### System tray
When **Minimize to tray on close** is enabled (the default), closing the main window hides it to the system tray rather than exiting. The tray icon provides:
- **Left-click** or **Open MultiExplorer**: restore the window
- **Minimize to tray on close**: toggle the behaviour
- **View log**: open the application log in the default text editor
- **About MultiExplorer**: version and licence information
- **Exit**: fully quit the application
### Single-instance enforcement
Only one instance of MultiExplorer runs at a time. If a second instance is launched while one is already running, it tells the first instance to show its window and then exits immediately.
---
## Keyboard shortcuts
| Shortcut | Action |
|----------|--------|
| **F1** | Open MultiExplorer Help |
| **Ctrl+Q** | Exit MultiExplorer |
| **Ctrl+P** | Show or hide the preview pane in the active file pane |
| **Ctrl+,** | Open MultiExplorer Settings |
| **Ctrl+Shift+N** | Create a new folder |
| **Ctrl+N / Ctrl+T** | Open a new tab in the active pane |
| **Ctrl+S** | Open Sync files for the two active folders |
| **F2** | Rename the selected item |
| **Del** | Delete the selected item(s) |
| **Ctrl+X / C / V** | Cut / Copy / Paste |
| **Ctrl+A** | Select all items |
| **Ctrl+D** | Select none |
| **Ctrl+I** | Invert selection |
| **Alt+Enter** | Show properties for the selected item |
| **Space** | QuickLook preview of the selected file (when enabled) |
| **F4** or **Enter** | Edit the path bar directly |
| **Escape** | Cancel path bar edit; or clear the active filter |
| **Backspace** | Go to the parent folder; in a filter, remove the last filter character |
| **Ctrl+Del / Ctrl+Shift+Del** (in filter) | Delete selected results to the Recycle Bin / permanently |
| **Double-click blank space** | Navigate to the parent folder |
| **Win+Ctrl+Alt+M** | Toggle MultiExplorer between its window and the system tray (global, configurable) |
Other Windows Explorer keyboard shortcuts (Alt+Left/Right for history, F5 to refresh, etc.) are forwarded to the shell view via `IShellView::TranslateAccelerator`.
---
## Installation
### Using the MSI installer (recommended)
Download `MultiExplorer-Setup.msi` from the Releases page and run it. The installer:
- Installs to `%LocalAppData%\Programs\MultiExplorer\` (no administrator rights required)
- Detects MultiExplorer even when it is hidden in the notification area and offers
  to close the running instance before installed files are changed.
- Replaces updated application binaries when installing a rebuilt package with the
  same displayed version, while preserving application settings.
- Reuses the existing installation directory when upgrading a previous version
- Offers **Repair** and **Remove** when the installed MSI is run again
- Allows a rebuilt installer with the same version to replace the existing installation
- Creates a **Desktop shortcut** and a **Start Menu** entry
- Registers in **Apps & features** so it can be fully uninstalled from there
- Closes any running instance automatically before installing, updating, or uninstalling
- Removes the previous version automatically during an upgrade
To uninstall, go to **Settings → Apps → Apps & features**, find MultiExplorer, and click Uninstall.
### Using the standalone app
If you prefer not to use the installer, copy the complete publish folder. It is
fully self-contained and runs without installation or a separate .NET runtime.
Keep every published file and language subfolder beside `MultiExplorer.exe`.
Application assemblies, configuration files, and the .NET runtime are shipped
as separate files alongside the executable. The file-operation helper uses the
same layout. Keep the complete folder together when copying a portable build.
Enable **… → Set Auto-start** to launch MultiExplorer automatically
when you sign in. Sign-in launches start quietly in the system tray and show a notification;
click the notification or tray icon to open the window. This is a per-user preference and
does not require administrator rights.
Use **… → Minimize to System Tray** to choose whether closing the main window
hides MultiExplorer in the notification area or exits the application. The menu
item is ticked while this behavior is enabled.
---
## Building from source
**Prerequisites**
- [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (Windows)
- Windows 10 or 11
**Development build**
```bat
dotnet build .\MultiExplorer.csproj
```
`dotnet build` uses the **Debug** configuration by default. From PowerShell, set the
.NET telemetry preference for the current shell before building:
```powershell
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'; dotnet build .\MultiExplorer.csproj
```
Output: `bin\Debug\net8.0-windows10.0.18362.0\win-x64\`
**Release — self-contained ReadyToRun folder**
```bat
dotnet publish -c Release
```
Output: `bin\Release\net8.0-windows10.0.18362.0\win-x64\publish\`
Copy the complete output folder. It runs on any x64 Windows 10/11 machine
without a separate .NET installation.
**MSI installer**
Requires [WiX Toolset v4](https://wixtoolset.org/) (downloaded automatically by `dotnet build` via NuGet on first run).
```powershell
.\Build-Installer.ps1 -Version 1.0.0
```
Options:
| Flag | Description |
|------|-------------|
| `-Version x.y.z` | Version embedded in the app and MSI (defaults to `Directory.Build.props`) |
| `-BuildDate yyyy-MM-dd` | Build date shown in setup (defaults to today's date) |
| `-SkipPublish` | Skip `dotnet publish`; use the existing publish folder (includes a staleness check) |
| `-SkipSigning` | Produce the MSI without code-signing it |
| `-SkipMsiValidation` | Skip WiX ICE and payload validation only when Windows Installer validation APIs are unavailable |
| `-Force` | With `-SkipPublish`, bypass the staleness check |
The script publishes the app, builds the MSI with WiX, and signs it with a self-signed certificate created automatically on first run (requires the Windows 10/11 SDK for `signtool.exe`). Output: `MultiExplorer.Installer\bin\Release\en-US\MultiExplorer-Setup.msi`.
---
## File locations
| File | Location |
|------|----------|
| Settings | `%APPDATA%\MultiExplorer\settings.json` |
| Log file | `%LOCALAPPDATA%\MultiExplorer\app.log` |
### Settings reference
| Key | Type | Default | Description |
|-----|------|---------|-------------|
| `WindowX` / `WindowY` | int | 0 | Screen position of the restored window |
| `WindowWidth` / `WindowHeight` | int | 0 | Size of the restored window (0 = first-run default: 80% of screen) |
| `WindowState` | string | `"Normal"` | `"Normal"` or `"Maximized"` |
| `SplitterDistance` | int | 1034 | Pixel position of the vertical splitter |
| `SplitterRatio` | double | 0 | Relative splitter position saved after layout (0 indicates legacy settings) |
| `SplitterPositionVersion` | int | 0 | Internal one-time migration marker for product-defined splitter defaults |
| `LeftPanelCollapsed` / `RightPanelCollapsed` | bool | `false` | Whether each panel is collapsed |
| `LeftPanelPath` / `RightPanelPath` | string | `"C:\"` | Active folder path for each panel |
| `LeftPanelTabs` / `RightPanelTabs` | string[] | `["C:\\"]` | Folder path for every open tab in each panel |
| `MinimizeToTray` | bool | `true` | Whether closing the window hides to tray |
| `StartWithWindows` | bool | `false` | Whether MultiExplorer starts when the current user signs in |
| `OpenExplorerWhenTabDroppedOutside` | bool | `false` | Whether dropping a tab outside MultiExplorer opens its folder in Windows File Explorer |
| `QuickLookEnabled` | bool | `false` | Whether Space triggers QuickLook preview |
| `ApplicationTheme` | string | `"Light"` | Selected `Light` or `Dark` application appearance |
| `UseDirect3DRendering` | bool | `false` | Draw the panes' Details file lists with DirectX 11 (GPU-accelerated rows) |
| `ShowWindowModifiers` | int | `0x000B` | Modifier flags for the global hotkey (Win\|Ctrl\|Alt) |
| `ShowWindowVk` | int | `0x4D` | Virtual-key code for the global hotkey (`0x4D` = M) |
### Log file
Warnings and errors appear in the status bar at the bottom of the window and are clickable (opens the log in your default text editor). The log rolls over at 512 KB by dropping the oldest half. Debug-level entries are written to the log but not shown in the status bar.
### Folder snapshots
Folder snapshots are shared by the managed Details view, filtering, and item
counts. A folder has at most one active snapshot scan. When changes arrive during
a scan, subsequent readers share a queued refresh; scans run sequentially. Readers
already waiting can finish, and an obsolete result is not retained in the cache.
Windows Shell can also enumerate folders independently. Separate changes arriving
after a scan finishes can legitimately require more scans.
### Checking startup performance
The main window appears with a loading indicator in each pane before native
folder initialization. Automatic **StartupTiming** reports have been removed
from both Debug and Release builds. Optional in-memory milestones remain for
startup regression tests; normal launches do not create a timing recorder.
For a comparable startup check, fully exit using **Exit** in the menu or tray,
keep the same saved folders and view settings, and time launching the same build.
After a Windows restart, the first launch provides a practical cold-start sample;
later launches are warm samples and should be recorded separately. Repeat across
several restarts to account for machine load. If starting automatically with
Windows, use a manual-launch session instead, since reopening a tray instance is
not a new process. Compare the same build configuration. Measure from the launch
action to the visible main window so the result also includes any delay before
the UI process is created, including an installed package's identity relaunch.
Windows performance recording can be used when detailed startup investigation
is needed.
Record the first launch of a newly built executable separately from the first
launch after restarting Windows. Windows validation of changed executable or DLL
files can affect the former even when the runtime and disk caches are already
warm. Compare the same kind of launch and record the time until both panes are
ready separately from the time until the window appears.
#### Managed bundle Debug trial
For testing first-launch binary validation costs, publish the application's
managed assemblies together while using the installed .NET Desktop Runtime:
```powershell
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
dotnet publish .\MultiExplorer.csproj -c Debug -r win-x64 `
  -p:SelfContained=false -p:PublishSelfContained=false `
  -p:PublishSingleFile=true -p:PublishReadyToRun=false `
  -p:IncludeNativeLibrariesForSelfExtract=false `
  -p:IncludeAllContentForSelfExtract=false `
  -p:EnableCompressionInSingleFile=false
```
The default output is
`C:\Projects\MultiExplorer\bin\Debug\net8.0-windows10.0.18362.0\win-x64\publish\MultiExplorer.exe`.
Keep the operation helper and supporting files beside it. This trial uses no
bundle compression or native-library extraction. Normal Debug builds keep their
separate assemblies. These bundle trials describe the earlier packaging;
Release 1.8.10 and later keep application assemblies and runtime files separate.
Use a clean default
publish directory when comparing layouts so old publish files are not mixed in.
During the earlier instrumented trial on this development machine, first
executions of fresh bundled Debug binaries
painted the window in 4.720 and 4.727 seconds, compared with 5.849 and 9.534 seconds
for separate application assemblies. The comparison order was reversed for the
second pair. These four runs used an already-warm OS/runtime cache; they establish
an initial packaging result, not a reboot-cold guarantee or Release benchmark.
#### Smaller executable with ReadyToRun retained
Publishes exclude `Microsoft.Windows.SDK.NET.dll` from ReadyToRun compilation.
Its complete managed assembly is shipped separately; Windows integration APIs
are compiled on first use. This avoids approximately 33 MB of precompiled code
for the large Windows API projection. The application, WinRT support library,
and .NET runtime retain ReadyToRun. Release uses separate files throughout.
A smaller publish payload is verified; a cold-start speed benefit
still requires comparable reboot measurements.
To test this packaging in the standard Debug publish directory:
```powershell
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
dotnet publish .\MultiExplorer.csproj -c Debug -r win-x64 `
  --self-contained true -p:PublishSingleFile=false
```
Use the executable in
`C:\Projects\MultiExplorer\bin\Debug\net8.0-windows10.0.18362.0\win-x64\publish\`.
Keep the supporting files beside it. This Debug publish uses the same separate-file
layout and ReadyToRun exclusion as Release. Normal `dotnet build` output does
not exercise the publish change. Debug startup skips automatic sign-in task
synchronization so testing it does not redirect the installed app's task.
Explicitly changing **Start with Windows** still changes the task.
---
## Architecture overview
MultiExplorer is a Windows desktop application with two runtime process types:
1. **`MultiExplorer.exe`** is the long-lived WinForms UI process. It owns the
   application lifecycle, dual-pane window, tabs, managed overlays, tray icon,
   settings, theming, logging, and coordination of file operations.
2. **`MultiExplorer.OperationHost.exe`** is a short-lived worker process launched
   once per copy, move, or delete request. It performs the operation through the
   Windows Shell and reports progress back to the UI through per-operation files.
The Windows Shell, registry, file system, preview handlers, and optional QuickLook
process are external runtime dependencies on the same workstation.
![MultiExplorer application architecture diagram](docs/images/application-architecture.png)
The diagram is generated from [`docs/application-architecture.dot`](docs/application-architecture.dot).
For the complete component, thread, filtering/input, file-operation IPC, persistence,
and design reference, see [`docs/MultiExplorer-Application-Architecture.md`](docs/MultiExplorer-Application-Architecture.md)
and its [printable PDF](docs/MultiExplorer-Application-Architecture.pdf). Render the Graphviz sources under [`docs/architecture`](docs/architecture)
whenever the runtime design changes so the diagrams remain aligned.
### Diagram notes
- **Process 1 - `MultiExplorer.exe`:** the main WinForms process owns application
  startup and lifetime, `MainForm`, both `PanelView` instances, cross-cutting
  services, and the `OperationManager`.
- **Explorer thread boundaries:** every tab has an `ExplorerHost` with a dedicated
  `BrowserThread` STA. `IExplorerBrowser` runs in-process and creates a native child
  window beneath the corresponding WinForms control. The dedicated STA prevents
  Shell modal loops from blocking the main UI thread.
- **Managed pane features:** each `PanelView` supplies the tab, breadcrumb, command
  bar, details pane, preview pane, type-to-filter overlay, and an optional responsive
  Details overlay around its native Shell view. The Details overlay is file-system
  watched, owner-drawn, and can be disabled immediately to reveal the retained native
  Shell Details view. Opening a managed-list or filtered file synchronizes selection
  back to the Shell view.
  The opposite-pane command opens the current folder in the other pane.
- **Process 2 - `MultiExplorer.OperationHost.exe`:** one short-lived worker is
  launched for each copy, move, recycle-delete, or permanent-delete request. It uses
  Windows `IFileOperation` and remains independent of the UI process lifetime.
- **Operation IPC:** the UI and worker exchange atomic request and state JSON files
  in `%LOCALAPPDATA%\MultiExplorer\Operations`. Cancellation is signalled with a
  sentinel file. These asynchronous file exchanges are shown with dashed arrows.
- **Windows platform dependencies:** solid arrows show direct ownership or calls to
  Windows Shell COM, the file system, registry, settings, and logging. The optional
  QuickLook integration uses a separate SID-scoped named pipe.
### Main components
| Component | File | Role |
|-----------|------|------|
| `Program` | `Program.cs` | Entry point; single-instance mutex; settings and theme bootstrap; PerMonitorV2 DPI setup |
| `MainForm` | `MainForm.cs` | Top-level window; dual-pane layout; splitter; tray icon; status bar; global hotkey; operation-exit policy |
| `PanelView` | `PanelView.cs` | One explorer pane; tab management; responsive Details view; type-to-filter overlay; optional details/preview panes; command dispatch |
| `ManagedDetailsListView` | `ManagedDetailsListView.cs` | Application-owned responsive file-system Details list |
| `ExplorerHost` | `ExplorerHost.cs` | Owns one native shell view per tab; selection and view-mode control; keyboard routing; drag/drop; QuickLook integration |
| `BrowserThread` | `BrowserThread.cs` | Dedicated STA thread and message pump for an `ExplorerHost` and its `IExplorerBrowser` COM object |
| `CommandBar` | `CommandBar.cs` | Toolbar with icon buttons plus custom layered More and Appearance popups |
| `TabBar` | `TabBar.cs` | Custom-drawn tab strip |
| `PathBar` | `PathBar.cs` | Breadcrumb path bar with inline text editor |
| `DetailsPanel` | `DetailsPanel.cs` | Bottom pane showing shell icon and file metadata |
| `PreviewPane` | `PreviewPane.cs` | Right pane hosting the `IPreviewHandler` shell extension |
| `OperationManager` | `OperationManager.cs` | Writes requests, launches operation hosts, polls progress, handles cancellation, and reports operation state |
| Operation contracts and store | `OperationContracts.cs` | Shared request/state models and atomic JSON file coordination used by both processes |
| `OperationHost` | `MultiExplorer.OperationHost/Program.cs` | Short-lived OLE-initialized worker entry point for one file-operation request |
| `ShellFileOperation` | `MultiExplorer.OperationHost/ShellFileOperation.cs` | Executes copy, move, recycle-delete, and permanent-delete through Windows `IFileOperation` COM |
| `HotkeyDialog` | `HotkeyDialog.cs` | Modal dialog for choosing a global hotkey combination |
| `ThemeManager` | `ThemeManager.cs` | Shared palette, menu renderer, and native Windows/Explorer theming |
| `LayeredPopupForm` / `PopupVisuals` | `LayeredPopupForm.cs` / `PopupVisuals.cs` | DPI-aware alpha-composited popup surface and shared rounded-menu rendering |
| `StartupManager` | `StartupManager.cs` | Maintains the current user's Windows sign-in launch registration |
| `AppSettings` | `AppSettings.cs` | Settings data model |
| `SettingsManager` | `SettingsManager.cs` | JSON serialisation to `%APPDATA%\MultiExplorer\settings.json` |
| `AppLog` | `AppLog.cs` | Static logger; Debug → file only; Warn/Error → file + status bar |
| `NativeMethods` | `NativeMethods.cs` | P/Invoke declarations and COM interface definitions |
### Startup and application lifetime
`Program` acquires the named `MultiExplorer.SingleInstance.v1` mutex before any UI
is created. If another interactive instance is launched, it broadcasts a registered
Windows message that asks the existing `MainForm` to restore and activate itself;
a duplicate Windows sign-in launch exits silently.
Settings and the selected theme are loaded before WinForms creates any windows. The
process then enables PerMonitorV2 DPI awareness, creates `MainForm` on the UI STA
thread, restores the saved window and pane state, and initializes the tray, hotkey,
logging, and operation-management services.
### Explorer hosting and threading
Each `PanelView` owns a collection of `ExplorerHost` controls, one for every open
tab. Only the active tab's host is visible. The two panels exchange mirror-navigation
events through `MainForm`, while application-wide choices such as theme, QuickLook,
startup registration, and the global hotkey remain synchronized.
An `ExplorerHost` creates `IExplorerBrowser` (CLSID
`71F96385-DDD6-48D3-A0C1-AE06E8B055FB`) in-process and parents its native child
window beneath the WinForms control. Each host uses its own dedicated
`BrowserThread` STA and message pump. This keeps native Shell modal loops, especially
drag/drop operations, from blocking the main WinForms message pump.
Shell accelerator keys are forwarded through `IMessageFilter` and
`IShellView::TranslateAccelerator`. Navigation callbacks update cached path snapshots
so the UI does not need to make synchronous cross-thread COM calls while polling pane
state. The optional preview pane renders `.txt` files itself; for other supported types,
it resolves the handler registered in `HKCR` and requests its `IPreviewHandler` using
`CLSCTX_LOCAL_SERVER`, allowing Windows to use the registered preview surrogate.
It prefers a native read-only `IStream`, with file or item initialization for handlers
that do not support streams. Failed previews are released and are not automatically
retried until selection changes or the pane is reopened. The browser site forces the
native Preview and Details panes off through `IExplorerPaneVisibility`; MultiExplorer's
own pane controls manage those views.
Type-to-filter is implemented as a managed layer rather than a second Shell view. It
intercepts printable keystrokes, asynchronously enumerates the current directory with
debouncing and cancellation, and renders matching items in a double-buffered,
owner-drawn `FilterListView` above the native Explorer window. This gives the filter
results a theme-aware hover state without whole-list flicker. When a filtered file is
opened, `ExplorerHost` selects the same path in the underlying Shell view before the
overlay yields focus, preserving the user's selection context.
### File-operation process and IPC flow
Copy, move, recycle-delete, and permanent-delete operations use a separate process:
1. `OperationManager` creates a request ID and atomically writes
   `<id>.request.json` under `%LOCALAPPDATA%\MultiExplorer\Operations`.
2. The UI launches `MultiExplorer.OperationHost.exe --request <request-path>`.
3. The host initializes OLE, reads the request, and configures Windows
   `IFileOperation` with the required Shell flags.
4. Its progress sink writes `<id>.state.json` snapshots containing status, item
   counts, the current item, errors, and the host process ID.
5. `OperationManager` polls state every 500 ms and updates the tray, status UI, and
   exit behavior. It also detects a host that exits without reporting completion.
6. Cancellation creates an `<id>.cancel` sentinel file. The worker checks it at
   throttled intervals and asks `IFileOperation` to abort safely.
The file-based contract keeps the UI and worker lifetimes independent and allows the
main process to discover operations that were already in progress.
### Persistence and external integrations
| Integration | Direction | Purpose |
|-------------|-----------|---------|
| `%APPDATA%\MultiExplorer\settings.json` | Read/write | Window, splitter, tab, theme, hotkey, startup, tray, QuickLook, and responsive-Details preferences |
| `%LOCALAPPDATA%\MultiExplorer\app.log` | Write | Rolling diagnostic log; warnings and errors are also surfaced in the status bar |
| `%LOCALAPPDATA%\MultiExplorer\Operations` | Read/write | Request, state, and cancellation files shared with operation-host processes |
| Windows Shell COM | In-process and worker-process calls | Folder views, navigation, thumbnails, context menus, drag/drop, previews, and file operations |
| Windows Task Scheduler | Read/write | Current-user, zero-delay logon task used for prompt sign-in launch |
| Current-user registry | Read/delete | MultiExplorer-specific per-folder Shell view state and Explorer display preferences; the obsolete Run entry is removed during startup migration |
| Classes-root registry | Read | Preview-handler discovery by file extension or ProgID |
| QuickLook named pipe | Optional outbound IPC | Sends the selected path to a running QuickLook process using a SID-scoped pipe |
### Architectural considerations
- **Responsiveness:** WinForms coordination stays on the main UI thread, each native
  Explorer view uses a dedicated STA, and managed directory filtering is asynchronous.
- **Fault containment:** Shell file operations run in a separate executable. Stale
  state and an unexpectedly exited worker are detected and reported as failures.
- **Windows fidelity:** Navigation, icons, thumbnails, context menus, drag/drop,
  preview handlers, and file operations delegate to native Windows Shell interfaces.
- **Data locality:** MultiExplorer operates offline; settings, logs, and operation
  coordination remain in the current user's profile.
- **Theme and DPI:** A shared managed palette is combined with native window theming.
  Shell views can be recreated for live theme changes, and PerMonitorV2 awareness
  keeps the WinForms and embedded Shell rendering contexts aligned.
- **Optional dependency:** QuickLook is feature-detected. If its process or pipe is
  unavailable, the core explorer continues to operate and reports a targeted message.
---
## Privacy
MultiExplorer operates entirely offline. It collects no user data, sends no telemetry, and contains no advertisements. See the [Privacy Policy](privacy.md) for the local files it creates, their retention, and the optional QuickLook integration.
---
## Licence
This is free and unencumbered software released into the public domain under the [Creative Commons CC0 1.0 Universal Public Domain Dedication](https://creativecommons.org/publicdomain/zero/1.0/). You may copy, modify, distribute, and use this work for any purpose, commercial or non-commercial, without asking permission.
