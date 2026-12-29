namespace MultiExplorer;

internal sealed record SettingsDialogState(
    ApplicationTheme Theme,
    int HotkeyModifiers,
    int HotkeyVirtualKey,
    bool StartWithWindows,
    bool MinimizeToTray,
    bool QuickLookEnabled,
    bool ConfirmFileAndFolderDeletions,
    bool OpenExplorerWhenTabDroppedOutside,
    bool SortFoldersWithFilesByName,
    bool UseDirect3DRendering,
    int MaximumTabsPerPane = AppSettings.DefaultMaximumTabsPerPane,
    bool BrowseArchivesAsFolders = false,
    bool ShowStartupNotification = true,
    bool UseFastLocalCopy = true,
    bool UseFastLocalMove = false,
    bool ArchiveAppendDateTime = true,
    bool? WindowsLongPathsEnabled = null,
    string? FileViewer = null,
    bool UseFastCopyForCompressedDestinations = true,
    bool AllowMultipleViewerWindows = false,
    bool SmoothScrollingEnabled = true);

internal sealed partial class SettingsForm : Form
{
    private readonly Action _openExplorerOptions;
    private readonly Func<bool, CancellationToken, Task<bool>> _setWindowsLongPaths;
    private readonly Func<CancellationToken, Task> _clearLog;
    private readonly Action _openLog;
    private readonly SettingsDialogState? _initialSettings;
    private bool _clearingLog;
    private readonly CancellationTokenSource _longPathCancellation = new();
    private bool? _windowsLongPathsEnabled;
    private bool _enablingLongPaths;
    private bool _updatingLongPathCheckState;
    private bool _longPathResourcesDisposed;
    private int _hotkeyModifiers;
    private int _hotkeyVirtualKey;

    internal ApplicationTheme SelectedTheme => cmbTheme.SelectedIndex == 1
        ? ApplicationTheme.Dark : ApplicationTheme.Light;
    internal int SelectedHotkeyModifiers => _hotkeyModifiers;
    internal int SelectedHotkeyVirtualKey => _hotkeyVirtualKey;
    internal bool StartWithWindows => chkStartWithWindows.Checked;
    internal bool ShowStartupNotification =>
        StartWithWindows && chkShowStartupNotification.Checked;
    internal bool MinimizeToTray => chkMinimizeToTray.Checked;
    internal FileViewerMode SelectedFileViewer => rdoQuickLook.Checked ? FileViewerMode.QuickLook
        : rdoBuiltInViewer.Checked ? FileViewerMode.BuiltIn : FileViewerMode.Disabled;
    internal bool QuickLookEnabled => SelectedFileViewer == FileViewerMode.QuickLook;
    internal bool AllowMultipleViewerWindows => chkMultipleViewerWindows.Checked;
    internal bool ConfirmFileAndFolderDeletions => chkConfirmDeletions.Checked;
    internal bool OpenExplorerWhenTabDroppedOutside => chkOpenDroppedTabs.Checked;
    internal bool SortFoldersWithFilesByName => chkSortFoldersWithFiles.Checked;
    internal bool UseDirect3DRendering => chkDirect3DRendering.Checked;
    internal bool SmoothScrollingEnabled => chkSmoothScrolling.Checked;
    internal bool BrowseArchivesAsFolders => chkBrowseArchives.Checked;
    internal bool ArchiveAppendDateTime => chkArchiveAppendDateTime.Checked;
    internal bool UseFastLocalCopy => chkFastLocalCopy.Checked;
    internal bool UseFastCopyForCompressedDestinations => chkFastCompressedDestinations.Checked;
    internal bool UseFastLocalMove => chkFastLocalMove.Checked;
    internal int MaximumTabsPerPane => (int)nudMaximumTabsPerPane.Value;

