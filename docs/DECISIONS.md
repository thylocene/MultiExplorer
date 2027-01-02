# MultiExplorer — Decision Log

## 2027-01-02 - Release View and Picture Mode improvements as 2.0.30

- The user requests an updated version, release notes and MSI after testing the
  Debug View-menu and Picture Mode changes. Advance the shared version, Help
  footer and release notes to 2.0.30.
- Include removal of the duplicate context-menu View submenu, View-mode keyboard
  shortcuts and labels, the requested menu order, persistent non-picture names
  in Picture Mode and centered name text.
- Build Release only and preserve the tested standard Debug output. Retain the
  pinned self-contained runtime, upgrade family, increasing binary file versions,
  existing MultiExplorer signing certificate and its trust configuration.
- Verify the fresh package payload, embedded notes, version metadata and signature
  without installing or repairing. Keep one versioned MSI with its matching
  verified Office-source ZIP.

## 2026-12-16 - Release operation-window and menu improvements as 2.0.19

- The user requests an updated MSI after testing the Debug changes. Advance the
  shared version, Help footer and release notes to 2.0.19, including taskbar
  minimize/restore, the dedicated operations icon, replacement-prompt visibility
  and the filled ellipsis menu button with the dark background #272d36.
- Build Release only and preserve the tested standard Debug output. Retain the
  pinned runtime, upgrade family, increasing binary file versions, existing
  MultiExplorer signing certificate and its current trust configuration.
- Verify the packaged payload, embedded notes, version metadata, signature and
  installer behavior without installing, repairing or removing the application.
  Keep one standard versioned MSI and matching verified Office-source ZIP in the
  distribution directory after the new package passes validation.

## 2026-12-16 - Release dialog behavior and theme fixes as 2.0.18

- The user requests a new version, updated release notes and a new MSI after
  delivery of the Debug dialog and theme fixes. Advance the shared version and
  Help footer to 2.0.18 and describe the final changes in the release notes.
- Include application-relative file-operation window order, modeless archive
  options, dark overflow scrollbars and shared slider rendering. Retain native
  input and accessibility, independent background operations and theme lifetimes.
- Build Release only and preserve the standard Debug binaries. Reuse the pinned
  runtime, upgrade family, increasing binary file versions and existing
  MultiExplorer signing certificate, with its current trust configuration.
- Validate the packaged payload, release metadata, embedded notes, signature and
  installer dialog conditions without installing, repairing or removing the app.
  After validation, keep one standard versioned MSI and its matching verified
  Office-source ZIP in the installer distribution directory.

## 2026-12-16 - Reduce delete preparation waits and smooth transfer graph motion

- Use the Shell navigation callbacks' cached current and pending paths to avoid
  a native query for a view outside the selected deletion targets. Retain live
  verification and completed navigation before deleting a folder open in a tab.
  Do not remove deletion confirmation, permanent-delete planning or Shell policy.
- Keep measured speed and remaining-time averages unchanged. Apply a second time
  filter to displayed graph rates so target changes preserve velocity. Sample
  that same analytic motion at fixed elapsed-time boundaries, independent of
  frame cadence, and retain paused/hidden behavior and bounded whole history.
- Give graph peaks headroom and ease vertical-axis growth, retaining old peaks
  without clipping or abruptly rescaling the whole curve for each new maximum.
- Compare controlled busy-Shell preparation and repeatable bursty graph traces
  before/after, exercise real deletion safeguards and graph rendering in supported
  themes/scales, and provide the standard Debug build before another MSI request.

## 2026-12-15 - Release the tested folder background fix as 2.0.17

- The user confirmed the dark folder canvas is correctly #1e232b and requested
  a new version and MSI with updated release notes and older packages removed.
  Advance the shared version and Help footer to 2.0.17. Include the folder canvas
  fix and the tested viewer, control-theme and folder-presentation ownership work.
- Build Release only, preserving the tested standard Debug binaries. Reuse the
  existing MultiExplorer signing certificate, upgrade family, pinned runtime,
  increasing binary file versions and verified Office-source companion.
- Validate the MSI payload, embedded notes, release metadata, signature and
  installer conditions without installing, repairing or removing the application.
  After successful validation, retain only the standard versioned 2.0.17 MSI and
  its matching Office-source ZIP in the installer distribution directory. Remove
  older generated MSI packages from the workspace, including intermediate copies.

## 2026-12-15 - Release the tested theme improvements as 2.0.16

- The user requests an updated version and MSI after testing the Debug viewer.
  Advance the shared version, Help footer and release notes to 2.0.16. Include
  shared dark-theme fixes, automatic Find Files Summary scrollbars, viewer
  text/code and Markdown themes, explicit log actions and the right-pane menu.
- Build Release only and preserve the tested standard Debug output. Retain the
  pinned runtime, upgrade family, increasing binary file versions, existing
  MultiExplorer signing certificate and verified Office-source companion.
- Validate the packaged payload, release metadata, signature and installer
  conditions without installing, repairing or removing the user's application.
  Keep one standard versioned MSI and its matching source ZIP in the distribution
  directory after successful validation.

## 2026-12-15 - Apply the viewer theme to text and code content

- The user's source-code screenshot confirms that dark window controls with a light
  text canvas do not meet the requested viewer theme. Supersede the initial
  controls-only pass: apply the selected application theme to native text previews,
  renderer backgrounds, source-code syntax, line numbers, scrollbars and generated
  Markdown. Follow the application's preference independently of the Windows theme.
- Theme changes update the open preview without reloading its file or restarting
  the renderer. Preserve authored HTML, rich-text/document and image colors; do not
  invert PDF pages or images to simulate dark mode.

