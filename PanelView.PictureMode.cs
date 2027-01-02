namespace MultiExplorer;

public sealed partial class PanelView
{
    internal const char PictureModeGlyph = '\uE91B';

    private readonly PictureModeView _pictureView = new() { Visible = false, TabIndex = 1 };
    private PictureModePreferences _pictureModePreferences = new();

    /// <summary>Remembers which folders use picture mode and the tile size.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal PictureModePreferences PictureModePreferences
    {
        get => _pictureModePreferences;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _pictureModePreferences = value;
            _pictureView.TileWidth = value.TileWidth;
        }
    }

    private bool IsPictureModeActive => _pictureView.Visible;

    private void InitializePictureMode()
    {
        _hostContainer.Controls.Add(_pictureView);
        _pictureView.ItemActivated += (_, path) => OpenFileContextPaths([path]);
        _pictureView.ItemContextMenuRequested += (_, e) =>
        {
            IReadOnlyList<string> selected = _pictureView.SelectedPaths;
            IReadOnlyList<string> paths = selected.Contains(e.Path, StringComparer.OrdinalIgnoreCase)
                ? selected : [e.Path];
            ShowShellContextMenu(paths, _pictureView, e.Location, allowInlineRename: false,
                renameAction: _pictureView.BeginRename);
        };
        _pictureView.BackgroundContextMenuRequested += (_, e) =>
            ShowManagedBackgroundContextMenu(e.Location, _pictureView);
        _pictureView.CommandRequested += (_, command) => ExecuteCommand(command);
        _pictureView.SelectionChanged += (_, _) => QueueManagedSelectionUiRefresh();
        _pictureView.RenameRequested += OnManagedDetailsRenameRequested;
        _pictureView.PreviewRequested += OnFilePreviewRequested;
        _pictureView.TileWidthChanged += (_, _) =>
            _pictureModePreferences.SetTileWidth(_pictureView.TileWidth);
        _pictureView.FilesDropped += (_, e) =>
            OperationManager.Current?.Start(e.Move ? FileOperationKind.Move : FileOperationKind.Copy,
                e.Paths, e.Destination);
        _pictureView.Enter += (_, _) => FocusReceived?.Invoke(this, EventArgs.Empty);
        _pictureView.MouseDown += (_, _) => FocusReceived?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Shows the current folder in picture mode and remembers that choice.</summary>
    private void EnterPictureMode()
    {
        if (ActiveHost is not { } host || IsBrowsingArchive) return;
        string folder = host.GetCurrentPathForPolling();
        if (!Directory.Exists(folder)) return;
        _pictureModePreferences.SetFolder(folder, enabled: true);
        PositionManagedDetailsView();
        UpdateCommandBarToggles();
        FocusActiveFileView();
    }

    /// <summary>Returns the current folder to the view chosen instead of picture mode.</summary>
    private void LeavePictureMode()
    {
        if (ActiveHost is { } host)
            _pictureModePreferences.SetFolder(host.GetCurrentPathForPolling(), enabled: false);
        if (!_pictureView.Visible) return;
        _pictureView.Visible = false;
    }

    /// <summary>
    /// Covers the browser with the picture view when the active folder uses
    /// picture mode. Returns true when picture mode owns the file area.
    /// </summary>
    private bool PositionPictureView()
    {
        ExplorerHost? host = ActiveHost;
        string? folder = host?.GetCurrentPathForPolling();
        bool show = host is not null && folder is not null && !IsBrowsingArchive
            && !_filterListView.Visible
            && host.NetworkStatus is not (NetworkPathStatus.Checking or NetworkPathStatus.Unavailable)
            && _pictureModePreferences.IsEnabled(folder)
            && Directory.Exists(folder);
        if (!show)
        {
            if (_pictureView.Visible)
            {
                bool hadFocus = _pictureView.ContainsFocus;
                _pictureView.Visible = false;
                if (hadFocus) BeginInvoke(FocusActiveFileView);
            }
            return false;
        }

        _managedSelectionOwner?.SetManagedFileListActive(false);
        _managedSelectionOwner = null;
        _managedDetailsListView.Visible = false;
        _pictureView.ShowFolder(folder!, host!.HiddenItemsVisible);
        Rectangle bounds = host.Bounds;
        if (_pictureView.Bounds != bounds) _pictureView.Bounds = bounds;
        if (!_pictureView.Visible)
        {
            _pictureView.Visible = true;
            _pictureView.BringToFront();
        }
        UpdateInitialFileListPresentation();
        return true;
    }

    private bool TryExecutePictureModeCommand(CommandBar.Cmd command, ExplorerHost? host)
    {
        if (!IsPictureModeActive) return false;
        IReadOnlyList<string> paths = _pictureView.SelectedPaths;
        switch (command)
        {
            case CommandBar.Cmd.Cut:
            case CommandBar.Cmd.Copy:
                CopyManagedPathsToClipboard(paths, cut: command == CommandBar.Cmd.Cut);
                return true;
            case CommandBar.Cmd.CopyPaths:
                if (paths.Count > 0) Clipboard.SetText(string.Join(Environment.NewLine, paths));
                return true;
            case CommandBar.Cmd.Paste:
                PasteIntoCurrentFolder();
                return true;
            case CommandBar.Cmd.Delete:
                if (paths.Count > 0)
                    OperationManager.Current?.Start(
                        ModifierKeys.HasFlag(Keys.Shift)
                            ? FileOperationKind.DeletePermanently
                            : FileOperationKind.Delete,
                        paths);
                return true;
            case CommandBar.Cmd.Rename:
                _pictureView.BeginRename();
                return true;
            case CommandBar.Cmd.NewFolder:
                _ = CreatePictureModeFolderAsync();
                return true;
            case CommandBar.Cmd.Properties:
                if (paths.Count > 0) ShowPathProperties(paths);
                else ShowSelectedProperties(host);
                return true;
            case CommandBar.Cmd.Refresh:
                _pictureView.RefreshFolder();
                return false;
            default:
                return false;
        }
    }

    /// <summary>Creates "New folder" (or the next free name) and opens its name editor.</summary>
    private async Task CreatePictureModeFolderAsync()
    {
        if (_pictureView.FolderPath is not { } folder) return;
        try
        {
            string? created = await Task.Run(() =>
            {
                if (!Directory.Exists(folder)) return null;
                string candidate = Path.Combine(folder, "New folder");
                for (int suffix = 2; Directory.Exists(candidate) || File.Exists(candidate); suffix++)
                    candidate = Path.Combine(folder, $"New folder ({suffix})");
                Directory.CreateDirectory(candidate);
                return candidate;
            });
            if (created is not null && !IsDisposed
                && string.Equals(_pictureView.FolderPath, folder, StringComparison.OrdinalIgnoreCase))
                _pictureView.BeginRenameWhenShown(created);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn(ex, nameof(CreatePictureModeFolderAsync), $"Could not create a folder in \"{folder}\".");
        }
    }

}

