# MultiExplorer — Decision Log

Durable decisions and conventions, newest first. Record choices that future sessions should keep
consistent — not routine edits. Read this before changing versioning, the installer flow, or
address-bar behaviour.

## 2026-11-11 — Package the tested preview and Network fixes as MSI 1.8.127

Package the tested Debug 1.8.127 source as a fresh self-contained Release MSI, including the
Markdown, SVG, preview-lifetime and Network device webpage fixes. Keep the existing upgrade
family, pinned .NET runtime, corresponding Office-source companion and MultiExplorer self-signed
code-signing certificate. Validate the embedded payload against the fresh publish and check
installer completion/launch conditions without installing. Preserve the tested standard Debug
output. An MSI-only request does not require another Debug build or a version increment.

## 2026-11-11 — Render referenced SVG images in both Markdown preview providers

The shipped Markdown plug-in serves referenced local files as application/octet-stream. Raster
formats can be sniffed by the browser; SVG requires its actual image/svg+xml media type. Prepare
local SVG image references as typed data URLs for both QuickLook and the built-in viewer, without
patching an installed QuickLook or changing original Markdown/SVG files. Apply this to Markdown
images and HTML img attributes, including nested linked images, and retain SVG fragment identifiers.

Track referenced SVG content hashes in the bounded preparation cache. Recheck image contents on
reuse so edits with identical length/timestamps, removal and recreation do not retain stale images.
Include image dependency metadata in the cache budget. Keep raster and external image handling.
Verify actual SVG rendering in both provider routes, in addition to the existing PNG checks, and
retest the user's unchanged PREVIEW_TEST.md fixture. Deliver standard Debug 1.8.127 first.

## 2026-11-11 — Complete Markdown navigation and open Network device webpages externally

Prepare every Markdown preview through one complete textarea encoding step, including documents
without file links. Preserve original entities, code examples and literal closing textarea tags.
Resolve HTML anchor/image attributes only in parsed HTML regions; leave comments, raw script/style
text and code untouched. Retain selected-provider callbacks for HTML and Markdown file links.
Reparse escaped file URIs before resolving references so relative heading fragments are not treated
as filename characters. Preserve QuickLook heading destinations in distinct stable prepared paths,
scroll after rendering, and handle same-document links directly in the document.

Bound retained Markdown source/prepared text to eight documents and 8 MiB per cache. Read original
content on every request to detect edits even with unchanged length/timestamp. Reuse parsing and
prepared files while content and snapshot metadata match. Cancel and join initial and link-triggered
preview tasks before disposing their callback server and snapshots.

For Network's View device webpage command, use the selected item's native Shell menu and its
PKEY_Devices_PresentationUrl. Route only its canonical open command to the default HTTP(S) browser;
retain other native verbs, device default actions, selection and the Network location. Also hand
off web URLs requested by embedded-browser navigation. Never change printer/router configuration
or browser certificate handling. F5 must refresh the active managed/native pane and Network.

The user's existing fast-copy/move options are enabled. Retain copy concurrency and the WSL copy
policy as requested. A 2,000-file same-drive experiment removing repeated volume/attribute probes
measured 9.56 seconds before and 9.69 seconds after, with no consistent gain. Restore the original
move implementation. Measure preparation separately from renames and file-copy throughput rather
than increasing concurrency without evidence. Deliver standard Debug 1.8.126 first; no MSI is requested.

## 2026-11-10 — Package preview-link navigation as MSI 1.8.125

The user explicitly requested an updated MSI after the Debug 1.8.125 delivery. Build Release only
and preserve the tested standard Debug output. Package the preview-provider link routing,
built-in Back/Forward history and current documentation using the normal Build-Installer.ps1 flow.
Keep the existing upgrade family, self-contained runtime pin and MultiExplorer signing certificate.

Verify every embedded application file against the fresh Release publish, check installer launch
conditions without installing the application, and verify signature integrity with the existing
self-signed signer. Deliver the complete versioned Office-source companion beside the MSI and
refresh the source-transfer records with both artifacts.

## 2026-11-10 — Follow file links inside the selected preview provider

Clicking a Markdown file link is preview navigation: retain QuickLook for QuickLook previews and
the built-in viewer for built-in previews. Reserve the explicit Open command for the associated
application. Resolve each destination from the original source document and retain the original
file path for the built-in window's title and Open command.

Use generated link actions and a private loopback callback with unguessable registered targets
to route clicks back to the owning provider without patching installed QuickLook or registering
a protocol handler. Bind only loopback, serve no file contents, bound requests, and close the
listener with its owner. Use QuickLook's Invoke command for link navigation rather than Toggle.
Keep fragment links within their document and load linked file types through the normal renderer.

Reuse the built-in window and renderer session, with Back/Forward history committed after a
successful load. Missing targets leave the current preview and history intact. Keep navigation
controls in the Designer layout, use RoundedButton, and verify supported DPI scales. Deliver
standard Debug 1.8.125 for testing before any separately requested installer build.

## 2026-11-10 — Resolve Markdown file links for both preview providers

Both QuickLook and the built-in Markdown renderer use an internal file://quicklook/ URL.
Prepare local temporary Markdown copies with file links and images resolved from the original
document's folder before handing them to either provider. Parse Markdown syntax rather than
replacing text patterns, so code examples, reference links, formatted labels and tables retain
their meaning. Emit resolved file links as inline HTML because Markdown-it rejects file: URLs
in ordinary Markdown link syntax. Preserve fragment-only links and external URLs.
Protect generated HTML through the template's textarea entity decoding before Markdown parsing.
Encode Unicode as numeric entities in BOM-less preview copies: the template restores the characters
before parsing, including code text. This avoids both legacy charset guesses and a retained BOM
breaking the first heading in older QuickLook templates.

Never change the original document or patch an installed QuickLook. Keep preview basenames and
reuse per-source preview paths for QuickLook toggling; refresh content when requested again.
The built-in window's Open command continues to use the original source path. External QuickLook
receives a prepared copy and its own Open command therefore opens that copy. Keep copies for the
preview controller's lifetime and clean them up at disposal. No change to provider selection or
fallback policy. Deliver standard Debug 1.8.124 for testing; do not build an MSI.

## 2026-11-10 — Skip a folder and its entire subtree in Sync files

Choosing Skip for a folder also sets all descendant file/folder rows to Skip, including rows hidden
by the Difference filter. Apply the rule to manual and bulk action changes; a descendant cannot
override a folder that is still skipped. Preserve unrelated choices, sorting and filtering. Match
whole path components with the existing case-insensitive Windows path semantics.

Normalize exclusions again when building and validating the sync plan, and do not validate ignored
descendants. Reject recursive parent actions that would include an excluded subfolder rather than
silently copying or deleting it. Retain the existing review and snapshot guards. Deliver standard
Debug 1.8.123 for testing before any further explicit request for an MSI.

## 2026-11-10 — Package the smaller viewer payload as MSI 1.8.122

The user explicitly requested the MSI after the Debug 1.8.122 delivery. Build Release only and
preserve the tested standard Debug output. Use the clean publish and normal Build-Installer.ps1
pipeline, with the complete versioned Office-source companion beside the MSI. Keep all built-in
preview engines, rendering fonts, QuickLook source, licences and installed source availability.

Validate every packaged application file against the fresh publish and verify the companion's
vendor and entry hashes. Run the installer completion/launch checks without installing the app,
reuse the existing MultiExplorer signing certificate, and record the actual MSI size reduction.
Keep the existing upgrade family and refresh the source-transfer manifest.

## 2026-11-10 — Reduce installer size while retaining all built-in previews

The signed 1.8.121 MSI is 1,069,568,000 bytes. Its three complete LibreOffice source archives occupy
590,169,539 bytes of embedded cabinets and barely compress further. Keep the original archives in
the source tree, but supply them in `MultiExplorer-Office-Sources-<version>.zip` beside the MSI or
on the same offline distribution media, without an additional charge. Keep installed source
availability, original download URLs, licences and provenance. Retain QuickLook's source with the
application. This supersedes installing LibreOffice's source archives with the private runtime.

Build the companion for direct WiX builds as well as Build-Installer.ps1, verify all pinned vendor
hashes and every ZIP entry, and fail packaging if the companion is missing or differs from source.
Exclude x86/ARM64 native plug-in libraries and vendor PDBs from the x64 viewer. Keep all preview
plug-ins, x64 decoders, Office support libraries, rendering fonts, shared locale data and notices.
Apply the same selection to stale helper, application, test and published outputs; reject stale
oversized publishes during installer harvesting. Retain native transactional MSI file handling.
Make the viewer helper output own `office_preview.py` as well as its runtime, so exact output
synchronization preserves the complete Office renderer in application, test and publish folders.

Deliver standard Debug 1.8.122 and verify real Office and native-library previews first. No new MSI
is authorized until the user explicitly requests it after testing. Quote any installer size as an
estimate until that later package is built and measured.

## 2026-11-10 — Package the startup-registration fix as MSI 1.8.121

The user explicitly requested the updated MSI after the Debug 1.8.121 delivery.
Publish and package Release only, preserving the tested standard Debug output.
Include the unchanged-task reuse fix, the existing performance improvements and
the current Help and release notes. Keep startup-task permissions and preferences
unchanged during packaging and validation; do not install or run the new package.

Validate the complete MSI payload against the fresh Release publish, run the
installer launch checks, and reuse the existing MultiExplorer signing certificate.
Keep the installer upgrade family and refresh the source-transfer manifest.

## 2026-11-10 — Reuse an unchanged Windows logon task without write access

The installed 1.8.120 logon task points to the correct executable and current user,
but its permissions grant the interactive user read access and reserve updates for
administrators. Do not force an identical task update at every Release launch. Query
its XML first and reuse it only when its action, current-user principal, immediate
logon trigger and requested settings match. Account names and SIDs may identify the
same current user; Task Scheduler can omit properties whose values equal schema defaults.

Missing or changed registrations still require creation/update, and access failures
remain failures. Do not modify task permissions, request elevation or silently switch
startup mechanisms to mask this warning. Preserve serialized preference changes,
legacy Run-key cleanup and the Debug startup-registration opt-out. Deliver standard
Debug 1.8.121 first; package another MSI only after an explicit request following testing.

## 2026-11-10 — Package the tested performance updates as MSI 1.8.120

The user explicitly requested an updated MSI after running the Debug performance build. Publish
and package Release 1.8.120 directly, preserving the standard Debug output. Include the retained
1.8.119 performance changes and 1.8.120 copy-preparation tuning without altering transfer limits.
Keep the withdrawn optical-recovery feature removed and retain the existing installer upgrade
family, lean English Office runtime, rendering fonts and native file-progress behavior.

Validate every packaged application file against the fresh Release publish and reuse the existing
MultiExplorer self-signed certificate. Record signing and installer checks separately from Debug
timings. Refresh the source-transfer manifest with the MSI and complete installer Release tree.

## 2026-11-10 — Tune copy preparation after measuring the existing transfer engine

Compare small-file, folder-heavy, large-file and mixed copies on disposable local temporary data.
Record preparation, complete application-copy time and a separate explicit flush pass. Verify every
payload, modification time, directory structure and completion count. The 36-run NVMe sweep does
not establish a consistent gain from higher concurrency; retain the current local/network limits.

For Keep both, remember the next suffix per original name and file/folder kind within each
destination's allocation pass. Reservations only grow, so this preserves the lowest free suffix,
existing/planned-name protection, case rules and cancellation. Reset this state on every call.
Keep native fail-if-exists/rename-on-collision protection for races after preparation.

Skip source-path normalization and cached volume lookup when a regular file's destination already
preserves streams. Retain directory stream checks and source checks for destinations without stream
support. Preserve all transfer, replacement, compression, pause/cancel and metadata policies.

Deliver standard Debug 1.8.120 for testing, with copy-specific regressions and measurements against
the saved 1.8.119 helper. No installer is requested. No network throughput claim follows from the
local measurements; network tests need a disposable share designated for the current task.

## 2026-11-10 — Reduce scan, refresh and search overhead across the application

Use enumeration metadata directly for shared directory snapshots, preserving local timestamps,
attributes, lengths, cancellation, nonrecursive scans and the existing watcher/cache lifecycle.
Coalesce managed file-list watcher notifications before posting to the interface thread.

Retain one ungrouped sorted array per prepared directory. Name sorting is independent of the
previous order; metadata sorting can reuse it only when the caller still displays that exact array.
A different previous order must resolve ties again, and grouping must recalculate date-based labels.
Keep cached arrays immutable and preserve inline-rename ordering, selection and viewport behavior.
Keep the existing load scheduling, control dispatch and cancellation/generation checks.

Use allocation-free filename predicate loops. Keep search counters mutable only under their existing
lock, publishing immutable statistics snapshots at the established reporting cadence. Preserve all
results, byte totals, exclusions, pause/cancel behavior, errors and completed/stopped status.

Compare the same workloads against Debug 1.8.118 using local temporary data and report component
timings separately from process startup and disk throughput. Deliver standard Debug 1.8.119 first.
Keep serialized native browser startup, bounded rendering caches, checksum validation and transfer
concurrency. No MSI is requested; the optical-recovery experiment remains removed.

## 2026-11-09 — Withdraw the corrupt-CD recovery experiment completely

The user explicitly asked to undo corrupt-CD recovery as a failed experiment.
Debug 1.8.118 removes both the 1.8.116 feature and the 1.8.117 reopen changes:
the Settings option, persisted setting, request/state fields, isolated reader,
sector/zero-fill copier, timeout policies, report generation and feature tests.
Restore the affected application and copy-host files from the pre-experiment
1.8.115 snapshot, retaining the 1.8.114 startup/compression fixes and 1.8.115
performance improvements. Optical copies use the original Windows Shell path.

Return to the standard v3 operation contract/queue rather than the experimental
v5 queue. Saved recovery flags from either withdrawn experiment are ignored and
are omitted on the next normal settings save; other saved preferences remain.
Leave existing user partial files and recovery reports alone. Mark investigation
documentation as historical and remove recovery instructions from current Help.
Deliver the standard Debug build and do not create an MSI without a new request
after testing. Do not reintroduce recovery unless the user explicitly requests it.
This decision supersedes the optical-recovery entries immediately below.

## 2026-11-09 — Retry transient optical reopen failures within the existing budget

The user's real-disc 1.8.116 log stopped at byte 8,650,752 because reopening the
source timed out after a stalled read. Keep the investigation focused on drive
I/O and the copier; media-player behaviour does not establish which byte ranges
are readable. Debug 1.8.117 gives a recovering drive up to three reopen attempts,
with increasing half-second delays, instead of failing on the first attempt.
Reopen delays and attempts consume the existing 20-second damaged-read budget;
the remaining budget also cancels a stalled reopen, including helper startup.
Exclude pause time and propagate user cancellation. Do not accumulate readers
while an earlier process is still terminating.

Distinguish file-opening timeouts from data-read timeouts in reported failures.
Resume at the unchanged byte offset after a successful reopen. Retain existing
sector-read rules, partial-file reporting and atomic destination protection.
Do not infer that a timed-out range is corrupt or replace untested remainder
with zeros. Keep the setting and operation contract compatible with 1.8.116.
Validate the exact read-timeout/reopen-timeout sequence and real IPC restart,
deadlines, cancellation, pause accounting, bytes and destination preservation.
Provide the standard Debug build for physical-disc testing; no MSI is requested.

## 2026-11-09 — Integrate revised optical recovery in Debug 1.8.116

The user asked for a Debug version after the VOB investigation. Integrate the
revised option into Settings > Performance, disabled by default. Use a new
RecoverCorruptOpticalFilesV2 persisted property so the withdrawn setting cannot
silently opt existing users in. Keep the option independent of ordinary fast
copying and isolate new helper requests in the v5 operation queue.

Use bulk reads for healthy ranges and sector-sized fallback reads around errors,
including bulk timeouts. Retry each failed sector once. Only two media errors
justify zero filling; any unresolved timeout remains incomplete. Preserve all
successfully read bytes and retain an explicitly named partial file if the
20-second damaged-read budget, 64 consecutive bad sectors, or repeated timeouts
prevent finishing. Preserve existing destinations on incomplete recovery. Reports
distinguish completed files, failed sectors, partial files and untested ranges.
Keep pause time outside the damage budget and retain isolated, cancellable drive
I/O. Preserve destination compression when preparing replacements.

Retain the 1.8.115 performance improvements and 1.8.114 startup/compression fixes.
Validate bytes and VLC decoding using the generated VOB, plus stalls, cancellation,
partial-file/report ownership, compression and settings at supported DPI scales.
Physical optical-drive testing remains for the user's other computer. Deliver
the standard Debug output; no new installer was requested for this change.

## 2026-11-09 — Require data preservation and playback checks for optical recovery

The user revisited the withdrawn recovery feature because copied VOBs would not
play in VLC while individual originals played from the disc. The disc is on
another computer. A local synthetic-video investigation confirms that the old
15-second damaged-read limit can commit a correctly sized file containing only
zeros, and that smaller reads can preserve data lost by a timed-out bulk request.
See docs/CD_RECOVERY_VOB_REVIEW_2026-11-09.md for the byte and VLC decode checks.

Any replacement must distinguish bad sectors, timeouts and untested ranges,
preserve successfully read data, and keep deadline-limited recovery explicitly
incomplete rather than promoting an untested zero-filled remainder. Validate
bytes outside fault ranges and actual video decoding; file size or a completed
progress bar does not establish successful recovery. Keep physical-drive timing
and playback validation separate from synthetic fault tests. This investigation
and its prototype do not reintroduce recovery into the released application.

## 2026-11-09 — Package the performance improvements as MSI 1.8.115

The user explicitly requested an updated MSI after the performance review.
Build the Release installer directly, preserving the existing Debug output;
the earlier Debug executable update was blocked by the running application.
Include the performance changes and the 1.8.114 startup/compression fixes while
keeping the withdrawn damaged-CD experiment reverted. Retain the upgrade family,
lean English Office runtime, rendering fonts and native installer file progress.
Validate the embedded application files against the fresh Release publish and
reuse the existing MultiExplorer self-signed signing certificate. Refresh the
source-transfer manifest with the new MSI and complete installer Release output.
Record Release validation separately from the earlier Debug component timings.

## 2026-11-09 — Reduce repeated work in selection, search and metadata sorting

For the deeper performance pass, measure the current Debug build against local,
repeatable component workloads before selecting changes. Scope drive-type reuse
to a single selected-size calculation so later calculations observe remapped
drives; never retain failed probes. Reuse the selected file's current FileInfo
metadata for its attributes and length. Continue skipping network selections and
directory reparse points.

Use vectorized span searches for text/binary detection and line-feed counting,
preserving the existing binary-control threshold and matching semantics. Read
literal content directly into the scan window without a second character buffer.
Normalize regex excerpts directly from spans, as literal hits already do. Keep the search
reader limits, cancellation, encoding fallbacks, hit previews and every stored hit.
Reuse a UTF-8 writer and batch complete newline-delimited JSON hit records in a
64 KiB buffer, flushing the tail and releasing write buffers before handing the
archive to a reader. Preserve delete-on-close ownership and discard cancelled or
rejected searches.