## 2026-12-15 - Start theming the built-in viewer's window controls

- The user reopens viewer theming after the broader application review. Apply the
  selected application theme to the viewer's title bar, header, navigation, action
  buttons, status text and loading overlay. Remove the forced-light button palette.
- Keep the renderer, document/image colors and initial preview content light for
  this first pass while the requested content-theme preference is pending. This
  narrows the earlier always-light exception to preview content rather than chrome.

## 2026-12-15 - Review dark theme through shared controls and complete dialog states

- Theme controls when they are added and when their native handles are created or
  recreated. Apply the shared grid and native text/list scrollbar faces to all
  application-owned surfaces, including operation-host dialogs, without replacing
  native scrolling, dragging, keyboard input or accessibility.
- Use automatic RichTextBox scrollbars for the Find Files Summary message panel.
  Short content has no scrollbars; each axis appears only when its content needs it.
- Share dark rendering for checkbox/radio choices, dropdown rows and arrow buttons,
  numeric spinners, tooltips, progress tracks, and confirmation/error prompts. Keep
  each prompt's choices, default action and cancellation semantics.
- Review normal, disabled, hovered, focused, overflow, resize and live-theme states
  using a dialog catalogue, native geometry/input checks and on-screen pixels.
- The user explicitly reconfirms that the built-in viewer must keep its existing
  always-light appearance for now. Do not recolor its window or authored content.

## 2026-12-15 - Share readable checkbox and dropdown rendering across dialogs

- Apply the same dark checkbox palette through the shared control theme, including
  checked, unchecked, indeterminate, disabled, hovered and pressed states. Retain
  the original WinForms control's input, focus, mnemonics and accessibility.
- Render ordinary combo-box popup rows with paired application background and text
  colors. Cover editable histories, fixed-choice selectors and dynamically created
  Sync Files action editors; preserve custom renderers and closed-field colors.
- Paint the comparison grids' scrollbar intersections with their dark track color,
  matching the existing Sync Files grid treatment. Retain native light/high-contrast
  rendering where applicable and scale popup row heights with fonts and DPI.

## 2026-12-15 - Show explicit log actions and distinguish closing from cancelling settings

- Replace Integration's Diagnostics menu with separate Open application log and
  Clear application log buttons. Log maintenance takes effect immediately and
  retains its asynchronous progress and completion feedback.
- Label the settings dismissal button Close while no pending values differ from
  their initial values, and Cancel while unsaved settings differ. Restoring the
  original values restores Close. Immediate actions, including log maintenance
  and the Windows long-path setting, do not count as unsaved changes.
- Show the application More commands menu only on the right-hand pane. Hide its
  preceding separator on the left while retaining the other pane commands.

## 2026-12-14 - Preserve same-version Repair after installer-only changes

- Updating only PackageCode while reusing an installed ProductCode makes a direct
  MSI launch fail with error 1638 before the wizard can offer Repair. Use fresh
  ProductCode and PackageCode values for installer-only reissues, matching the
  existing ProductCode="*" build convention and transactional same-version Repair.
- Rotate both identities in Configure-ProgressDialog.ps1 whenever its database
  edits are committed, including incremental builds and UI-only reissues.
- Validate against registered installed identities and run FindRelatedProducts in
  a read-only test session to check the actual same-version Repair conditions.
  Do not install, remove or repair the user's installation as a test.
- Keep the version at 2.0.13 and replace the one standard-named MSI in the
  distribution folder. Retain the existing payload and Office-source companion.

## 2026-12-14 - Keep one installer with the standard filename

- The user requires one installer and rejects added filename suffixes. Use
  MultiExplorer-Setup-2.0.13.msi for the corrected package. Do not keep an
  unversioned MSI alias or a second installer with a revision suffix.
- Remove older MSI files and superseded Office-source archives from the installer
  distribution directory. Retain the current matching Office-source archive.
  This supersedes the earlier instructions to retain previous installers.

## 2026-12-14 - Remove the installer time estimate

- The user requests removal of the inaccurate time-remaining message. Remove its
  control and both TimeRemaining and ScriptInProgress subscriptions, including
  the raw 0/1 messages produced by the latter. Retain the
  current phase, file details, native progress bar and immediate launch checkbox.
  This supersedes the earlier decision to display a native time estimate.
- Deliver the installer-only update of 2.0.13 with a new package code using the
  standard filename. Reuse the already verified application cabinet and matching
  Office sources.
- Verify that the application cabinet and installation actions are unchanged,
  exercise the updated progress and launch controls, and sign with the existing
  certificate. Do not rebuild or install the application for this UI-only change.

## 2026-12-14 - Package installer UI fixes as version 2.0.13

- The user explicitly requests the updated installer after reporting the progress
  and late launch-checkbox issues. Advance the shared version to 2.0.13 and keep
  the Help footer and release notes in step with the new MSI.
- Build Release only, preserving the standard Debug output and existing versioned
  installer artifacts. Retain the pinned runtime, upgrade family, monotonic binary
  file versions, existing self-signed certificate and Office-source companion.
- Verify the final MSI's dialog behavior, embedded release notes, signature and
  complete payload using local disposable copies without installing the product.

## 2026-12-14 - Keep installer activity and completion controls visible

- Keep the installation phase subscribed only to ActionText and file details only
  to ActionData. Windows Installer hides ActionData subscribers at each new action;
  combining both events can hide the phase during registration or finalization.
- Show phase descriptions for setup, component registration, cleanup and final
  restart checks, alongside the native Windows Installer time estimate. Explain
  that file checks and final changes can pause the progress bar.
