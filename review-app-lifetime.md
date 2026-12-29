# Review: application lifetime and shared UI chrome

Scope: `Program.cs`, `MainForm.cs` + partials, `TabBar.cs`, `CommandBar.cs`, `PathBar.cs`,
`ThemeManager.cs` / `ThemeColors.cs` / `ThemeNative.cs` / `ThemeRegistration.cs` /
`ThemedMessageBox.cs` / `ThemedMessageDialog.cs`, `SettingsForm.cs`, `SettingsManager.cs`.
Read-only review; no source file was modified.

---

## 1. "Wait then exit" keeps arming the auto-exit after the user reopens the window

**Severity: High** — `MainForm.cs:937-943` (and `944-952`), `MainForm.cs:1427-1433`,
`MainForm.cs:1136-1160`

```csharp
case OperationExitChoice.WaitInTray:
    e.Cancel = true;
    _forceClose = false;
    _exitWhenOperationsComplete = true;
    HideMainWindowToTray();
```

```csharp
private void OnOperationsBecameIdle(object? sender, EventArgs e)
{
    if (!_exitWhenOperationsComplete || ActiveOperationCount > 0) return;
    _exitWhenOperationsComplete = false;
    _skipOperationPrompt = true;
    _forceClose = true;
    Close();
}
```

**Trigger:** a copy/move/compression is running, the user closes the window and picks
**"Wait then exit"** (or **"Cancel then exit"**) in `OperationExitDialog`. The app hides to the
tray. The user then reopens it from the tray icon, the tray menu, or the global hotkey
(`ShowMainWindow`, `MainForm.cs:1136`) and carries on browsing.

**Consequence:** `_exitWhenOperationsComplete` is never cleared on restore —
`ShowMainWindow` / `ShowPreparedMainWindow` / `HideMainWindowToTray` do not touch it, and the
operation manager keeps accepting new work (`AcceptingNewOperations` stays `true` on this path).
When the queue next drains, `OnOperationsBecameIdle` sets `_forceClose = true` and closes the
application underneath the user, with no prompt, while the window is visible and in use. Any
operation finishing later (including a newly started one) triggers it.

**Existing tests:** `MultiExplorer.Tests/ArchiveLifetimeTests.cs:87` and `:93` explicitly write
`_exitWhenOperationsComplete = false` by reflection before completing the operation, precisely so
the harness is not closed. No test asserts the behaviour after a tray restore.

**Confidence:** Confirmed by reading the code.

---

## 2. `MainForm.Dispose` does not undo what the constructor registered; only `OnFormClosing` does

**Severity: Medium** — `MainForm.cs:992-1009` versus `MainForm.cs:1014-1040`

```csharp
// OnFormClosing, the only place this happens:
Application.RemoveMessageFilter(this);
_trayIcon.Visible = false;
_trayIcon.Dispose();
_pathPollTimer.Dispose();
_statusClearTimer.Dispose();
AppLog.MessageLogged -= OnLogMessage;
```

`Dispose(bool)` releases `_historyLifetime`, `_keyboardShortcutsForm`, `_startupNotification` and
`_operations`, but never the notification icon, `_trayMenu`, the two `System.Windows.Forms.Timer`
instances, the `AppLog.MessageLogged` static subscription or the `Application` message filter
added in the constructor (`MainForm.cs:255`, `291`).

**Trigger / consequence:** any teardown that does not run `OnFormClosing` to its final block leaves
a tray icon in the notification area and keeps the form rooted by the static `AppLog.MessageLogged`
event and by `Application`'s filter list. Reachable paths: an exception thrown by an earlier
statement in `OnFormClosing` (the `OperationExitDialog`, `_archiveNotifier.Dispose()`), and any host
that constructs and disposes `MainForm` without closing it. The test project already works around
exactly this: `MultiExplorer.Tests/MainFormStartupTests.cs:465-474`
(`DisposeNonControlResources`) disposes `_pathPollTimer`, `_statusClearTimer`, `_trayIcon`,
`_trayMenu`, unsubscribes `AppLog.MessageLogged` and calls `Application.RemoveMessageFilter`
by hand. The normal `WindowsShutDown` close *does* reach the cleanup block (the guard at
`:967` exempts it), so ordinary shutdown is fine.

**Confidence:** Confirmed by reading the code (the test helper demonstrates the gap).

---

## 3. Status-bar logging can run on a background thread before the form has a handle

**Severity: Medium** — `MainForm.cs:2209-2227`, subscription at `MainForm.cs:291`

```csharp
private void OnLogMessage(LogEntry entry)
{
    if (InvokeRequired)
    {
        try { BeginInvoke(() => OnLogMessage(entry)); }
        catch (InvalidOperationException) { }
        return;
    }
    ...
    _statusClearTimer.Stop();
    ShowStatus(entry);
    if (entry.Severity == LogSeverity.Warn) _statusClearTimer.Start();
}
```

