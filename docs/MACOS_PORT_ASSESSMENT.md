# MultiExplorer macOS port assessment

Assessed: 15 December 2026. Based on the current working tree, including existing uncommitted changes. This is a source and documentation investigation; no application code, project targets, versions, or installer behavior were changed, and no macOS build was executed.

## Recommendation

Build a separate **Avalonia macOS desktop application**, sharing extracted C# services with the existing Windows application. Keep the current WinForms application during the migration. A shared Windows/macOS UI can be considered later, after the Mac application proves its file-list performance and native integration.

This is feasible, but it requires a new presentation layer and substantial operating-system integration. Changing the runtime identifier to `osx-arm64` will not port the current application. WinForms, Windows Explorer hosting, Direct3D rendering, and the bundled Windows preview host are fundamental dependencies.

Avalonia is the best initial fit if preserving the C# investment and a similar dual-pane interface are the priorities. Swift with AppKit/SwiftUI is the stronger alternative if the overriding goal is an independently designed, native Mac application and less shared code is acceptable.

## Findings in this repository

| Area | Evidence | Port consequence |
| --- | --- | --- |
| Main application | `MultiExplorer.csproj:5` targets `net8.0-windows10.0.18362.0`; line 7 enables WinForms; line 38 selects `win-x64`. The project also references the Windows Desktop WPF framework. | A separate Mac application project is required. The current project cannot simply be retargeted. |
| Explorer hosting | `ExplorerHost.cs` embeds `IExplorerBrowser` and uses Shell COM interfaces and Windows child-window handles. `PanelView.cs` coordinates those hosts. | Build the folder browser, selection, navigation, commands, and context menus in the new UI. Do not base the plan on embedding Finder. |
| Managed Details view | `ManagedDetailsListView.cs:22` inherits Windows Forms `ListView`. Its own documentation says the native ExplorerBrowser remains underneath it. | Its behavior and some data preparation can inform the new list, but the control itself is not portable. |
| Rendering | `Direct3DPaneRenderer.cs` uses Vortice Direct3D11, Direct2D, DirectWrite, GDI images, and Windows Forms types. | Replace rendering with the new UI framework's facilities. Establish performance with a prototype before recreating custom rendering. |
| File operations | `MultiExplorer.OperationHost` targets `net8.0-windows` with WinForms. `ShellFileOperation.cs` uses COM; `NativeFileCopy.cs` uses `CopyFile2` and other Windows APIs. | Reuse request/progress/error concepts, then implement a Mac operation backend and progress UI. |
| Built-in previews | `MultiExplorer.ViewerHost` targets .NET Framework 4.6.2 and references WPF, Windows WebView2, and QL-Win QuickLook binaries. `FirstPdfPagePreview.cs` uses `Windows.Data.Pdf`. | Replace this pipeline on macOS. The bundled QL-Win project is distinct from Apple's Quick Look framework. |
| Archive creation | `ArchiveCreationService.cs:25` names the bundled `ThirdParty/7-Zip/x64/7za.exe`. | Provide a Mac archive writer or an appropriate managed implementation; do not copy the Windows executable. |
| Shell features | `ShellContextMenu.cs`, `QuickAccessService.cs`, `StartPinService.cs`, `FileSharingService.cs`, `StartupManager.cs`, `RecycleBinService.cs`, and related modules implement Windows behavior. | Implement Mac equivalents where useful and explicitly scope platform-only features. |
| Tests | `MultiExplorer.Tests.csproj` targets Windows and references the complete application. | Extract portable service tests into an independent test project; retain Windows UI tests separately. |

The scan found **52 application/helper C# files declaring native imports or COM interfaces**, excluding third-party code, tests, and diagnostic tools. This understates the total coupling because other files call the central wrappers. It is not a measured percentage of code that must be rewritten.

## What can be reused

These are candidates for extraction, not assemblies already proven portable:

| Candidate | Expected work |
| --- | --- |
| `TextDiffService.cs`, comparison models, `DifferenceOverviewData.cs` | Strong candidates for largely direct reuse. Keep drawing and controls outside the core. |
| `FileComparisonService.cs`, `FolderComparisonService.cs`, `TextMergeFileService.cs` | Preserve comparison, hashing, encoding, staging, and conflict-detection logic. Audit path identity, replacement behavior, metadata, and backup naming. |
| `FileSearchService.cs`, `FileSearchQuery.cs`, `FileSearchDates.cs`, `SearchHitArchive.cs` | Reuse parsing, matching, streaming, and progress logic. Remove the dependency on `ExplorerHost.IsNetworkPath`; review Windows encoding fallbacks and path comparison. |
| `ArchiveCatalog*.cs`, archive options and password/session models | Reuse format handling and policies after separating UI/platform dependencies. Review entry-name identity and extraction destination rules. |
| `DirectorySnapshotCache.cs`, `FileSystemMetadata.cs` | Reuse snapshot models and ordinary enumeration. Replace native incremental reads in `DirectorySnapshotChanges.cs` and remove Shell-dependent network classification. |
| `OperationContracts.cs`, `OperationMetrics.cs`, error aggregation and conflict policies | Preserve useful contracts and policies while separating WinForms confirmation and execution. |
| `AppSettings.cs`, `SettingsManager.cs` | Reuse JSON persistence and relevant preferences. Separate Windows virtual-key constants, window state, platform locations, and startup integration. |

For example, `TextMergeFileService` currently uppercases a full path to derive a backup identity, and folder/archive dictionaries commonly use `OrdinalIgnoreCase`. Those assumptions need explicit policies before reuse on case-sensitive storage.

Do not put an unchanged copy of every service into a library and call it portable. Some apparent service code still references `ExplorerHost`, native filesystem helpers, or Windows constants.

## Framework choices

| Choice | Fit for this application | Main tradeoff |
| --- | --- | --- |
| **Avalonia + C#** | Recommended starting point: desktop UI, Windows and macOS support, retained C# services, and native Mac view embedding where needed. | Rebuild the UI and add Mac adapters. macOS integration and list performance still need validation. |
| **Swift + AppKit/SwiftUI** | Best fit for a separate application designed around Mac conventions. AppKit can handle desktop file lists and native preview integration. | Rewrite more behavior or maintain a bridge/process boundary to shared .NET services. Highest duplication if both apps evolve independently. |
| **.NET MAUI** | Official macOS support is through Mac Catalyst; C# services remain reusable. | For this desktop-heavy file manager, assess Catalyst's interaction model and native integration before choosing it. It does not preserve the existing WinForms UI. |
| **Electron/Tauri + a new web UI** | Technically possible, particularly for a team already invested in web UI. | Adds a new UI stack and possibly a service/IPC boundary without recovering the existing WinForms interface. Little advantage for this repository. |

Avalonia's core is MIT-licensed. Commercial Avalonia products are separate choices; the assessment does not assume a paid migration product. Avalonia XPF targets WPF migration, whereas the main MultiExplorer interface is WinForms.

Microsoft documents WinForms as a Windows desktop framework. Avalonia documents Windows/macOS desktop support, Apple Silicon and Intel architectures, and native `NSView` hosting. These capabilities make Avalonia a candidate; they do not establish performance for this application. See sources below.

## Suggested architecture

```text
MultiExplorer.Core
  Comparison, diff/merge, search, archive policies, models, operation contracts
  No WinForms, WPF, Windows Shell, HWNDs, or platform drawing types

Existing MultiExplorer Windows application
  Current WinForms UI and Windows adapters
  Adopts extracted core services incrementally

MultiExplorer.Mac
  Avalonia dual-pane UI, tabs, breadcrumbs, virtualized lists, dialogs
  Mac adapters for icons, open/reveal, Trash, previews, and file operations

MultiExplorer.Core.Tests
  Runs on Windows and macOS without loading either desktop UI
```

Use constructor-injected interfaces at actual platform boundaries, such as file operations, path identity, previews, platform actions, and metadata. Keep filesystem entry models independent of controls. Avoid trying to make `ExplorerHost` itself the shared abstraction: its current responsibility is Windows Shell hosting.

For the new Mac executable, use a supported .NET release, such as **.NET 10 LTS**. The current Windows app is .NET 8; a .NET 10-only core cannot be referenced by it. An interim `net8.0` core library can be consumed by both the current .NET 8 Windows executable and a .NET 10 Mac executable. That library target does not force the Mac executable to run on .NET 8. Upgrade the Windows executable's runtime as a separate, validated change. Microsoft's current policy lists .NET 8 support as ending on 10 November 2026.

## Mac-specific behavior to design