- Include the completion-page bitmap in the control chain before the launch
  checkbox. This prevents the bitmap from painting over the initially visible
  checkbox. Preserve the checked default and launch only after successful install,
  upgrade or repair when Finish is clicked; never launch after removal.
- Validate with linked WiX authoring, native dialog previews and progress messages
  using disposable local MSI copies. Do not run an installation during these checks.

## 2026-12-14 - Package Network appearance and navigation stability as MSI 2.0.12

- Advance the shared product version from 2.0.11 to 2.0.12 for the requested installer.
- Package the current Network appearance changes and virtual-list navigation fix;
  keep release notes and the embedded Help version in sync with the installer.
- Build Release only and preserve the existing standard Debug output for comparison.
- Retain the upgrade family, monotonic binary file versions, pinned runtime and
  existing MultiExplorer self-signed certificate. Validate the packaged payload
  without installing or changing certificate trust, and provide the matching
  Office-source companion alongside the versioned MSI.

## 2026-12-14 - Preserve the prepared built-in viewer between files

- Reuse the healthy private renderer for the first preview after background
  preparation, subsequent files and reopening a closed preview. Restarting it
  on every open discards the preparation and repeats runtime and plug-in startup.
- Continue clearing file content and releasing document snapshots between files.
  Replace a failed or disconnected renderer through the existing recovery path,
  and stop all owned renderers during application shutdown.
- Verify reuse with actual text and image previews, alongside failure recovery,
  linked-document navigation and independent viewer-window cleanup.

## 2026-12-14 - Display common images before the renderer initializes

- Show bounded local JPEG/JFIF, PNG and BMP images directly in the viewer while
  the private renderer starts and creates its first content window. Background
  process preparation alone still leaves a visible delay on the first image.
- Decode outside the UI thread, honor camera orientation, preserve transparency
  and close the source stream before displaying the image. Defer large images,
  remote paths, placeholders and other formats to the isolated renderer.
- Retain the initial image until rendered content is ready, or if the renderer
  fails. Dispose its bitmap on replacement, file changes and viewer closure.
- Keep control initialization in the WinForms designer and fill the responsive
  viewport at all supported DPI scales. Test startup cancellation, handoff and
  bitmap ownership using synthetic fixtures; keep supplied photos out of source.

## 2026-12-14 - Release the tested viewer improvements as 2.0.14

- The user confirmed the faster first image display and requested a new version
  and installer. Advance the shared product version and Help footer to 2.0.14,
  and include immediate local-image display and healthy renderer reuse in the
  release notes.
- Build and package Release only, preserving the standard Debug build used for
  testing. Retain the pinned runtime, existing upgrade family, increasing binary
  file versions and existing MultiExplorer self-signed certificate.
- Validate packaged payload hashes, release metadata and installer dialog rules
  without installing, repairing or changing certificate trust. Keep one standard
  versioned MSI and its matching verified Office-source ZIP in the distribution
  folder after the new package passes validation.

## 2026-12-14 - Extend fast viewer startup across common formats

- Prepare shared window and theme resources in the private renderer before its
  Ready response. The preparation window stays off screen, has no taskbar entry,
  receives no user content and never activates. Defer an unsuccessful optional
  preparation to the normal interactive rendering path.
- Initialize Windows PDF rendering once in the background using an in-memory
  blank page. Render the first page of bounded local PDFs and converted Office
  snapshots concurrently with the full viewer. Keep all navigation, zoom and
  document interactions in the existing full viewer.
- Cancel and join initial page work with its preview request. Discard late page
  images after full content is ready, and release all source handles before the
  initial image is shown. Normalize Windows PDF DIPs to bounded bitmap pixels.
- Extend initial text display to 256 KiB and additional code/text extensions;
  retain encoding checks, line-length limits and isolated handling of remote or
  placeholder files. Verify real first and reopened previews across PDF, Office,
  Markdown, HTML, CSV, ZIP, audio and larger source files using local fixtures.

## 2026-12-14 - Preserve files and UI ownership when reporting failures

- Stop archive creation before writing output when any selected source cannot be
  enumerated. A returned error summary is a failed creation: retain an existing
  destination and remember output preferences only after a successful commit.
- Share one archive notifier between panes. Marshal tray changes to the main
  window, consult its current tray state on completion, and cancel notifications
  during disposal. A notification must not hide a minimized application's icon.
- Recognize a pending rename before classifying a changed row path as a reorder.
  Preserve in-place updates while validating other rows and genuine sort changes.
- Treat every private-renderer log write as best-effort, including startup and
  exception handlers. Diagnostic I/O failures must not stop file previews.
- Show error details in a bound, scrollable grid with responsive Designer layout,
  DPI scaling and RoundedButton actions. Keep headers and actions visible at the
  minimum size and supported scales. Keep rows compact; expose complete messages
  and paths in cell tooltips and the full log.
- Keep regression coverage for behavior, safety and lifecycle. Remove obsolete
  manual diagnostic probes, redundant benchmarks and assertions for removed UI
  details or exact tuning constants; update useful tests when internal helpers
  change instead of dropping their behavioral checks.

## 2026-12-14 - Package reliability and viewer improvements as version 2.0.15

- The user explicitly requests the updated MSI after the Debug fixes and test
  cleanup. Advance the shared version, Help footer and release notes to 2.0.15.
- Include the broader first-page/text viewer improvements and the fixes for archive
  preservation, tray ownership, rename row stability, safe renderer logging and
  error-summary layout.
- Build Release only and preserve the tested standard Debug output. Retain the
  pinned runtime, upgrade family, monotonic binary file versions, existing signing
  certificate and matching verified Office-source companion.
- Validate the fresh MSI payload, version metadata, signature and installer UI
  conditions without installing the product. Keep one standard versioned MSI and
  its source companion in the distribution directory after successful validation.