    internal SettingsForm(SettingsDialogState state, Action openExplorerOptions,
        Func<bool, CancellationToken, Task<bool>>? setWindowsLongPaths = null,
        Func<CancellationToken, Task>? clearLog = null,
        Action? openLog = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(openExplorerOptions);
        _openExplorerOptions = openExplorerOptions;
        _clearLog = clearLog ?? AppLog.ClearAsync;
        _openLog = openLog ?? AppLog.OpenLogFile;
        var longPathSupport = new WindowsLongPathSupport();
        _setWindowsLongPaths = setWindowsLongPaths ?? longPathSupport.SetEnabledAsync;
        _windowsLongPathsEnabled = state.WindowsLongPathsEnabled;
        _hotkeyModifiers = state.HotkeyModifiers;
        _hotkeyVirtualKey = state.HotkeyVirtualKey;
        InitializeComponent();
        cmbTheme.SelectedIndex = state.Theme == ApplicationTheme.Dark ? 1 : 0;
        chkStartWithWindows.Checked = state.StartWithWindows;
        chkShowStartupNotification.Checked =
            state.StartWithWindows && state.ShowStartupNotification;
        UpdateStartupNotificationAvailability();
        chkMinimizeToTray.Checked = state.MinimizeToTray;
        FileViewerMode viewer = FileViewerSettings.Resolve(state.FileViewer, state.QuickLookEnabled);
        rdoQuickLook.Checked = viewer == FileViewerMode.QuickLook;
        rdoBuiltInViewer.Checked = viewer == FileViewerMode.BuiltIn;
        rdoViewerDisabled.Checked = viewer == FileViewerMode.Disabled;
        chkMultipleViewerWindows.Checked = state.AllowMultipleViewerWindows;
        UpdateViewerWindowAvailability();
        chkConfirmDeletions.Checked = state.ConfirmFileAndFolderDeletions;
        chkOpenDroppedTabs.Checked = state.OpenExplorerWhenTabDroppedOutside;
        chkSortFoldersWithFiles.Checked = state.SortFoldersWithFilesByName;
        chkDirect3DRendering.Checked = state.UseDirect3DRendering;
        chkSmoothScrolling.Checked = state.SmoothScrollingEnabled;
        chkBrowseArchives.Checked = state.BrowseArchivesAsFolders;
        chkArchiveAppendDateTime.Checked = state.ArchiveAppendDateTime;
        chkFastLocalCopy.Checked = state.UseFastLocalCopy;
        chkFastCompressedDestinations.Checked = state.UseFastCopyForCompressedDestinations;
        UpdateCompressedCopyAvailability();
        chkFastLocalMove.Checked = state.UseFastLocalMove;
        nudMaximumTabsPerPane.Value = Math.Clamp(state.MaximumTabsPerPane,
            AppSettings.MinimumTabsPerPane, AppSettings.MaximumAllowedTabsPerPane);
        UpdateHotkeyDescription();
        UpdateLongPathStatus();
        ThemeManager.ApplyTo(this);
        _initialSettings = CapturePendingSettings();
        UpdateDismissButton();
    }

    // Immediate actions, including the Windows long-path switch, are not pending settings.
    private SettingsDialogState CapturePendingSettings() => new(
        Theme: SelectedTheme,
        HotkeyModifiers: SelectedHotkeyModifiers,
        HotkeyVirtualKey: SelectedHotkeyVirtualKey,
        StartWithWindows: StartWithWindows,
        MinimizeToTray: MinimizeToTray,
        QuickLookEnabled: QuickLookEnabled,
        ConfirmFileAndFolderDeletions: ConfirmFileAndFolderDeletions,
        OpenExplorerWhenTabDroppedOutside: OpenExplorerWhenTabDroppedOutside,
        SortFoldersWithFilesByName: SortFoldersWithFilesByName,
        UseDirect3DRendering: UseDirect3DRendering,
        MaximumTabsPerPane: MaximumTabsPerPane,
        BrowseArchivesAsFolders: BrowseArchivesAsFolders,
        ShowStartupNotification: ShowStartupNotification,
        UseFastLocalCopy: UseFastLocalCopy,
        UseFastLocalMove: UseFastLocalMove,
        ArchiveAppendDateTime: ArchiveAppendDateTime,
        FileViewer: SelectedFileViewer.ToString(),
        UseFastCopyForCompressedDestinations: UseFastCopyForCompressedDestinations,
        AllowMultipleViewerWindows: AllowMultipleViewerWindows,
        SmoothScrollingEnabled: SmoothScrollingEnabled);

    private void PendingSetting_Changed(object? sender, EventArgs e) => UpdateDismissButton();