1. **Folder browsing and performance.** Implement an application-owned browser over filesystem snapshots. Preserve virtualization, cancellation, incremental updates, and bounded icon/thumbnail caches. Navigation must remain responsive on slow or disconnected volumes. Native open/save panels and Quick Look supply specific functions, not the entire existing Explorer host.
2. **Path identity.** Support case-sensitive and case-insensitive volumes, Unicode filename equivalence, `/` paths, symlinks, and mounted volumes. Use volume-aware policies for identity and collision decisions; a single global case-insensitive comparer is insufficient. Archive entry identity needs its own policy, independent of the host volume.
3. **Copies, moves, and deletion.** Preserve cancellation, progress, conflict review, destination preservation, and error summaries. Define metadata handling for permissions, executable bits, extended attributes, resource forks, links, timestamps, and cross-volume moves. Do not assume a byte-copy implementation preserves Finder behavior. Use the native Trash API rather than treating deletion as `File.Delete`. Windows Shell undo needs a separately designed Mac equivalent if retained.
4. **Icons and application actions.** Use Mac services, for example `NSWorkspace`, for icons and opening files. Recreate relevant context-menu actions. Windows Shell extensions, Quick Access, Start menu pinning, `.lnk` files, and Windows share-management dialogs do not transfer directly.
5. **Previews.** Start with Apple's `QLPreviewPanel` for a floating preview. Consider `QLPreviewView` embedded through a native-view host for the preview pane. Validate focus, keyboard routing, lifecycle, and supported formats in the spike. Apple's preview panel is shared within an application, so it does not automatically reproduce the current multiple-viewer-window behavior. Assess PDF, Office, Markdown, archives, and media individually; native Quick Look is not a promise of format parity with the bundled QL-Win engine. Keep additional renderers isolated where useful.
6. **Network and cloud locations.** Initially browse SMB volumes already mounted by macOS. Map connection/reconnection to Mac facilities rather than carrying over UNC paths, drive letters, WNet calls, and Windows sharing administration. Handle permission denial, offline mounts, and cloud placeholders without blocking the UI. Any live share testing must use a disposable share designated for this task.
7. **Mac interaction and accessibility.** Adopt Command-key shortcuts, the application menu, Finder-oriented actions, Retina scaling, VoiceOver support, and Mac window behavior. Preserve the dual-pane concept without reproducing Windows-only input assumptions.
8. **Permissions and persistence.** Distinguish normal filesystem errors, privacy permission restrictions, and sandbox restrictions. Direct distribution does not bypass macOS privacy permissions. If sandboxed distribution is later selected, user-selected locations and persistent access/bookmarks become explicit design requirements.

Apple documents case-sensitive and case-insensitive APFS variants, `NSWorkspace` actions, Quick Look preview APIs, Trash, and App Sandbox; links are provided below.

## Distribution and hardware

Start with a directly distributed `.app` in a `.dmg`, signed with an **Apple Developer ID Application** certificate and notarized, including the required hardened-runtime configuration. Sign and validate bundled native libraries and helper executables as well. The existing self-signed Windows certificate and MSI/WiX pipeline cannot supply this Mac distribution identity.

Start testing on Apple Silicon. Add a separate `osx-x64` package if Intel support is required; both application and native dependencies need compatible builds. A universal package is an additional packaging task, not a consequence of publishing once. Establish the minimum supported macOS version against the selected .NET runtime, Avalonia release, and native preview APIs.

Avalonia can cross-compile its normal desktop app from Windows, but plan for a real Mac, Xcode command-line tooling, and macOS CI for native bridges, integration tests, signing, notarization, and Gatekeeper checks. A real Mac is also required to assess Finder drag/drop, permissions, preview focus, accessibility, Retina behavior, and network-volume behavior adequately.

Prefer direct distribution for the first release. The Mac App Store requires App Sandbox, which changes broad filesystem access and adds scope for a file manager. Choosing direct distribution does not remove signing, notarization, or privacy-permission work.

## Incremental delivery plan

### 1. Prove the difficult parts first

Time-box a feasibility prototype to roughly **1–2 engineer-weeks**, assuming access to a Mac and familiarity with the chosen tools:

