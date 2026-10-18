namespace MultiExplorer;

// These values are the Shell's SFGAO selection capabilities. Native views can
// contain drives and virtual items, which do not support every file operation.
[Flags]
internal enum SelectionCapabilities : uint
{
    None = 0,
    Copy = 0x1,
    Move = 0x2,
    Rename = 0x10,
    Delete = 0x20,
    Properties = 0x40,
    All = Copy | Move | Rename | Delete | Properties,
}

internal sealed record ShellSelectionSnapshot(string FolderPath, int ItemCount,
    int Count, string[] Paths, SelectionCapabilities Capabilities)
{
    internal static ShellSelectionSnapshot Empty { get; } =
        new(string.Empty, 0, 0, [], SelectionCapabilities.None);
}

internal readonly record struct PaneCommandState(bool Ready, bool HasLocation,
    bool FileSystemFolder, bool HasParent, ShellSelectionSnapshot Selection,
    bool ClipboardHasFiles, bool UndoAvailable = false, bool RedoAvailable = false)
{
    internal bool CanOpen => Ready && Selection.Count > 0;

    internal bool IsEnabled(CommandBar.Cmd command) => command switch
    {
        CommandBar.Cmd.Undo => UndoAvailable,
        CommandBar.Cmd.Redo => RedoAvailable,
        CommandBar.Cmd.Cut => CanUseSelection(SelectionCapabilities.Move),
        CommandBar.Cmd.Copy => CanUseSelection(SelectionCapabilities.Copy),
        CommandBar.Cmd.CopyPaths => CanOpen && Selection.Paths.Length > 0,
        CommandBar.Cmd.Rename => Selection.Count == 1
            && CanUseSelection(SelectionCapabilities.Rename),
        CommandBar.Cmd.Delete => CanUseSelection(SelectionCapabilities.Delete)
            && Selection.Paths.Length > 0,
        CommandBar.Cmd.Properties => CanUseSelection(SelectionCapabilities.Properties),
        CommandBar.Cmd.NewFolder => Ready && FileSystemFolder,
        CommandBar.Cmd.Paste => Ready && FileSystemFolder && ClipboardHasFiles,
        CommandBar.Cmd.SelectAll => Ready && Selection.ItemCount > Selection.Count,
        CommandBar.Cmd.SelectNone => CanOpen,
        CommandBar.Cmd.InvertSelection => Ready && Selection.ItemCount > 0,
        CommandBar.Cmd.GoToParent => HasLocation && HasParent,
        CommandBar.Cmd.Refresh or CommandBar.Cmd.MirrorToOther => HasLocation,
        CommandBar.Cmd.ComparePanes => Ready && FileSystemFolder,
        CommandBar.Cmd.ViewDetails or CommandBar.Cmd.ViewList
            or CommandBar.Cmd.ViewTiles or CommandBar.Cmd.ViewIcons
            or CommandBar.Cmd.ViewMediumIcons or CommandBar.Cmd.ViewSmallIcons
            or CommandBar.Cmd.ViewContent or CommandBar.Cmd.ShowNavPane
            or CommandBar.Cmd.ShowCompactView or CommandBar.Cmd.ShowCheckboxes
            or CommandBar.Cmd.ShowFileExtensions or CommandBar.Cmd.ShowHiddenItems => Ready,
        _ => true,
    };

    private bool CanUseSelection(SelectionCapabilities capability) =>
        CanOpen && (Selection.Capabilities & capability) != 0;

    internal static bool IsFileSystemLocation(string path) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path)
        && (!path.StartsWith(@"\\", StringComparison.Ordinal)
            || path.AsSpan(2).TrimEnd('\\').Contains('\\'));

    internal static bool HasParentFolder(string path) =>
        IsFileSystemLocation(path)
        && !string.IsNullOrEmpty(Path.GetDirectoryName(path.TrimEnd('\\', '/')));
}
