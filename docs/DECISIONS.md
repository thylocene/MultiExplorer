# MultiExplorer — Decision Log

Durable decisions and conventions, newest first. Record choices that future
sessions should keep consistent — not routine edits. Read this before changing
versioning, the installer flow, or address-bar behaviour.

## 2026-10-18 — UI-thread marshaling for list binds (DirectX crash follow-up)

**Scope:** `ManagedDetailsListView` async paths; applies to any future async
code that touches WinForms control state.

Two defects were fixed together after the DirectX feature shipped:

- **`LvmGetCountPerPage` was `0x1008`, which is `LVM_DELETEITEM`** — every
  per-frame rows-per-page query deleted a row. Now `0x1028`
  (`LVM_GETCOUNTPERPAGE`). Check `NativeMethods` constants against the
  winuser/commctrl headers before trusting them.
- **Bind continuations ran on thread-pool threads.** The ambient WinForms
  `SynchronizationContext` is only installed while WinForms owns the thread's
  message loop and is uninstalled when a loop exits (tests pump with
  `Application.DoEvents`), so `await sortTask` / `await Task.Run(...)` resumed
  inline on the pool. Binding the ListView from there races the UI thread's
  message processing: corrupted managed/native row counts, NREs inside
  `Items.Clear()`/`WM_DESTROY`, phantom `BeginUpdate` windows.

**Rule:** never trust the ambient `SynchronizationContext` in this control.
`LoadDirectoryAsync` and `BindWhenSortedAsync` funnel every control-state step
through `RunOnUiThreadAsync(Action)`, which runs the action synchronously when
already on the UI thread and otherwise **posts the action itself** via
`BeginInvoke`. Do not "hop" by awaiting a `TaskCompletionSource` completed on
the UI thread — the runtime may re-dispatch that continuation to the pool
(inlining is rejected when a non-default sync context is current), which
quietly defeats the hop. Contract: all control access belongs inside the
action; after `await RunOnUiThreadAsync(...)` only state-machine completion is
allowed, on any thread.

- The `WndProc` catch (logs message id + `ProbeListState()` full state, then
  rethrows) is permanent diagnostics, not a workaround.
- Verified by `Direct3DStressReproTests.Direct3D_FocusChurnAfterRepopulateDoesNotThrow`
  with zero app-log entries for the run.

## 2026-10-18 — Recycle Bin in the address bar

**Scope:** Path-bar button + dropdown only. MultiExplorer panes do not browse the
Recycle Bin, because the panes use `ExplorerHost.NavigateTo`, which requires
`Directory.Exists` and therefore cannot open shell-namespace paths.

- **Button:** a leading trash-can glyph in `PathBar` using Segoe Fluent Icons /
  Segoe MDL2 Assets `0xE74D`, not a shell stock icon, for DPI crispness and theme
  consistency. Tooltip "Recycle Bin".
- **Menu items:** `Open Recycle Bin`, `Restore all items`, `Empty Recycle Bin`.
- **Open:** launch a separate Explorer window via `explorer.exe /n,` with the
  Recycle Bin namespace path `::{645FF040-5081-101B-9F08-00AA002F954E}`
  (equivalently `shell:RecycleBinFolder`). Verified window title:
  "Recycle Bin - File Explorer".
- **Empty:** `SHEmptyRecycleBin(owner, null, 0)` so Windows shows its own
  confirmation and progress UI. A cancelled prompt returns `S_FALSE` (1) and is
  treated as completed, not a failure.
- **Restore all:** get the Recycle Bin namespace folder's `IContextMenu` and
  invoke the canonical shell verb `undelete` by ordinal through
  `ShellContextMenu.TryHandleCanonicalShellCommand`. Rejected
  `Shell.Application` `InvokeVerb("ESTORE")` / `"Restore"` — it does **not**
  restore items.
- **Enablement:** query `SHQueryRecycleBin` every time the menu opens; disable
  "Restore all items" and "Empty Recycle Bin" while the Bin is empty.
- **Flow:** `PathBar.RecycleBinActionRequested` →
  `PanelView.RecycleBinActionRequested` → `MainForm.OnRecycleBinActionRequested`,
  matching the existing `HistoryRequested` pattern. Restore-all refreshes both
  panes on success; empty needs no refresh.
- **Canonical verbs confirmed on this machine:** Recycle Bin root → `empty`;
  Recycle Bin item → `undelete` (display label "R&estore"). `GCS_VERBW` is
  required for localized-safe verb lookup.
- **Files:** `RecycleBinAction.cs`, `RecycleBinService.cs`, `PathBar.cs`,
  `PanelView.cs`, `MainForm.cs`, `NativeMethods.cs`.

## 2026-10-18 — Versioning and release process

- `Directory.Build.props` `<Version>` is the single source of truth. It drives the
  About dialog (read at runtime from the assembly version), the MSI
  `ProductVersion`, and the identity-package versions. Do not hardcode the
  version anywhere else.
- When bumping the version, also update:
  - `release_notes.txt` — add a new top section with the version, release date,
    and Highlights.
  - `MultiExplorer.Help.html` — the footer `MultiExplorer <version> Help · Updated <date>`
    (also embedded into the exe as offline Help).
  - `BUILD_SUMMARY.txt` — informational version and date stamps.