## 2026-12-15 - Give viewer appearance one lifecycle owner

- Keep the private renderer's text syntax, content-color policy, browser palette
  and generated-Markdown styling in the ViewerAppearance module. It owns the
  content, property and browser subscriptions and detaches them before a preview
  is replaced, retried or closed. Ignore late callbacks from a previous preview.
- Keep file opening, plug-in selection, renderer reuse and link/fragment
  navigation in RendererApplication. Apply live theme changes without reloading
  the file; preserve authored HTML, rich-text, PDF and image colors.
- Verify appearance through real preview/theme changes and format transitions
  in a reused renderer, alongside existing startup, navigation and authored-color
  tests. Deliver the standard Debug build for user testing before any installer.

## 2026-12-15 - Share control theme registration across application and operation dialogs

- ThemeRegistration owns control-tree discovery, one registration per control,
  late-child and native-handle events, and release of its subscriptions on
  disposal. Reparenting a subtree updates its palette owner without stacking
  event handlers. Link the same module into the operation host.
- Keep palette choices in ThemeManager and OperationDialogForm. Preserve their
  distinct grid/selection colors, the viewer's custom theme, native owning-thread
  checks and Shell exclusions. An application-wide pass honors operation-dialog
  palette ownership.
- Register choice, spinner, disabled-control and grid-scrollbar treatments in
  the shared module. Keep their existing painters, native input, accessibility
  and specialized handle cleanup. Verify late controls, reparenting, handle
  recreation and live themes in both hosts before delivering the Debug build.

## 2026-12-15 - Give folder navigation presentation one owner

- FolderNavigationPresentation owns the active request token, displayed/ready/
  completed paths, retained native or Direct3D frame, reveal/input state and
  network loading-cover lifetime for each managed file list. The pane asks it
  whether the list can be shown and when the cover can be released.
- Keep enumeration, watcher/prepared-row caches, selection/rename behavior and
  pane geometry with their existing owners. A refresh of the same folder retains
  usable rows; a retained picture of another folder never exposes its old paths.
- Accept completion only for the current path and request token, including an
  earlier visit to the same path. Release visuals on cancellation, hiding and
  disposal. Preserve both rendering paths and supported DPI behavior.
- Verify rapid navigation, delayed completion, cancellation, resize and loading
  covers with synthetic local fixtures. Network presentation tests may simulate
  path/status changes without contacting a server; a real network integration
  test still requires a disposable share designated by the user for that task.

## 2026-12-16 - Keep operation dialogs above MultiExplorer within normal window order

- File operation progress and Shell prompts must use the normal window band.
  Keep progress above the requesting main window while preserving unrelated
  applications already above it. Do not repeatedly raise progress to the desktop's
  topmost band. Confirmation and conflict prompts remain above progress.
- Include the main HWND and process identity in operation placement data. Use
  relative window order rather than cross-process ownership so Exit, keep running
  continues to work after the main window closes. Ignore stale window identities.
- Open Compress to > Additional options as an owned modeless window. Keep its
  captured source selection, asynchronous creation, cancellation and remembered
  destination behavior. Refresh the destination after successful completion and
  explicitly close and dispose the modeless window on completion or cancellation.
- Deliver the standard Debug build for testing before creating an installer.

## 2026-12-16 - Include overflowing panels and sliders in shared theme coverage

- The Create archive screenshot exposes an unthemed native scrollbar when its
  options panel overflows. Extend the shared native scrollbar treatment to
  AutoScroll containers in both application and operation-host theme paths.
  Preserve native scrolling, hit testing, keyboard access and handle cleanup.
- Apply the shared dark palette to slider channels and thumbs using native custom
  draw. Keep native value changes, dragging, tick marks and accessibility, and
  retain the system renderer in light and high-contrast modes.
- Record explicit control and state coverage in AGENTS.md. All application-owned
  forms and late-created controls follow the shared rules, including checkboxes,
  radio buttons, inputs, dropdowns, numeric spinners, progress and overflow states.
- Verify the busy, compact archive dialog using rendered scrollbar pixels at all
  four supported scales, along with existing choice, disabled, live-theme and
  handle-lifetime checks. Deliver Debug for user testing before any installer.

## 2026-12-16 - Keep minimized file-operation progress accessible on the taskbar

- Show the independent file-operation progress window on the taskbar so its
  Minimize button has a visible restore path. Retain normal window order and
  independence from the main application when operations continue after exit.
- Keep the window minimized while active operations are refreshed, added or
  completed. Hide it when no progress remains and reset its window state so a
  subsequent operation opens normally instead of inheriting minimization.
- Verify native minimize/restore behavior and taskbar window styles alongside
  existing prompt-order and user-position checks. Deliver the standard Debug
  build for testing before another installer is requested.

## 2026-12-16 - Distinguish operation windows and keep replacement choices accessible

- Give the operation host and progress window a dedicated cyan/amber transfer
  icon, with native icon sizes for taskbar and title-bar use. Keep the main
  application's existing icon and the progress taskbar restore path.
- Keep managed replacement/review prompts above the requesting main window as
  well as their progress owner, including delayed or minimized progress. Apply
  the same ordering to native Shell prompts. Preserve normal window order over
  unrelated applications and release polling and event hooks when prompts close.
- Label the right-hand application toolbar menu Menu with a persistent rounded
  accent border, maintaining shared light/dark/high-contrast rendering and DPI
  sizing. Retain the existing menu commands and right-pane-only placement.
- Validate prompt order with a main window on another UI thread, taskbar icon
  identity, and rendered menu borders across both themes and supported scales.
  Deliver Debug for testing before another installer is requested.

