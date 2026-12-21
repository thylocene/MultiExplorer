# MultiExplorer

A dual-pane Windows file explorer built on the native Windows Shell (`IExplorerBrowser` COM
interface), written in C# .NET 8.0 WinForms.

**Author**: David Piscopo  
**License**: [CC0 1.0 Universal Public Domain Dedication](https://creativecommons.org/publicdomain/zero/1.0/).
Third-party viewer engines retain their own licences; see [notices](ThirdPartyNotices.txt).  
**Platform**: Windows 10 / Windows 11 (x64)

See [release notes](release_notes.txt) for version history and [build details](BUILD_SUMMARY.txt)
for the latest verified output.

The [30 October 2026 application review](docs/APPLICATION_REVIEW_2026-10-30.md) records the 1.8.78
findings, measured performance and subsequent 1.8.79 fixes for findings 1–4.

---

## Features

### Dual-pane layout

Two independent explorer panels sit side-by-side, separated by a draggable splitter. Each panel is
backed by a native Windows Shell view, preserving File Explorer navigation, shell extensions,
thumbnails, file icons, and context menus.  

Fluent Polish uses calm light and dark surfaces, neutral tabs and a blue active-pane indicator.
Each pane keeps its own tabs, command bar, address bar and navigation. Soft file selections retain
readable text, with a quieter neutral selection in the inactive pane. Compact view remains available.
By default, main file lists start with **Date modified** sorted newest first, with folders above
files. Column headers change the sort column or direction. Breadcrumb subfolder menus retain
alphabetical ordering.

Each panel can be **collapsed** to a thin bar using the arrow buttons on the splitter, giving the
remaining panel the full window width. Clicking the arrow again restores the previous split.

### Tabs

Each pane supports multiple tabs. Tabs can be:

- **Added**: click the **+** button at the end of the tab bar.
- **Closed**: click the **×** on any tab (a pane always keeps at least one tab open).
- **Switched**: click any tab label.
- **Reordered within a pane**: drag a tab along its current tab bar and drop it at the insertion
  marker. Its folder view stays open and the preview says "Reorder tabs in current pane". Dropping
  below the tab bar in the same pane moves it to the end.
- **Duplicated within a pane**: hold **Ctrl** while dropping a dragged tab anywhere in its own pane
  to duplicate that folder tab at the end, just as Ctrl+T does. The floating preview says "Duplicate
  in current pane".
- **Moved or copied into the other pane**: drop a tab on the other pane to move it there, or hold
  **Ctrl** to copy it while keeping the source tab. Drop on its tab bar to choose the position, or
  elsewhere in the pane to append it. The floating preview describes the action. If the moved tab
  was the source pane's only tab, that pane opens a new tab at `C:\`.
- **Opened in Windows File Explorer**: enable the option in MultiExplorer Settings, then drag a tab
  outside the MultiExplorer window and release it. The floating preview appears outside
  MultiExplorer and says "Open in File Explorer". File Explorer opens on the screen where you
  release it, then the MultiExplorer tab closes. A pane's last tab cannot be dropped on the desktop:
  only the blocked cursor appears, with no floating preview. It can still be moved into the other
  pane.  
  Hovering a tab shows a tooltip with the full folder path. All open tab paths are saved and
  restored between sessions.

### Sync files between panes

Press **Ctrl+S** or choose **View → Sync files...** to compare the two active folders, including
subfolders. Results include matching files, missing items, different sizes or contents, newer
modified times, and file/folder conflicts. Missing folders appear as one row that includes their
contents.

The **Action** column initially copies missing items and files newer by more than two seconds toward
the other side. Matches and items without a clear direction start at **Skip**. You can change an
action even when files match.

- **Actions ▾ → Copy all left → right** and **Copy all right → left** change eligible shown rows,
  including matches. Rows without a source, links and file/folder conflicts are set to **Skip**.
  **Skip all** clears the shown choices.
- The **Difference** menu lists only populated categories and their counts. **Hide matches** hides
  **Same contents** or **Same size/time**. Individual categories can be unchecked; **Show all
  categories** restores them.
- Category selections stay open for multiple changes. Click outside the menu, click its button
  again, or press **Escape** or **Enter** to dismiss it. Enter closes the menu without changing a
  category or starting an operation.
- Hidden rows retain their edited actions. The **Actions** menu and **Review actions...** use only
  shown rows. Category filters remain in effect when comparing again.
- Drag a header edge to resize a column independently. Widths remain adjusted while the dialog is
  open, including after comparing again or toggling checksums.

Click outside **Actions**, click its button again, or press **Escape** to dismiss the menu without
changing sync choices. **Enter** activates the highlighted action; review is still required to start
file operations.

**Review actions...** lists source and destination paths before work starts. Selected copies form
one batch across subfolders and both directions: one existing-file decision covers them, with
Replace, Skip, per-file review or cancellation. Deletions retain a separate confirmation. Compared
files and paths are checked again before submission; changes require a new comparison.

By default, comparison uses size and modified time with a two-second tolerance. Enable **Compare
contents (SHA-256)**, then click **Compare again**, to compare contents. Full values appear in
**Left checksum** and **Right checksum** columns. Every ordinary file represented by a result row is
hashed, including one-sided and different-size files. Folders, links and missing files show a dash.
Matching contents count as a match even if timestamps differ. Selected hashed files are checked
again before operations start.

The scan starts when the dialog opens, including for network folders. Content comparison reads files
and can take longer. Reparse points are shown but cannot sync. Unreadable folders and comparison
limits stop the scan rather than presenting an incomplete plan.

### File comparison and merging

In **Sync files**, select a file present on both sides and click **Compare & merge…** (or
double-click its Relative path, Difference, Left or Right value). Comparison is available by default, independently of the checksum
option. The button becomes available when the selected result represents an ordinary file on both
sides.

A short hint above the results explains the double-click action. Binary files open automatically in
a read-only hex/ASCII view. It shows byte offsets, highlighted differing bytes, file sizes and a
difference count. **Previous/Next change** navigate changed regions; **Previous/Next page** browse
larger files. File navigation can move between binary and text comparisons. Binary comparison reads
snapshots up to 128 MB per file and never changes either file. You can close the viewer to cancel
loading. Bytes are compared at the same offsets; added or removed bytes can shift later differences.

The narrow overview at the right shows where differences occur throughout both files: red marks
changes on the left, and green marks changes on the right. Its outline shows the portion currently
visible. Click a marker or drag along the overview to jump to that part of the comparison. Binary
overviews include every page. When the overview has focus, arrows, Page Up/Down and Home/End also
navigate. The map updates as merge drafts change and when you undo, redo or switch files.

The viewer aligns source lines side by side, marks changed blocks and highlights changed text.
Scrolling and line selection stay aligned. **Previous/Next change** (F7 / Shift+F7) navigate blocks;
**Previous/Next file** follow the currently shown Sync file pairs. Each side scrolls horizontally.
Choose **Merge into: Right file** or **Left file**, then select a change and use the arrow button to
copy that block into the destination draft. Undo/Redo affect the draft. **Save right/left** (Ctrl+S)
writes the destination; closing or switching files with an unsaved draft asks before discarding it.
This is a two-way, block-based merge; it does not resolve three-way conflicts or edit text directly.

Every save preserves the destination encoding, byte-order mark and existing line endings. Copied
lines use the destination's predominant newline; a selected final-line change can add or remove the
final newline. Both files are checked for external changes before a staged replacement. The merged
Sync row is refreshed and set to **Skip**, preserving other rows' actions and the Difference filter.

Save and Restore also validate the version actually displaced by atomic replacement. A concurrent
external save causes a conflict notice and an attempt to restore that version. Recovery copies of
intervening versions are retained beside the destination with a `.recovery` extension. If continued
editing or an I/O error prevents recovery, the message identifies those copies for review; the
operation does not report success.

**Restore backup…** restores the bytes from before the latest merge save, including after reopening
the comparison. Backups are created automatically when saving; restoration checks the current
contents against the saved checksum before writing. The original bytes and a destination/checksum
manifest are kept under `%LOCALAPPDATA%\MultiExplorer\MergeBackups`. Keep these backups until you
are satisfied with the merge.

Text merging accepts UTF-8, or UTF-16/UTF-32 with a byte-order mark, up to 2 MB and 20,000 lines per
file. Binary formats, unsupported encodings and files exceeding text-layout limits use the hex
viewer. Links and text comparisons with too many changes are declined with an explanation. Both
comparison modes work with the Sync checksum option off.

### Copy, move, delete, Undo and Redo

In **Sync files**, setting a folder to **Skip** also skips every file and subfolder below it,
including rows hidden by the Difference filter. The folder's Skip choice continues to exclude its
contents when other shown actions change. An unrelated folder with a similar name is unaffected.

Copies and conflicting moves use the shared themed decision and per-file review dialogs. Choose to replace existing items, skip
them, review individual versions, or cancel. Per-file review can keep either version, both with a
numbered destination name, or skip the source. Skipped move sources remain in place. Moves without existing destination names keep their quick path without a recursive conflict scan.

**Use fast copying for local and network files** is enabled by default in **Settings →
Performance**. Supported copies use bounded parallel transfers while preserving timestamps,
attributes and supported alternate streams. Folder merges use bounded source/destination lookahead
to avoid indexing unrelated destination files for small selections. Direct name queries require
confirmed case-insensitive folder behaviour; other folders retain enumeration-based matching.
Large batches of small files copied on the same local
SSD use up to four file workers, bounded by the available processors. Storage capabilities are
checked once per volume for each operation; HDDs, unknown devices and network copies retain
their existing limits, with one active large-file transfer. NTFS-compressed destination folders, folder merges
and replacement files use the same fast pipeline without changing folder compression. The separate
**Use fast copying into NTFS-compressed folders** switch on the Performance tab is enabled by
default. Turn it off to use Windows copying for compressed destinations; ordinary fast copying
can stay enabled. Saving applies to new copies without restarting and preserves running copies'
original choice. The child switch remembers its choice while the master fast-copy switch is off. Compressed
source items continue through Windows copying. In mixed eligible batches, ordinary neighbours use
fast copying while special items or subtrees use Windows, with one combined progress record.
Small and large files share the existing worker limits without large-file waits occupying small-file
workers. Mixed copies have no Windows Undo record. Windows handles unsupported items and filesystem
capabilities. Native and mixed-operation Shell replacements are staged beside the destination;
cancelling or failing an in-progress transfer keeps the previous destination file. Files inside
merged special folders receive the same protection. Commit errors retain a recovery copy when
needed and identify its path. Shell error prompts belong to the progress window. Fast copies
have no Windows Undo.

Version 1.8.120 reduces Keep both preparation work for repeated original names and avoids redundant
path lookups in stream-policy checks. The [copy tuning results](docs/COPY_TUNING_2026-11-10.md)
record verified local measurements, retained transfer limits and validation scope.

The [1.8.164 mixed-copy measurements](docs/COPY_ROUTING_2026-11-24.md) compare the saved copy
helper with the Debug update, including ordinary-file controls and the limits of the measured gains.

**Use fast same-drive moves (Windows Undo unavailable)** is off by default. Eligible moves use
renames on the same local fixed drive. Conflicts, folder merges, special items, network locations
and cross-drive moves use Windows.

Large eligible permanent deletions have their own fast local path. Ordinary read-only files on
supported NTFS volumes are deleted without changing attributes on surviving hard links. Recycle Bin
deletion retains its Windows path. Copy and permanent-delete engine choices are independent.

The operation helper stays ready for 60 seconds after finishing its work. New requests wake it
immediately, reducing repeated operation startup delays. It exits after that idle window and
continues active operations independently when the main application closes.

The progress window supports pause, resume and cancellation. **Undo** and **Redo** on the command
bar, **Ctrl+Z** and **Ctrl+Y** use Windows' shared operation history. Windows determines
availability; fast copies, fast moves and permanent deletions have no Windows Undo record. Text
fields retain their text-editing shortcuts.

### File search

Press **Ctrl+F**, click Search, or choose **… → Search** to search from the active folder. Search
supports filename expressions, optional subfolders, text content, Boolean or regular-expression
matching, and modified/created/accessed date limits. Results and summary counts update while
searching; searching can be stopped. The search window stays open while using the explorer.

Content search reads supported text encodings; it does not extract text from Office documents, PDFs
or archives. Inputs and histories are saved locally. See
[application Help](MultiExplorer.Help.html#search) for syntax and result actions.

Local Boolean/literal content searches use up to two readers, limited by processor availability.
Regex searches and searches containing a network location use one reader. The candidate queue stays
bounded, with pause, cancellation and complete hit storage available in either mode.

### Archives

Right-click selected items and choose **Compress to…**. **ZIP File**, **7z File** and **TAR File**
create an archive immediately in the current folder. **Additional options…** provides format,
method, level and destination choices. Names use the selection's containing folder, append local
date/time by default, and add a number on collision. Only Additional options remembers its output
folder. Quick commands open a progress window with the current item, destination, elapsed time and
Cancel. ZIP/7z show the writer's percentage; TAR progress follows processed items. Preparation and
finalization show an activity indicator. Compression keeps the originals; clicking status-bar
progress also cancels.

Enable **Browse archives as folders (ZIP, 7z, TAR, RAR)** in **Settings → Explorer Options** to
browse supported archives in a tab. ZIP, 7z, RAR/RAR5 and uncompressed or supported compressed TAR
files can be browsed and extracted. Passwords for supported encrypted archives remain in memory only
while the archive tab is open.

Indexed archive entries are checked again before extraction writes any destinations. A reordered or
renamed selection is rejected even when a replacement preserves the archive's size and modified
time. Close and reopen the archive tab when prompted.

**Extract all…** and **Extract selected…** open the same progress window as archive drops after you
choose a destination. The window shows the current file, source, destination, item counts and
elapsed time, with Cancel. Destination panes update automatically for these commands too.

Select multiple archive files or folders and drag them onto a folder in the opposite pane's file
list or navigation tree, or onto a folder segment in either breadcrumb address bar. Filtered file
lists also accept archive drops. Extraction starts after the drop and opens a progress window
showing the current file, source, destination, item counts and elapsed time; use Cancel to stop it.
Destination panes update automatically during extraction and when it finishes. Selected folders
retain their contents and hierarchy, relative to the open archive folder. If files already exist,
one prompt offers replacement, skipping or cancellation.

Archive browsing is read-only. Opening an item launches a temporary copy; extract it first to keep
or edit it. Existing extraction targets are skipped unless replacement is selected. Rename, delete,
paste and sync are unavailable inside archives.

### Create shortcuts and links

Right-click one file or folder and choose **Create shortcut...**. The dialog fills  
in the selected item's path and a suggested name. Choose a Windows shortcut  
(`.lnk`), a hard link, or a symbolic link, then place it in the current folder,  
its parent, the Desktop, or the other browser pane. Existing names receive a  
numbered suffix so they are not replaced. Hard links work for files on the same  
volume; symbolic links may require Windows Developer Mode or permission.  
The status bar at the bottom of each pane shows separate totals for the active tab's visible files
and folders. Its right side shows the number of selected files and folders plus their combined size,
including the contents of selected folders, using decimal storage units (1 KB = 1,000 bytes). Local
counts refresh when folder contents change. Automatic count and selected-folder size scans are
skipped for network locations; explicit browsing, filtering or comparison can enumerate them.

### Breadcrumb path bar

The path bar beneath the tab bar renders the current folder path as clickable breadcrumb segments
separated by **›** chevrons.

- **This PC**: click the label or its chevron to choose a top-level filesystem folder or drive from
  Windows' This PC. Saved network locations open their recorded shortcut target; local shortcut
  changes request a navigation refresh. Missing local metadata alone does not remove a location.
  Scroll to the beginning of a long path to reach it. This PC does not become part of the editable
  folder address.
- **Click a segment**: navigate directly to that ancestor folder.
- **Scroll a long path**: drag the horizontal scrollbar beneath the breadcrumbs, or click its track,
  to stop anywhere along a deep path and reach folders in the middle. The deepest folder is shown
  initially. The mouse wheel and horizontal trackpad gestures also scroll the path. Faded edges
  indicate hidden content. Hover a folder for its full path; with the address bar focused, use
  Left/Right to scroll or Home/End to reach either end.
- **Click a chevron**: open a dropdown menu listing the immediate sub-folders of the folder to its
  left. The trailing chevron opens the current folder's subfolders, including at a drive root.
- **Windows long paths**: in Settings > Explorer Options, check **Enable Windows long file and
  folder paths** to enable the Windows setting, or uncheck it to disable it. Changes apply to the
  Windows setting immediately, independently of Save/Cancel, and may request administrator approval.
  Restart MultiExplorer afterwards; Windows may also need to restart.
- **Click empty path-bar space or press F4**: edit the path manually. The dropdown lists recently
  visited paths for that pane, with the most recent first. Use **Up/Down** to select a recent path
  while keeping focus in the editor. **Enter** navigates to the displayed address; **Escape**
  cancels. Typing edits the address and clears the history highlight.
- **Click blank space, press F4, or press Enter**: switch to a plain text editor for typing or
  pasting any path. Environment variables (e.g. `%USERPROFILE%`) are expanded on Enter. A leading
  `~` means your home folder, so `~\Documents` opens your Documents folder. UNC paths
  (e.g. `\\server\share`) are supported. Press **Escape** to cancel.

### Toolbar (command bar)

| Button                 | Shortcut     | Action                                                                    |
| ---------------------- | ------------ | ------------------------------------------------------------------------- |
| New folder             | Ctrl+Shift+N | Create a new folder and immediately start renaming it                     |
| Cut                    | Ctrl+X       | Cut selected item(s)                                                      |
| Copy                   | Ctrl+C       | Copy selected item(s)                                                     |
| Copy as path           | Ctrl+Shift+C | Copy the full paths of all selected files and folders, one per line       |
| Paste                  | Ctrl+V       | Paste from clipboard                                                      |
| Rename                 | F2           | Rename the selected item                                                  |
| Delete                 | Del          | Delete the selected item(s)                                               |
| View ▾                 | —            | Change view mode and toggle panes (see below)                             |
| ↑ (Go up)              | —            | Navigate to the parent folder                                             |
| ⇄ (Open in other pane) | —            | Open the active pane's current folder in the opposite pane                |
| **… ▾**                | —            | Explorer options, appearance, hotkey, auto-start, logs, Help, About, Exit |

Double-click empty space in the file list to go to the parent folder. In Details view, the folder
you just left stays selected and visible after the parent loads and through later refreshes.

In Details view, **F2** opens the name editor on the existing row. Completing or cancelling a rename
keeps the file list intact and leaves the item at the same row and scrollbar position. While
editing, **Tab** commits the name and starts renaming the next file or folder in the displayed
order; **Shift+Tab** commits and moves to the previous item. These shortcuts also work in filtered
results. **Enter** commits and finishes; **Escape** cancels the current edit and finishes. Earlier
commits are retained. Finish at the first or last item without wrapping. A failed rename stays on
the current item for correction. Press **F5** or change the sort or grouping to place edited names
in order.

Renaming a folder to an existing folder's name asks whether to merge them. The dialog shows both
folders and their creation dates. **Yes** starts a move with the normal progress window and Windows
prompts for conflicting contents; **No** leaves both folders unchanged. The original folder is
removed only when empty, so skipped files remain there. In filtered results, the filter stays open
and **Tab** continues to the next available item. Merge completion updates affected rows after the
current editor closes. File-name conflicts show an informational dialog and leave both files
unchanged. These dialogs also report other rename failures.

### Application appearance

Open **Settings → Appearance** or **… → Set appearance** to choose Light or Dark. The choice applies
to managed controls and native Explorer folder views, including menus, path bars, navigation trees,
scrollbars and selection feedback.

Changes take effect immediately. Native Shell views can reload to apply their theme, preserving
folders and selection where possible. Disabled captions, checkboxes, radio buttons, buttons, text
fields and dropdowns use readable muted text in Dark mode while remaining unavailable. This styling
also applies to file-operation dialogs. Password fields stay masked, and editing controls return to
their normal rendering when re-enabled. The preference is stored as `ApplicationTheme` in
`%APPDATA%\MultiExplorer\settings.json`. A new installation defaults to Light.

### Type-to-filter

- Start typing any printable character while the file list has focus to instantly filter the current
  folder's contents. There is no need to press a dedicated key — typing begins filtering
  immediately.  
  A yellow **Contains:** bar appears above the results with a larger label and filter textbox, and
  a results list overlays the shell view:
- Results show **Name**, **Type**, **Size**, and **Date modified** columns. Folders are listed first
  (alphabetically), followed by files (alphabetically).
- Results have a theme-aware hover treatment and keep normal selection feedback without repainting
  the full list.
- **Double-click or Enter**: navigate into the matched folder, or open the matched file with its
  default application. When a file opens, that same item becomes selected in the underlying Explorer
  view as the filter closes.
- **Right-click**: shows the full Windows shell context menu for the item (copy, delete, properties,
  open with, etc.).
- **Drag and drop**: drag filtered files and folders to another pane or Windows Explorer. Drop files
  onto a folder result to target that folder, or onto a file result or empty area to target the open
  folder. Hold **Ctrl** to copy or **Shift** to move.
- **Ctrl+Delete**: move selected filtered results to the Recycle Bin; **Ctrl+Shift+Delete**:
  permanently delete them.
- Renaming keeps the filter and displayed order open, including entries whose new names no longer
  match. Reapply the filter to update its matches. A completed move or delete clears the filter;
  copying leaves it open.
- **Backspace**: removes the last character from the filter.
- **Up / Down** from the filter text moves to the results, keeping the selected item.
  With no selection, Down starts at the first result and Up at the last.
- **Tab / Shift+Tab** switches between the filter text and results while filtering.
  During filename editing, Tab and Shift+Tab still rename the next or previous item.
- **Escape** or click **×**: clears the filter and returns focus to the shell view.
- Typing continues to refine the filter while the results list is open.

### View modes

Open **View** on the toolbar to choose a presentation:

| Mode         | Description                                                                                      |
| ------------ | ------------------------------------------------------------------------------------------------ |
| Details      | Responsive columns for name, date, type and size; right-click a header for more Shell properties |
| List         | Compact multi-column list                                                                        |
| Tiles        | Large icon with two lines of metadata                                                            |
| Large icons  | 96 px thumbnails                                                                                 |
| Medium icons | 48 px thumbnails                                                                                 |
| Small icons  | Small icons in a grid                                                                            |
| Content      | Wide rows with extended metadata                                                                 |

Drag a header left or right to reorder Details or filtered columns. Name and its icons remain first;
other column positions are retained per pane. A floating header and insertion feedback show the
move; Escape cancels it.

View modes and icon sizes are remembered per folder. Main file lists initially sort by Date modified
descending with folders first; headers can change sorting.

Recent local folders can reuse their prepared rows, sort order and column widths while their
snapshots remain valid. First visits and changed folders still require reading their contents.
The recent-folder budget is twelve folders and 400,000 prepared entries per pane, with a bounded
inactive snapshot budget. Large grouped and checkbox lists also create native rows on demand;
group headings are visual rows and are excluded from file selections and operations.
When a different folder needs preparation, Details retains a captured viewport until the new
contents are ready, followed by a short reveal. Files from that captured frame cannot be selected
or activated. Clicking, typing or scrolling ends the reveal immediately. The animation follows
the Smooth scrolling setting. Returning from a large folder to a small one reuses the virtual
list and graphics surface, avoiding repeated window recreation.

Mouse-wheel movement eases into place in file lists, navigation trees, overflowing tabs and
breadcrumbs, text views, grids and scrolling dialogs. The ungrouped DirectX Details view uses pixel
motion between rows. Standard controls retain their row or line increments, and native view modes
and preview engines retain their own scrolling capabilities. **Smooth scrolling** in Settings →
Appearance is enabled by default independently of Windows animations. High contrast uses direct
scrolling. Keyboard navigation, scrollbar dragging and zoom gestures retain their direct behavior.

**Settings → Appearance → Use DirectX rendering for the file list (GPU-accelerated rows)** enables
DirectX 11 row drawing. It is off by default. Headers, scrollbars, selection and menus keep their
behavior; standard drawing is used if the graphics device cannot be used. Initial startup rows are
shown before the optional DirectX renderer is initialized. During inline rename, DirectX keeps
drawing the rows beneath the native name editor so the other fields retain their text spacing.

### Show submenu (under View)

These display options apply only to the active tab. Each tab retains its own choices for the
lifetime of the current MultiExplorer instance; changing them does not alter another tab, the other
pane, or Windows File Explorer:

- **Navigation pane (Ctrl+B)**: show or hide the active explorer's left-side folder tree.
  Click inside the left or right explorer to choose which side Ctrl+B affects.
  **Ctrl+Shift+B** toggles the navigation panes on both sides together: if either
  is open, both collapse; press again to restore both. Inactive tabs keep their state.
- **Compact view**: reduced row height in Details mode
- **Item check boxes**: selection checkboxes on every item
- **File name extensions**: show/hide file extensions
- **Hidden items**: show/hide hidden and system files  
  The row directly below MultiExplorer's command bar is the **Explorer command band**. MultiExplorer
  presents a theme-matched command band with Organize, Open, New folder, View and Help actions.

### Panes

- Two optional content panes can be toggled from the **View** dropdown:

#### Details pane (bottom)

- Shows metadata for the currently selected item: shell icon, file name, type description, file size
  (formatted as B / KB / MB / GB), and last-modified date. Updated every 300 ms as the selection
  changes.

#### Preview pane (right)

- Shows `.txt` files in an app-owned text viewer that follows the light or dark theme, loading up to
  500,000 characters. Other supported file types use their registered shell `IPreviewHandler` COM
  extension in a separate Windows preview-host process. Closing the pane releases the preview and
  stops pending text loads. The embedded Explorer's own preview pane is disabled so the preview icon
  controls a single pane. Unsupported or failed previews show an unavailable message.

### **File viewer and QuickLook integration**

- Select the **QuickLook**, **Built-in viewer** or **Disabled** radio button under
  **Settings → Integration → File viewer (Space)**. Press **Space** on a selected file in either
  pane or search results.
  The choice is saved; existing QuickLook preferences are retained.
- The built-in viewer opens MultiExplorer's own WinForms window, titled **MultiExplorer —
  Built-in viewer**, with **Open** and **Close** controls. It embeds content from the bundled
  QuickLook renderer plug-ins in a separate process. Markdown has headings, tables and code blocks;
  PDFs have their own zoom and page controls. Images, text/code, HTML, media, archives, fonts,
  certificates and databases use the corresponding renderers. The bundled viewer's
  [format catalogue in Help](MultiExplorer.Help.html#built-in-viewer-formats) lists **589 distinct
  named extensions**, plus six special filenames and eight compound suffixes. This includes
  extension aliases and 13 common media examples; additional readable text and media are detected
  by content. The catalogue distinguishes rendered documents, archive listings, design thumbnails
  and file information. Its [source inventory](docs/BUILT_IN_VIEWER_FORMATS.json) records the
  category lists and counting rules for maintenance.
  Word, Excel, PowerPoint and supported Visio/OpenDocument files use a
  private bundled LibreOffice engine for local PDF previews. Microsoft Office, installed Office
  preview handlers, and separate LibreOffice or Python installations are not required.
  The private Office runtime uses an English interface. Non-English interface packs, dictionaries
  and translated resources are omitted; fonts, Unicode and shared locale data are retained for
  document fidelity. The build also removes these language assets from older output folders.
  LibreOffice's own Help, disabled extensions and duplicate installer font copies are omitted
  to reduce installation work; the rendering fonts and MultiExplorer Help remain bundled.
  The x64 viewer omits unused x86/ARM64 native libraries and vendor debug symbols.
  Complete LibreOffice source archives are a separate companion download; they are not needed
  for previews. QuickLook source and all runtime licences remain with the application.
  Open uses the original file. Conversion uses a temporary
  snapshot and private engine shared by both panes. The engine prepares in the background,
  unchanged previews are cached until app exit, and closing stops an active conversion.
  The active pane's viewer stays ready between previews. Small local JPEG/JFIF, PNG and BMP
  images appear while the full image controls initialize,
  including the first preview after startup. This initial display respects photo orientation
  and transparency and releases its bitmap when the full preview is ready or the window closes.
  Background preparation also initializes shared rendering resources for document, web,
  table, archive and media previews. Local PDFs and converted Office documents can display
  their first page while the interactive viewer loads. Larger local text and code files
  can be read before syntax highlighting is ready.
  The first Office preview after
  application startup may wait briefly for preparation to finish.
  Office previews open at page width for readable text, with manual zoom still available.
  A failed Office engine is restarted automatically and the same document is retried once;
  closing the preview cancels this work. Press Space again after a failed preview to retry it.
  A content renderer that times out or loses its connection is stopped; the next preview starts
  a fresh private renderer. Application exit waits for viewer and Office-engine cleanup,
  including removal of temporary document snapshots and cached previews.
  Native folder views detach before final Shell cleanup; a stalled Windows Explorer notification
  handler gets a short grace period after detachment so it cannot hold application exit indefinitely.
  Audio/video decoders (LAV Filters) are bundled; a separate Windows codec extension or codec pack
  is not normally required. HTML, Markdown and other web-based previews require Microsoft Edge
  WebView2 Runtime. The built-in viewer requires .NET Framework 4.6.2 or later on the computer.
  The MSI includes the main application's .NET 8 runtime; no separate .NET 8 installation is needed.
  The separate side Preview pane uses registered Windows preview handlers for non-text formats.
  The viewer's controls, text/code previews and generated Markdown follow the application's
  selected Light or Dark theme, including syntax highlighting, line numbers and scrollbars.
  Authored document and image colors are preserved.
  **Space** opens or activates a preview; **Esc** closes it. Space remains available for text
  entry and normal preview controls. File panes and search results share the Office engine and
  document cache. No separate QuickLook installation is needed.
- [QuickLook](https://github.com/QL-Win/QuickLook) remains an optional separate application and must
  already be running when selected. Installed but stopped copies are reported as not running.
  The bundled renderer has its own settings and process. It does not create QuickLook's application
  or preview window, register its shortcuts, or use that application's pipe.
  Its GPL licence, corresponding source and build instructions ship in `BuiltInViewer`.

### Global window hotkey

- A global hotkey toggles MultiExplorer between its main window and the system tray from any
  application. When the window is visible, pressing the hotkey hides it to the tray. Press it again
  while it is in the tray to restore and activate the window.

**Default hotkey: Win + Shift + E**  
Change the hotkey any time via **… → Set hotkey**. The dialog lets you pick any combination of Win /
Ctrl / Alt / Shift plus a letter (A–Z) or function key (F1–F12). The choice takes effect immediately
and is saved to `settings.json` for future launches. Saved combinations, including Win+Ctrl+Alt+M,
are restored unchanged.  
If the configured hotkey is claimed by another application, MultiExplorer silently falls back to
**Ctrl+Alt+M**. If that is also unavailable, a note is written to the log and the tray icon can
still restore the window.

### System tray

When **Minimize to tray on close** is enabled (the default), closing the main window hides it to the
system tray rather than exiting. The tray icon provides:

- **Left-click** or **Open MultiExplorer**: restore the window
- **Minimize to tray on close**: toggle the behaviour
- **View log**: open the application log in the default text editor
- **About MultiExplorer**: version and licence information
- **Exit**: fully quit the application

### Single-instance enforcement

- Only one instance of MultiExplorer runs at a time. If a second instance is launched while one is
  already running, it tells the first instance to show its window and then exits immediately.

---

## **Keyboard shortcuts**

| Shortcut                                  | Action                                                                             |
| ----------------------------------------- | ---------------------------------------------------------------------------------- |
| **F1**                                    | Open MultiExplorer Help                                                            |
| **Ctrl+Q**                                | Exit MultiExplorer                                                                 |
| **Ctrl+P**                                | Show or hide the preview pane in the active file pane                              |
| **Ctrl+B**                                | Show or hide the navigation pane in the active explorer                            |
| **Ctrl+Shift+B**                          | Show or hide the navigation panes on both sides together                           |
| **Ctrl+,**                                | Open MultiExplorer Settings                                                        |
| **Ctrl+Shift+N**                          | Create a new folder                                                                |
| **Ctrl+N / Ctrl+T**                       | Open a new tab in the active pane                                                  |
| **Ctrl+S**                                | Open Sync files for the two active folders                                         |
| **Ctrl+F**                                | Open file search                                                                   |
| **Ctrl+Z / Ctrl+Y**                       | Undo / Redo; text editing when a text field has focus                              |
| **F2**                                    | Rename the selected item                                                           |
| **Tab** (during rename)                   | Commit the current name and rename the next item in Details or filtered results    |
| **Shift+Tab** (during rename)             | Commit the current name and rename the previous item                               |
| **Enter / Escape** (during rename)        | Commit / cancel the current edit and finish renaming                               |
| **Del**                                   | Delete the selected item(s)                                                        |
| **Ctrl+X / C / V**                        | Cut / Copy / Paste                                                                 |
| **Ctrl+A**                                | Select all items                                                                   |
| **Ctrl+D**                                | Select none                                                                        |
| **Ctrl+I**                                | Invert selection                                                                   |
| **Alt+Enter**                             | Show properties for the selected item                                              |
| **Space**                                 | Preview with the built-in viewer or QuickLook, as selected in Settings             |
| **F4** or **Enter**                       | Edit the path bar directly                                                         |
| **Escape**                                | Cancel path bar edit; or clear the active filter                                   |
| **Backspace**                             | Go to the parent folder; in a filter, remove the last filter character             |
| **Ctrl+Del / Ctrl+Shift+Del** (in filter) | Delete selected results to the Recycle Bin / permanently                           |
| **Double-click blank space**              | Navigate to the parent folder                                                      |
| **Win+Shift+E**                           | Toggle MultiExplorer between its window and the system tray (global, configurable) |

Other Windows Explorer shortcuts, including Alt+Left/Right and F5, are forwarded to the Shell view
through `IShellView::TranslateAccelerator`.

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
  To uninstall, go to **Settings → Apps → Apps & features**, find MultiExplorer, and click
  Uninstall.

### Using the standalone app

- If you prefer not to use the installer, copy the complete publish folder. It is  
  fully self-contained and runs without installation or a separate .NET runtime.  
  Keep every published file and language subfolder beside `MultiExplorer.exe`.  
  Application assemblies, configuration files, and the .NET runtime are shipped  
  as separate files alongside the executable. The file-operation helper uses the  
  same layout. Keep the complete folder together when copying a portable build.  
  Enable **… → Set Auto-start** to launch MultiExplorer automatically  
  when you sign in. Sign-in launches start quietly in the system tray and show a notification;  
  click the notification or tray icon to open the window. This is a per-user preference.  
  Version 1.8.121 reuses an existing matching logon task without requesting write access.  
  Windows permissions still apply when changing or removing an administrator-owned task;  
  a failed change leaves the saved preference unchanged and records the error in the log.  
  Use **… → Minimize to System Tray** to choose whether closing the main window  
  hides MultiExplorer in the notification area or exits the application. The menu  
  item is ticked while this behavior is enabled.

---

## Building from source

Use Windows 10/11 x64 and a .NET SDK capable of building the .NET 8 targets. Release restores
runtime packs pinned in `Directory.Build.props`. The Windows SDK supplies packaging and signing
tools. Run PowerShell without profiles (`pwsh -NoProfile`).

### Development build

```powershell
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
dotnet build .\MultiExplorer.csproj -c Debug
```

Standard executable:

```text
C:\Projects\MultiExplorer\bin\Debug\net8.0-windows10.0.18362.0\MultiExplorer.exe
```

Keep the helper and supporting files beside it. Close a running Debug instance if it locks this
output; do not redirect builds to another folder.

### Release publish

```powershell
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
dotnet publish .\MultiExplorer.csproj -c Release
```

Output: `bin\Release\net8.0-windows10.0.18362.0\win-x64\publish\`. The complete self-contained
ReadyToRun folder runs without a separate .NET installation. Keep the operation helper, assemblies
and runtime files together.

### MSI installer

Build and test Debug after application changes. Build an MSI when requested after testing. An
MSI-only request builds Release without rebuilding Debug.

```powershell
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
.\Build-Installer.ps1
```

The script publishes fresh Release files, builds WiX 4, checks packaged files against the publish
output and signs the MSI. It reuses the existing self-signed MultiExplorer certificate; initial
online setup can create one when absent. WiX packages are restored from NuGet. Signing needs the
Windows SDK.

| Flag                    | Description                                                                                   |
| ----------------------- | --------------------------------------------------------------------------------------------- |
| `-Version x.y.z`        | Override app/MSI version; default is `Directory.Build.props`                                  |
| `-BuildDate yyyy-MM-dd` | Build date displayed by setup                                                                 |
| `-Offline`              | Use restored packages and existing certificate; no online timestamp                           |
| `-SkipPublish`          | Reuse publish files after a source-staleness check                                            |
| `-SkipSigning`          | Produce an unsigned MSI                                                                       |
| `-SkipMsiValidation`    | Skip administrative-extraction payload validation when Windows Installer APIs are unavailable |
| `-Force`                | Bypass the staleness check with `-SkipPublish`                                                |

WiX ICE checks are suppressed by the installer project. Payload hash validation is a separate check
and normally remains enabled.

The final distribution is under `MultiExplorer.Installer\bin\Release\en-US\`. Keep one installer,
`MultiExplorer-Setup-<version>.msi`, and its matching Office-source companion there; remove the
unversioned build copy and superseded releases after validating the new package.
Rebuilt binaries receive increasing internal file versions
while retaining the displayed product version. Since 2.0.7 the installer no longer registers a
sparse package identity: Windows refuses the unsigned package for a per-user install. Install and
uninstall remove any identity registration left by an earlier version.

The build also creates `MultiExplorer-Office-Sources-<version>.zip` in that folder. Offer it
beside the corresponding MSI without an additional charge, or include it on offline distribution
media. It contains the complete pinned LibreOffice source archives, notices and renderer build
inputs. The build verifies vendor hashes and every ZIP entry. Source availability and upstream
download URLs remain installed in `BuiltInViewer\OfficeRenderer\SOURCE.txt`; the source archives
are not installed or downloaded during previews. QuickLook's matching source stays installed.

The shared viewer targets also clean excluded files from older Debug, test and publish folders.
Check that cleanup independently with `powershell.exe -NoProfile -File tools\Test-ViewerPayload.ps1`.

### Markdown checks

`.markdownlint-cli2.jsonc` covers maintained Markdown and excludes generated output and scratch
folders. With Node.js installed:

```powershell
npx --yes markdownlint-cli2@0.24.0
```

Prose uses a 100-character limit. Code and table rows retain their natural width; structural, link
and table checks remain enabled.

---

## File locations

| File     | Location                                |
| -------- | --------------------------------------- |
| Settings | `%APPDATA%\MultiExplorer\settings.json` |
| Log file | `%LOCALAPPDATA%\MultiExplorer\app.log`  |

### Settings reference

| Key                                          | Type       | Default    | Description                                                                            |
| -------------------------------------------- | ---------- | ---------- | -------------------------------------------------------------------------------------- |
| `WindowX` / `WindowY`                        | int        | 0          | Screen position of the restored window                                                 |
| `WindowWidth` / `WindowHeight`               | int        | 0          | Size of the restored window (0 = first-run default: 80% of screen)                     |
| `WindowState`                                | string     | `"Normal"` | `"Normal"` or `"Maximized"`                                                            |
| `SplitterDistance`                           | int        | 1034       | Pixel position of the vertical splitter                                                |
| `SplitterRatio`                              | double     | 0          | Relative splitter position saved after layout (0 indicates legacy settings)            |
| `SplitterPositionVersion`                    | int        | 0          | Internal one-time migration marker for product-defined splitter defaults               |
| `LeftPanelCollapsed` / `RightPanelCollapsed` | bool       | `false`    | Whether each panel is collapsed                                                        |
| `LeftPanelPath` / `RightPanelPath`           | string     | `"C:\"`    | Active folder path for each panel                                                      |
| `LeftPanelTabs` / `RightPanelTabs`           | string\[\] | `["C:\\"]` | Folder path for every open tab in each panel                                           |
| `MinimizeToTray`                             | bool       | `true`     | Whether closing the window hides to tray                                               |
| `StartWithWindows`                           | bool       | `false`    | Whether MultiExplorer starts when the current user signs in                            |
| `OpenExplorerWhenTabDroppedOutside`          | bool       | `false`    | Whether dropping a tab outside MultiExplorer opens its folder in Windows File Explorer |
| `FileViewer`                                 | string?    | `null`     | `Disabled`, `BuiltIn` or `QuickLook`; null preserves the legacy preference             |
| `QuickLookEnabled`                           | bool       | `false`    | Legacy QuickLook preference, used when FileViewer is not configured                    |
| `ApplicationTheme`                           | string     | `"Light"`  | Selected `Light` or `Dark` application appearance                                      |
| `UseDirect3DRendering`                       | bool       | `false`    | Draw Details rows with DirectX 11                                                      |
| `SmoothScrollingEnabled`                    | bool       | `true`     | Ease mouse-wheel scrolling in supported controls; independent of Windows animations     |
| `UseFastLocalCopy`                           | bool       | `true`     | Fast supported local/network copies without Windows Undo                               |
| `UseFastLocalMove`                           | bool       | `false`    | Fast supported same-drive moves without Windows Undo                                   |
| `BrowseArchivesAsFolders`                    | bool       | `false`    | Browse supported archives in tabs                                                      |
| `ArchiveAppendDateTime`                      | bool       | `true`     | Append date/time to suggested archive names                                            |
| `ShowWindowModifiers`                        | int        | `0x000C`   | Global hotkey modifiers: Win + Shift                                                   |
| `ShowWindowVk`                               | int        | `0x45`     | Global hotkey key: E                                                                   |

### Log file

Warnings and errors appear in the status bar at the bottom of the window and are clickable (opens
the log in your default text editor). The log rolls over at 512 KB by dropping the oldest half.
Debug-level entries are written to the log but not shown in the status bar.

### Folder snapshots

Folder snapshots are shared by the managed Details view, filtering, and item  
counts. A folder has at most one active snapshot scan. When changes arrive during  
a scan, subsequent readers share a queued refresh; scans run sequentially. Readers  
already waiting can finish, and an obsolete result is not retained in the cache.  
Windows Shell can also enumerate folders independently. Separate changes arriving  
after a scan finishes can legitimately require more scans.

Sync folder scanning reuses metadata supplied by directory enumeration, with independent live
validation before applying changes. Browsing and filtering share repeated type and size labels
within each preparation pass and preserve stable display ordering. Binary comparison skips equal
blocks while retaining differing-byte counts and change navigation. See the
[performance review](docs/PERFORMANCE_REVIEW_2026-11-02.md) for measurement conditions.

Version 1.8.119 reads snapshot metadata directly from directory enumeration, reuses unchanged
metadata sort orders and coalesces file-change notifications before posting UI work. Filename
matching avoids per-file predicates, and search counters publish immutable snapshots only when
reporting progress. The [application performance pass](docs/PERFORMANCE_UPDATE_2026-11-10.md)
records controlled Debug measurements and validation limits.

Version 1.8.89 also reduces idle Shell selection queries: input and navigation request an immediate
refresh, with a ten-second local fallback. Input arriving during a query schedules one follow-up;
network folders retain their event-driven policy. Theme application clears shared drawing resources
once and invalidates the root once after traversing its controls. See the
[performance update](docs/PERFORMANCE_UPDATE_2026-11-02.md) for focused checks and a warm local
search measurement.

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

### ReadyToRun and first-launch measurements

Release precompiles the application and supporting runtime assemblies with ReadyToRun.
`Microsoft.Windows.SDK.NET.dll`, the large Windows API projection, is excluded and shipped as a
managed assembly. Methods used from it are JIT-compiled when needed, which can add work on a fresh
process launch.

The earlier packaging comparison reported approximately 33 MB less precompiled code with this
exclusion. That size saving does not establish a cold-start speed improvement or identify the cause
of a first-launch delay. Method compilation, filesystem/runtime caches, Windows binary validation,
package activation and initial Shell navigation are separate factors.

Historical bundled/separate-file trials used warm OS/runtime caches and changed more than this
projection's ReadyToRun setting. They do not isolate this DLL's startup cost. Compare otherwise
equivalent Release builds with and without the exclusion over repeated Windows restarts before
drawing a causal conclusion. Use standard Debug output for functional testing and unique local
temporary folders for test data. Network tests need a disposable share designated for the current
task.

See [the performance index](PERFORMANCE_INDEX.md) for current implementation references and
historical proposals.

---

## Architecture overview

`MultiExplorer.exe` owns the WinForms UI, panes, tabs, settings, tray and operation coordination.
Each tab retains an `ExplorerHost` on a dedicated `BrowserThread` STA. Managed Details/filter views
use asynchronous directory snapshots; the optional preview uses a managed text viewer or a
registered preview-handler local server.

`MultiExplorer.OperationHost.exe` is a shared operation broker with a progress window. It can host
multiple requests. Asynchronous preflight selects bounded fast filesystem workers or an
OLE-initialized Shell STA for fallback.

```mermaid
flowchart LR
    subgraph UI["MultiExplorer.exe"]
        Panels["MainForm and PanelView"]
        Views["Managed views and BrowserThread STAs"]
        Manager["OperationManager"]
        Panels --> Views
        Panels --> Manager
    end
    Files["Operations/v3: request, state, pause and cancel files"]
    subgraph Host["MultiExplorer.OperationHost.exe"]
        Broker["OperationBrokerContext"]
        Runner["FileOperationRunner"]
        Fast["Fast copy, move and delete"]
        Shell["Windows IFileOperation worker STA"]
        Broker --> Runner
        Runner --> Fast
        Runner --> Shell
    end
    Manager -. requests and control .-> Files
    Broker -. reads and publishes .-> Files
```

### File-operation process and IPC flow

1. `OperationManager` atomically writes a uniquely identified request under
   `%LOCALAPPDATA%\MultiExplorer\Operations\v3`.
2. It launches `MultiExplorer.OperationHost.exe --broker --exit-when-idle`. An existing broker can
   accept the work; a redundant launch exits.
3. The broker scans every 125 ms and owns initial acknowledgement. Copy preflight checks all
   source/destination pairs before one existing-file decision. Selected Sync copies share one
   request across subfolders and directions.
4. `FileOperationRunner` selects fast copy, opted-in same-drive moves, eligible fast permanent
   deletion, or Shell fallback on an OLE-initialized STA.
5. Workers publish phase, item/byte progress, errors and process ID in atomic state snapshots.
   `OperationManager` polls every 500 ms.
6. Pause and cancellation use sentinel files and cooperative checkpoints. A blocking OS call can
   take time to return. Progress display is delayed for short successful work; failures become
   visible promptly.
7. Transient request/control files are removed after completion. Retained states support
   reconciliation and are cleaned after the retention period.

The v3 queue keeps destination-aware requests and folder-merge cleanup away from older helpers.
`MULTIEXPLORER_OPERATION_DIR` selects an exact queue for isolated diagnostics; the queue path also
determines the broker mutex name.

### Main components

| Component                        | Source                                                                                | Role                                                                                |
| -------------------------------- | ------------------------------------------------------------------------------------- | ----------------------------------------------------------------------------------- |
| `Program` / `MainForm`           | `Program.cs`, `MainForm.cs`                                                           | Activation, separate Debug/Release instance mutexes, UI lifetime, settings and tray |
| `PanelView`                      | `PanelView.cs`                                                                        | Pane, tabs, command availability, managed views and previews                        |
| `ExplorerHost` / `BrowserThread` | `ExplorerHost.cs`, `BrowserThread.cs`                                                 | Native Shell view and owning STA per tab                                            |
| Managed views                    | `ManagedDetailsListView.cs`, `DirectorySnapshotCache.cs`                              | Responsive rows and shared asynchronous snapshots                                   |
| Sync files                       | `FolderComparisonService.cs`, `FolderCompareDialog.cs`                                | Comparison, optional SHA-256, filters, validation and batch submission              |
| Operation coordination           | `OperationManager.cs`, `OperationContracts.cs`                                        | Requests, durable IPC, cancellation and reconciliation                              |
| Broker                           | `MultiExplorer.OperationHost/OperationBrokerContext.cs`                               | Request collection and shared progress UI                                           |
| Runner                           | `MultiExplorer.OperationHost/FileOperationRunner.cs`                                  | Copy preflight, decisions and engine selection                                      |
| Fast engines                     | `FastFileOperation.cs`, `FastLocalMove.cs`, `FastPermanentDelete.cs` in OperationHost | Eligible filesystem operations                                                      |
| Shell fallback                   | `MultiExplorer.OperationHost/ShellFileOperation.cs`                                   | Windows `IFileOperation` execution                                                  |
| Windows integration              | `PreviewPane.cs`, `StartupManager.cs`, `StartPinService.cs`                           | Preview hosting, startup task and optional package-based Start integration          |

See [the application architecture reference](docs/MultiExplorer-Application-Architecture.md) for
source links and detailed threading, input, IPC and packaging behavior. Exported PDFs and older
Graphviz diagrams are snapshots; maintained Markdown describes the current implementation.

### Persistence and external integrations

| Location or mechanism                        | Purpose                                                                                    |
| -------------------------------------------- | ------------------------------------------------------------------------------------------ |
| `%APPDATA%\MultiExplorer\settings.json`      | Preferences, paths/tabs, search history, archive choices, theme, hotkey and startup        |
| `%LOCALAPPDATA%\MultiExplorer\app.log`       | Rolling diagnostics                                                                        |
| `%LOCALAPPDATA%\MultiExplorer\Operations\v3` | Request/state JSON and pause/cancel markers                                                |
| Windows Shell and Registry                   | Folder views, metadata, context menus, file associations, previews and fallback operations |
| Windows Task Scheduler                       | Optional current-user sign-in launch                                                       |
| Sparse package identity                      | Not registered since 2.0.7; earlier registrations are removed by the installer             |
| QuickLook named pipe                         | Optional local preview requests to a running QuickLook process                             |

## Privacy

MultiExplorer operates entirely offline. It collects no user data, sends no telemetry, and contains
no advertisements. See the [Privacy Policy](privacy.md) for the local files it creates, their
retention, and the optional QuickLook integration.

## Licence

This is free and unencumbered software released into the public domain under the
[Creative Commons CC0 1.0 Universal Public Domain Dedication](https://creativecommons.org/publicdomain/zero/1.0/).
You may copy, modify, distribute, and use this work for any purpose, commercial or non-commercial,
without asking permission.

Bundled third-party components retain their own licences. See
[third-party notices](ThirdPartyNotices.txt) and the
[bundled archive writer's licence](ThirdParty/7-Zip/License.txt).
