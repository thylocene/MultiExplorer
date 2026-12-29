namespace MultiExplorer;

internal enum FileViewerMode
{
    Disabled,
    BuiltIn,
    QuickLook,
}

internal static class FileViewerSettings
{
    internal static FileViewerMode Resolve(string? value, bool quickLookEnabled) => value switch
    {
        "Disabled" => FileViewerMode.Disabled,
        "BuiltIn" => FileViewerMode.BuiltIn,
        "QuickLook" => FileViewerMode.QuickLook,
        _ => quickLookEnabled ? FileViewerMode.QuickLook : FileViewerMode.Disabled,
    };
}