## 2026-12-16 - Use a filled ellipsis button for the application menu

- Restore the compact ellipsis and down-chevron label instead of Menu, using a
  solid fill without the accent outline. In dark mode the idle fill uses the
  shared background colour #272d36; light mode uses the pale hover surface.
- Retain shared hover, pressed, disabled and high-contrast rendering, accessible
  naming, the existing commands and DPI sizing. Verify rendered output and
  deliver the standard Debug build for testing.

## 2026-12-16 - Show measured compression progress in Additional options

- Consume the archive writer's existing percentage updates in Create archive.
  Show a determinate progress bar and a separate percentage label while retaining
  the current-file message. Keep preparation and finishing indeterminate when
  those stages do not supply a measured percentage.
- Reset progress between attempts, keep late updates from replacing cancellation
  feedback, and retain coalesced UI-thread updates and shared theme rendering.
  Verify the busy footer at all supported scales in both themes and deliver the
  standard Debug build before any further installer is requested.

## 2026-12-16 - Keep compression accessible and include it in exit choices

- Give Create archive and quick compression progress independent taskbar windows,
  minimize/restore controls, a dedicated archive icon and a window-specific
  application identity. Centre on the requester without native lifetime ownership.
- Track active compression independently of panes. Include it with file operations
  in Stay open, Wait then exit, Cancel then exit and Exit, keep running. Wait and
  cancellation finish only after both kinds of work are idle.
- Keep the UI message loop alive after the main window closes until compression
  finishes or cancellation cleans up. Preserve pending work through pane disposal
  only on the actual main-window exit path; normal pane disposal still cancels.
- Release the main-window instance mutex on closure so a fresh main window can
  open while compression continues. Merge a later archive preference save into
  current settings instead of replacing them with the closed window's snapshot.
- Stop accepting work from the closed main window and close idle options windows
  before the background-only message loop can finish. Preserve active compression.
- Preserve the shared theme, progress reporting, source files and atomic archive
  replacement. Deliver Debug for testing, then review the broader application for
  possible regressions before another installer is requested.

## 2026-12-16 - Make large compressed TAR indexing visible and cancellable

- A supplied 1 GB tar.bz2 expands to about 1.76 GB of TAR data. Listing a
  compressed TAR requires sequential decoding; the old browser showed only
  Reading archive until the entire scan finished.
- Stream BZip2 and xZ through the bundled native decoder for listing and
  extraction. Keep TAR parsing, path/link validation and atomic extraction in
  the existing managed catalogue; validate decoder exit and checksums on a
  complete read, and stop the decoder on cancellation or a partial extraction.
- Show loading percentage, entry count, current path and a themed progress bar.
  Expose Cancel while indexing and coalesce updates on the UI thread. Retain
  managed decoding when the native tool is unavailable. Deliver Debug for testing.
- Explicitly drain entry data on nonseekable TAR streams before advancing. The
  .NET 8 implicit skip can leave a one-byte file unread, shifting the next header
  and making a valid archive look unsupported. Apply the same treatment when
  skipping unselected or existing files during extraction; retain seekable TAR
  metadata-only reads. Cover Gzip, BZip2, xZ and Zstandard and the supplied archive.

## 2026-12-16 - Acquire the main-window mutex by ownership

- A process finishing compression can retain the named mutex object after its
  main window releases ownership. Use a zero-timeout acquisition to decide
  whether a main window already exists; the constructor's created-new result
  describes object lifetime and does not establish ownership of an existing mutex.
- Treat an abandoned mutex as acquired and keep release on the owning UI thread.
  Cover both a new mutex and an existing, unowned object retained by another handle.

## 2026-12-16 - Follow native marquee speed changes in the shared progress bar

- Starting a marquee by changing its speed from zero does not change the WinForms
  Style or Visible properties. Observe PBM_SETMARQUEE in the shared themed control
  so the dark animation starts and stops for calls made through ProgressBar as well.
- Stop timer work during disposal and retain native light/high-contrast rendering.
  Verify timer ticks, changing rendered frames, stop/restart and live theme changes.

- Preserve the native message box Ctrl+C shortcut in the shared dark dialog.
  Copy its caption, message and choices without dismissing the decision. Inject
  clipboard writing in tests so verification never replaces the user's clipboard.

## 2026-12-16 - Theme ZIP extraction launched from the file context menu

- Windows' ZIP Extract All menu item uses the canonical extract verb and launches
  its own unthemed wizard. Intercept that verb for a single ZIP in the pane's shared
  item-menu handler, after the popup closes, and use the application extraction dialog.
- Reuse catalogue validation, password handling, atomic per-file writes, cancellation,
  progress and destination refresh. Keep the source archive unchanged and retain
  explicit replace/skip choices. Leave other Shell verbs and selections to Windows.
- Retain Show extracted files when complete, opening the result in the requesting
  MultiExplorer pane. Keep the option hidden for existing archive-browser commands.
- Verify the canonical route, complete/cancel paths, replacement and completion
  choices, source preservation and destination layout at 100%, 150%, 200% and 250%.

## 2026-12-16 - Package archive and extraction fixes as version 2.0.20

- The user requests an updated MSI after receiving the tested Debug archive and
  extraction fixes. Advance the shared version, Help footer and release notes to
  2.0.20. Include measured compression and archive-reading progress, independent
  archive taskbar windows, exit choices, mutex handover, one-byte TAR handling,
  themed ZIP context-menu extraction and shared animation/message-copy fixes.
- Build Release only and preserve the standard Debug files. Retain the pinned
  runtime, upgrade family, increasing binary file versions, existing signing
  certificate and current trust configuration. Keep the two disclosed broader
  review findings visible as known issues; do not imply the full suite passed.