/// <summary>
/// Picture-mode choices persisted in settings: the folders shown in picture
/// mode and the tile width used by every pane.
/// </summary>
internal sealed class PictureModePreferences(AppSettings? settings = null, Action<AppSettings>? save = null)
{
    internal const int MaximumFolders = 500;
    private readonly AppSettings _settings = settings ?? new AppSettings();

    internal int TileWidth => Math.Clamp(_settings.PictureModeTileWidth <= 0
        ? PictureModeView.DefaultTileWidth : _settings.PictureModeTileWidth,
        PictureModeView.MinimumTileWidth, PictureModeView.MaximumTileWidth);

    internal bool IsEnabled(string folder) =>
        _settings.PictureModeFolders.Any(candidate => string.Equals(candidate, Normalize(folder), StringComparison.OrdinalIgnoreCase));

    internal void SetFolder(string folder, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(folder)) return;
        string normalized = Normalize(folder);
        int existing = _settings.PictureModeFolders.FindIndex(candidate =>
            string.Equals(candidate, normalized, StringComparison.OrdinalIgnoreCase));
        if (enabled == existing >= 0) return;
        if (enabled)
        {
            _settings.PictureModeFolders.Add(normalized);
            // Forget the oldest choices once the list is long.
            if (_settings.PictureModeFolders.Count > MaximumFolders)
                _settings.PictureModeFolders.RemoveRange(0, _settings.PictureModeFolders.Count - MaximumFolders);
        }
        else _settings.PictureModeFolders.RemoveAt(existing);
        save?.Invoke(_settings);
    }

    internal void SetTileWidth(int width)
    {
        int clamped = Math.Clamp(width, PictureModeView.MinimumTileWidth, PictureModeView.MaximumTileWidth);
        if (_settings.PictureModeTileWidth == clamped) return;
        _settings.PictureModeTileWidth = clamped;
        save?.Invoke(_settings);
    }

    private static string Normalize(string folder) =>
        Path.TrimEndingDirectorySeparator(folder.Trim());
}