Resolve each row's previous position once when a metadata sort encounters its
first tie; unique-key sorts avoid creating the index. Preserve
case-insensitive path identity, first-occurrence ranks, culture-aware Name/Type
ordering, folder/group placement and the existing fallback for new rows. Keep
the established bounded caches, copy-worker limits and serialized native browser
startup. Use a case-insensitive destination set for fast-copy eligibility instead
of scanning the destination array once per source/destination; preserve its
existing validation and transfer policy. Report component timings with their
runtime and warm-cache limits.

Deliver standard Debug 1.8.115 for testing. Keep the 1.8.114 startup/compression
fixes. The damaged-CD experiment remains reverted. No installer was requested.

## 2026-11-09 — Fix startup tab nulls and preserve replacement compression

Address findings 1 and 2 from the 1.8.112 application review. Accept null persisted
tab lists as empty collections so each pane falls back to its saved folder, and
retain defensive startup checks without resetting unrelated settings. Cover both
panes independently and together through deserialization and the startup handler.

Preserve an existing destination file's NTFS compression state when it differs
from its parent's default. Prepare an empty sibling replacement with the required
compression before CopyFile2 writes data, retaining a handle that denies deletion
and renaming until copying finishes. Allow overwrite only of that owned staging
file; promote it atomically after successful copying. Keep original files intact
on cancellation, callback failure or compression-setting failure. Preserve the
inverse case too: an explicitly uncompressed file inside a compressed folder.
Retain the existing fast-copy/compressed-destination settings and normal path
when destination compression already matches the parent. Validate source
read-only attributes, alternate streams, timestamps and interrupted replacements.

Deliver Debug 1.8.114 so it is distinct from the withdrawn 1.8.113 experiment.
The CD/DVD recovery approach remains reverted. No installer was requested.

## 2026-11-09 — Revert the damaged CD/DVD recovery experiment

The user tested Debug 1.8.113 and requested that its changes be undone. Restore
the pre-change 1.8.112 sources, version, copy engine, settings UI and v3 operation
queue. Remove the optical recovery reader, zero-filling path, reports, related
test additions and feature documentation. Retain the existing compressed-copy
setting and all functionality from before the experiment. Rebuild the standard
Debug output for testing. Do not reintroduce this recovery approach without a
new user request. Files copied during the user's tests and their reports are
user data and are not part of this source rollback.

## 2026-11-06 — Package the fast-copy Performance setting as MSI 1.8.112

The user requested an updated MSI after receiving Debug 1.8.112. Build Release
only and preserve the tested Debug output. Include compressed-destination fast
copying, its persisted Performance-tab switch and current Help/release notes.
Retain the existing upgrade family, lean English Office runtime, rendering
fonts and native installer file progress. Validate every embedded application
file against the fresh publish and sign with the existing MultiExplorer
self-signed certificate. Refresh the source-transfer manifest with the new MSI
and complete installer Release output.

## 2026-11-06 — Make compressed-destination fast copying optional

Add UseFastCopyForCompressedDestinations, enabled by default for new and existing
settings to preserve 1.8.111 behaviour. Expose it in Settings > Performance below
the master fast-copy checkbox. Disable the child control when fast copying is
off without clearing its saved choice. Capture the setting in each new copy
request so saving takes effect without restart and does not change transfers
already running. When off, retain Windows copying for compressed destination
ancestors, merge folders and replacement files; ordinary fast copying remains
available. Preserve the destination's compression in either mode. Update Help
and deliver Debug 1.8.112 before any separately requested MSI.

## 2026-11-06 — Keep fast copying into NTFS-compressed backup folders

The user compared equivalent file sets with Copy-ReleaseSource.ps1 using eight
workers. Their C:\Backups folder uses NTFS compression, which previously rejected
the fast pipeline. Accept compression on destination ancestors, merge folders
and replacement files, while retaining the existing special-source checks and
other destination safeguards. Use CopyFile2 and the destination's normal NTFS
inheritance; do not alter the user's folder-compression settings. Retain staged
replacements, metadata/alternate-stream preservation, pause and cancellation.
Keep the established local/network worker limits until measurements justify a
change. Validate identical payloads in fresh compressed local temporary folders,
rotating Windows, eight-worker PowerShell and fast-copy runs. Report the timing
limits; do not infer a difference in the user's selected file set. Deliver Debug
1.8.111 before any separately requested MSI.

## 2026-11-06 — Package the 7z password-prompt fix as MSI 1.8.110

The user requested an updated MSI after receiving Debug 1.8.110. Build Release
only and preserve the tested Debug output. Include the empty-file 7z encryption
flag correction and current Help/release notes. Retain the existing upgrade
family, lean English Office runtime, rendering fonts and native installer file
progress. Validate every embedded application file against the fresh publish
and sign with the existing MultiExplorer self-signed certificate. Refresh the
source-transfer manifest with the new MSI and complete installer Release tree.

## 2026-11-06 — Ignore the empty-file 7z encryption flag

SharpCompress 0.50.5 reports a 7z file entry without a compression folder as
encrypted, including ordinary empty files created by MultiExplorer. Treat this
flag as requiring a password only for nonempty 7z payloads, both when indexing
the archive and when extracting entries. Keep the library's checked extraction,
CRC validation and missing-password handling; preserve encrypted headers and
password protection for other archive formats. Existing unencrypted archives
must work without recreating them. Cover empty-only and mixed archives across
all six creation methods, selected extraction and genuine encrypted fixtures.
Deliver Debug 1.8.110 before any separately requested MSI.

## 2026-11-06 — Package the viewer and search fixes as MSI 1.8.109

The user requested an updated MSI after receiving Debug 1.8.109. Build Release
only and preserve the tested Debug output. Package Esc-only preview dismissal,
quoted search roots and the shared Office renderer/cache with updated Help and
release notes. Retain the lean English Office runtime, rendering fonts, existing
upgrade family and native installer progress details. Validate the entire
embedded application payload against the fresh publish and sign with the
existing MultiExplorer self-signed certificate. Refresh source-transfer records
with the new MSI and the complete installer Release tree.

## 2026-11-06 — Use Esc dismissal, quoted search roots and shared Office previews

The user explicitly requested Esc as the built-in viewer's only dismissal
shortcut, replacing the previous Space/Esc policy. Space continues to open or
activate a preview from a file list and passes through inside the preview.
Retain explicit Close controls and QuickLook's own behaviour. Keep the host
message filter and helper hook/routed handler consistent.

Parse quoted search roots before splitting semicolon-separated lists. Format
roots with semicolons when supplying the initial folder, adding folders,
normalising a search and storing history; do not add filesystem probes to the
UI-thread parser. Pass MainForm's IOfficeDocumentRenderer into search previews
through constructor injection. Search does not own or dispose that shared
engine; MainForm remains responsible after its viewer shutdown coordinator.

Validate real browser Space entry/Esc dismissal, repeated opening requests,
semicolon-folder searches/history and shared-cache ownership. Deliver Debug
1.8.109 before any separately requested MSI.

## 2026-11-05 — Package the full Open with chooser as MSI 1.8.108

The user requested an updated MSI after receiving Debug 1.8.108. Build Release
only and preserve the tested Debug output. Package original-context Open with
invocation so Choose another app retains Always and Just once, with quiet
cancellation, updated Help and release notes. Keep the lean English Office
runtime, rendering fonts, existing upgrade family and native installer progress
details. Validate the entire embedded application payload against the fresh
publish and sign with the existing MultiExplorer self-signed certificate.
Refresh source-transfer records with the new MSI and complete Release tree.

## 2026-11-05 — Preserve the full Windows chooser, including Always

Supersede the SHOpenWithDialog adapter introduced in Debug 1.8.107. Microsoft
documents that this API can only open a single file on Windows 10 and later;
registration flags are ignored. It omits the user's required Always option.
Invoke the original IContextMenu instance and selected dynamic command offset
for openas. Bypass application overrides and live-selection re-querying for this
command. Keep named app entries and other overrides intact, and treat normal
Shell cancellation HRESULTs as a completed action without retrying.

The original Shell command was visually confirmed to show both Always and
Just once on this Windows installation. Regression checks must verify both
choices and cancellation using a disposable local file, without changing the
user's default associations. Deliver Debug 1.8.108 before any requested MSI.