- Verify the packaged payload, embedded notes, release metadata, signature and
  installer behavior without installing, repairing or removing the application.
  After validation retain the standard versioned MSI and matching verified
  Office-source ZIP in the installer distribution directory.

## 2026-12-16 - Order pane disposal and archive completion explicitly

- Dispose the pane's managed and filtered lists before the pane's native window
  is destroyed. Stop their asynchronous work and let ListView unhook native rows
  while their windows still exist, including when filtering hides the main list.
- Complete the archive progress window on the UI thread before publishing the
  terminal extraction update. Reapply the final browser status in that same UI
  action so a pending progress tick cannot replace the completion message.

## 2026-12-16 - Keep keyboard focus within active filtering

- Plain Up/Down from filter text enters the results, preserving selected items.
  Without a selection, Down starts at the first result and Up at the last.
- Tab and Shift+Tab switch between filter text and results while filtering is
  active. Retain filename-editing Tab navigation and modified application
  shortcuts. Escape clears filtering and restores ordinary pane navigation.
- Results arriving after keyboard entry select a row only if the results still
  have focus. Preserve matching selected paths when publishing an updated query;
  never reclaim focus from the filter text, another control or another pane.
- Keep Contains, its input and the clear button together above the results.
  Use a slightly larger shared font, measure the label height as well as the
  textbox height, and recalculate the strip with the existing DPI lifecycle.

## 2026-12-16 - Package filter and responsiveness fixes as version 2.0.21

- The user requests the updated MSI as quickly as possible after testing Debug.
  Advance the shared version, embedded Help footer and release notes to 2.0.21.
  Include filter keyboard navigation, its larger aligned top strip and square
  shaded clear button, delete-startup and graph improvements, and the verified
  pane-disposal and archive-completion fixes.
- Build Release only with cached packages, retaining the pinned runtime,
  existing signing certificate, upgrade family and increasing binary versions.
  Preserve the tested Debug output. Retain payload, signature and metadata
  validation and the matching verified Office-source companion.
- After validation, keep the standard versioned MSI and its matching Office
  source ZIP in the distribution folder. Do not run an installation or repair.

## 2026-12-17 - Use confirmed SSD storage for small-file copy concurrency

- Query the Windows seek-penalty capability through a read-only local volume
  handle while preparing the existing per-operation path profile. Require a
  successful, complete descriptor reporting no seek penalty before treating a
  volume as SSD storage; device-query or access failures retain conservative limits.
- Use up to four CPU-bounded file workers for same-volume SSD copies with at
  least 128 items averaging at most 512 KiB. Retain existing HDD/unknown-device,
  network, cross-volume, directory-completion and one-large-file limits.
- Keep detection off the UI thread and reuse each volume's capabilities within
  the operation. Preserve metadata, stream handling, replacement protection,
  cancellation, pause/resume and Shell handling for special items.
- Validate policy boundaries and the complete before/after copy pipeline. Use
  only a unique disposable child of the network test directory designated by
  the user for this task; retain diagnostics and staging under local TEMP.

## 2026-12-17 - Limit destination indexing for small recursive folder merges

- Buffer at most 33 source entries when scanning an existing merge destination.
  With at most 32 entries, retain metadata only for selected names and examine
  a bounded destination prefix before considering direct name queries. Larger
  source directories retain the existing bulk destination index and stream the
  remaining source entries through the original scan.
- Direct queries require Windows to confirm that the individual destination
  folder is case-insensitive. Preserve WSL's ordinal matching and continue
  filtered enumeration for case-sensitive or unknown folders. Small destination
  folders finish enumerating without extra per-file metadata requests.
- Preserve complete conflict review, metadata, cancellation, special-item routing
  and the existing live execution checks. Never reuse destination results across
  scans; files arriving since an earlier scan must be reconsidered.
- Validate local and designated-share merges at the lookahead boundaries, empty
  folders, case differences, metadata and new arrivals. Compare full preflight
  plans and timings against the saved pre-change operation helper.

## 2026-12-17 - Reuse the operation broker for sixty idle seconds

- Normal submissions select the broker's 60-second reuse mode. Retain explicit
  immediate-exit and persistent CLI modes for compatibility and diagnostics.
- Publish each durable request before signalling queue-scoped named events.
  Keep a lightweight launcher as handover/crash insurance. A non-owner wakes a
  ready broker; if readiness is withdrawn it allows a bounded mutex handover.
- Withdraw readiness before the final background queue check at idle exit.
  Requests published before withdrawal are checked again; later requests have
  their launcher to acquire ownership. Never replay acknowledged partial work.
- Coalesce notifications on the broker UI thread and repeat an in-flight scan
  when a wake arrives after its snapshot. Poll at 125 ms during work and at
  1 second while idle, retaining periodic discovery if notification is unavailable.
- Active work resets the idle deadline. Preserve independent operations after
  main-window exit, existing pause/cancel, and installer/session shutdown paths.
- Verify queue isolation, publication ordering, in-flight wakes, real idle expiry,
  startup handover and shutdown; repeat the startup benchmark and record idle
  CPU/memory before delivering the standard Debug build.

## 2026-12-17 - Release file-operation performance and theme improvements as 2.0.22

- The user requests a version update and MSI after receiving the Debug changes.
  Advance the shared version, Help footer and release notes to 2.0.22. Include
  sixty-second operation-helper reuse and wake-up signalling, confirmed-SSD
  small-file workers, selective merge scanning, the light toolbar/menu palette,
  theme-selector focus correction and readable CSV/TSV/PSV dark previews.
- Build Release only and preserve the tested standard Debug output. Retain the
  pinned self-contained runtime, upgrade family, increasing binary file versions,
  existing signing certificate and its current trust configuration.
