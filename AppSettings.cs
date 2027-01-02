using System.Diagnostics.CodeAnalysis;

namespace MultiExplorer;

/// <summary>
/// Persisted application state. Serialised to / deserialised from
/// %APPDATA%\MultiExplorer\settings.json by <see cref="SettingsManager"/>.
/// </summary>
public sealed class AppSettings
{
    public const int CurrentSplitterPositionVersion = 1;
    public const int DefaultSplitterDistance = 1034;
    public const int DefaultPreviewPaneWidth = 300;
    public const int MinimumTabsPerPane = 1;
    public const int MaximumAllowedTabsPerPane = 100;
    public const int DefaultMaximumTabsPerPane = 10;

    private int _maximumTabsPerPane = DefaultMaximumTabsPerPane;

    /// <summary>Maximum number of tabs that can be opened in either pane.</summary>
    public int MaximumTabsPerPane
    {
        get => _maximumTabsPerPane;
        set => _maximumTabsPerPane = Math.Clamp(value, MinimumTabsPerPane, MaximumAllowedTabsPerPane);
    }

    // ── Window geometry ──────────────────────────────────────────────────────

    /// <summary>Left edge of the restored (non-maximised) window in screen coordinates.</summary>
    public int WindowX { get; set; } = 0;

    /// <summary>Top edge of the restored window in screen coordinates.</summary>
    public int WindowY { get; set; } = 0;

    /// <summary>
    /// Width of the restored window in pixels.
    /// 0 means "not yet saved" — MainForm will compute 80 % of the current screen width.
    /// </summary>
    public int WindowWidth { get; set; } = 0;

    /// <summary>
    /// Height of the restored window in pixels.
    /// 0 means "not yet saved" — MainForm will compute 80 % of the current screen height.
    /// </summary>
    public int WindowHeight { get; set; } = 0;

    /// <summary>"Normal" or "Maximized".</summary>
    public string WindowState { get; set; } = "Normal";

    /// <summary>Keyboard-shortcuts popup bounds relative to its saved monitor and DPI.</summary>
    public KeyboardShortcutsPlacement? KeyboardShortcutsPlacement { get; set; }

    // ── Splitter ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Width of the left panel in pixels (= left edge of the splitter bar).
    /// The product default is applied once per splitter-position version; after
    /// that, this stores the user's last position for compatibility.
    /// </summary>
    public int SplitterDistance { get; set; } = DefaultSplitterDistance;

    /// <summary>
    /// Left panel's share of the usable two-panel width (0 to 1).
    /// 0 means an older settings file; SplitterDistance is used once and migrated.
    /// </summary>
    public double SplitterRatio { get; set; } = 0;

    /// <summary>
    /// Version of the product-defined initial splitter position already applied.
    /// Older settings have 0, allowing a changed default to take effect once without
    /// preventing later user adjustments from being restored.
    /// </summary>
    public int SplitterPositionVersion { get; set; } = 0;

    /// <summary>When true the left explorer panel is collapsed on start-up.</summary>
    public bool LeftPanelCollapsed  { get; set; } = false;

    /// <summary>When true the right explorer panel is collapsed on start-up.</summary>
    public bool RightPanelCollapsed { get; set; } = false;

    // ── Explorer panel state ─────────────────────────────────────────────────

    public string LeftPanelPath  { get; set; } = @"C:\";
    public string RightPanelPath { get; set; } = @"C:\";

    /// <summary>Last preview-pane width selected in the left explorer.</summary>
    public int LeftPreviewPaneWidth { get; set; } = DefaultPreviewPaneWidth;

    /// <summary>Last preview-pane width selected in the right explorer.</summary>
    public int RightPreviewPaneWidth { get; set; } = DefaultPreviewPaneWidth;

    // Reserve the native navigation/command-band space while Shell starts.
    // Null means an older settings file; dimensions are stored in 96-DPI units.
    public ExplorerContentLayout? LeftExplorerContentLayout { get; set; }
    public ExplorerContentLayout? RightExplorerContentLayout { get; set; }

    /// <summary>Whether the navigation pane shared by both explorers is shown.</summary>
    public bool SharedNavigationPaneVisible { get; set; } = true;

    /// <summary>Shared navigation pane width in 96-DPI units; 0 selects the default.</summary>
    public int SharedNavigationPaneWidth { get; set; }

    /// <summary>Folders shown in picture mode.</summary>
    public List<string> PictureModeFolders { get; set; } = [];

    /// <summary>Picture-mode tile width in 96-DPI units; 0 selects the default.</summary>
    public int PictureModeTileWidth { get; set; }

    /// <summary>Visual Details column order, stored independently for each pane.</summary>
    public List<string> LeftDetailsColumnOrder { get; set; } = [];
    public List<string> RightDetailsColumnOrder { get; set; } = [];