- Show two panes with tabs, breadcrumbs, a virtualized Details list, selection, and keyboard navigation.
- Measure enumeration, scrolling, sorting, and memory on locally generated large folders; check repeated navigation and cancellation.
- Open/reveal files, show native icons, preview representative PDF/image/Office files, and test Finder drag/drop in both directions.
- Copy, cancel, handle a conflict, rename, and move to Trash using disposable local fixtures.
- Exercise case-sensitive storage and sample extended attributes/permissions. Validate framework-to-native preview hosting and focus handling.
- Produce a test Mac app bundle and record limitations. Do not integrate the prototype into the Windows UI or change Windows installer behavior.

Acceptance should cover data preservation and responsiveness as well as visual similarity. If native preview hosting or the file-list behavior is unsuitable, decide between an alternate control approach and a native AppKit frontend before expanding scope.

### 2. Extract and validate shared services

Move one coherent service group at a time with its behavioral tests. Remove platform calls and drawing types from the shared project. Add Mac cases for path identity, Unicode names, links, replacement, archive collisions, and metadata. Keep current Windows tests running against the extracted implementation.

### 3. Ship a focused first version

Initial scope: dual panes, tabs/history/favorites, Details view, filtering, search, new folder, rename, copy/move with progress and conflict handling, Trash, comparison, basic archive browsing/extraction, native previews, and settings.

Defer exhaustive view modes, full preview-format parity, complex sync/merge UI, advanced archive writing, Windows-equivalent shell integration, network-share administration, global shortcuts, and an application-wide undo system until the first version is stable.

### 4. Add broader parity and release validation

Expand format support and advanced operations based on demand. Validate upgrades, permissions, crashes, recovery, signed payloads, and clean-machine launch on the supported Mac/OS matrix. Decide separately whether migrating the Windows UI to the shared frontend is worthwhile.

## Planning estimate and limitations

For one experienced full-time developer, a reasonable initial planning allowance is:

| Milestone | Rough elapsed effort |
| --- | --- |
| Feasibility prototype | 1–2 weeks |
| Usable first Mac version with the focused scope above | Approximately 3–5 months total, including core extraction and Mac testing |
| Broad parity with today's preview, operation, sync/merge, archive, and integration behavior | Approximately 6–12+ months total |

These are engineering judgment, not measured delivery commitments. Familiarity with Avalonia/macOS, native bridging, metadata-preserving operations, required preview formats, Intel support, and quality expectations can move the estimates substantially. Re-estimate after the spike; source counts cannot establish a reliable code-reuse percentage.

This investigation did not compile an extracted core, benchmark Avalonia, test a Mac, run the existing Windows test suite, or change application behavior. The recommendation is supported by source inspection and current platform documentation; runtime feasibility remains the first prototype's purpose. No Debug build or installer is needed for this documentation-only investigation.

## Official references checked

- [Microsoft: Windows Forms overview](https://learn.microsoft.com/en-us/dotnet/desktop/winforms/overview/)
- [Avalonia: supported platforms and architectures](https://docs.avaloniaui.net/docs/overview/supported-platforms)
- [Avalonia: macOS integration and native view hosting](https://docs.avaloniaui.net/docs/platform-specific-guides/macos)
- [Avalonia: MIT license](https://github.com/AvaloniaUI/Avalonia/blob/master/licence.md)
- [Avalonia XPF: WPF migration scope](https://avaloniaui.net/xpf)
- [Microsoft: .NET MAUI supported platforms](https://learn.microsoft.com/en-us/dotnet/maui/supported-platforms)
- [Microsoft: .NET support policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)
- [Apple: QLPreviewPanel](https://developer.apple.com/documentation/quicklookui/qlpreviewpanel)
- [Apple: QLPreviewView](https://developer.apple.com/documentation/quicklookui/qlpreviewview)
- [Apple: NSWorkspace](https://developer.apple.com/documentation/appkit/nsworkspace)
- [Apple: moving an item to Trash](https://developer.apple.com/documentation/foundation/filemanager/trashitem(at:resultingitemurl:))
- [Apple: APFS filename and case-sensitivity behavior](https://developer.apple.com/library/archive/documentation/FileManagement/Conceptual/APFS_Guide/FAQ/FAQ.html)
- [Apple: notarizing macOS software before distribution](https://developer.apple.com/documentation/security/notarizing-macos-software-before-distribution)
- [Apple: App Sandbox](https://developer.apple.com/documentation/security/app-sandbox)

The web search tool was unavailable during the investigation; official pages were retrieved directly over HTTPS. For Apple documentation rendered with JavaScript, the corresponding documentation JSON was inspected.