- Verify the fresh MSI payload, embedded notes, metadata, signature, installer
  launch/progress and shutdown/identity rules without installing or repairing.
  Retain one versioned MSI and its matching verified Office-source ZIP after
  validation; keep diagnostics and extraction staging under local TEMP.

## 2026-12-17 - Compare from sync value columns and preserve parent-navigation focus

- Open the existing file comparison on a double-click in Relative path,
  Difference, Left or Right for an eligible file pair. Preserve Action editing,
  header behavior and the existing restrictions for folders and missing files.
- Repeated Backspace presses continue to navigate successive parent folders.
  When loading temporarily hides the focused managed file list, restore only
  its automatic focus transfer when the list is shown again. Keep further
  Backspace presses usable while that navigation is pending.
- Cancel restoration after explicit keyboard/mouse input or a newer focus
  choice; scope it to the same browser host and remove its message filter on
  completion, tab/presentation changes and pane disposal. Preserve filter text,
  inline editing, parent-folder selection and ordinary tab navigation.
- Verify repeated native key messages in both rendering modes, focus changes
  during a held directory load and the actual modal comparison from each value
  column. Deliver the standard Debug build before another MSI request.

## 2026-12-17 - Package sync activation and Backspace fixes as version 2.0.23

- The user requests the MSI after delivery of the tested Debug changes. Advance
  the shared version, Help footer and release notes to 2.0.23. Include comparison
  activation from all four value columns, successive parent navigation and focus
  retention, including pending navigation and later user focus choices.
- Record the separate large-folder selection visibility finding; it reproduces
  against the previously published 2.0.22 assembly and is not fixed in this release.
- Build Release only, preserving the tested standard Debug output. Keep the pinned
  runtime, existing certificate/trust, upgrade family and increasing binary versions.
- Validate the fresh package payload, notes, metadata, signature and installer
  behavior without installing or repairing. Keep one versioned MSI and matching
  verified Office-source ZIP; retain diagnostics and superseded artifacts locally
  under a unique TEMP directory after the new package passes verification.

## 2026-12-18 - Use the shared themed replacement dialogs for move conflicts

- Moves with existing destination names use the existing shared conflict choices
  and per-file review, with move-specific wording. Keep Shell move execution and
  its undo/error handling; apply only the replacement/keep-both policy reviewed
  by the user. Skipped sources remain in place and cancellation before review
  completes must not move any files.
- Preserve the quick path for moves without existing target names with a bounded
  top-level target probe. Keep the optional fast same-volume engine unchanged;
  it already defers conflicts to the Shell preparation path before moving items.
- For reviewed moves within merged folders, use each candidate's destination and
  numbered name. Remove only recorded, ordinary, empty source merge directories,
  deepest first and non-recursively, after successful completion. Retain skipped
  files, new arrivals and folders from failed or cancelled operations.
- Keep both shared dialogs registered with OperationDialogForm, put their layouts
  in Designer files, and retain light/high-contrast handling and live theme changes.
  Verify move choices through the real helper and rendered controls at all four
  supported DPI scales; deliver the standard Debug build before packaging.

## 2026-12-21 - Tie the operation broker's reuse window to the application

- A running MultiExplorer reserves its resident operation host so repeated
  operations reuse one process; the reservation is withdrawn when the owning
  instance exits, ending the sixty-second reuse window at once. The broker still
  exits only when its queue is idle, so an operation left running after exit
  finishes first and the host closes about a second later.
- The durable request is a `broker.release` marker in the operation queue folder,
  read by the broker's background poll and announced through the existing wake
  event. Publishing a request withdraws it, the owning instance withdraws it at
  startup, and an exiting broker removes it, so a stale marker cannot shorten a
  later session's reuse window.
- Windows shutdown keeps its own cancelling path, and the launcher handover for an
  idle-exited or crashed broker is unchanged. Verify that a released idle host
  exits well inside the reuse window, that work outranks a release, and that the
  sixty-second window still applies while the application runs.

## 2026-12-21 - Package the application-scoped broker lifetime as version 2.0.24

- The user requests a new version and MSI after the tested Debug changes. Advance
  the shared version, Help footer and release notes to 2.0.24, covering the
  operation helper closing with the application while keeping the sixty-second
  reuse window during a session and finishing operations continued after exit.
- Build Release only and preserve the tested standard Debug output. Retain the
  pinned self-contained runtime, upgrade family, increasing binary file versions,
  the existing MultiExplorer signing certificate and its trust configuration.
- Verify the fresh package payload, embedded notes, version metadata and signature
  without installing or repairing. Keep one versioned MSI with its matching
  verified Office-source ZIP, and keep diagnostics and staging under local TEMP.

## 2026-12-22 - Guard network navigation state against late Shell reports

- The browser STA records the folder it reports only while the navigation
  generation it captured is still current. Every UI navigation, including a
  network navigation, advances the generation before writing the new path, so
  a late report cannot replace it and leave a share stuck on Checking. Keep the
  write on the STA: the hooks installed after navigation read the new path.
- A theme change while a share is unavailable leaves a pending rebuild. Leaving
  that share for a local folder opens the folder in a new browser with the
  current theme. Creating any new browser clears the pending rebuild.
- A failed availability check before a navigation-pane rebuild counts as no
  response and restores the previous pane state.
- Tests of rendered native colours poll the pixels until they settle, within a
  deadline, instead of capturing after a fixed delay.

## 2026-12-22 - Package network reliability and scrollbar corner theme as 2.0.26

- The user requests a new version and MSI after the tested Debug changes. Advance
  the shared version, Help footer and release notes to 2.0.26, covering the
  network navigation state fixes and the themed file-list scrollbar corner.