    private void UpdateDismissButton()
    {
        if (_initialSettings is null) return;
        btnCancel.Text = CapturePendingSettings() != _initialSettings ? "Cancel" : "Close";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_longPathResourcesDisposed)
        {
            _longPathResourcesDisposed = true;
            _longPathCancellation.Cancel();
            _longPathCancellation.Dispose();
            components?.Dispose();
        }
        base.Dispose(disposing);
    }

    private void chkFastLocalCopy_CheckedChanged(object? sender, EventArgs e) => UpdateCompressedCopyAvailability();

    private void rdoBuiltInViewer_CheckedChanged(object? sender, EventArgs e) => UpdateViewerWindowAvailability();

    private void UpdateViewerWindowAvailability() => chkMultipleViewerWindows.Enabled = rdoBuiltInViewer.Checked;

    private void UpdateCompressedCopyAvailability() =>
        chkFastCompressedDestinations.Enabled = chkFastLocalCopy.Checked;

    private void UpdateLongPathStatus(bool justChanged = false)
    {
        UpdateLongPathCheckState();
        lblWindowsLongPaths.Text = justChanged
            ? "Restart MultiExplorer; Windows may also need to restart."
            : "Windows setting; applies immediately. Administrator approval may be required.";
        chkWindowsLongPaths.Enabled = !_enablingLongPaths;
    }

    private void UpdateLongPathCheckState()
    {
        _updatingLongPathCheckState = true;
        try
        {
            chkWindowsLongPaths.CheckState = _windowsLongPathsEnabled switch
            {
                true => CheckState.Checked,
                false => CheckState.Unchecked,
                null => CheckState.Indeterminate,
            };
        }
        finally { _updatingLongPathCheckState = false; }
    }

    private async void chkWindowsLongPaths_ChangeRequested(object? sender, EventArgs e)
    {
        try
        {
            if (_updatingLongPathCheckState) return;
            if (_enablingLongPaths)
            {
                UpdateLongPathCheckState();
                return;
            }
            bool enabled = _windowsLongPathsEnabled != true;
            _enablingLongPaths = true;
            // UI Automation changes CheckState directly. Restore the last confirmed
            // value while both automation and ordinary clicks await the same request.
            UpdateLongPathCheckState();
            chkWindowsLongPaths.Enabled = false;
            lblWindowsLongPaths.Text = enabled ? "Enabling Windows long paths…" : "Disabling Windows long paths…";
            bool success = await _setWindowsLongPaths(enabled, _longPathCancellation.Token);
            CompleteLongPathChange(enabled, success);
        }
        catch (OperationCanceledException) when (_longPathCancellation.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(chkWindowsLongPaths_ChangeRequested));
            CompleteLongPathChange(enabled: false, success: false, ex.Message);
        }
    }

    private void CompleteLongPathChange(bool enabled, bool success, string? error = null)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired)
        {
            BeginInvoke((Action)(() => CompleteLongPathChange(enabled, success, error)));
            return;
        }
        _enablingLongPaths = false;
        if (success) _windowsLongPathsEnabled = enabled;
        UpdateLongPathStatus(justChanged: success);
        FitHeightToContent();
        if (error is not null)
            MessageBox.Show(this, "Windows could not change long-path support." + Environment.NewLine
                + Environment.NewLine + error, "Windows long paths",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        FitHeightToContent();
    }

    private void SettingsForm_Shown(object? sender, EventArgs e) =>
        ThemeManager.ApplyNativeWindow(Handle);

    private void chkOption_HandleCreated(object? sender, EventArgs e)
    {
        // Other tabs create their checkboxes after the form's initial theme pass.
        // Apply the same native theme when each checkbox gets its own window.
        if (sender is ButtonBase option)
            ThemeManager.ApplyNativeWindow(option.Handle, includeChildren: false);
    }

    private void SettingsForm_DpiChanged(object? sender, DpiChangedEventArgs e) =>
        BeginInvoke((Action)FitHeightToContent);

    private void btnOpenExplorerOptions_Click(object? sender, EventArgs e) =>
        _openExplorerOptions();

    private void btnOpenLog_Click(object? sender, EventArgs e) => _openLog();

    private async void btnClearLog_Click(object? sender, EventArgs e)
    {
        if (_clearingLog) return;
        _clearingLog = true;
        try
        {
            btnClearLog.Enabled = false;
            lblLogStatus.Text = "Clearing application log…";
            await _clearLog(_longPathCancellation.Token);
            if (!IsDisposed && !Disposing) lblLogStatus.Text = "Application log cleared.";
        }
        catch (OperationCanceledException) when (_longPathCancellation.IsCancellationRequested)
        { return; }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(btnClearLog_Click), "Could not clear the application log.");
            if (!IsDisposed && !Disposing) lblLogStatus.Text = "Could not clear the log: " + ex.Message;
        }
        finally
        {
            _clearingLog = false;
            if (!IsDisposed && !Disposing) btnClearLog.Enabled = true;
        }
    }

    private void chkStartWithWindows_CheckedChanged(object? sender, EventArgs e) =>
        UpdateStartupNotificationAvailability();

    private void UpdateStartupNotificationAvailability()
    {
        chkShowStartupNotification.Enabled = chkStartWithWindows.Checked;
        if (!chkStartWithWindows.Checked)
            chkShowStartupNotification.Checked = false;
    }

    private void btnChangeHotkey_Click(object? sender, EventArgs e)
    {
        using var dialog = new HotkeyDialog(_hotkeyModifiers, _hotkeyVirtualKey);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _hotkeyModifiers = dialog.SelectedModifiers;
        _hotkeyVirtualKey = dialog.SelectedVk;
        UpdateHotkeyDescription();
        UpdateDismissButton();
    }

    private void UpdateHotkeyDescription() =>
        lblHotkey.Text = "Show or hide MultiExplorer" + Environment.NewLine
            + HotkeyDialog.Describe(_hotkeyModifiers, _hotkeyVirtualKey);
}