Reference: [SHOpenWithDialog](https://learn.microsoft.com/en-us/windows/win32/api/shlobj_core/nf-shlobj_core-shopenwithdialog)

## 2026-11-05 — Route the Open with app chooser through its Windows API (superseded)

Handle the Shell's canonical openas command for one captured file with
SHOpenWithDialog and OAIF_EXEC, using the menu owner's HWND and the captured
Unicode path. Inject the native adapter for focused checks. Treat cancellation
as a completed action, and surface other failures without trying another menu.
Exclude openas from live-selection context re-querying so dynamic submenu state
cannot be invalidated. Preserve named application commands on their original
Shell context, plus the existing folder/multi-selection behaviour. Verify the
actual chooser appears and cancel the test without changing file associations.
Deliver Debug 1.8.107 before any later requested MSI.

The interactive check must observe the fully drawn Windows app picker, not its
small interim proxy window. The real PanelView menu displayed and cancelled the
picker with the existing application manifest and preserved the default file
association. No compatibility-manifest change is needed. Keep the wider manual
checks in docs/OPEN_WITH_CHECKS.md alongside the automated routing checks.

## 2026-11-05 — Package the tested viewer fixes as MSI 1.8.106

The user requested an updated MSI after receiving Debug 1.8.106. Build Release
only and preserve that tested Debug output. Include the focus-aware Space
handling, disposal cleanup, resize coalescing, single-pass Office snapshots and
updated Help/release notes. Retain the lean English Office runtime, rendering
fonts, existing upgrade family and native installer file-progress details.
Compare every embedded application file with the fresh publish and sign with
the existing MultiExplorer self-signed certificate. Refresh the transfer list
with the new MSI and the complete installer Release output tree.

## 2026-11-05 — Preserve interactive preview input and reduce duplicate work

Unmodified Space closes the preview surface while buttons and editable controls
retain their normal keyboard input. The renderer hook and routed WPF handler
must use the same focus policy; host controls handle their own Space input.
Give the host preview surface initial focus. Unregister its message filter on
Dispose as well as FormClosed, and never access a disposed or uncreated handle
from that filter. Keep the existing private WPF helper boundary.

Coalesce resize notifications while another viewer command is active, then send
the latest viewport size. Hash the exact Office snapshot bytes during their
copy instead of reading the snapshot again. Preserve the content/path cache key,
source-change detection, cancellation and private temporary snapshots. Deliver
Debug 1.8.106 with focused keyboard, disposal, cache and resizing checks before
any separately requested MSI.

## 2026-11-05 — Package viewer maintenance as MSI 1.8.105

The user requested an updated MSI after receiving Debug 1.8.105. Build Release
only, preserving the tested Debug output. Package the quieter viewer logs,
bounded renderer shutdown, explicit media playback, Settings log maintenance
and updated Help. Retain the lean English Office runtime, all rendering fonts,
live installer file progress and existing upgrade family. Compare the extracted
payload against the fresh publish and sign with the existing MultiExplorer
self-signed certificate. Refresh the source-transfer manifest, including the
complete installer Release tree and the new versioned MSI.

## 2026-11-05 — Quiet viewer lifecycle logs and add log maintenance

Remove routine connected/ready messages and keep benign cancellation/disconnect
details in debugger output instead of app.log. Genuine preview failures remain
warnings. An unhealthy/completed renderer reader must not receive another Close
request. Dispose the writer before its pipe, bound that disposal and process
shutdown, and close the embedding window after transport/process cleanup.

QuickLook's plug-in explicitly starts playback, while WPFMediaKit defaults to
Play on load and Close on unload. Set both behaviours to Manual when the media
content is assigned, before its source is opened, so embedding/layout cannot
automatically restart the graph. Keep plug-in playback controls and cleanup.
The helper's private inspection protocol reports graph opens/position for tests;
offscreen media checks are muted. Vendor plug-in binaries remain unchanged.

Tuck Open/Clear application log into Settings → Integration → Diagnostics.
Queue clear operations with writes on the existing log writer; reopen/truncate
there so buffered older entries cannot reappear. Acknowledge completion or show
the failure in Settings, and continue normal logging. Use the existing rounded
button and responsive Designer layout. Tests use isolated logs and generated MP3
fixtures. Deliver Debug 1.8.105 before the next requested MSI.

## 2026-11-05 — Include installer Release output in source transfers

At the user's request, RELEASE_SOURCE_FILES.txt includes every regular file
under MultiExplorer.Installer\bin\Release and all its subfolders. Preserve this
exception in Copy-ReleaseSource.ps1's -UpdateManifest discovery, including MSI
and symbol files. Other build output remains excluded; bundled dependency bin
folders retain their existing treatment. Keep linked-entry exclusions and copy
destination-folder creation unchanged. Update the transfer count and size when
refreshing the manifest.

## 2026-11-05 — Package the path-copy and mouse-rename fixes as MSI 1.8.104

The user requested an updated MSI after receiving Debug 1.8.104. Build Release
only through Build-Installer.ps1, preserving the tested Debug output. Include
unquoted Copy as path, basename selection for delayed mouse-click rename,
updated Help/release notes and the existing lean English viewer payload.
Retain native installer file-progress details and the existing upgrade family.
Validate extracted files against the fresh publish and sign with the existing
MultiExplorer self-signed certificate. Record package identity and SHA-256.

## 2026-11-05 — Select file basenames for delayed mouse-click rename

Native list-view label editing bypasses BeginInlineRename. After a mouse-started
editor completes its default selection, apply the same basename selection used
by F2. Capture the editor handle and item index so a queued selection cannot
change a replacement editor. Select the full name for directories, dotfiles and
names without a visible extension. Keep explicit rename/continuation handling
unchanged. Verify native and F2 editing with GDI/DirectX and virtual rows.
Include this with the unquoted Copy as path fix in Debug 1.8.104.

## 2026-11-05 — Copy file and folder paths without quotation marks

Intercept the context menu's canonical copyaspath verb before invoking the
Windows handler. Copy the menu's captured selection as plain paths, one per
line, matching the toolbar and Ctrl+Shift+C. Apply this shared menu routing to
files, folders, navigation-tree items and external/filtered selections; preserve
spaces and Unicode. Other Shell commands keep their existing handling.
Deliver Debug 1.8.104 for testing before the next requested MSI.

## 2026-11-05 — Package the updated payload as MSI 1.8.103

The user requested a new MSI after receiving Debug 1.8.103. Build Release only,
with a clean publish through Build-Installer.ps1; keep the tested Debug output.
Include the navigation-startup/Recycle Bin fixes, current Help and release notes,
native installer file-progress display and the lean English Office runtime.
The retained Office source runtime has 5,318 files and all 135 rendering fonts;
omit the 6,242 unused Help/extension/duplicate-font files from the older MSI.

Use the existing MultiExplorer self-signed certificate and pinned self-contained
runtime. Validate extracted application files against the fresh publish, verify
the progress controls and retained runtime resources, and record package identity,
signature status and SHA-256. Use fresh cabinets for the changed payload.

## 2026-11-05 — Avoid input activation during startup and preserve virtual Shell locations

Use IShellView.UIActivate(SVUIA_ACTIVATE_NOFOCUS) when navigation completes.
Call IInputObject.UIActivateIO only for explicit keyboard-focus requests; doing
so inside OnNavigationComplete delayed light-theme startup by approximately two
seconds per pane. Keep serialized browser initialization and theme-before-reveal.
Optional native StartupTiming milestones capture creation, view readiness and
activation without enabling logging for normal launches.

Resolve folder PIDLs to filesystem paths or SIGDN_DESKTOPABSOLUTEPARSING names.
Preserve canonical virtual Shell paths through navigation, tree selection and
tab restoration. Hide/cancel managed filesystem rows for these locations so
Recycle Bin uses its native Shell view. Keep filesystem-only command checks.
Use a single named Recycle Bin breadcrumb rather than passing its namespace
identifier through filesystem path normalization. Verify both themes, native
tree navigation, returning to local folders, startup/tray and keyboard focus.
Deliver Debug 1.8.103 for testing before any requested installer build.

## 2026-11-04 — Reduce Office-runtime file operations during installation

Use Optimize-OfficeRuntime.ps1 to omit LibreOffice's own Help and the bundled
extensions already disabled by office_preview.py's BUNDLED_EXTENSIONS override.
Remove an original Fonts copy only after comparing it with the byte-identical
share/fonts/truetype runtime font. Keep rendering fonts, common font resources,
import/export engines, Unicode and locale data, licences and matching source.

Apply the selection to the source payload and after helper/application/test
builds and publishing, including stale files left by previous outputs. Use a
local ZIP backup for removed source resources. The first reduction removes
6,242 files / 95,538,072 bytes; the Office runtime goes from 11,560 to 5,318 files.
File count is the main target: native MSI handles each installed file separately.
Verify real Office/OpenDocument previews and preserve rendering-font hashes.
Keep Windows Installer's normal transactional file handling. Deliver Debug
1.8.102 for document-rendering checks before the next requested MSI.

## 2026-11-04 — Show current file activity in the native MSI progress page

Configure the linked stock ProgressDlg before signing: add a wrapping file/step
field below the progress bar and subscribe it to ActionData and ActionText.
Author standard action descriptions and filename/directory templates in
Package.wxs. ActionText updates the detail field when the phase changes so the
previous filename does not linger during registration or other non-file work.
Use native MSI dialog units and preserve the existing progress bar, Cancel
behaviour and control-navigation cycle. Configure-ProgressDialog.ps1 is an
idempotent part of the normal installer build and reads the authored messages.

The native progress page was previewed with a long filename/folder without
running installation. This installer-UI-only reissue keeps application version
1.8.101 and its tested payload. Refresh ProductCode and PackageCode; compare the
File and Media tables and SHA-256 of all 12 embedded cabinet streams with the
previous signed MSI before reusing that payload. Re-sign with the existing
MultiExplorer certificate. Normal future releases still use Build-Installer.ps1.

## 2026-11-04 — Package the tested viewer updates as MSI 1.8.101

The user requested an updated MSI after receiving Debug 1.8.101. Package the
shared version without another Debug build. Include renderer recovery/cleanup,
responsive native exit, the 589-extension Help catalogue and English Office
runtime. Reuse the existing CN=MultiExplorer self-signed certificate, preserve
vendor notices/source, and retain the pinned self-contained .NET runtime.

The signed Release MSI passes full extracted-payload hash comparison. The
certificate's untrusted-root result matches MSI 1.8.96; it does not require a
commercial certificate or automatic changes to system trust. Record that
condition explicitly in the release receipt. The offline signature has no
timestamp. Future MSI builds continue through Build-Installer.ps1.

## 2026-11-04 — Bundle an English-only Office interface

Omit non-English LibreOffice interface resources, language registrations,
dictionaries, AutoCorrect/AutoText, translated help/configuration/readmes and
localized new-document templates. Keep all English variants, common resources,
fonts, Unicode and shared locale/number-format data so document contents still
render correctly. Keep original notices and matching source archives.

Use `MultiExplorer.OfficeRenderer/Set-EnglishRuntime.ps1` for the selection. The
shared `EnglishRuntime.targets` reapplies it after builds and publishing, including
test output, because copying a smaller source runtime does not remove files left
by an older build. When replacing the vendor runtime, apply the same selection
to the extracted source payload. Do not require PowerShell 7 for release builds;
the script works with Windows PowerShell 5.1 and always runs without profiles.

The initial selection removes 8,095 files / 832,151,929 bytes from the private
runtime. Retained vendor files are unchanged. Verify actual Word, Excel,
PowerPoint and OpenDocument text/spreadsheet/presentation/drawing previews.
Deliver Debug 1.8.101 for testing; no MSI is requested.

## 2026-11-04 — Count named preview extensions and describe preview fidelity

Keep the built-in viewer's format catalogue in Help and its maintenance snapshot
in `docs/BUILT_IN_VIEWER_FORMATS.json`. Derive it from the bundled renderer's actual
dispatch rules, embedded syntax definitions, independent Office mappings and the
13 common media examples in the pinned upstream format guide. Exclude commented
out formats, the disabled plug-in installer and virtual shell identifiers.

Count named extensions case-insensitively and once across overlapping categories;
extension aliases count individually. List special filenames and compound suffixes
separately. This is a catalogue count, not an upper limit: text, PDF, images and
media can also be recognised by content. Distinguish rendered pages, syntax text,
archive listings, embedded thumbnails and metadata; recognition of an extension
does not guarantee every file variant can render. Re-audit when bundled renderers
or Office mappings change. Debug 1.8.100 documents existing capabilities; no MSI
is requested.

## 2026-11-04 — Separate startup test teardown from checks and bound Shell exit

Stop the startup watchdog before ending its application context on both success
and failure. WinForms context disposal can pump nested messages during native
browser destruction; the timer must not assert startup visibility on a form
already being disposed.

Native Shell destruction may wait synchronously on Windows Explorer's folder
change-notification server. For application exit, hide and detach each native browser host from its
WinForms parent on the owning STA before COM cleanup. Application exit must first
await that detachment and all viewer/Office cleanup, then allow three seconds for
native browser cleanup. If Shell still waits, log the timeout and close the main
window; detached windows and background browser threads end with the process.
Retain full awaited cleanup for ordinary tab disposal and browser recreation.
Suppress user input while detachment is pending; disable the main window only
after detachment, since disabling a busy cross-thread child blocks the UI.
Test actual main-window previews and process exit in separate child processes,
and verify a deliberately stalled detached cleanup without stalling Windows Explorer.
Deliver Debug 1.8.99 for testing; no MSI is requested.

## 2026-11-04 — Reap failed content renderers and await viewer shutdown

Track the content response-reader task and session health. A timed-out request,
lost connection or failed reader invalidates the content process; tear it down
before another preview can reuse it. Preserve healthy workers after ordinary
format errors. Bound shutdown writes/waits and use the same private lifetime-job
mechanism for Office and content renderers.

Make viewer/controller disposal awaitable and idempotent. Register pane and
search controllers with an injected application shutdown coordinator until their
cleanup completes, including search windows already closing. Await them and the
shared Office renderer in the existing exit preparation. Keep the UI dispatcher
alive through an ApplicationContext shutdown barrier if the main form closes
before cleanup finishes. Preserve tray hiding and file-operation exit choices.
Deliver Debug 1.8.98 for testing before any MSI request.

## 2026-11-04 — Recover Office previews without restarting the application

An idle Office worker may retain a lost UNO connection, including after suspend
and resume. Retry a failed engine/protocol conversion once using a fresh private
worker and the same verified document snapshot. Keep the shared gate held, the
existing cache and overall timeout, and never retry cancellation or a missing
renderer installation. Stop only processes owned by the renderer's lifetime job.
After two failures, report the engine failure and allow another Space request.

Only a successfully displayed preview can toggle closed on Space. Clear failed
request identity and ignore zero/stale close notifications. Consume the Office
conversion task before awaiting it so an already-reported failure is not logged
again as an unused cancellation. Preserve page-width zoom and the fixed light
appearance. Verify a killed private engine, a persistent invalid document and a
failed-then-retried viewer. Deliver Debug 1.8.97 first; no MSI was requested.

## 2026-11-03 — Rebuild MSI 1.8.96 with corrected viewer requirements

The user explicitly requested an MSI containing the corrected Help. Keep the
user-tested product version 1.8.96 for this documentation-only rebuild; regenerate
the Release application with the established monotonic binary and identity stamps
so a same-version upgrade replaces its embedded recovery Help as well as loose
installed Help. Build no additional Debug output. Reuse the existing self-signed
certificate, preserve the preceding MSI in a unique local temporary folder, and
validate the fresh payload and embedded/loose Help before delivering the installer.

## 2026-11-03 — Package the user-tested built-in viewer in MSI 1.8.96

The user accepted Debug 1.8.96 and explicitly requested an updated MSI. Publish
Release 1.8.96 with the existing monotonic binary/identity version stamping and
self-signed MultiExplorer certificate. Build no additional Debug configuration.
Include current Help, release notes, notices and all private renderer runtime and
source files. Harvest the BuiltInViewer hierarchy recursively with stable IDs,
retain the existing known-root guard and remove empty viewer directories on uninstall.
Set Private=false on the viewer-host project reference. Its explicit copy targets
own the BuiltInViewer layout; transitive content copying must not also flatten
the helper's runtime, source and plug-in folders into the application's root.
Validate the extracted MSI payload against the fresh publish and check completion
dialog launch conditions without installing the package or changing user settings.

## 2026-11-03 — Reuse the Office engine and open documents at page width

Use one application-owned Office renderer, injected into both panes. Start its
private engine after the initial window presentation when Built-in viewer is
selected, and when that choice is saved in Settings. Reuse the engine through a
local UNO connection and the bundled Python driver, using private standard I/O
for parent/worker requests. Assign the worker to a job before authorizing engine
startup; closing the job stops only this worker and its children on app exit.
Keep Very High profile macro security, load with NEVER_EXECUTE and NO_UPDATE,
read-only/hidden documents, temporary snapshots and no installed Office dependency.

Keep at most eight converted PDFs / 64 MiB in a private temporary session cache.
Fingerprint source path and snapshot contents; edits must invalidate the cache.
Each open preview gets its own disposable PDF copy. Stop active native conversion
on cancellation and clear the cache on application exit. Start conversion in
parallel with viewer startup. Do not use external QuickLook for built-in previews.
Prepare the active pane's content renderer in the background as well. Closing a
preview unloads its document, keyboard hook and child window, while keeping the
private renderer ready until the pane is disposed. Guard close notifications with
the open request ID so an old window cannot close a newer preview. Stop the
renderer when the pane closes or its private parent pipe disconnects.

Office previews open at page width, with the first page scrolled to the top.
Set the pinned PDF control's absolute render factor and rerender at the required
pixel density. Its delayed image-zoom events can snap back to fit-page during
initialization; do not use those events for the initial Office width. Retain
manual zoom, ordinary PDF behavior and tests for the pinned control adapter.
Deliver Debug 1.8.96 for testing; no installer was requested.

## 2026-11-03 — Render Office documents independently and keep the viewer light

Bundle a private LibreOffice 26.2.6.3 x64 runtime for Word, Excel, PowerPoint,
Visio and supported OpenDocument previews. Convert a local snapshot to PDF using
an isolated temporary profile, Very High macro security and cancellable headless
execution. Do not require Microsoft Office, installed Office preview handlers or
a system LibreOffice installation. Keep Open linked to the original document.
Unload the PDF before cleaning its temporary files and cancel conversion on Close.
Include original notices, verified provenance and matching source archives.
Do not install/register the suite, change associations or reuse user suite profiles.
Skip bundled extension initialization and initial setup in each conversion profile;
fix its UI locale to en-US and disable GPU/OpenCL in the child environment.

The built-in viewer is excluded from the application's selected theme. Its canvas
and controls use #fafafa, dark text, a light title bar and light code highlighting,
including PowerShell. Force the renderer's light theme and disable OS-selected
dark highlighting. Fix WebView2's private profile color scheme to Light and the
generated Markdown canvas to #fafafa. Preserve authored document colors. App-theme changes must not
restyle the viewer or change the rest of the application as a side effect.
Deliver Debug 1.8.95 for testing; no installer was requested.

## 2026-11-03 — Keep the built-in preview window owned by MultiExplorer

The built-in choice must open MultiExplorer's own WinForms window, identified as
MultiExplorer — Built-in viewer, with application-owned Open/Close controls.
Embed only renderer content from the separate WPF helper. Do not instantiate
QuickLook.App or QuickLook.ViewerWindow, initialise its native selection bridge,
register its shortcuts, start its tray, or send built-in requests to its pipe.
Load the upstream IViewer implementations directly with separate renderer resources
and per-session local temporary settings/cache, so panes do not contend for config files.
Do not initialise the plug-in installer; preview its packages as archive content.

Parent the helper's content HWND to the WinForms preview panel and update its size
on layout/DPI changes. Scope Space/Esc dismissal to that preview, including focused
browser/media children. Show loading and error feedback in the application window.
Ignore repeated requests while a preview is opening; never fall back to external
QuickLook when built-in rendering fails. Keep external QuickLook as its own radio
choice. Verify the native content parent, owning process, rich rendering and both
native/managed file-list routes. Deliver Debug 1.8.94 before any installer request.

## 2026-11-03 — Bundle the QuickLook renderers for rich file previews

Supersede the limited rendering design below. The user explicitly approved a
separate bundled QuickLook-based WPF renderer process as an exception to the
WinForms-only rule. Keep the main application and settings UI WinForms. The GPL
host uses the actual engine and all 25 renderer projects from pinned commit
8170d955d4a7ac0fabbc86df6bddd8bf79b41c68, with upstream format prerequisites.
Do not substitute plain-text Markdown or low-resolution Windows PDF thumbnails.

Use private current-user IPC and separate per-user state. Bypass QuickLook's
normal entrypoint, tray, updater, public IPC and global selection monitoring.
Only stop the renderer process owned by that session. Space/Esc must dismiss
previews even when a browser/media child owns keyboard focus. Declare per-monitor
DPI awareness for the helper. Include the GPL, corresponding source archives,
host source and build compatibility inputs in the Debug/publish output.

Integration uses QuickLook, Built-in viewer and Disabled radio buttons in that
order. Preserve saved provider values. Detect ARP/MSIX product registration as
well as common executable paths so an installed-but-stopped copy reports not
running even when its uninstall entry has no InstallLocation.

Deliver 1.8.93 in the standard Debug output for user testing. Build no installer
until explicitly requested after testing.

## 2026-11-03 — Select the Space-bar file viewer in Integration

Persist FileViewer as Disabled, BuiltIn or QuickLook. Missing or unrecognised values
retain the legacy QuickLookEnabled preference; explicitly selected providers take
precedence. Keep the legacy Boolean in saved settings for older application versions.
On first startup, prefer an available QuickLook installation, otherwise the built-in
viewer. Preserve existing users' enabled/disabled preferences.

Native Shell Space requests must be posted to the main UI thread; external QuickLook
IPC and all built-in file reads/rendering run asynchronously off that thread. Use the
same provider for managed file lists, Ctrl+Space out of filtering, and search results.
Keep plain Space available to inline rename and filtering text editors.

Use a modeless WinForms viewer with Designer-owned layout, RoundedButton controls,
responsive DPI scaling, Space/Esc dismissal and PDF paging. Preview common images,
bounded plain/source text and PDF pages directly; reuse the existing isolated Shell
preview worker for other formats. Do not execute HTML or scripts while previewing.
Cancel superseded loads and dispose late results. Detach images from their files and
release PDF streams after each render. Bound text to 500,000 characters, encoded images
to 64 MiB/40 megapixels, PDFs to 256 MiB, and PDF rendering to 4,096 pixels per dimension.

QuickLook's linked licence is GPLv3 and its viewer uses WPF. The built-in implementation
uses MultiExplorer's own WinForms code and Windows APIs; no QuickLook source or plug-ins
are incorporated. Retain external QuickLook integration and its acknowledgements.
Deliver 1.8.92 Debug for testing; do not build an MSI until requested after testing.

## 2026-11-02 — Preserve network locations and follow saved targets

Supersede the 1.8.90 deletion-based guard. A missing local Network Shortcuts wrapper is insufficient
evidence that a Shell network location was deleted. Never emit a removal notification or suppress a
namespace item solely because that local metadata cannot be read.

For a direct child of the local Network Shortcuts folder, read `target.lnk` through IPersistFile and
IShellLinkW.GetPath with SLGP_RAWPATH. Do not call Resolve or probe the destination while reading
metadata. Redirect mouse, Enter and native pending navigation to the saved target through normal
bounded network availability checks. Retain Shell handling when no target can be read. This PC
breadcrumb entries use the same mapping, including network locations exposed as Shell folders.

Use DirectorySnapshotCache's shared local watch to observe creation, replacement and removal of
shortcut records. Coalesce refresh work, post nonblocking UPDATEDIR notifications for the local root
and This PC on the browser STA, and cancel/release the subscription on disposal. Refresh once after
browser creation. Do not watch redirected network profile roots. Deliver 1.8.91 Debug for testing;
the latest MSI remains 1.8.88.

## 2026-11-02 — Reject removed network-location shortcuts (superseded in 1.8.91)

Embedded Shell navigation can retain a This PC network location after its local Network Shortcuts
folder has disappeared. Check only direct children of the local Network Shortcuts folder, using
metadata without resolving or probing their network targets. Treat FileNotFound/DirectoryNotFound as
removed; preserve normal Shell handling for existing entries, access errors, virtual locations,
unrelated folders and redirected network profiles.

Reject these stale entries on mouse/Enter activation and return E_ABORT from OnNavigationPending as
a fallback. Cancel delayed navigation retries, retain the current folder, and post a Shell removal
notification plus navigation selection restoration on the owning browser STA. Report a concise
status message. Do not delete saved shortcuts, pins or network destinations. Deliver 1.8.90 Debug
for testing; the latest MSI remains 1.8.88.

## 2026-11-02 — Bound content search and reduce redundant UI work

Use at most two content readers for local Boolean/literal searches, limited by processor
availability, behind the existing bounded 256-candidate queue. Keep regex and any search containing
a network location serial. Retain locked shared statistics, per-file hit ownership, encoding
fallback, regex bounds, pause and cancellation. Add no user setting for the worker count.

Keep immediate coalesced Shell selection requests on input/navigation. Use a ten-second fallback
after the last completed local snapshot; keep network idle polling quiet. Track request generations
so input arriving during an active query schedules one follow-up rather than waiting for fallback.
UI preview/status polling reads cached snapshots and never waits for Shell work.

Clear the shared GDI cache once per managed theme pass, recurse without clearing or invalidating at
each node, then invalidate the root once. Preserve native window ownership checks and Shell
exclusions. Deliver 1.8.89 Debug first; the latest MSI remains 1.8.88 until requested after testing.

## 2026-11-02 — Share readable disabled-control rendering

Use the shared dark disabled-text colour #B0B0B0. Keep it distinct from enabled text, with at least
4.5:1 contrast on the normal application surfaces. Cover disabled labels, links, checkboxes, radio
buttons, group captions, standard/rounded buttons, edit fields, dropdowns and toolbar labels.

Apply DisabledControlTheme from both the main theme pass and OperationDialogForm; link the helper
into the operation host. Managed controls paint their disabled captions; native edit/combo windows
paint their disabled content without changing Enabled, document data or selection values. Preserve
password masks and bound text drawn in unavailable large edit fields. Detach native hooks on handle
destruction/disposal and follow handle recreation. Skip the new rendering in Light and Windows
high-contrast modes. Keep enabled checkbox accents and regular editing behavior.

Remove the Sync-only disabled-checksum subclass now that normal CheckBox controls share the fix.
Deliver 1.8.88 Debug for testing; the latest installer remains 1.8.87 until requested after testing.

## 2026-11-02 — Select address history from the editor with arrow keys

Keep focus in the address editor while unmodified Up/Down selects and scrolls recent paths in the
nonactivating history popup. Treat these arrows as input keys, preview the selected path in the
editor, and retain Enter to navigate and Escape to cancel. First Down selects the newest path; first
Up selects the oldest, and selection stops at either end. Selection alone does not reorder history.
User edits clear the history highlight so Enter uses the edited address.

Reuse an existing history popup when its deferred opening catches up with an early arrow key. Ignore
an old popup's queued close callback after another popup has opened. Keep mouse selection,
filesystem autocomplete and focus-loss cancellation. Deliver 1.8.87 Debug for testing; the latest
MSI remains 1.8.86 until requested after testing.

## 2026-11-02 — Add This PC and current-folder breadcrumb menus

Put a This PC label and chevron at the beginning of the scrolling breadcrumb viewport. Keep the
Recycle Bin pinned and retain the existing width for scrolling long paths. The This PC controls open
the searchable folder picker for the actual filesystem folders/drives in Windows' This PC. Enumerate
Shell metadata on a bounded background STA only when opened; do not probe drive readiness or
enumerate network contents. Virtual devices without filesystem addresses are outside the
application's existing filesystem navigation scope.

Keep This PC out of path parsing, editing, history and archive drop targets. Add a final chevron
after the deepest filesystem segment, including drive roots, using the same asynchronous subfolder
picker as the other chevrons. Retain popup cancellation, delayed navigation, themes, DPI scaling and
breadcrumb scrolling. Deliver 1.8.86 Debug for testing; the latest MSI remains 1.8.85.

## 2026-11-02 — Show a whole-file comparison overview

Use a 20-logical-pixel overview column with a 2-pixel left margin (narrowed in 1.8.85 at the user's
request) to the right of the existing side-by-side comparison, with separate red left-file and green
right-file tracks and an outline of the visible rows. Map aligned comparison rows so
insertions/deletions remain intelligible on both sides. Support clicking, dragging and keyboard
navigation; binary clicks must navigate across pages using global row indexes.

Keep map storage and painting bounded to 2,048 buckets. Accumulate binary change ranges during the
existing comparison rather than rescanning bytes on the UI thread. Build text maps alongside the
background line comparison, and refresh after merge/undo/redo and file switches. Preserve explicit
Save and all existing data-integrity guards. Use theme-aware colours and DPI-scaled painting;
initialize the new control and layout in TextCompareDialog.Designer.cs.

Deliver 1.8.84 Debug for testing. The latest MSI remains 1.8.82 until requested after testing.

## 2026-11-02 — Optimize scans and rows without weakening validation

Sync scans reuse the attributes, length and UTC timestamp carried by directory enumeration. Keep
live ReadSnapshot queries for checksum and pre-operation validation, the existing entry/difference
limits, inaccessible-directory failures and nontraversal of reparse points. Keep all captured
checksums.

Binary comparison skips equal 4 KiB blocks but preserves per-row masks, missing-byte handling and
change-region continuity. Check cancellation even while skipping equal blocks.

Managed row display ordering sorts indexes stably. Preserve culture-aware Name/Type ordering, folder
placement, grouping and previous metadata-sort ties. Avoid the intermediate sort by retaining each
row's original name for the former ordinal fallback, including through inline rename. Share
type/size display strings only within one preparation pass, with at most 256 cached values per kind.
Filtering formats its visible columns directly. Keep existing snapshot/cache invalidation, selection
and rename behavior.

Deliver 1.8.83 Debug for testing. The latest MSI remains 1.8.82 until requested after testing.

## 2026-10-30 — Remove the navigation collapse feature

The user rejected the navigation collapse changes. Remove the custom controls, layout reservations,
native tree-width adjustments and feature-specific tests introduced in 1.8.80 and 1.8.81. Restore
the original navigation implementation and retain View → Show → Navigation pane for each active tab.
Preserve the original left/right whole-pane collapse controls and all earlier review fixes.

This decision supersedes both navigation-collapse decisions below. Deliver 1.8.82 Debug for testing;
the latest MSI remains 1.8.78. Do not reset user settings or unrelated Shell preferences.

## 2026-10-30 — Put navigation collapse on the right edge

The user's placement correction supersedes 1.8.80's outer-left collapse strip. Put the collapse
button to the right of the navigation tree, before the file list. Keep the expand control at the
left edge when the tree is collapsed. Use separate expanded/collapsed containers so the file view
does not reserve an unnecessary outer strip when navigation is open.

The native divider is narrower than the button. Reserve the required width by resizing only the tree
viewport on its owning browser STA, preserving its scrollbar and the file-view bounds. Coalesce at
most one pending request per browser instance and ignore retired browser callbacks. The small
collapse button leaves the native divider available above and below it for resizing. Keep layout and
initialization in PanelView.Designer.cs and retain existing tab/menu behavior.

Deliver 1.8.81 Debug for testing. The latest MSI remains 1.8.78.

## 2026-10-30 — Add independent navigation collapse controls

Give each explorer pane a narrow arrow strip at the navigation area's outer left edge. Keep the
expand arrow available when navigation is collapsed. Reuse the active tab's Navigation pane command
and state, including the existing network checks; do not introduce a global preference or change
another pane or tab. Retain the native navigation scrollbar and resizing divider.

Dock the strip beside the host container, below the outer bars and above bottom status/details, and
reserve its width through docking rather than covering native content. Hide it for filter and
archive views. Scale its width and arrow height with the pane's DPI, use RoundedButton chevrons, and
retain existing Tab traversal with the View menu as the keyboard alternative. Initialize and lay out
the new controls in PanelView.Designer.cs. Dispose its tooltip with the pane.

Deliver 1.8.80 Debug for testing. The latest MSI remains 1.8.78 until a new installer is requested.

## 2026-10-30 — Validate committed merge versions and bound network probes

Text merge Save and Restore retain the destination actually displaced by atomic replacement in a
unique sibling recovery file and validate its hash. A mismatch is a failed save with a clear
conflict message. Attempt atomic recovery without cancellation, retaining every intervening version
if another editor races recovery. Bound recovery attempts and preserve copies for manual recovery if
it cannot finish. Keep recovery files on the destination volume; normal successful commits remove
their redundant sibling copy and retain the usual persistent backup.

Before non-solid indexed extraction touches destinations, validate selected entry names, kinds,
sizes, modified times and link/split flags against the reopened archive. Container size and modified
time alone do not establish catalog identity.

Network availability uses a shared scheduler with at most four outstanding synchronous provider
calls and no additional waiting queue. Coalesce the same path/probe while it remains outstanding;
timeouts and individual waiter cancellation must not release capacity or cancel another waiter.
Server-root Shell containers still bypass filesystem probing.

Theme-mutating STA tests must await cleanup and shared-theme restoration on success and failure
before completing the test. Keep their collection serialized. Deliver these fixes in 1.8.79 Debug;
retain 1.8.78 as the latest installer until a new MSI is requested.

## 2026-10-29 — Use one progress workflow for all archive extraction commands

Extract all, Extract selected and archive drops use the same extraction runner and owned modeless
progress window. Show it before extraction starts, keep cancellation linked to the archive view, and
send destination updates during extraction and after success, cancellation or failure. Normal
commands retain the destination dialog's overwrite choice without a second conflict prompt. Extract
all continues to use the archive root; selected extraction remains relative to the open archive
folder. Reuse the existing password session and checked extraction APIs.

## 2026-10-29 — Preserve replacements and keep browser shutdown asynchronous

Fast-copy replacements use a unique sibling staging file and promote it only after CopyFile2
succeeds and cancellation is checked. Cancellation or failure must preserve the previous destination
and remove the incomplete staging file, including read-only copies. Ordinary new-file copies retain
their existing cancellation cleanup.

Post void Shell commands and use cached selection snapshots on the UI thread. Shut down browsers on
their own STAs without waiting on the UI thread. Defer browser recreation until its predecessor has
finished teardown. Prepare native browsers asynchronously before closing tabs or disposing the main
window: destroying a parent HWND too early can itself wait for a busy native child.

Saved hotkey values are authoritative. Apply Win+Shift+E only when values are absent; do not infer a
migration from an existing combination. This supersedes the previous legacy-default hotkey
migration. Report every TAR file start and let the progress UI coalesce updates. Keep archive
Create/Cancel in a fixed footer and scroll options when the monitor cannot fit the entire dialog.

## 2026-10-29 — Show quick compression in the shared progress window

Quick ZIP, 7z and TAR commands immediately show an owned modeless progress window, reusing the
archive-extraction layout. Show source, destination, current item, elapsed time and Cancel; closing
the window requests cancellation. Continue to allow cancellation from the status bar and cancel when
the pane is disposed. This supersedes the status-bar-only presentation below. Preserve quick
filenames, collision handling and destination preferences.

Read ZIP/7z progress and filenames from the bundled writer's UTF-8 text output, with bounded line
buffering and coalesced UI updates. Keep compressed TAR's binary stdout separate from progress. TAR
percentages represent processed entries, rather than bytes. Show activity while a percentage is
unavailable, including preparation and finalization. Do not present an estimated percentage.

## 2026-10-21 — DirectX accelerates visible row painting

DirectX uses the same folder enumeration, metadata, sort and native list interaction paths as
standard rendering. Do not describe it as accelerating folder loading or changing scrolling
behaviour. Grouping and inline rename still suspend the overlay. Large ungrouped lists without
checkboxes are already virtualized in both modes.

Cache DirectWrite text layouts across repaints, bounded to 2,048 entries with least-recently-used
eviction and disposal. Text, font, alignment, width and row height determine reuse; position and
selection/hover colours do not. Dispose all layouts when the renderer is released. Compute column
positions once per scene rather than repeating native queries for every visible cell.

## 2026-10-21 — Default archive names use the selected items' parent folder

Compress to quick commands and Additional options use the name of the first selected item's parent
folder for the default archive filename. When that parent is a drive or network-share root, retain
the first selected item's name (without its extension for files). The output folder, including the
destination remembered by Additional options, does not determine the filename. Keep format
extensions and collision numbering unchanged.

## 2026-10-20 — Consistent Details row metrics on network shares

Use ManagedDetailsListView for available filesystem network folders as well as local folders,
independently of the folders-first/name-mixing preference. This keeps Compact view and DPI-scaled
row spacing consistent. Preserve native network column/sort import and local column restoration;
load snapshots off the UI thread. Keep the Shell view available until the managed load succeeds,
including after an enumeration failure. Server roots (share containers), unavailable locations and
non-Details views continue to use the Shell. Reapply image-list row metrics on handle creation as
well as font/DPI changes.

## 2026-10-20 — MSI includes the bundled archive writer and licence/source

Version 1.8.23 is the first installer with archive creation. The WiX directory tree and
published-file directory map explicitly include ThirdParty\7-Zip, its DOC folder and x64 folder.
Keep their IDs stable for upgrades, and retain the rejection of unexpected publish directories.
Require all six bundled writer/licence/source/provenance files before packaging; normal
administrative extraction validates every packaged file against the fresh publish by hash.

## 2026-10-20 — Quick compression uses the current folder without a dialog

ZIP File, 7z File and TAR File capture the selection and current pane folder, then run
asynchronously after closing the context menu. They do not create an ArchiveCreateDialog. Use
collision-numbered filenames and never overwrite an existing archive. Search-result and
navigation-tree selections use the first selected item's parent, since they may be outside the
pane's current folder. Show progress in the existing item-count status label; clicking it cancels.
Keep progress visible across item-count updates, cancel when the pane is disposed, and restore the
item-count text when finished.

Only Additional options reads or saves ArchiveLastOutputFolder, and only after successful creation.
The dialog always waits for Create. Quick commands must neither read nor update the preference. This
narrows the destination-memory decision below; preferences are still shared by both panes and across
restarts.

## 2026-10-20 — Archive creation must not require an external installation

The user requested removal of RAR creation because it required an installed RAR/WinRAR writer.
Compress to offers ZIP, 7z and TAR using the bundled writers. Keep RAR/RAR5 browsing and extraction,
which work without an external program. Do not reintroduce an installed-RAR dependency without a new
user request.

## 2026-10-20 — Compression destination memory and compressed TAR browsing

`ArchiveLastOutputFolder` is saved only after successful archive creation. Both panes receive the
same ArchiveCreationPreferences instance backed by the MainForm's settings and save callback.
Additional options reuse the folder across restarts but generate a fresh filename for the current
selection, retaining collision numbering. Missing saved folders are recreated by the creation
service. Cancelled or failed creation leaves the preference unchanged; malformed saved paths fall
back to the selected item's parent.

The existing archive-browsing option now covers all generated formats, including TAR with Gzip,
BZip2, XZ and Zstandard filters and their common aliases. Keep the System.Formats.Tar reader and
path validation; wrap the original file in a streaming decompressor. Do not materialize an expanded
TAR on disk or in memory just to browse it. Retain the compressed file's length/time for change
detection, and drain the decoder after TAR end markers while indexing so compression trailers are
checked. Navigation, selected extraction and opening files use the same read-only archive view. This
supersedes the compressed-TAR limitation in the creation decision below; it does not enable archive
editing.

## 2026-10-20 — Archive creation is separate from read-only archive browsing

`Compress to…` is available on filesystem selections, independently of the archive-browsing setting.
Quick commands use ZIP/Deflate, 7z/LZMA2 or raw TAR and choose a collision-free sibling filename.
Additional options uses a 96-DPI WinForms designer layout, the shared theme and RoundedButton
controls.

Use the bundled, unmodified x64 7-Zip Extra 26.04 `7za.exe` for ZIP/7z writing and BZip2/Gzip/XZ
filters. Windows' built-in tar.exe crashes on Unicode PAX filenames on the tested Windows build,
even outside the sandbox. Do not switch back to that writer without Unicode round-trip coverage. The
existing SharpCompress 0.50.5 7z writer lacks several requested codecs and its XZ provider is
decode-only. Keep the 7-Zip licence, LGPL text and matching source archive in the Debug/publish
payload with the executable; provenance and hashes are recorded in
`ThirdParty\7-Zip\Provenance.txt`.

TAR headers and file access use System.Formats.Tar; its bytes feed the bundled filters or the
existing SharpCompress Zstandard stream. Pass native arguments through
ProcessStartInfo.ArgumentList, with a UTF-8 list and literal-name matching. Deflate 7z uses separate
streams because SharpCompress's solid Deflate reader misaligns consecutive entries. Other 7z codecs
retain normal solid compression. Compression levels run 1–9 (mapped to 1–19 for Zstandard).

Enumerate and compress off the UI thread. Never launch an associated app or depend on a separately
installed 7-Zip. Cancellation kills only the owned writer, closes streams and removes temporary
files. Treat writer warnings as failures to avoid silently omitting unreadable files. Create beside
the target and move into place only on success; explicit source files cannot be replaced by their
output, and the destination/temporary files are excluded from input. This does not enable editing
archives or browsing compressed TAR archives.

## 2026-10-19 — Tray startup must re-assert the Win32 hide after the ShowInTaskbar recreate

**Scope:** `MainForm.StartInSystemTray()`.

A `--startup` launch with a saved `WindowState: Maximized` showed an empty main window that never
loaded the explorer panes. Root cause: the transparent startup show runs with
`ShowInTaskbar = false`; `StartInSystemTray()` then hides the form and toggles
`ShowInTaskbar = true`, which recreates the handle. `Form.RecreateHandleCore()` captures the old
window's `WINDOWPLACEMENT` and replays it on the new window via `SetWindowPlacement`. A hidden
maximized window still reports `showCmd = SW_SHOWMAXIMIZED`, so the restore re-shows the recreated
window even though the form's logical `Visible` state stays false (no `SetVisibleCore`, no
`WM_SHOWWINDOW` — WinForms never learns). Since `Visible` remains false,
`BeginInitialPresentation()` never runs and the window stays empty on screen. Managed `Hide()`
cannot repair this: `Control.SetVisibleCore` skips the `ShowWindow` call when the managed state
already matches.

