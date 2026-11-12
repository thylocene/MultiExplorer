namespace MultiExplorer;

/// <summary>Archive preferences, shared by both panes through the existing settings store.</summary>
internal sealed class ArchiveCreationPreferences
{
    private readonly AppSettings _settings;
    private readonly Action<AppSettings> _saveSettings;

    internal ArchiveCreationPreferences(AppSettings settings, Action<AppSettings> saveSettings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(saveSettings);
        _settings = settings;
        _saveSettings = saveSettings;
    }

    internal string? OutputFolder => _settings.ArchiveLastOutputFolder;
    internal bool AppendDateTime => _settings.ArchiveAppendDateTime;

    internal void RememberDestination(string destination)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        _settings.ArchiveLastOutputFolder = Path.GetDirectoryName(Path.GetFullPath(destination));
        _saveSettings(_settings);
    }
}