`AppLog.MessageLogged` is documented to fire on the calling thread ("Subscribers must marshal to
the UI thread themselves if needed", `AppLog.cs`), and `Control.InvokeRequired` returns **false**
while no handle exists, so the guard does not marshal anything until the window is created. The
constructor subscribes at `:291` and then starts `SynchronizeStartupRegistrationAsync()` on the
thread pool at `MainForm.cs:373-380`; the form's handle is only created later, when
`Application.Run` shows it (`Program.cs:134-140`).

**Trigger:** a `Warn`/`Error` logged from any background thread during that window — e.g. the
start-with-Windows registration failing (`"Could not synchronize the start-with-Windows
preference."`).

**Consequence:** `ToolStripStatusLabel` properties are mutated from a pool thread and
`_statusClearTimer.Start()` creates its native timer on that thread, so the 30-second auto-clear
never fires (the warning sticks) and the strip's layout state is written without synchronization.

**Confidence:** Likely (the race window and the missing marshalling are in the code; observing a
corrupted strip needs a runtime repro).

---

## 4. Exit withdraws the broker reservation *after* handing the single-instance mutex over

**Severity: Medium** — `Program.cs:76-91` with `Program.cs:134-141`

```csharp
SetBrokerReservation(reserved: true);
try { RunUi(startedWithWindows, activationPath, ReleaseMainWindowMutex); }
finally
{
    ReleaseMainWindowMutex();
    SetBrokerReservation(reserved: false);   // RequestBrokerRelease()
}
```

```csharp
form.FormClosed += (_, _) => mainWindowClosed();   // releases the mutex here
using var context = new ViewerApplicationContext(form);
```

The mutex is released from `FormClosed`, deliberately early, because
`ViewerApplicationContext.CompleteExitAsync` keeps the message loop alive while viewers and
compression finish (`ViewerApplicationContext.cs:21-32`). `Application.Run` therefore returns
seconds later, and only then does the `finally` write `broker.release`. The reservation flag is a
single shared file with no reference counting (`OperationContracts.cs:669-677`).

**Trigger:** the user exits MultiExplorer and immediately relaunches it (or launches it from a
folder pin) while the old process is still shutting its viewers down.

**Consequence:** the new instance acquires the mutex and calls `CancelBrokerRelease()`; the old
process then re-creates `broker.release`, so the resident operation host exits even though a live
instance wants it kept warm. The next copy/move pays a cold host start. Queued work is not lost —
`FileOperationStore.WriteRequest` deletes the marker when publishing a request. Secondary nit on
the same code: the `catch` filter at `Program.cs:101` only covers `IOException` and
`UnauthorizedAccessException`, so any other failure of `RequestBrokerRelease` escapes from a
`finally` at the very end of `Main`.

**Existing tests:** `MultiExplorer.Tests/OperationBrokerReuseTests.cs:208-241` covers the marker
semantics (`RequestBrokerRelease` / `CancelBrokerRelease` / `WriteRequest`), not the
overlapping-instance ordering.

**Confidence:** Confirmed by reading the code for the ordering; Likely for the host actually
exiting (depends on the broker's poll timing).

---

## 5. Closing can be cancelled indefinitely if operation discovery never completes

**Severity: Medium** — `MainForm.cs:917-927` with `MainForm.cs:889-910`

```csharp
if (!_skipOperationPrompt && userRequestedExit
    && e.CloseReason != CloseReason.WindowsShutDown && !_operations.InitialDiscoveryComplete)
{
    e.Cancel = true;
    if (!_checkingInitialOperationsBeforeClose) { ...; _ = CloseAfterInitialOperationDiscoveryAsync(); }
    return;
}
```

`CloseAfterInitialOperationDiscoveryAsync` only re-issues `Close()` when
`_operations.InitialDiscoveryComplete` has become true, and there is no timeout or escape hatch.
`OperationManager.ReadStates` clears `_discoveryPending` at its start (`OperationManager.cs:637`)
but sets `_initialDiscoveryComplete` only at its end (`:798`), and
`OperationManager.RefreshStatesAsync` short-circuits to `Task.CompletedTask` once
`!_discoveryPending && _states.Count == 0 && DateTime.UtcNow < _nextArtifactCleanupUtc`
(`:553`), where the cleanup interval is one hour.

**Trigger:** any exception escaping `ReadStates` during the first poll (the per-operation loop and
`CleanupExpiredOperationArtifacts` are the unguarded parts; `DiscoverExistingOperations` swallows
its own exceptions).

**Consequence:** every later close request — window **X**, Ctrl+Q, tray **Exit** — is cancelled and
does nothing at all (no dialog, no log entry on the repeat attempts), for up to an hour. Only a
Windows shutdown, which is exempted at `:918`, or killing the process gets out.

**Confidence:** Likely / needs runtime check. The "cannot exit" logic is confirmed by reading;
I could not point to a guaranteed throw site inside `ReadStates`, so the entry condition is the
uncertain part. The cheap fix is independent of that: treat a failed/absent discovery as "no
operations" after one attempt instead of cancelling the close forever.

---

## 6. Address-bar Recycle Bin menu is recreated and never disposed

**Severity: Low** — `PathBar.cs:1116-1129`

```csharp
var menu = new ContextMenuStrip { Font = _font };
menu.Items.Add("Open Recycle Bin", null, ...);
...
menu.Show(this, new Point(_binHit.Left, Height));
```

**Trigger:** clicking the Recycle Bin glyph in the address bar; repeatable.

**Consequence:** a new `ContextMenuStrip` (window handle, items, renderer assigned by
`ThemeManager.ApplyToolStrip`) is created per click and never disposed — unlike the `Form`-derived
popups in this file and in `CommandBar`, which `Close()` does dispose. The handles accumulate for
the lifetime of the process. `MainForm._trayMenu` (`MainForm.cs:330`) is likewise never disposed,
but it is a single long-lived instance.

**Confidence:** Confirmed by reading the code.

---

## 7. `CommandBar` glyph rendering leaks GDI+ objects on every theme and DPI change

**Severity: Low** — `CommandBar.cs:505-530`, `CommandBar.cs:121`, `CommandBar.cs:368-378`

```csharp
var fmt = new StringFormat
{
    Alignment     = StringAlignment.Center,
    ...
};
g.DrawString(code.ToString(), font, brush, new RectangleF(0, 0, _iconPx, _iconPx), fmt);
```

The `Font` and `SolidBrush` beside it use `using`; the `StringFormat` does not. `MakeGlyph` runs
once per glyph item (~30 per bar) and `RecreateGlyphs` re-runs it for all of them from
`ApplyTheme()` (`:291-295`) and from `ApplyDpi()` on `OnDpiChangedAfterParent` (`:338-342`), i.e.
on every light/dark switch and every move between monitors with different DPI, for both panes.
Separately, the control font assigned at `CommandBar.cs:121` (`Font = new Font("Segoe UI", 9f)`)
is never disposed, while the sibling `_moreButtonFont` is (`:444`).

**Trigger:** toggling the theme, or dragging the window between monitors with different scaling.

**Consequence:** delayed reclamation of GDI+ handles (both types have finalizers, so this is
pressure rather than an unbounded leak) and a violation of the project's "wrap every GDI object in
`using`" rule.

**Confidence:** Confirmed by reading the code.

---

## What I examined, and what I did not

**Examined in full:** `Program.cs`, `ViewerApplicationContext.cs`, `StartupTrayNotification.cs`,
`SmoothWheelMessageFilter.cs`, `MainForm.cs` (all 2 358 lines), `MainForm.Designer.cs`,
`MainForm.BrowserShutdown.cs`, `MainForm.ArchiveOperations.cs`, `MainForm.Power.cs`,
`ThemeManager.cs`, `ThemeColors.cs`, `ThemeNative.cs`, `ThemeRegistration.cs`,
`ThemedMessageBox.cs`, `ThemedMessageDialog.cs`, `SettingsForm.cs`, `SettingsManager.cs`,
`PathBar.Designer.cs`, `TabBar.Scrolling.cs`, `OperationExitDialog.cs`. Supporting reads outside
the scope, only to confirm reachability: `OperationManager.cs`, `OperationContracts.cs`,
`AppLog.cs` and the matching tests (`ArchiveLifetimeTests`, `MainFormStartupTests`,
`MainFormStatusTests`, `OperationBrokerReuseTests`).

**Examined by targeted search rather than line by line:** `TabBar.cs`, `CommandBar.cs` and
`PathBar.cs` were read around their constructors, `Dispose`, DPI handlers, popups and painting,
and grepped for `async void`, `.Result`/`.Wait()`, `InvokeRequired`, GDI allocations and
`ContextMenuStrip`; their hit-testing, drag-and-drop and layout maths were not reviewed.

**Deliberately not reviewed:** everything outside the stated scope — `PanelView`, `ExplorerHost`
and the native browser hosting, the archive and viewer subsystems, the operation host projects,
and the installer. Also not reviewed: naming, formatting and refactoring opportunities, per the
brief.

**Checked and found *not* to be defects** (recorded so they are not re-reported):
`MessageBox.Show` throughout `MainForm`/`SettingsForm` *is* themed — `GlobalThemeAliases.cs` maps
`global using MessageBox = MultiExplorer.ThemedMessageBox;`. No `SystemEvents` handler exists
anywhere in the project, so there is nothing to unsubscribe. `Mutex.ReleaseMutex` in `Program.cs`
runs on the acquiring thread (the `FormClosed` handler is on the UI thread, which is `Main`'s
thread), and the `AbandonedMutexException` path at `Program.cs:115` does own the mutex. The
`async void` handlers in scope (`OnHistoryRequested`, `OnSettingsRequested`,
`OnOpenInFileExplorerRequested`, `chkWindowsLongPaths_ChangeRequested`, `btnClearLog_Click`) all
wrap their awaits in `try`/`catch`; `OnStartWithWindowsToggled` awaits a `TrySetEnabledAsync` that
returns its error instead of throwing. The posted tray-restore callbacks are all guarded by the
`ReferenceEquals(cancellation, _trayRestoreCancellation)` check that `CancelTrayRestore` clears
during `OnFormClosing`.

No `.Result`, `.Wait()` or `Thread.Sleep` on the UI thread was found in the reviewed files.

Report file: C:\Projects\Multiexplorer\review-app-lifetime.md