- Durable decision: after a handle recreation that runs while the form is logically hidden,
  re-assert the hidden state explicitly
  (`if (!Visible && IsWindowVisible(Handle)) ShowWindow(Handle, SW_HIDE)`). The other
  `ShowInTaskbar = true` toggles (`BeginInitialPresentation`, `ShowMainWindow`) recreate while the
  form is visible, where the placement restore is harmless — do not add the guard there.

## 2026-10-19 — Identity package registration is always a clean re-registration

**Scope:** `MultiExplorer.Identity\Manage-IdentityPackage.ps1` (Install action).

Windows revalidates a sparse package's `-ExternalLocation` folder and flags the registration
`Modified` / `NeedsRemediation` whenever the installed binaries change. Any launch that resolves
through the package identity (Start menu entry, pinned tile, search) then shows the "You'll need to
go to advanced options and select Repair" dialog. The old script made that state permanent on
repaired or upgraded machines: `Add-AppxPackage` refuses to reinstall a registered package of the
same identity version (0x80073CFB), the MSI custom action is `Return="ignore"`, and the stale
registration survived while `InstallFiles` re-copied the binaries — so the repair Windows recommends
could never clear itself.

Durable rules for the Install action:

- Remove any existing `MultiExplorer.Identity` registration first (tolerating removal failures with
  a warning), wait for AppX to settle, then add. This clears `Modified` / `NeedsRemediation` on
  install, upgrade and repair.
- Retry transient AppX deployment failures (up to 3 attempts) and verify the final `Status` is `Ok`;
  report an unhealthy status as an error.
- Registration stays optional: the MSI custom action keeps `Return="ignore"`, and missing AppX
  cmdlets or unsupported Windows builds exit 0 with a warning.
- `Package.wxs` scheduling is unchanged: register after `InstallFiles` on any non-uninstall run;
  remove only on a real uninstall (`NOT UPGRADINGPRODUCTCODE`).
- Manual binary updates that bypass the MSI (copying a publish folder over the install directory)
  still require re-running the script once afterwards; the MSI cannot intercept that workflow.

## 2026-10-19 — TAR browsing and extraction

The archive-folder option also opens uncompressed `.tar` files through the same read-only browser
and extraction workflow. TAR root entries (`.` or `./`) are omitted; leading `./` prefixes are
removed before applying the existing Windows path and link checks. Use `System.Formats.Tar` for TAR:
SharpCompress 0.50.5 can misread GNU access/change timestamps as a filename prefix. Extract entries
by their validated paths through the existing temporary-file and overwrite checks. This adds no
archive creation or compressed-TAR support.

## 2026-10-19 — Dark menu bitmap ownership and row measurement

When converting a normal Shell menu row to owner drawing, retain its real icon bitmap in the
renderer but clear `hbmpItem` on the HMENU entry. Windows otherwise uses the bitmap height instead
of sending `WM_MEASUREITEM`, producing mixed row heights even when the renderer reports a consistent
size. The bitmap's original owner retains responsibility for its lifetime. Keep command IDs, item
data, extension-owned drawing and callback/stock bitmap handles intact. Verify layout using
`TrackPopupMenuEx` and `GetMenuItemRect`, not just direct measurement calls. Use the native menu
height at the target DPI, with a 20-logical-pixel icon minimum, rather than adding touch-sized
vertical padding in dark mode. Center extension bitmaps using their actual height. Compare displayed
dark and light menus when changing spacing so consistent rows do not make the menu too tall.

## 2026-10-19 — Archive passwords are scoped to the open archive view

Prompt for passwords only when encrypted headers or file contents require them. Keep credentials in
the archive view's in-memory session, never in settings, logs or tab persistence. Closing the view
clears the session; moving the tab between panes preserves it. Cancel during initial header loading
restores the containing folder. Cancel during extraction keeps completed files.

Use checked extraction to unique temporary files before replacing destinations. Wrong-password
retries retain completed/skipped results rather than rewriting files or counting them twice. Reopen
using the detected archive format: automatic format detection may conceal an AES ZIP password error
as an unknown format.

## 2026-10-19 — Present prepared local rows before Shell startup completes

Local managed Details rows may appear before the native ExplorerBrowser is ready. While native
startup is pending, reserve navigation and command-band space using each pane's last measured
file-view insets (stored in 96-DPI units, with defaults for older settings). Use actual native
bounds as soon as they exist. Constrain both the early rows and the loading overlay to the file area
so neither hides a ready tree. Native frame/view creation posts a layout update independently of
navigation completion. Keep browser startup serialized and keep tab changes and folder/archive
activation gated or queued until that pane's native startup finishes. A visible file list is
distinct from `InitialBrowserReady`; do not use it to launch the other native browser or drain
pending navigation. Network availability and native view-mode restoration still control network and
non-Details views. Record first-list presentation separately from full browser readiness in startup
diagnostics.

In dark mode, keep the native browser container hidden until its children have received their theme
on their owning STA and the UI has positioned the themed Explorer command band. Reveal
asynchronously without activating the pane. The managed command band uses the reserved startup
bounds before native layout is ready, preventing the legacy Shell band's light canvas from flashing
through.

Use GDI for the initial rows and defer Direct3D surface creation until the pane's native startup
completes. Preserve the requested DirectX setting and activate it automatically afterwards;
device/swap-chain startup must not delay first rows.

Managed row icons are cached by file type. Use `SHGFI_USEFILEATTRIBUTES` for these lookups, avoiding
first-file content reads and per-file icon handlers on the UI thread during cold startup.

## 2026-10-19 — Prepare both file lists during serialized Shell startup

After the first window paint, prepare both panes' saved tabs, directory snapshots and managed rows.
Keep native ExplorerBrowser initialization serialized: the second browser starts only after the
first reports native navigation completion, to protect the shared Shell navigation-tree image lists.
Tree expansion/selection is background restoration, not a prerequisite for displaying a ready file
list. Polling and the initial-loading timeout must respect a deferred native browser; keep
navigation disabled and queued activation intact until it is launched.