    // Per-panel tab paths. If empty on load, LeftPanelPath / RightPanelPath are used instead.
    private List<string> _leftPanelTabs = [@"C:\"];
    private List<string> _rightPanelTabs = [@"C:\"];

    [AllowNull]
    public List<string> LeftPanelTabs
    {
        get => _leftPanelTabs;
        set => _leftPanelTabs = value ?? [];
    }

    [AllowNull]
    public List<string> RightPanelTabs
    {
        get => _rightPanelTabs;
        set => _rightPanelTabs = value ?? [];
    }

    /// <summary>Selected tab in each pane. Null means an older settings file.</summary>
    public int? LeftActiveTabIndex { get; set; }
    public int? RightActiveTabIndex { get; set; }

    // Most-recent-first address-bar histories, maintained independently per pane.
    public List<string> LeftPathHistory  { get; set; } = new();
    public List<string> RightPathHistory { get; set; } = new();

    // Experimental file-search inputs, most recent first.
    public List<string> SearchFileNameHistory { get; set; } = [];
    public List<string> SearchContentHistory { get; set; } = [];
    public List<string> SearchFolderHistory { get; set; } = [];
    // Null means an older settings file; an empty string is an intentionally cleared field.
    public string? SearchLastFileName { get; set; }
    public string? SearchLastContainingText { get; set; }
    public bool SearchSubfolders { get; set; } = true;
    public bool SearchMatchCase { get; set; } = false;
    public bool SearchUseRegex { get; set; } = false;

    /// <summary>Last normal search-dialog position, relative to its monitor's work area.</summary>
    public SearchDialogPosition? SearchDialogPosition { get; set; }

    // ── System tray ──────────────────────────────────────────────────────────

    /// <summary>When true, closing the main window hides it to the system tray instead of exiting.</summary>
    public bool MinimizeToTray { get; set; } = true;

    /// <summary>When true MultiExplorer is registered to start when this user signs in.</summary>
    public bool StartWithWindows { get; set; } = false;

    /// <summary>Show the brief --startup tray greeting while StartWithWindows is enabled.</summary>
    public bool ShowStartupNotification { get; set; } = true;

    /// <summary>When true, file and folder deletions require confirmation.</summary>
    public bool ConfirmFileAndFolderDeletions { get; set; } = true;

    /// <summary>When true, dropping a tab outside MultiExplorer opens its folder in Windows File Explorer.</summary>
    public bool OpenExplorerWhenTabDroppedOutside { get; set; } = false;

    /// <summary>When sorting by Name, interleave files and folders alphabetically.</summary>
    public bool SortFoldersWithFilesByName { get; set; } = false;

    /// <summary>
    /// When true, file-list rows are painted through a Direct3D (DirectX)
    /// swap-chain overlay instead of the GDI owner-draw path.
    /// </summary>
    public bool UseDirect3DRendering { get; set; } = false;
    public bool SmoothScrollingEnabled { get; set; } = true;
    public bool BrowseArchivesAsFolders { get; set; } = false;

    /// <summary>Use native parallel local/network copies without Windows Shell Undo records.
    /// The persisted property name is retained for compatibility.</summary>
    public bool UseFastLocalCopy { get; set; } = true;

    /// <summary>Allow the fast-copy engine to retain NTFS compression at the destination.</summary>
    public bool UseFastCopyForCompressedDestinations { get; set; } = true;

    /// <summary>Opt in to same-drive renames without Windows shared Undo records.</summary>
    public bool UseFastLocalMove { get; set; }

    /// <summary>Last successful Additional options compression destination, shared by both panes.</summary>
    public string? ArchiveLastOutputFolder { get; set; }

    /// <summary>Append local date and time to suggested archive filenames.</summary>
    public bool ArchiveAppendDateTime { get; set; } = true;

    // ── File viewer ──────────────────────────────────────────────────────────

    /// <summary>"Disabled", "BuiltIn" or "QuickLook". Null preserves the legacy QuickLook preference.</summary>
    public string? FileViewer { get; set; }

    /// <summary>Open each built-in file preview in a new window instead of reusing one.</summary>
    public bool AllowMultipleViewerWindows { get; set; }

    internal FileViewerMode SelectedFileViewer =>
        FileViewerSettings.Resolve(FileViewer, QuickLookEnabled);

    /// <summary>Legacy QuickLook preference, retained for compatibility with older settings.</summary>
    public bool QuickLookEnabled { get; set; } = false;

    // ── Appearance ───────────────────────────────────────────────────────────

    /// <summary>"Light" or "Dark". Stored as text for forward-compatible settings files.</summary>
    public string ApplicationTheme { get; set; } = "Light";

    // ── Global window-toggle hotkey ───────────────────────────────────────────

    /// <summary>MOD_WIN/MOD_CONTROL/MOD_ALT/MOD_SHIFT flags for the window-toggle hotkey (without MOD_NOREPEAT).</summary>
    public int ShowWindowModifiers { get; set; } =
        NativeMethods.MOD_WIN | NativeMethods.MOD_SHIFT;

    /// <summary>Virtual-key code for the window-toggle hotkey.</summary>
    public int ShowWindowVk { get; set; } = NativeMethods.VK_E;
}