- Build Release only and preserve the tested standard Debug output. Retain the
  pinned self-contained runtime, upgrade family, increasing binary file versions,
  the existing MultiExplorer signing certificate and its trust configuration.
- Verify the fresh package payload, embedded notes, version metadata, signature
  and installer launch/progress/identity checks without installing or repairing.
  Keep one versioned MSI with its matching verified Office-source ZIP; retain
  superseded packages and diagnostics under a unique local TEMP folder.

## 2026-12-23 - Subtle button borders and a danger fill for irreversible actions

- RoundedButton outlines use ThemeManager.ButtonBorder, a quieter tone than the
  structural Border colour. Default buttons keep their accent outline.
- Buttons that confirm irreversible actions set RoundedButton.Destructive and paint
  #f07a8c with black text (darker red when pressed, lighter when hovered). The
  permanent-delete confirmation, including network deletes that bypass the Recycle
  Bin, uses it. High-contrast mode keeps system colours.

## 2027-01-01 - One navigation pane shared by both explorers

- ExplorerBrowser no longer shows its own navigation tree in any tab. A single
  standalone NamespaceTreeControl (SharedNavigationTree), on its own STA thread,
  sits inside the left explorer below its bars.
- The tree highlights the active explorer's folder and opens folders there.
  Changing the active explorer or tab only moves the highlight, so nothing
  navigates or is rebuilt. Single left clicks and Enter open folders; arrow keys
  only move the highlight.
- Ctrl+B and either View menu toggle the shared pane; Ctrl+Shift+B is unmapped. Its
  visibility and width (96-DPI units) are saved as SharedNavigationPaneVisible and
  SharedNavigationPaneWidth. The pane hides with a collapsed left explorer.

## 2027-01-01 - Rounded orange outline marks the active explorer

- The active explorer is outlined by a thin (1px at 96 DPI) rounded rectangle in
  #fb923c (ThemeManager.ActivePaneBorder), running from above its tabs to its
  bottom edge. It replaces the blue tab underline, address-bar underline and
  divider strip. High-contrast mode uses the system highlight colour.
- Each explorer keeps a uniform inner margin for the outline and an extra outer
  margin: left and bottom for the left explorer, right and bottom for the right.

## 2027-01-01 - Package the shared navigation pane and active outline as 2.0.27

- The user requests a new version, release notes and MSI after testing the Debug
  changes. Advance the shared version, Help footer and release notes to 2.0.27,
  covering the shared navigation pane, the orange active-pane outline and margins,
  the removed file-view border, subtler button borders and the danger button fill.
- Build Release only and preserve the tested standard Debug output. Retain the
  pinned self-contained runtime, upgrade family, increasing binary file versions,
  the existing MultiExplorer signing certificate and its trust configuration.

## 2027-01-01 - Upgrade the application to .NET 10

- The user approved moving from .NET 8 to .NET 10 as a separate change before
  picture mode. The application, operation host, tests and menu diagnostic now
  target net10.0; SelfContainedRuntimeVersion pins 10.0.16. The ViewerHost stays
  on net462.
- The standard Debug output is now bin\Debug\net10.0-windows10.0.18362.0\ and the
  Release publish path follows the same framework folder; AGENTS.md, README.md,
  Build-Installer.ps1 and the WiX project use the new paths.
- The System.Text.Json, Encodings.Web and Pipelines exclusions were removed: on
  .NET 10 the framework copies are newer, so NuGet prunes those packages.
- Code-only control properties carry DesignerSerializationVisibility.Hidden to
  satisfy the WinForms WFO1000 analyzer.

## 2027-01-01 - End the process without native teardown after PDF previews

- A debugger capture showed the recurring exit crash (access violation in the
  NVIDIA driver, surfacing as exception 0x87a) comes from Windows.Data.Pdf's
  DLL-detach destructor releasing its static Direct3D device after the driver has
  been torn down during ExitProcess.
- After the UI has closed, settings are saved and AppLog is flushed, Program ends
  the process with TerminateProcess when Windows.Data.Pdf.dll is loaded, so no
  DLL-detach destructors run. Processes that never loaded it exit normally.

## 2027-01-01 - Picture mode

- Picture mode (View > Picture mode, and the managed background View menu) shows a
  folder as same-width tiles in a masonry layout: aspect ratio preserved, shortest
  column first, 3-pixel gaps at every display scale. Names appear only in a translucent strip on hover.
  Ctrl+mouse wheel sets the tile width (96-512, 96-DPI units); plain wheel scrolls.
- The choice is remembered per folder (PictureModeFolders, capped at 500) and the
  width is shared (PictureModeTileWidth). Choosing any other view leaves it.
- Tiles and dimensions come from the Windows Shell (IShellItemImageFactory and the
  property store), so any previewable format works. Non-picture items show their
  Shell icon. Thumbnails load on three background workers into a bounded cache.
- The keyboard shortcut list tolerates a missing or damaged Help page: it logs a
  warning and shows no rows instead of failing at startup.

## 2027-01-01 - Package picture mode and the .NET 10 runtime as 2.0.28

- The user requests a new version, release notes and MSI after testing the Debug
  changes. Advance the shared version, Help footer and release notes to 2.0.28,
  covering picture mode and its file commands, folder navigation in the viewer,
  live folder sizes, the exit-crash fix, dark dialog first paint, the Help page
  fallback and the move to the .NET 10.0.16 self-contained runtime.
- Build Release only and preserve the tested standard Debug output. Retain the
  upgrade family, increasing binary file versions, the existing MultiExplorer
  signing certificate and its trust configuration.