- `PERFORMANCE_*.md` / `PERFORMANCE_REPORT.txt` state "1.8.18+", meaning
  "1.8.18 and later"; they do not need bumping.
- Generated copies under `obj/` and `bin/` refresh themselves during builds.

**Release flow:** bump the version → build Debug (for testing) → when the user
explicitly asks for an installer, run `Build-Installer.ps1` (Release publish +
WiX 4 MSI + payload validation + signing with the existing self-signed
`CN=MultiExplorer` certificate). The versioned MSI lands in
`MultiExplorer.Installer\bin\Release\en-US\` as `MultiExplorer-Setup-<version>.msi`.

## 2026-10-18 — Working preferences reaffirmed

- After adding functionality, always produce the standard Debug build first so
  the user can test it, at
  `C:\Projects\MultiExplorer\bin\Debug\net8.0-windows10.0.18362.0\`.
- Do not build an installer package unless the user explicitly requests one.


## 2026-10-18 - Optional DirectX row rendering

- New settings checkbox "Use DirectX rendering for the file list
  (GPU-accelerated rows)" (`AppSettings.UseDirect3DRendering`, default off).
  Plumb: `AppSettings` -> `SettingsDialogState` -> `SettingsForm` (Appearance
  group) -> `MainForm.ShowSettingsAsync` + ctor startup propagation ->
  `PanelView.SetDirect3DRendering` -> `ManagedDetailsListView.SetDirect3DRendering`.
- Implementation: a transparent, non-activating WS_CHILD overlay hosted inside
  `ManagedDetailsListView` owns a D3D11 flip-model swap chain
  (`SwapEffect.FlipSequential`, `B8G8R8A8_UNorm`, `AlphaMode.Ignore` - the
  combination DXGI accepts for a Win32 HWND; the Direct2D surface render
  target must declare the same format and alpha mode) plus a Direct2D/DirectWrite
  painter. The overlay covers only the rows area (header and scroll bars stay
  GDI), reports `WM_NCHITTEST` as `HTTRANSPARENT`, and repaints from the
  list-view's `WM_PAINT`, so input, selection, and context menus are unchanged.
- The renderer core (device, DXGI/D2D/DWrite factories) is created off-thread
  via `Task.Run`; the swap chain attaches on the UI thread (`Invoke` fallback
  when no ambient WinForms synchronization context is captured).
- GDI owner-draw (`OnDrawItem`/`OnDrawSubItem`) returns early while the surface
  is active. The overlay is suspended during inline rename and while grouping
  is active, and any failure (no device, device loss, attach failure) tears it
  down so the GDI path resumes seamlessly. Icon bitmaps are cached per
  `_rowHeightImageList` generation (`_iconCacheGeneration`, bumped in
  `TryAddRowIcon`/`UpdateRowHeight`).
- First NuGet dependencies of the project: `Vortice.Direct3D11` 3.8.3 +
  `Vortice.Direct2D1` 3.8.3 (`AllowUnsafeBlocks` was already enabled).
- Tests: `Direct3DRenderingTests` (toggle lifecycle on/off/re-on + settings
  default) and the settings checkbox round-trip in `SettingsFormTests`.

## 2026-10-18 - Runtime payload consistency guard (1.8.20 regression fix)

- Root cause of the 1.8.20 permanent-delete regression ("operation host did
  not acknowledge the request before the startup timeout"): SharpGen.Runtime
  2.4.2-beta (a transitive Vortice dependency for the DirectX renderer)
  declares System.Text.Json 9.0.1. In a self-contained publish, NuGet wins
  over the runtime pack whenever its version is higher, so the .NET 9
  System.Text.Json.dll (plus System.Text.Encodings.Web.dll; System.IO.Pipelines
  followed the same path) overwrote the pinned 8.0.31 runtime pack copies in
  the publish output. The operation host shares the install folder, loaded the
  .NET 9 assemblies on .NET 8, and failed silently on every request path.
  Neither Vortice nor SharpGen references System.Text.Json at all.
- Durable decisions:
  - `MultiExplorer.csproj` pins `System.Text.Json`, `System.Text.Encodings.Web`,
    and `System.IO.Pipelines` 9.0.1 with `ExcludeAssets="all"` so the
    framework's own copies are always used. Do not remove these pins without a
    replacement mechanism.
  - `Build-Installer.ps1` validates the publish payload against the pinned
    runtime packs (every framework-named assembly must match the pack's file
    version) and fails the build on any mismatch. This check must stay.
  - `Package.wxs` contains a `RemovePoisonedRuntimeAssemblies` component that
    deletes `System.Text.Json.dll`, `System.Text.Encodings.Web.dll`, and
    `System.IO.Pipelines.dll` from the install folder before InstallFiles.
    This is required because Windows Installer keeps existing files whose file
    version is higher than the incoming one - without it, machines infected
    by the 1.8.20 payload keep the broken .NET 9 assemblies through any
    in-place upgrade.
  - A plain `dotnet publish` does not delete files that left the dependency
    closure; always start installer publishes from a wiped publish directory
    (Build-Installer.ps1 already does this).