## 2026-10-19 — Optional, read-only archive browsing

`BrowseArchivesAsFolders` defaults to false. When enabled, ZIP, 7z and RAR activation uses an
archive view in the current pane/tab, independently of native or DirectX filesystem rendering.
Archive entries are not real filesystem paths: file mutation, clipboard transfer and sync commands
must not reach the underlying Shell folder while an archive view is active. Extraction is explicit,
preserves folder structure and skips existing files unless replacement is selected. Validate archive
names and reject links and conflicting Windows paths; refuse extraction through existing descendant
reparse points. Cancel leaves completed files and removes the current partial output. The source
archive stays unchanged.

The address bar shows the archive path followed by archive folder segments and routes those segments
within the archive view. Each tab owns its archive session; startup tab persistence continues to
store the containing filesystem folder. Opening an archive file extracts a temporary copy for the
associated application; users must explicitly extract files they intend to keep or edit. ZIP, 7z,
RAR and RAR5 use SharpCompress 0.50.5. Solid archives are decoded sequentially to avoid repeatedly
decompressing the same block. Password-protected, multi-part and link entries are unsupported. Ship
ThirdPartyNotices.txt with the dependency.

## 2026-10-19 — Pin every self-contained desktop framework reference

Self-contained application builds explicitly reference and pin the shared
`Microsoft.WindowsDesktop.App` runtime, as well as the existing WindowsForms, WPF and NETCore
references, to `SelfContainedRuntimeVersion`. Pinning only the desktop profiles still let the newer
SDK select the shared WindowsDesktop 8.0.32 runtime pack while the application and operation host
were configured for 8.0.31. The installer payload validator caught this mismatch. Keep the shared
desktop runtime pinned and retain the payload validation when servicing the runtime. Avoid a global
`RuntimeFrameworkVersion` in the main project: it also overrides the separately versioned Windows
SDK projection pack.

## 2026-10-19 — DirectX rendering during inline rename

The row overlay must follow the native list-view label editor's lifecycle. Delayed click-to-rename
does not call `BeginInlineRename`, so the shared `OnBeforeLabelEdit` override suspends rendering and
tracks the edited row. Resume only after the editor closes; a rejected edit has no end notification
and must release any programmatic suspension itself. Keep a native editor check in
`SynchronizeDirect3DSurface` so a repaint cannot cover a live editor.

## 2026-10-18 — UI-thread marshaling for list binds (DirectX crash follow-up)

**Scope:** `ManagedDetailsListView` async paths; applies to any future async code that touches
WinForms control state.

Two defects were fixed together after the DirectX feature shipped:

- **`LvmGetCountPerPage` was `0x1008`, which is `LVM_DELETEITEM`** — every per-frame rows-per-page
  query deleted a row. Now `0x1028` (`LVM_GETCOUNTPERPAGE`). Check `NativeMethods` constants against
  the winuser/commctrl headers before trusting them.
- **Bind continuations ran on thread-pool threads.** The ambient WinForms `SynchronizationContext`
  is only installed while WinForms owns the thread's message loop and is uninstalled when a loop
  exits (tests pump with `Application.DoEvents`), so `await sortTask` / `await Task.Run(...)`
  resumed inline on the pool. Binding the ListView from there races the UI thread's message
  processing: corrupted managed/native row counts, NREs inside `Items.Clear()`/`WM_DESTROY`, phantom
  `BeginUpdate` windows.

**Rule:** never trust the ambient `SynchronizationContext` in this control. `LoadDirectoryAsync` and
`BindWhenSortedAsync` funnel every control-state step through `RunOnUiThreadAsync(Action)`, which
runs the action synchronously when already on the UI thread and otherwise **posts the action
itself** via `BeginInvoke`. Do not "hop" by awaiting a `TaskCompletionSource` completed on the UI
thread — the runtime may re-dispatch that continuation to the pool (inlining is rejected when a
non-default sync context is current), which quietly defeats the hop. Contract: all control access
belongs inside the action; after `await RunOnUiThreadAsync(...)` only state-machine completion is
allowed, on any thread.

- The `WndProc` catch (logs message id + `ProbeListState()` full state, then rethrows) is permanent
  diagnostics, not a workaround.
- Verified by `Direct3DStressReproTests.Direct3D_FocusChurnAfterRepopulateDoesNotThrow` with zero
  app-log entries for the run.

## 2026-10-18 — Recycle Bin in the address bar

**Scope:** Path-bar button + dropdown only. MultiExplorer panes do not browse the Recycle Bin,
because the panes use `ExplorerHost.NavigateTo`, which requires `Directory.Exists` and therefore
cannot open shell-namespace paths.

- **Button:** a leading trash-can glyph in `PathBar` using Segoe Fluent Icons / Segoe MDL2 Assets
  `0xE74D`, not a shell stock icon, for DPI crispness and theme consistency. Tooltip "Recycle Bin".
- **Menu items:** `Open Recycle Bin`, `Restore all items`, `Empty Recycle Bin`.
- **Open:** launch a separate Explorer window via `explorer.exe /n,` with the Recycle Bin namespace
  path `::{645FF040-5081-101B-9F08-00AA002F954E}` (equivalently `shell:RecycleBinFolder`). Verified
  window title: "Recycle Bin - File Explorer".
- **Empty:** `SHEmptyRecycleBin(owner, null, 0)` so Windows shows its own confirmation and progress
  UI. A cancelled prompt returns `S_FALSE` (1) and is treated as completed, not a failure.
- **Restore all:** get the Recycle Bin namespace folder's `IContextMenu` and invoke the canonical
  shell verb `undelete` by ordinal through `ShellContextMenu.TryHandleCanonicalShellCommand`.
  Rejected `Shell.Application` `InvokeVerb("ESTORE")` / `"Restore"` — it does **not** restore items.
- **Enablement:** query `SHQueryRecycleBin` every time the menu opens; disable "Restore all items"
  and "Empty Recycle Bin" while the Bin is empty.
- **Flow:** `PathBar.RecycleBinActionRequested` → `PanelView.RecycleBinActionRequested` →
  `MainForm.OnRecycleBinActionRequested`, matching the existing `HistoryRequested` pattern.
  Restore-all refreshes both panes on success; empty needs no refresh.
- **Canonical verbs confirmed on this machine:** Recycle Bin root → `empty`; Recycle Bin item →
  `undelete` (display label "R&estore"). `GCS_VERBW` is required for localized-safe verb lookup.
- **Files:** `RecycleBinAction.cs`, `RecycleBinService.cs`, `PathBar.cs`, `PanelView.cs`,
  `MainForm.cs`, `NativeMethods.cs`.

## 2026-10-18 — Versioning and release process

- `Directory.Build.props` `<Version>` is the single source of truth. It drives the About dialog
  (read at runtime from the assembly version), the MSI `ProductVersion`, and the identity-package
  versions. Do not hardcode the version anywhere else.
- When bumping the version, also update:
  - `release_notes.txt` — add a new top section with the version, release date, and Highlights.
  - `MultiExplorer.Help.html` — the footer `MultiExplorer <version> Help · Updated <date>` (also
    embedded into the exe as offline Help).
  - `BUILD_SUMMARY.txt` — informational version and date stamps.
- `PERFORMANCE_*.md` / `PERFORMANCE_REPORT.txt` state "1.8.18+", meaning "1.8.18 and later"; they do
  not need bumping.
- Generated copies under `obj/` and `bin/` refresh themselves during builds.

**Release flow:** bump the version → build Debug (for testing) → when the user explicitly asks for
an installer, run `Build-Installer.ps1` (Release publish + WiX 4 MSI + payload validation + signing
with the existing self-signed `CN=MultiExplorer` certificate). The versioned MSI lands in
`MultiExplorer.Installer\bin\Release\en-US\` as `MultiExplorer-Setup-<version>.msi`.

## 2026-10-18 — Working preferences reaffirmed

- After adding functionality, always produce the standard Debug build first so the user can test it,
  at `C:\Projects\MultiExplorer\bin\Debug\net8.0-windows10.0.18362.0\`.
- Do not build an installer package unless the user explicitly requests one.

## 2026-10-18 - Optional DirectX row rendering

- New settings checkbox "Use DirectX rendering for the file list (GPU-accelerated rows)"
  (`AppSettings.UseDirect3DRendering`, default off). Plumb: `AppSettings` -> `SettingsDialogState`
  -> `SettingsForm` (Appearance group) -> `MainForm.ShowSettingsAsync` + ctor startup propagation ->
  `PanelView.SetDirect3DRendering` -> `ManagedDetailsListView.SetDirect3DRendering`.
- Implementation: a transparent, non-activating WS_CHILD overlay hosted inside
  `ManagedDetailsListView` owns a D3D11 flip-model swap chain (`SwapEffect.FlipSequential`,
  `B8G8R8A8_UNorm`, `AlphaMode.Ignore` - the combination DXGI accepts for a Win32 HWND; the Direct2D
  surface render target must declare the same format and alpha mode) plus a Direct2D/DirectWrite
  painter. The overlay covers only the rows area (header and scroll bars stay GDI), reports
  `WM_NCHITTEST` as `HTTRANSPARENT`, and repaints from the list-view's `WM_PAINT`, so input,
  selection, and context menus are unchanged.
- The renderer core (device, DXGI/D2D/DWrite factories) is created off-thread via `Task.Run`; the
  swap chain attaches on the UI thread (`Invoke` fallback when no ambient WinForms synchronization
  context is captured).
- GDI owner-draw (`OnDrawItem`/`OnDrawSubItem`) returns early while the surface is active. The
  overlay is suspended during inline rename and while grouping is active, and any failure (no
  device, device loss, attach failure) tears it down so the GDI path resumes seamlessly. Icon
  bitmaps are cached per `_rowHeightImageList` generation (`_iconCacheGeneration`, bumped in
  `TryAddRowIcon`/`UpdateRowHeight`).
- First NuGet dependencies of the project: `Vortice.Direct3D11` 3.8.3 + `Vortice.Direct2D1` 3.8.3
  (`AllowUnsafeBlocks` was already enabled).
- Tests: `Direct3DRenderingTests` (toggle lifecycle on/off/re-on + settings default) and the
  settings checkbox round-trip in `SettingsFormTests`.

## 2026-10-18 - Runtime payload consistency guard (1.8.20 regression fix)

- Root cause of the 1.8.20 permanent-delete regression ("operation host did not acknowledge the
  request before the startup timeout"): SharpGen.Runtime 2.4.2-beta (a transitive Vortice dependency
  for the DirectX renderer) declares System.Text.Json 9.0.1. In a self-contained publish, NuGet wins
  over the runtime pack whenever its version is higher, so the .NET 9 System.Text.Json.dll (plus
  System.Text.Encodings.Web.dll; System.IO.Pipelines followed the same path) overwrote the pinned
  8.0.31 runtime pack copies in the publish output. The operation host shares the install folder,
  loaded the .NET 9 assemblies on .NET 8, and failed silently on every request path. Neither Vortice
  nor SharpGen references System.Text.Json at all.
- Durable decisions:
  - `MultiExplorer.csproj` pins `System.Text.Json`, `System.Text.Encodings.Web`, and
    `System.IO.Pipelines` 9.0.1 with `ExcludeAssets="all"` so the framework's own copies are always
    used. Do not remove these pins without a replacement mechanism.
  - `Build-Installer.ps1` validates the publish payload against the pinned runtime packs (every
    framework-named assembly must match the pack's file version) and fails the build on any
    mismatch. This check must stay.
  - `Package.wxs` contains a `RemovePoisonedRuntimeAssemblies` component that deletes
    `System.Text.Json.dll`, `System.Text.Encodings.Web.dll`, and `System.IO.Pipelines.dll` from the
    install folder before InstallFiles. This is required because Windows Installer keeps existing
    files whose file version is higher than the incoming one - without it, machines infected by the
    1.8.20 payload keep the broken .NET 9 assemblies through any in-place upgrade.
  - A plain `dotnet publish` does not delete files that left the dependency closure; always start
    installer publishes from a wiped publish directory (Build-Installer.ps1 already does this).

## 2026-10-21 - Responsive refresh and bounded resource retention

- Network Details views use a shared asynchronous directory poll every five seconds. Only changed
  snapshots trigger a row rebind. Polls never overlap for the same subscription and stop when its
  last subscriber leaves. Existing rows remain visible while a refresh loads; refreshes preserve
  managed columns/sort.
- Unwatched directory snapshots expire after 45 seconds and are bounded to 16 snapshots / 200,000
  items. A periodic sweep also runs when browsing is idle. Active readers and watched folders remain
  valid until their owners release them.
- Managed selection paths are captured once per selection change and reused by selected-size and
  command-state updates, including virtual selection ranges.
- Shell preview activation, initialization, rendering, resize and unload belong to a dedicated
  pumped STA per preview pane. The UI never waits synchronously for these calls. Cancellation
  removes superseded queued requests; disposal requests asynchronous cleanup on the owning STA. A
  non-returning third-party COM call cannot be forcibly aborted safely; cleanup completes when it
  returns.
- Row icon caches retain at most 256 extension keys plus a generic fallback. Start pin-state caches
  retain at most 256 paths and remove expired entries. Partial DirectX initialization failures
  release all resources already created.

## 2026-10-21 - Faster folder revisits and responsive filtering

- Each managed Details view retains prepared rows for at most two directories, bounded to 200,000
  source items in total. Reuse requires a current snapshot with identical paths and metadata, plus
  matching hidden-file, extension, column and culture settings. This does not retain directory
  watchers or skip the normal scan/watch lifecycle. Disposal clears the prepared-row cache.
- Only ungrouped Name ordering is cached. Metadata sorts keep their existing tie-order behavior, and
  date-dependent groups are rebuilt. Shell property columns bypass row reuse because their data can
  change independently of the directory snapshot. Navigation cancels pending row presentation as
  well as enumeration so an old sort cannot replace a new folder's rows.
- Filtering coalesces typing for 80 ms and cancels superseded work immediately. Result preparation
  and large result re-sorts run on workers. Publication checks the current folder, query, columns
  and sort state, and re-sorts preserve selection/focus by path. Narrowing a query reuses formatted
  rows only from the same snapshot and columns; widening it or changing the snapshot rebuilds the
  results. Default Name filtering avoids a redundant second sort.

## 2026-10-21 - Preserve the command-band cover during navigation

- Keep the application command band at the current host's last measured height while the Shell
  replaces its file view and temporarily has no usable bounds. Scale that fallback for DPI changes,
  and replace it when native bounds return. Do not briefly resize the cover to the default toolbar
  height during ordinary positioning: that exposes the legacy Windows toolbar's light canvas.
- Add the Properties shortcut display text using the Shell's canonical `properties` verb. Preserve
  the localized label, accelerator and command ID; the Shell still owns and executes Properties in
  both light and dark menus.

## 2026-10-21 - Brief, optional startup greeting

- `ShowStartupNotification` defaults to true for existing and new settings. Its independent checkbox
  in Startup and window behaviour controls the tray greeting for any `--startup` launch, including
  launches outside the scheduled sign-in task. Disabling it does not affect the tray icon or
  automatic startup.
- Dismiss the greeting after two seconds measured from `BalloonTipShown`. Modern Windows ignores the
  legacy balloon timeout, so send NIF_INFO with empty native text through NotifyIcon to dismiss it
  without recreating the icon. Opening the main window or exiting also cancels the greeting and its
  timer.

## 2026-10-21 - Tabbed settings and dependent startup notification

- Settings has five tabs: Explorer Option, Appearance, Hotkey, Startup and window behaviour, and
  Integration. Save and Cancel remain outside the pages. Use the largest page to size the dialog,
  with scrolling on constrained screens; tab headers and pages use the current light/dark palette.
- Superseding the independent checkbox above: the startup notification requires Start with Windows.
  Turning automatic startup off unchecks and disables the notification option; turning it back on
  leaves notification selection to the user. Normalize old inconsistent preferences when opening
  Settings, and gate the saved preference and actual greeting on automatic startup being enabled.

## 2026-10-21 - Navigation-tree command selection

- Explicit navigation-tree input owns the file commands until explicit input in the native, managed
  or filtered file list. Moving focus to a toolbar or menu, or the Shell moving focus while loading,
  must not substitute a file selection.
- Cache the selected tree folder and its Shell capabilities on the browser STA. Publish snapshots
  without blocking the UI, and discard a result if the file list took ownership while the query ran.
  Respect unsupported operations on drive roots and virtual items; never fall through to a stale
  file selection.
- Use the same target for toolbar/menu availability, clipboard operations, Properties, inline tree
  rename and confirmed deletion. Paste targets the tree folder and still requires clipboard data.
  Undo/Redo remain governed by Shell history availability, independently of selection.

## 2026-10-21 - Filter visibility and file-list selection commands

- Filtered results honor the active tab's hidden-item preference. Prepared-row reuse and
  asynchronous publication validate that preference, and changing it refreshes an active filter
  without requiring another keystroke.
- Properties uses all selected filtered paths, matching the managed file list.
- Select all, Select none and Invert selection always act on the displayed file list. Their
  availability uses that list's item and selection counts even while the navigation tree owns Cut,
  Copy, Rename, Delete and Properties.
- A local destination requested while a new tab's native browser initializes is retained until its
  first navigation completes. Replay it on the browser STA after the callback returns, and discard
  it if a newer navigation supersedes it.

## 2026-10-22 - Recover navigation colours after tray restore

- Windows can reset a native navigation tree's colours after hibernation while retaining its HWND
  and the application's already-themed marker. On visibility restoration, check the actual
  background/text colours on the browser STA and bypass the theme marker only for navigation trees
  whose palette changed.
- Check once immediately and again after 500 ms to catch late resume updates. Hiding or disposing
  the host cancels pending recovery. Do not recreate browser views or retheme the file-view subtree;
  preserve folders and selections, and keep unchanged trees free from redundant theme messages and
  redraws.

## 2026-10-22 - Paint dark tray restores before revealing the window

- Temporarily cloak an existing dark main window with DWM before showing it. Repaint native browser
  children asynchronously on their owning STAs, then paint managed controls on the UI thread,
  including non-client scrollbar frames, before removing the cloak. Paint overlays after the windows
  they cover.
- Keep existing HWNDs, tabs, selections and scroll positions. Do not reapply the whole theme or
  recreate Shell views for a tray restore. A busy browser has a one-second preparation limit; hiding
  or disposing cancels pending restoration. Preserve the separate first-launch loading presentation
  and light-mode flow.

## 2026-10-22 - Fast local copying

- Fast local copying defaults on, following the user's explicit preference for speed over Windows
  shared Undo history. Settings -> Explorer Option exposes the choice and the Undo limitation.
  Snapshot the preference in each operation request; older requests without the flag retain the
  Windows Shell path.
- Keep the existing preflight and conflict dialogs. Ordinary fixed-drive copies use CopyFile2,
  retaining alternate streams and native file metadata. Stream file jobs through a bounded queue to
  at most four workers; serialize files of 32 MiB or more to avoid competing large sequential
  transfers. Restore metadata on newly created directories after their children finish.
- Keep UNC/removable paths, same-location duplicate naming, overlapping source selections, links,
  encrypted/compressed/sparse/offline items and type conflicts on the Shell path, as well as
  directory alternate streams and replacements of read-only files. Decide before writing; never
  retry a partially written fast operation through another engine. Unexpected destination files fail
  without overwriting, except for replacements explicitly approved during preflight.
- Monitor Pause/Cancel off the transfer callbacks and publish progress at most every 150 ms plus
  status changes. Await every producer, worker and monitor on failure or cancellation. CopyFile2
  cancellation removes its partial file; completed files remain, matching the existing cancellation
  behavior.

## 2026-10-22 - Finish folders during the copy pipeline

- Finalize each directory as soon as enumeration and all descendant file/folder work have finished.
  Use two independent metadata workers, with parent completion dependencies, rather than saving all
  directory metadata for a serial final pass. An enumeration sentinel prevents quick children from
  finalizing a folder before its remaining siblings have been discovered. Existing merge folders
  retain their own metadata.
- Count directories as complete after metadata succeeds. Restore all three directory timestamps
  through one native handle and avoid setting attributes again for an ordinary newly created
  directory. Keep this off the UI thread.
- If folders remain after the file pipeline ends, publish a Finalizing phase: show "Finishing
  folders", the real remaining folder count and folders/second. Reset byte-rate graph history when
  changing units. Pause/Cancel still apply, and no operation completes until every metadata worker
  has stopped successfully.

## 2026-10-22 - Large local permanent deletion

- After the existing permanent-delete confirmation, preflight selections of ordinary files on fixed
  local drives. For 256 or more files/folders, delete planned children before parents using
  filesystem operations on a worker. This avoids the Shell's long per-item processing after files
  have disappeared.
- Count every file and directory, publish progress at most every 150 ms plus status changes, and
  retain Pause/Cancel. Report completion only after all planned items are gone; errors report the
  current item and stop the operation.
- Keep small selections, Recycle Bin deletion, network/removable paths, duplicate or overlapping
  selections, drive roots, junctions and other reparse points, and protected/offline/encrypted items
  on the Shell path. Decide before deleting; never recursively retry through another engine after a
  partial deletion.
- Recheck item and ancestor attributes before deleting. Never clear protection flags or follow a
  newly introduced junction. Remove planned directories only when empty so newly added, unplanned
  contents are preserved and cause failure.

## 2026-10-22 - Fast copying for network shares

- Extend the existing fast-copy preference to ordinary UNC shares and mapped network drives. Retain
  the persisted `UseFastLocalCopy` name for compatibility and label the setting "Use fast copying
  for local and network files". Fast copies retain the existing tradeoff of no Windows shared
  Undo/Redo history.
- Resolve mapped drives, including mappings to share subdirectories, for source/destination overlap
  checks. Normalize extended UNC spellings for the same checks. Keep WSL locations, unsupported
  drives and unknown/read-only destination filesystems on the Shell path before writing.
- Query volume capabilities once per volume per operation, off the UI thread. Skip alternate-stream
  probes when the source filesystem has no named streams. When the destination cannot store named
  streams, check source files as well as folders and leave operations containing alternate streams
  to the Shell. Preserve the existing local special-item and conflict safeguards.
- Use up to eight file workers for network copies and allow two large files at once to overlap
  network waits. Keep local limits at four file workers and one large transfer; both paths retain
  two folder-completion workers. Keep pause/cancel, progress, descendant-before-parent metadata
  completion and the rule against retrying a partially written operation through another engine.
- Network integration tests are opt-in with a disposable share path. Create unique child folders,
  verify contents and conflict choices, and guard recursive cleanup so it removes only those test
  folders.

## 2026-10-22 - Local scratch folders and offline installer builds

- Use unique local temporary folders for diagnostics, staging and ordinary tests. Never reuse a
  previously used network share as scratch space. A network integration run requires a disposable
  share designated by the user for that task; do not infer permission from earlier commands or
  conversation history.
- Network-path examples use a reserved documentation address and an illustrative share name.
  Historical test-report labels are anonymized in the same way; their outcomes and measurements are
  unchanged.
- Build-Installer.ps1 -Offline uses restored packages with --no-restore and NuGet audit disabled,
  and signs with the existing certificate without an online timestamp. Keep fresh publishing and
  complete MSI payload validation.

## 2026-10-22 - Helper-process tests in Release

- Locate the test configuration above the target-framework and optional runtime directories, so both
  Debug and win-x64 Release layouts work.
- Run process-level helper tests from the helper project's own output. The test runner's
  dependencies can include framework assemblies incompatible with the helper. Validate the shared
  publish directory separately with the installer runtime/payload checks and a local operation smoke
  test.

## 2026-10-23 - Local copy concurrency measurements

- Results and reproducible benchmark source are in
  `docs\benchmarks\copy-concurrency-2026-10-23\report.txt` and adjacent artifacts. The isolated
  Release harness changes only the copy pipeline's namespace and concurrency selector, using the
  existing 1.8.26 helper and Windows CopyFile2.
- A 42-run exploratory sweep and 21-run normal-user confirmation all passed content, timestamps,
  structure and completion-count checks. Three repetitions per tested profile, fresh destinations
  and warm Windows caches; C: to C: on the KIOXIA NVMe SSD. Two folder-finalization workers were
  held fixed.
- Normal-user small-file medians improved from 3.955 s at four file workers to 1.826 s at sixteen.
  Folder-heavy medians were 2.260 s and 2.225 s respectively, with substantial variation; more file
  workers did not establish a benefit.
- Eight 256 MiB files completed in 0.679/0.429/0.314 s at one/two/four simultaneous large transfers.
  Including a separate explicit per-file flush pass, medians were 1.986/1.707/1.590 s. Two versus
  four was less distinct in the first sweep.
- These findings support testing higher local-SSD limits, not a universal setting for HDDs, network
  shares or cold-cache/mixed workloads. Production defaults and MSI 1.8.26 were not changed by the
  benchmark. All generated source/destination fixtures were local temporary data and were removed.

## 2026-10-23 - Debug candidate for local copy concurrency

- Version 1.8.27 tests the local NVMe benchmark's leading limits in the normal application: one file
  worker per logical processor, clamped to 1-16, with up to four simultaneous files of 32 MiB or
  larger (never more than the file worker count). Folder completion keeps its existing cap of two
  workers.
- Network limits remain two file workers per processor, capped at eight, and two large transfers.
  Local fixed drives are not classified as SSD versus HDD, so this candidate needs user testing on
  the intended storage; the benchmark does not establish a benefit on all drives or workloads.
- Deliver the standard Debug build for testing. The existing 1.8.26 MSI is unchanged; a new
  installer requires the user's explicit request.

## 2026-10-23 - Refresh only views affected by completed file operations

- Do not refresh both panes when the active-operation count falls. Dispatch each terminal request
  with its state, including copies and failures/cancels, because an incomplete operation can still
  leave partial filesystem changes.
- Copy refreshes its destination and views within copied destination folders; move also refreshes
  source parents/descendants, and delete refreshes affected source views. Unrelated panes and copy
  sources retain their current view.
- Determine affected folders with lexical path comparisons only. Completion handling must not probe
  or enumerate a network source to decide to refresh.
- Retain existing filter-clearing behavior for successful/partially completed moves and deletions.
  Build 1.8.28 Debug for testing, without a new installer.

## 2026-10-23 - Stable pane stacking during periodic layout

- The managed Details list has a custom vertical scrollbar painted by a sibling control above it.
  Unconditionally bringing the list to the front covers the scrollbar, forcing it to raise itself
  again and causing periodic flicker.
- Pane layout now only moves the command band or file list when it is behind its native browser
  host. Do not bring these controls to the front on every path poll; preserve their order relative
  to scrollbar and other overlays.
- A regression using injected network rows reproduced 20 list and 20 scrollbar reorderings across 20
  unchanged layout passes in 1.8.28. It also checks that a newly raised browser is covered correctly
  and retains selection/scroll.
- Deliver 1.8.29 Debug for testing; retain normal change monitoring and the existing selective
  operation-completion refresh behavior.

## 2026-10-23 - Speed history follows completion shading

- Render the speed history inside the same pixel bounds as the percentage background. Scale the
  available samples across that width, including before the history buffer fills, so the newest
  sample stays at the completion edge.
- Keep rate sampling, smoothing, vertical scaling and the bounded history. A single sample fills the
  completed width at that rate; zero progress has no history area. Retain the full-width grid and
  readable rate guide/caption.
- Deliver 1.8.30 Debug for testing, with no installer until explicitly requested.

## 2026-10-23 - Retain transfer history from its beginning

- The 1.8.30 width alignment still used a rolling 240-frame history, dropping the beginning after
  roughly eight seconds. Retain the whole transfer span instead, with the first sample at the
  shading's left edge and the latest sample at its completion edge. Do not remove the oldest samples
  as new ones arrive or clip a scrolling graph to make it appear aligned.
- Bound storage with 512 adjacent intervals. When full, combine pairs using their sums/counts and
  increase the interval size. Keep exact first/latest samples separately and draw by elapsed
  position, including a partial tail. Long transfers lose fine detail as resolution decreases, not
  their beginning.
- Keep the historical vertical maximum so retained peaks do not get clipped as current speed drops.
  Exclude paused/hidden timer ticks from the history; preserve the existing reset when the
  measurement unit changes.
- Deliver 1.8.31 Debug for testing. New regressions must advance past the old rolling limit and
  check the early waveform as well as both painted edges.

## 2026-10-23 - Complete DirectX redraw after native navigation

- Native keyboard paging can scroll existing pixels and issue paint messages during selection
  notifications. Queue a complete overlay redraw after the native navigation message returns, when
  row positions and selection agree. Mouse movement must not be required to restore the displayed
  rows.
- Coalesce pending refreshes for keyboard navigation, scrollbar/wheel input and explicit native
  scrolling/ensure-visible messages. Keep native range selection and scrolling; do not enumerate
  folders or rebuild the file list.
- Ignore queued callbacks for an overlay that has been replaced or disabled, and clear pending state
  when the overlay is torn down or its handle changes.
- Deliver 1.8.32 Debug for testing. Regression coverage uses local snapshots, repeated Shift+Page
  Down/Up, both virtual and materialized rows, checkboxes, and 100/150/200/250 percent row metrics
  without mouse-triggered repainting.

## 2026-10-23 - Smooth progress graph motion between reports

- Keep fractional work percentages through the row and graph; round only the text caption. Animate
  the shading and history width from the same displayed value, with critically damped motion that
  preserves velocity between reports. Never predict work beyond the latest report. Snap
  terminal/paused states to their actual progress and keep the native 99-percent cap until
  completion.
- Use a 15 ms animation timer and Stopwatch elapsed time. Store rate history every 50 ms
  independently of timer delivery, with a live interpolated endpoint between stored samples. Bound
  catch-up after long UI stalls; exclude hidden and paused ticks. Preserve the existing rate-unit
  reset and full-span history.
- Keep fractional drawing coordinates for the shared completion edge and rate guide. Rates already
  have time-based smoothing; do not additionally smooth by a fixed sample count, which changes its
  time span abruptly after compaction.
- Deliver 1.8.33 Debug for testing. Check actual rendered edges, uneven frame timing, pause/resume,
  terminal completion and the earlier full-history rules.

## 2026-10-23 - Finish pane redraws while dragging the divider

- After pane/divider bounds change, invalidate and immediately redraw the layout hierarchy,
  including child windows and frames. A stream of mouse input must not leave copied pixels and
  pending WM_PAINT messages in the tab/header area.
- Skip this additional redraw when bounds are unchanged, the form is hidden, or the layout handle
  has not been created. Preserve native content layout, pane stacking, selection and the active tab.
- Five regressions fail on 1.8.33 because none of the six pane headers paints before the next
  simulated drag input. They pass after the fix in light/dark themes and at 100/150/200/250 percent
  metrics; 95 related layout/startup checks also pass. These are paint-delivery checks, not an
  on-screen pixel capture.
- Deliver the standard Debug build for user testing. No new installer requested.

## 2026-10-23 - Opt-in fast same-drive moves

- A local Shell trace reproduced repeated resolution of unrelated Recent/Home entries after
  directory move callbacks. Bulk queuing and changing Undo flags did not remove the delay. Keep
  Windows' shared Undo behavior on the Shell path.
- The user accepted a fast-move option without Windows shared Undo. Add a separate UseFastLocalMove
  setting, off by default for existing settings and requests. Label the tradeoff in Settings and
  Help; do not repurpose fast copy.
- Plan the full selection without mutations. Only ordinary paths on local fixed drives with matching
  roots and no redirected ancestors qualify. Conflicts, overlapping selections, protected/special
  items and other drives stay with the Shell before any files move. Do not scan descendants of
  selected folders.
- Recheck source/destination ancestors after pause/resume and before each move. Rename with
  MoveFileExW flags zero: never replace a newly created destination and never fall back to copying
  across volumes. Preserve the original file objects, contents, timestamps and streams; directory
  contents move together.
- Publish progress for completed selected-item renames, without presenting the selected count as a
  complete count of descendants. Support pause/resume/cancel and record UsedFastMove. Fail visibly
  after a partial move; never rerun that selection through the Shell. Existing completion refreshes
  update both panes.
- Tests cover a real helper process, contents/streams/timestamps, planning-only declines, conflicts
  introduced after planning, partial completion, locked files, junction ancestors,
  pause/resume/cancel and opt-in defaults.

## 2026-10-23 - Keep expensive content painting out of divider input

- The user confirmed that 1.8.34 removed divider artefacts but introduced jerky dragging. The
  synchronous whole-hierarchy redraw also paints native and managed file lists, including Direct3D
  swap chains, for intermediate positions.
- Supersede the whole-hierarchy redraw rule above: immediately redraw only the exposed layout
  background, pane focus borders, tabs, path/command bars and divider. Include child controls within
  headers, but exclude content windows when repainting their parent. Leave resized content
  invalidation queued so Windows can combine paints after input; do not freeze content until
  release.
- Invalidate resized content without forcing a paint. Automatic column width changes can also
  synchronously paint the native list; combine resize updates in one queued callback using the
  latest client width, then queue the complete Direct3D viewport refresh. Do not toggle WM_SETREDRAW
  during each resize.
- Clear pending column-resize state when the native handle is destroyed; ignore callbacks for
  disposed controls or replaced handles. Keep initial sizing synchronous before a handle exists and
  retain existing column-sizing rules.
- Keep divider bounds synchronous and preserve the existing input, collapse, equalize, selection,
  scrolling and pane-stacking behavior. No global graphics renderer or display-vsync changes are
  required.
- Retain the immediate-header regressions and add populated GDI/Direct3D tests at 100/150/200/250
  percent metrics. Check that input does not force content paints and that final content paints
  arrive with selection/viewport preserved.
- Deliver 1.8.35 in the standard Debug output for testing. The user confirmed the fast-move fix;
  leave that implementation and its settings unchanged.

## 2026-10-23 - Keep native and managed pane resize work synchronized

- The user reported little improvement from 1.8.35. Extend divider coverage to real embedded
  Explorer browsers: synthetic panes did not expose stale native file-view bounds or the extra
  native window work during dragging.
- Size the managed list from the current viewport and the last complete native insets, including
  right/bottom borders. Cache browser-thread resize results; do not combine a new native root size
  with an old child rectangle. Refresh insets when native navigation/frame creation completes and
  when idle so changes to the native navigation divider remain observable.
- Allow one outstanding native resize and retain only the latest requested dimensions. A 16 ms timer
  starts work on the browser STA; a completion posted to the UI releases the pending slot, publishes
  geometry and schedules any newer size. Ignore completions for replaced browsers. Reset pending
  state when launching a replacement. Do not synchronously flush native paints on every resize, or
  require the path watchdog to finish the managed layout.
- Preserve the immediate redraw of pane headers, borders and divider. Supersede the 1.8.35
  whole-tree invalidation: resized managed lists explicitly queue their final frame, and native
  resize completion invalidates the browser. Do not repeatedly dirty the obscured native lists from
  the main layout.
- Calculate final automatic column widths before applying them. Leave unchanged columns alone and
  shrink before growing others, reducing unnecessary native scrollbar/layout work. Retain the
  existing responsive and fit-content rules.
- Exercise real native panes with path polling disabled, immediate file-list alignment, final
  native/GDI/Direct3D geometry, selection and scrolling. Also verify unchanged widths issue no
  native column-width messages. Retain the existing immediate-header and synthetic content-paint
  tests at all four DPI scales. Timing output is diagnostic, not a claim of on-screen frame rate.
- Deliver 1.8.36 Debug in the standard output. Preserve the confirmed same-drive move behavior and
  defer an installer until the user requests it after testing.

## 2026-10-23 - Preserve text pixels during DirectX pane resizing

- The user reported stretched Name text and little improvement from 1.8.36. The HWND swap chain used
  Scaling.Stretch, allowing the compositor to rescale a previously presented frame between window
  resizing and the next paint.
- Use Scaling.None for the file-list swap chain. Preserve one rendered pixel per window pixel and
  clip at the new window edge. Match the swap-chain background to the pane's current colour for
  newly exposed space, including after a theme change. Keep existing device-pixel scene/font
  coordinates.
- Defer buffer reallocation from overlay OnResize to OnPaint, using the latest client dimensions
  immediately before rendering. Coalesce intermediate sizes and retain the existing device-loss
  fallback for resize and paint failures.
- Use interval-zero Present for the windowed flip-sequential file-list surface so the compositor may
  replace stale frames. Keep tearing disabled. This supersedes the earlier decision to leave
  file-list presentation unchanged; it does not change the separate file-operation progress graph
  renderer.
- Regressions inspect the actual DXGI scaling/background, verify that a burst of size notifications
  retains buffers until painting, and compare GPU-read glyph pixels after widening and narrowing at
  100/150/200/250 percent metrics. The old build fails the scaling check and all four
  deferred-resize cases.
- Deliver 1.8.37 Debug in the standard output. Automated geometry, paint and pixel checks do not
  replace visual testing of live divider motion.

## 2026-10-23 - Confine active-pane green to the divider strip

- The user observed green flickering at the extreme right while dragging with the right pane active.
  PanelView used its active indicator colour as the whole BackColor, exposing green under child
  windows while they resized.
- Keep the parent canvas at ThemeManager.Window in initialization and theme changes. Changing focus
  must not recolour the whole canvas. Paint the active or inactive indicator explicitly, only inside
  the existing divider-side padding below the tab row. Use actual padding and tab bounds after
  scaling.
- Retain immediate header/divider redraw, queued content painting and unscaled DirectX presentation.
  Do not introduce a recursive synchronous content repaint.
- Test native HWND background rendering with child layout pending, for both divider edges,
  light/dark themes, four scale factors, widening/narrowing, focus transitions and a live theme
  change. The 1.8.37 baseline paints green outside the divider strip in all 16 cases.
- Deliver 1.8.38 Debug in the standard output. Pixel tests establish the colour boundary; on-screen
  drag smoothness remains a separate visual check.

## 2026-10-23 - Keep More beside the command-bar icons

- The user prefers the More commands button beside the other icons while resizing panes. Use normal
  left-aligned ToolStrip layout, keeping More last in the command group and retaining its
  Never-overflow setting.
- Remove the far-right post-layout repositioning and the native overflow button's compensating
  margins. Keep the native hidden-commands control accessible without overlapping More. Extra pane
  width stays after the group.
- Update the existing resizing/clickability check for the new order and verify that growing a wide
  pane does not move More away from the other icons.
- Deliver 1.8.39 Debug in the standard output and update Help to describe the menu's new position.
  No installer requested.

## 2026-10-23 - Group Preview and Help beside New folder

- The user wants Preview and Help next to New folder, in a distinct group, instead of at the
  far-right edge. Use normal left-aligned ToolStrip layout with the visual order New folder,
  separator, Preview, Help.
- Also add the requested vertical separator between Windows Settings and More commands in the main
  command bar. Retain the existing menu actions, tooltips, preview checked state, keyboard
  navigation and overflow behavior.
- Initialize the new separators in Designer partials. Deliver 1.8.40 Debug in the standard output,
  with Help updated to describe the folder-command group.

## 2026-10-23 - Put fast file-operation settings in Performance

- Add a Performance tab immediately after Explorer Option. Move the existing fast-copy and
  fast-same-drive-move checkboxes into its autosizing layout, retaining their labels, persisted
  values, defaults and operation behavior.
- Keep the layout in SettingsForm.Designer.cs and retain the common theme, DPI scaling, tab
  scrolling and Save/Cancel behavior.
- Update the existing tab-layout expectation, Help and release notes. Deliver 1.8.41 Debug in the
  standard output after the settings checks pass.

## 2026-10-23 - Open Explorer folder drops as tabs in the receiving pane

- Accept filesystem FileDrop payloads on either tab bar, including its overflow scroll buttons, and
  use the existing insertion marker and scrolling behavior. Keep the internal tab-reorder/copy/move
  format separate.
- Opening tabs uses a Link effect where supported, falling back to Copy, never Move. Do not send
  file-operation requests or alter the dragged folders.
- Read the OLE data on the UI thread, then validate the copied paths in the background. Ignore
  files, missing paths and duplicate folder paths within a drop. Honor the receiving pane's tab
  limit and select the last added folder.
- Cancel pending work when its pane closes and recheck capacity after validation. Wire the new pane
  event in its Designer partial. Verify actual FileDrop routing to both panes, source preservation,
  capacity, disposal, overflow and the existing internal tab drag behavior. Deliver 1.8.42 Debug for
  testing.

## 2026-10-23 - Offer launch after successful installer repairs

- Own the completion dialog in Package.wxs. The stock WixUI ExitDialog hides its optional checkbox
  when Installed is set, which removes the launch choice during maintenance/repair even after setup
  closes the running application.
- Show Launch MultiExplorer on successful install, upgrade and repair paths, checked by default.
  Finish launches only when the user leaves it checked. Both checkbox visibility and the Finish
  action exclude REMOVE=ALL without regard to case. Keep failure/cancellation dialogs and shutdown
  handling.
- Preserve the existing completion layout and ShellExecute launch action. Explicitly schedule
  MultiExplorerExitDialog only for successful UI completion.
- Check compiled installer conditions with tools\Test-InstallerLaunch.ps1. It accepts a linked WiX
  intermediate or an MSI and evaluates install, repair, close-and-continue, unchecked and removal
  cases without executing actions.

## 2026-10-26 - Dark background for the Settings theme dropdown

- Apply the native DarkMode_CFD theme to cmbTheme when its handle is created. The Explorer theme
  leaves its closed selection field white even though the managed BackColor and the open list
  already use the dark palette.
- Apply the shared native theme first so its per-window marker preserves the combo's theme during
  the Settings form's later native-theme pass. Repeat on handle recreation. Scope this treatment to
  Settings > Appearance and retain the existing light-mode appearance and selection/Save/Cancel
  behavior.
- Deliver 1.8.44 Debug in the standard output for testing.

## 2026-10-26 - Refresh shared history after activity instead of idle polling

- Keep the latest Undo/Redo snapshot while the window is idle. Rebuilding the live Shell background
  menu every two seconds runs Shell menu handlers even when nothing has changed. Request a refresh
  after pane activity, operations, and application activation; retain the existing throttle and
  single query.
- Defer history queries while a modal dialog disables the main window. Keep forced refresh requests
  pending until the owner is enabled. Clear a request before awaiting the Shell so new activity
  during the query is retained.
- Preserve the path/selection/filesystem watchdogs and recheck the native command at invocation.
  Returning from another application invalidates the snapshot because Windows shares operation
  history across applications.

## 2026-10-26 - Timestamp default archive filenames

- Extend the existing parent-folder naming rule with a local timestamp using invariant
  `yyyyMMdd-HHmmss` formatting and a 24-hour clock, for example `Photos-20261026-090807.zip`.
  Capture time once per suggested destination.
- Apply the same base name to ZIP, 7z, TAR, TAR.GZ, TAR.BZ2, TAR.XZ and TAR.ZST in both quick
  commands and Additional options. Changing the container/filter changes only the extension and
  preserves the chosen name and timestamp.
- Preserve source-based naming when a different output folder is selected or remembered, the
  existing drive/share-root fallback, and collision numbering after the timestamp. Never overwrite
  an archive because two requests occur in the same second. Deliver 1.8.45 in the standard Debug
  output for testing.

## 2026-10-26 - Optional archive filename timestamps in Explorer Options

- Add Append date and time to archive names to Settings > Explorer Options, independently of archive
  browsing. Persist ArchiveAppendDateTime, defaulting to true for new and existing settings to
  preserve 1.8.45's naming behavior.
- Share the setting through ArchiveCreationPreferences so both panes use the saved value
  immediately. Apply it when suggesting quick-command and Additional options destinations; capture
  it before starting background I/O.
- When disabled, suggest the source parent-folder name without a timestamp. Keep all format
  extensions, drive/share-root fallback, remembered output folders, explicit filenames and collision
  numbering. This makes the prior timestamp decision optional without changing the timestamp's
  format.
- Deliver 1.8.46 in the standard Debug output for testing.

## 2026-10-26 - Scroll long breadcrumb paths and reveal the current folder

- Keep the full breadcrumb chain in a clipped horizontal viewport, with the Recycle Bin icon pinned
  before it. On a new path, resize, DPI/font change or return from editing, reveal the deepest
  folder. Repainting or polling the same path retains a manually scrolled position.
- Show borderless RoundedButton chevrons only for overflowing paths with room for them. Keep both
  buttons in place while scrolling and disable the one at an endpoint. Use subtle edge fades where
  content remains hidden.
- Support scrolling by folder through the buttons or Left/Right keys, wheel panning, horizontal
  wheel/trackpad input, and Home/End on the focused bar. Scrolling never navigates or changes
  history; folder clicks still navigate.
- Clip GDI text as well as graphics, and restrict both segment and subfolder chevron hit testing to
  the viewport. Translate hit targets immediately even if painting is deferred, then refresh this
  small control. Anchor menus inside the visible viewport and show full-path tooltips for folder
  segments.
- Retain full folder text, including names wider than the viewport; it remains reachable by
  scrolling. No filesystem enumeration is needed to lay out or scroll a path. Deliver 1.8.47 Debug
  for testing.

## 2026-10-26 - One-click breadcrumb endpoints and Windows long paths

- Path-bar mouse buttons jump directly to the beginning/end, using outlined RoundedButtons with
  arrow shafts and stop bars. Subfolder chevrons remain unchanged. Keep wheel panning, Left/Right
  steps and Home/End jumps.
- Settings > Explorer Options reads Windows' actual LongPathsEnabled DWORD. Its Enable action
  requests administrator permission and changes only that value to 1. Do not store a misleading
  per-app boolean or disable the global setting. The action is immediate, like opening Windows
  Explorer options; Save/Cancel do not undo Windows changes. Declining UAC is a normal cancellation.
- Run the fixed --enable-windows-long-paths command before identity activation and the instance
  mutex, so the short elevated process does not start a second UI or relaunch the installed package.
  Keep normal execution asInvoker.
- Embed longPathAware in the main application manifest while preserving its existing identity and
  privilege declarations. The operation host already has the flag. Explain restart requirements and
  filesystem/Shell limits in Help. Reference:
  <https://learn.microsoft.com/en-us/windows/win32/fileio/maximum-file-path-limitation>

## 2026-10-26 - Quiet Shell polling on available network folders

- Network folders, including available ones, use the cached navigation path during watchdog ticks.
  Only local folders retain the periodic Shell fallback.
- Do not schedule selection/attribute Shell queries for network locations from PanelView.PollPath.
  Actual native input, explicit refresh and navigation still request snapshots. Keep availability
  probes and disconnect handling.
- Regression fixtures model network status over a local directory with an instrumented Shell
  browser; never use an existing network share as scratch space. Deliver the combined changes as
  1.8.48 Debug for testing.

## 2026-10-26 - Drag to any part of a breadcrumb path

- Add a visible proportional scrollbar beneath overflowing breadcrumbs within the existing bar
  height. Drag the thumb or click the track to select any intermediate position. Use mouse capture
  for dragging outside the rail; release it on mouse-up, path/layout changes, editing or capture
  loss.
- Reserve separate breadcrumb and scrollbar hit regions so a drag cannot navigate or open address
  editing. Translate hit targets and the thumb immediately, including while Windows defers painting.
  Preserve manual positions across ordinary repaints and same-path polling.
- Retain endpoint buttons, wheel/trackpad panning and keyboard controls. This extends the earlier
  endpoint decision; those buttons alone do not provide convenient access to folders in the middle
  of a long path.
- Windows long paths was already enabled on the user's machine. Replace the disabled Enabled button
  with an active, read-only Check status action and explicit Already enabled text. Only a disabled
  Windows setting offers Enable. Supply real default callbacks so a missing optional callback never
  greys out the action. Continue to avoid changing Windows policy during automated tests.
- Deliver 1.8.49 in the standard Debug output for testing.

## 2026-10-26 - Simplify path scrolling and allow disabling Windows long paths

- Remove both beginning/end buttons from PathBar now that the proportional scrollbar reaches every
  position. Give their space back to the breadcrumbs. Retain thumb dragging, track clicks,
  wheel/trackpad input, Left/Right steps and Home/End keys. Keep the Recycle Bin pinned and the
  viewport clipped.
- The user explicitly requires both enabling and disabling long paths from MultiExplorer. Replace
  the earlier enable/status action with a checkbox in Settings > Explorer Options. This supersedes
  the enable-only and read-only status decisions above. The value is the actual Windows machine
  setting, not a separate per-application preference.
- Apply changes immediately, independently of the Settings Save/Cancel result. Use fixed
  --enable-windows-long-paths and --disable-windows-long-paths commands to set only LongPathsEnabled
  to DWORD 1 or 0. Request Windows administrator approval as needed, verify the result, and preserve
  the last confirmed checkbox state when approval is declined. Keep helper dispatch before package
  activation and the instance mutex, and retain asInvoker and longPathAware in the main manifest.
- Explain the Windows scope and restart requirement in Settings and Help. Exercise both directions
  and cancellation with injected callbacks; automated validation must not change the machine's
  long-path policy.
- Deliver 1.8.50 in the standard Debug output for testing.

## 2026-10-26 - Keep installer staging and extraction in local temporary folders

- Build-Installer.ps1 uses a unique system-temporary directory for MSI payload extraction;
  Build-IdentityPackage.ps1 does the same for MSIX staging. Validate the resolved parent before any
  recursive cleanup. This applies the existing local-scratch rule to both release scripts, including
  direct WiX builds.
- Keep final Release publish and versioned MSI output locations unchanged. An MSI-only request
  packages the tested product version without rebuilding Debug. Reuse the existing MultiExplorer
  signing certificate and retain full payload validation.

## 2026-10-26 - Sort Help shortcuts by their key sequences

- Keep the Help shortcut table alphabetized by its Shortcut column so entries with the same modifier
  prefix stay together. Order function keys numerically. Preserve shortcut/action pairs, including
  alternate keys and drag gestures.
- Deliver the updated loose and embedded Help as 1.8.51 in the standard Debug output for testing.

## 2026-10-26 - Address the four main findings from the 1.8.51 audit

- Shorten only automatically generated archive stems to fit a 255-character filename component,
  preserving Unicode surrogate pairs, the captured local timestamp and collision number. Reserve the
  longest supported extension so changing container/filter in Additional options keeps the
  suggestion valid. Keep explicit filenames and ordinary short default names unchanged.
- For ZIP/7z creation in a long working directory, use its filesystem short alias when available. If
  none is usable, launch from the system directory with full input paths and normalize archive root
  names in one update using a UTF-8 rename list. Preserve hierarchy, duplicate leaf names,
  exclusions and literal names. Stage that update in a guarded unique local temporary folder,
  cleaning it on success, failure and cancellation.
- Route both Click and CheckStateChanged through the same long-path request. Suppress events during
  confirmed-state updates, and restore that state while approval is pending or cancelled. This
  includes the UI Automation Toggle pattern without permitting a visual-only change or duplicate
  request.
- Clear the old file-list command snapshot on successful navigation and queue one coalesced
  selection refresh after the new Shell view is ready. Preserve navigation-tree ownership and the
  quiet network idle watchdog; failed navigation must not start another selection query.
- Parse breadcrumbs forward once per path, storing prefix lengths rather than allocating each
  ancestor's full path. Cache text metrics until path/font/DPI changes, translate cached hits on
  scroll/layout changes, and binary-search visible cells for painting and hit tests. Materialize
  full paths only when needed for a click, tooltip or subfolder menu. Keep clipping, scrollbar
  capture, keyboard/wheel input and manual scroll positions.
- Verify real long-name file creation, surrogate boundaries, multi-digit collisions, automation
  approval/cancellation, one-shot network refresh and bounded repaint allocation with a
  1,000-segment path. Use local network models; do not change Windows policy during automated
  validation.
- Deliver 1.8.52 in the standard Debug output for testing.

## 2026-10-26 - Keep breadcrumb subfolder dropdowns responsive

- Replace synchronous directory enumeration and one ToolStrip item per folder with a searchable,
  scrollable virtual list. Show the dropdown immediately, enumerate only immediate directory names
  off the UI thread, and publish sorted partial snapshots before enumeration finishes. Do not
  request icons, Shell metadata, recursive listings or periodic network refreshes.
- Coalesce progress to the newest snapshot and filter names off the UI thread. Keep selection and
  scroll position by path as new names arrive. Bound native enumeration workers because a blocked
  SMB read is not immediately cancellable. Capture the chosen mouse target on press so newly sorted
  rows cannot change the navigation target before release.
- Cancel work when the popup closes, the breadcrumb path changes or the control is disposed. Ignore
  late results, defer navigation until the popup closes, retain partial results on read errors and
  show a useful empty/error status.
- Use a DPI-scaled Designer layout and the existing theme/popup styling. Keep mouse, keyboard,
  Escape and outside-click dismissal available. Test large local fixtures and simulated
  delayed/disconnected sources; the user's example network share is not a disposable
  integration-test location.
- Deliver 1.8.53 in the standard Debug output for testing.

## 2026-10-26 - Polish the breadcrumb folder dropdown

- Keep the asynchronous source, coalesced snapshots, filtering and virtual list. Draw generic folder
  glyphs locally rather than querying Shell icons.
- Use a rounded search field with an accessible RoundedButton to clear it, parent-path context,
  padded rows, soft themed hover/selection backgrounds and a separated status footer. Preserve the
  native list's keyboard and accessibility behavior and the existing stable mouse navigation target.
- Scale the row-height image list and owned fonts on font/DPI changes and dispose drawing resources.
  Keep control layout and wiring in the Designer.
- Verify light/dark rendering and supported DPI metrics, plus the existing large-list, filtering,
  cancellation and selection regressions. Deliver 1.8.54 in the standard Debug output for testing.

## 2026-10-27 - Keep cold Explorer startup off the main window thread

- Apply native themes only to windows owned by the calling thread. The main window's recursive pass
  must not send synchronous theme or colour messages to the separate Explorer or preview STA while
  it loads folders or handlers. Queue and coalesce Explorer theme passes on that browser's own
  thread; preserve the existing theme-before-reveal sequence and deferred second pass.
- Defer Direct3D before enabling the saved rendering preference in MainForm's constructor. Child
  handles can be created before Shown/BeginInitialLoading, so deferring only there permits
  unnecessary device creation and teardown. Preserve the requested setting and release deferral at
  pane readiness.
- Keep both managed folder preparations and serialized native browser startup, including lazy tray
  startup. Verify native thread ownership, light/dark first reveal, startup/tray restoration and
  Direct3D lifecycle. Deliver 1.8.55 in the standard Debug output for testing after a restart.

## 2026-10-27 - Start main file lists with the newest folders first

- Initialize each pane's main Details list with Date modified descending, keeping folders above
  files. Apply the same native System.DateModified descending default so Shell views and imported
  network sorting agree. Subsequent user column and direction choices continue to control that
  pane's list.
- This preference applies to the main file list. Breadcrumb subfolder dropdowns keep their
  alphabetical order and asynchronous name-only enumeration.

## 2026-10-27 - Give read-only key dropdowns a dark selection field

- Use DarkMode_CFD for managed DropDownList combo boxes in the shared native dark-theme pass. This
  includes the hotkey dialog's Key selector and matches the existing Settings theme selector. Keep
  the shared per-window theme marker and the existing Explorer styling for light mode and other
  native controls.

## 2026-10-27 - Theme combo popup scrollbars separately from the closed field

- Keep DarkMode_CFD on managed read-only combo boxes for the dark selection field. Resolve their
  owned list windows with GetComboBoxInfo and apply the shared Explorer native theme to those lists,
  including their scrollbars.
- Include these owned popup windows even when only the combo itself is being themed; they are
  outside EnumChildWindows. Keep thread-ownership checks and per-window theme markers so light-mode
  changes and repeated passes work.

## 2026-10-27 - Keep read-only Git pack files on the fast permanent-delete path

- Ordinary read-only files on local NTFS volumes no longer reject an entire large permanent-delete
  plan. Delete them through a DELETE-only native handle with FileDispositionInfoEx /
  IGNORE_READONLY_ATTRIBUTE; do not clear ReadOnly or alter the attributes of surviving hard links.
  Keep extended paths working.
- Limit this extension to supported Windows versions and NTFS, cache support once per volume during
  planning, and retain Shell handling for read-only directories, System/Offline/Encrypted items,
  reparse points and other existing exclusions. A file that becomes read-only after planning still
  stops deletion.
- Keep ancestor checks, non-recursive directory removal, cancellation, pause and failure handling.
  Never retry a partial fast deletion through the Shell. Record UsedFastDelete in operation state
  for diagnosing the selected engine.
- This narrows the read-only exclusion in the 2026-10-22 decision. The fast-copy setting remains
  specific to copies; Recycle Bin deletion keeps its Shell path.

## 2026-10-27 - Filter Sync files by Difference without losing action choices

- Add a checked category menu above the comparison grid, with counts, Hide matches and Show all.
  Match labels distinguish Same contents for SHA-256 comparisons from Same size/time for metadata
  comparisons. Keep the menu open for several category toggles, with normal outside-click and Escape
  dismissal.
- Keep edited actions and column sorting when filtering, and retain category choices across
  comparisons. Bulk buttons, selected-action counts and Review actions use only shown rows. Hidden
  rows never enter the review plan; restoring their category restores their previous choices. Keep
  the existing review, deletion confirmation and comparison-snapshot validation.
- Draw the disabled checksum option with the dark theme's MutedText while retaining its disabled
  input/accessibility state and native light/high-contrast behavior. Keep control initialization and
  event wiring in the Designer partial and preserve responsive layouts and DPI-scaled row metrics.
- Deliver 1.8.56 in the standard Debug output for testing. A new MSI requires an explicit request
  after testing.

## 2026-10-27 - Keep normal dismissal for the Sync files Difference menu

- Use category menu items with DismissWhenClicked=false and bypass the dropdown's OnItemClicked
  dismissal for those items only. Retain AutoClose for outside clicks, Escape and ordinary commands.
  Do not cancel Closing to keep category selections open; leave the normal WinForms menu filter
  active.
- List only categories with entries in the complete comparison and count only those categories in
  the filter button. Counts include filtered-out rows, so unchecked categories remain available to
  show again. Preserve category choices across comparisons, including categories temporarily absent
  from a result.
- Deliver the correction as 1.8.57 in the standard Debug output for testing.

## 2026-10-27 - Dismiss the Difference menu independently of ToolStrip tracking

- While the menu is visible, monitor outside mouse input through a scoped IMessageFilter and the
  owning dialog controls' MouseDown events. Directly delivered native mouse messages bypass the
  ordinary menu loop. Unregister these observers when the menu closes or is disposed; pass the
  outside click through to its intended control.
- Escape and Enter dismiss the menu without toggling a category, accepting the dialog or starting
  sync. Clicking the filter button again closes it without reopening it on the same mouse release.
  Deactivating the dialog also closes it.
- Keep the populated-only categories and visible-entry action scope. Deliver the correction as
  1.8.58 in the standard Debug output for testing.

## 2026-10-27 - Share one existing-file decision across Sync files copies

- Submit all selected sync copies as one operation with explicit source and destination pairs. Do
  not start a separate copy request for every destination folder: that causes repeated existing-file
  prompts and separate decisions.
- Scan all destinations before asking once. Keep Replace, Skip, per-file review, cancellation,
  fast-copy eligibility and Shell fallback, including identically named files in different
  subfolders and copies in both directions.
- Preserve comparison validation, hidden-row exclusions, review and separate deletion confirmation.
  Copies retain their individual destination paths and refresh the appropriate destination views;
  present a batch as multiple locations.
- Use the Operations\v2 queue and its directory-derived broker mutex for the new destination-aware
  requests. Older helpers ignore unknown JSON fields and must never consume these batches as copies
  into the first destination. Keep explicit diagnostic/test queue overrides unchanged and leave
  existing v1 work alone.
- Deliver 1.8.59 in the standard Debug output for testing. A new MSI requires a further explicit
  request after testing.

## 2026-10-27 - Current documentation and historical performance evidence

- Update README and the architecture reference when user-visible behavior, request formats, queue
  locations or build instructions change. Link version and validation evidence to
  Directory.Build.props, release_notes.txt and BUILD_SUMMARY.txt.
- Preserve dated performance proposals as historical material. Label estimates and illustrative code
  explicitly. Functional test counts are not performance benchmarks. Do not attribute first-launch
  delays to a ReadyToRun exclusion without a controlled comparison and startup trace.
- Run markdownlint-cli2 with the repository configuration. Wrap prose to 100 characters; retain
  natural source-code/table widths and enable structural, link and table checks.

## 2026-10-28 - Keep Details rows intact during inline rename

- Start the native name editor on the existing row, including virtual rows. Do not materialize or
  repopulate the list when F2 is pressed, and do not rebuild unchanged rows after cancellation.
- Apply an isolated rename to the existing row and its sorted position. Retain selection, grouping
  and the viewport anchor; identical follow-up snapshots must leave the native rows intact.
- Defer row binding while the editor is active. Continue processing folder changes after editing,
  including concurrent changes that require a normal bind. Column, checkbox, grouping and icon
  layout changes must still rebuild rows when necessary.
- Deliver 1.8.60 in the standard Debug output for testing. Build an MSI only after a further
  explicit request from the user.

## 2026-10-28 - Keep renamed items at their existing vertical position

- The initial rename correction still re-sorted the edited row and scrolled it into view. Keep the
  row index, group membership and viewport unchanged for an isolated local rename instead.
- Retain this display order through duplicate watcher and poll snapshots. Apply the new name's
  sorted/grouped position when the user refreshes, changes sorting/grouping or navigates. Preserve
  cached sorted arrays so these commands remain effective.
- Do not assign TopItem or call EnsureVisible after an in-place rename. At edit start, only reveal
  the selected item if it is outside the visible vertical viewport.
- Test the item's actual vertical coordinate and native scrollbar value in scrolled lists, including
  files, folders, virtual rows, checkboxes, grouping, Direct3D and all supported DPI scales.
- Deliver 1.8.61 Debug for testing before any further explicit request for an MSI.

## 2026-10-28 - Keep the same text renderer during inline rename

- Supersede the inline-rename exception in the 21 October DirectX decision: keep the GPU row surface
  active while the native name editor is open. Switching all rows to GDI causes other field values
  to shift because text metrics differ.
- Keep the native editor above the GPU child window without changing focus, size or position. Omit
  only the edited Name text from the GPU scene. Grouping and device failure retain GDI.
- Verify actual rendered pixels outside the edited Name cell, alongside existing row/scroll checks,
  at 100%, 150%, 200% and 250% scaling. Cover files, folders, virtual rows and native edits.
- Deliver 1.8.62 in the standard Debug output for testing; build an MSI only on a further request.

## 2026-10-28 - Tab advances inline renaming through the displayed Details rows

- While editing a main Details row, Tab commits its name and opens the next displayed file/folder's
  native editor. Enter commits and stops; Escape cancels the current edit and stops. Prior Tab
  commits remain. Finish at the last item without wrapping.
- Intercept Tab before WinForms dialog navigation so focus remains in the file list. Capture the
  next path before committing, and wait for the current rename to bind before opening its editor.
  Unchanged names advance, while failures reopen the current item with its entered text.
- Preserve extension hiding, virtual rows, row order, scroll behavior and DirectX drawing. Stop a
  queued continuation on Enter/Escape, navigation, disposal or loss of focus, and suppress file
  commands during the transition between editors.
- Run focus-dependent keyboard tests in the existing nonparallel MainForm startup collection so
  other off-screen test windows cannot interrupt a rename sequence by taking focus.
- Deliver 1.8.63 Debug first. An MSI requires a further explicit request after testing.

## 2026-10-28 - Rename in either direction and retain filtered results

- Extend inline rename to Shift+Tab for the previous displayed file or folder. Keep Tab for the next
  item. Commit and finish at either end without wrapping. Enter saves and finishes; Escape cancels
  only the current edit and finishes. Retain earlier commits.
- Use the same keys in filtered results. Keep the query and displayed order, updating renamed rows
  in place. Retain renamed entries even when their new names no longer match until the user
  reapplies the filter. Do not close or repopulate the results after each rename.
- Declare the reusable filtered editor and event wiring in the Designer partial. Perform file I/O
  off the UI thread, capture the adjacent target before committing, and retain focus while awaiting
  completion. Stop continuation on focus loss, navigation, disposal or a changed filter.
- Deliver 1.8.64 Debug for testing before any further explicit request for an MSI.

## 2026-10-28 - Clear filtered selection backgrounds across the full row

- Invalidate the full visible row width for filtered selection and hover changes, including virtual
  selection ranges. Native invalidation can stop at the final column, leaving stale highlighting in
  the trailing area.
- Paint that trailing background from the last displayed subitem as well as DrawItem. Windows can
  request partial cell repaints without another DrawItem callback. Respect reordered columns.
- Repaint only affected rows; preserve the filter, virtual data, selection and scroll position.
  Check retained pixels across selection changes, both themes, active/inactive selection and
  supported DPI scales. Deliver 1.8.65 Debug first; an MSI requires a further explicit request.

## 2026-10-28 - Keep the departed folder selected after going up

- When navigating to a parent or higher ancestor, select its child corresponding to the folder just
  left. Keep that row focused and visible when the managed Details snapshot finishes loading.
- Scope the pending request to the destination path. Consume it once before load-completion
  notifications, cancel it on another navigation or tab activation, and preserve later user
  selections through refreshes. Do not move keyboard focus from another control.
- Cover the actual blank-space double-click, ordinary and virtual rows, explicit and watcher
  refreshes, navigation cancellation and later user selections. Deliver 1.8.66 Debug first.

## 2026-10-28 - Confirm folder merges and explain file-name conflicts during rename

- Share an injected asynchronous rename service between the Details and filtered editors. Show
  folder names, paths and creation dates before merging; default to No. File conflicts and other
  rename problems show an informational dialog. A file-name conflict never replaces a file.
- A confirmed folder merge uses one normal move operation for the immediate contents, retaining
  progress, cancellation and Windows conflict decisions. Carry MergeSourceDirectory in the request;
  validate sibling folders and child sources, reject folder links, and remove the original only when
  empty after success. Keep remaining items on skip, cancellation or failure.
- Use Operations/v3 with its directory-derived broker mutex so older helpers cannot omit merge
  cleanup. Leave v2 work untouched and preserve explicit diagnostic/test queue overrides.
- Keep both dialogs owned by the main form, with RoundedButton controls and DPI layouts in the
  Designer. Wait for asynchronous rename decisions before Tab continuation; a confirmed merge
  finishes native Details renaming. Deliver these changes with the 1.8.66 Debug update.

- Testing correction: filtered merges keep the filter open and Tab continues to the next available
  item. Do not reapply the query or clear the filter when the move finishes. Defer removal of merged
  source rows while another filtered name editor is active, preserve selection and scroll anchors by
  path, and retain originals when a move is skipped or interrupted.

## 2026-10-28 - Isolate merge cleanup when filtering is closed and reopened

- Reset merge tracking before cancelling the filtered editor on exit. Advance a session generation
  so an earlier cleanup cannot modify results or reset work flags in a newly opened filter, even
  when its text and host are the same. File operations continue independently.
- Clear selection and focus before shrinking virtual results; restore surviving items by path. Cover
  repeated Escape/re-entry after Yes and No, normal renames, and a delayed cleanup released after
  the next filter has loaded. Deliver 1.8.67 Debug first.

## 2026-10-28 - Dispatch filter completion through the live panel

- The user reproduced filtering becoming unusable without a folder merge, so merge cleanup alone
  cannot explain the reported failure. A controlled test reproduces an empty filter when its
  continuation is captured by an earlier synchronization context that no longer processes posts.
- Do not capture the ambient context for snapshot loading, filter preparation or native-column
  lookup. Marshal later view-state reads and result publication through the live panel handle.
  Validate request ownership and sort state in the publication callback; retry changed ordering on a
  worker rather than silently dropping the prepared query.
- Retain the column collection when its definitions are equal. Each request releases its own
  cancellation source without clearing a newer request's ownership. Keep filtered rename completion
  on the same explicit panel dispatch path.
- Cover managed and native columns with a deliberately suspended ambient context, plus Tab renames
  near the bottom of a 2,048-folder list followed by repeated filter re-entry. Add Debug request
  tracing for any recurrence. Deliver 1.8.68 Debug first; the user's original sequence still needs
  confirmation in their testing.

## 2026-10-29 - Copy selected archive entries by dragging to folders

- Advertise a versioned, copy-only archive selection payload with a source-view identifier, archive
  path, current archive folder and selected entry paths. Do not extract during drag feedback.
- Route drops from Details, filtered results, the native navigation tree and physical breadcrumb
  segments back to the source archive view through MainForm. Reuse its catalogue and password
  session, validate entry membership, and extract directly into the requested destination on a
  worker. Keep the archive unchanged and preserve selected folder contents relative to the open
  archive folder.
- Keep extraction progress and cancellation in the source view. Ask once to replace all conflicts,
  skip existing files or cancel. Cancelling or closing the archive keeps completed output files.
- Native navigation drops reuse the existing asynchronous ordinary-file operation callback. Resolve
  archive targets through the Shell item under the pointer, with the existing tree-path fallback.
  Breadcrumb targets exclude virtual paths inside archives, retain existing scrolling, and pan near
  the edges during dragging. Deliver the feature in Debug 1.8.69 before any new MSI request.

## 2026-10-29 - Keep native focus requests off the interface thread's wait path

- The supplied event matches a Cross-thread hang at 06:48 on 28 October, shortly after resume. Its
  file version 9796.8853.1.8 maps to 1.8.59; the installed executable is now 1.8.68 and the user is
  unsure whether it has recurred. No matching thread dump is available, so the exact cause remains
  unconfirmed.
- A controlled busy-browser test makes the old FocusShellView block the UI for 820 ms. Queue focus
  work on the owning browser STA and retain request identity, visibility, foreground and UI-focus
  checks so delayed work cannot steal a newer selection's focus. Cover actual focus delivery with
  both idle and busy browser threads.
- Log Windows suspend and resume notifications, the assembly version, visibility/tray state and
  rendering preference. Keep system power notifications free of synchronous Shell work. Actual
  hibernation recovery still requires the user's testing; do not hibernate their machine as a test.

## 2026-10-29 - Show archive-drop progress and refresh extracted files

- Show an owned modeless progress window immediately after dropping archive entries. Display source,
  destination, current item, completed/total item counts and elapsed time, with RoundedButton
  Cancel. Coalesce worker updates on a UI timer; show activity while the first large file is being
  written. Briefly show the outcome before closing. Keep layout and event wiring in the Designer
  partial.
- Preserve ordinary extraction's completed-item progress contract. Offer active-file notifications
  through a separate optional interface, while retaining checked extraction, CRC/password validation
  and temporary-file promotion.
- Dispatch bounded destination updates through a request observer owned by MainForm. Always send a
  final update, including on cancellation or failure, so completed files appear without F5 even if
  filesystem watcher updates are suppressed. Reload relevant managed views and filters, invalidate
  snapshots, and post native refreshes without waiting on their STAs. Keep the displayed folder.
- Deliver Debug 1.8.70 for testing. The latest MSI remains 1.8.68 until explicitly requested.

## 2026-10-30 - Experimental text comparison and reversible merging

- Add an opt-in checkbox in Sync files, persisted as `ExperimentalTextMergeEnabled` (default off).
  Disabling it restores the existing interaction without deleting saved merge backups.
- Compare paired ordinary files in a WinForms viewer with aligned rows, line numbers, block and
  intraline highlights, linked vertical scrolling and independent horizontal scrolling. File
  navigation follows the shown Sync rows. Use a bounded, cancellable Myers diff without new UI
  dependencies; limit files to 2 MB / 20,000 lines and report unsupported inputs explicitly.
- Copy selected blocks into one destination draft. Undo/Redo never write files; Save is explicit.
  Preserve encoding/BOM, existing destination line endings and normalize inserted lines to its
  predominant newline. Check both original hashes under read guards and stage a sibling replacement.
- Keep each pre-save file and a manifest under the local user's `MultiExplorer/MergeBackups` folder.
  Restore works after reopening the viewer and checks the current and backup hashes before replacing
  anything. Preserve backups until the user chooses to remove them. Do not follow file/folder links.
- Refresh saved pairs and their comparison snapshots without clearing the Sync grid. Set their
  actions to Skip before refresh, retaining other actions, sort and category filters.
- Deliver 1.8.74 Debug first. Keep a source and Debug snapshot plus a guarded rollback script in a
  unique local temporary folder so this experiment can be removed. No installer was requested.

## 2026-10-30 - Simplify Sync files and enable text comparison by default

- Remove the experimental checkbox, setting and constructor callback. Always offer Compare & merge
  when a shown result is an ordinary file pair, regardless of any saved experimental preference.
- Use one command row for Compare again, Compare & merge, Actions and Difference filtering. Move
  copy-left-to-right, copy-right-to-left and Skip into the Actions menu. Keep Show all categories in
  the Difference menu and remove its duplicate button. Preserve all per-row actions and filtering.
- Shorten the checksum label and move supporting explanations into tooltips and Help. Keep the
  checksum option and result counts in one compact row so the grid has more space.
- Preserve explicit merge saves, backups and restore. Retain the pre-experiment rollback snapshot
  and update its guarded file manifest for this revision. Deliver 1.8.75 Debug before any MSI.

## 2026-10-30 - Simplify merge backup controls and clarify dark button states

- Remove Open backups from the comparison viewer. Keep automatic pre-save copies and Restore backup,
  including restoration after reopening the viewer; explain the automatic backup in its tooltip and
  Help.
- Correct the shared RoundedButton dark palette: enabled buttons have a clearer outline and normal
  text, while disabled buttons have a subdued outline, parent-coloured fill and readable grey text.
  Apply the same foreground to chevrons. Keep the light palette and use system colours in high
  contrast. Clear stale hover/pressed state when availability changes.
- Deliver 1.8.76 Debug for testing and retain the guarded pre-experiment rollback snapshot.

## 2026-10-30 - Share click-away dismissal between Sync menus

- Reuse the established outside-click filter and control MouseDown observation for both Actions and
  Difference menus. Remove observers when a menu closes or is disposed, preserve the destination
  click, and suppress reopening when that click is on the menu's own source button.
- Keep category multi-selection in Difference. Escape closes either menu; Enter only dismisses
  Difference, while Actions retains normal keyboard activation of its selected command.
- Deliver 1.8.77 Debug for testing and update the guarded rollback manifest for this revision.

## 2026-10-30 - Explain file comparison and support binary files

- Add a short muted label beside the checksum option explaining that double-clicking a file name
  compares source and destination. Retain the compact toolbar and result counts.
- Load file snapshots asynchronously and choose text merging for supported small text, or a
  read-only hexadecimal/ASCII comparison for binary formats, unsupported text encodings and files
  exceeding text-layout limits. Refuse file/folder links and preserve filesystem errors.
- Bound snapshots to 128 MB per file. Compare equal byte offsets, count all differing/missing byte
  positions, and index change regions. Show at most 4,096 sixteen-byte rows at once; use page
  buttons and Previous/Next change to navigate the entire snapshot without creating millions of grid
  rows.
- Highlight each differing byte in both hex and ASCII. Hide text-merge controls in binary mode and
  restore them on text-file navigation. Binary comparison never writes either file or creates a
  merge backup. Allow closing during loading to cancel background I/O.
- Deliver 1.8.78 Debug for testing and retain the guarded pre-feature rollback snapshot.
