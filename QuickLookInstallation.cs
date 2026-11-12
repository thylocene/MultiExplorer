using Microsoft.Win32;

namespace MultiExplorer;

/// <summary>Includes custom MSI installations whose InstallLocation value is empty.</summary>
internal sealed class QuickLookInstallation(
    Func<IEnumerable<string>>? executablePaths = null,
    Func<IEnumerable<string>>? installedProducts = null,
    Func<string, bool>? fileExists = null)
{
    private readonly Func<IEnumerable<string>> _executablePaths = executablePaths ?? GetExecutablePaths;
    private readonly Func<IEnumerable<string>> _installedProducts = installedProducts ?? GetInstalledProducts;
    private readonly Func<string, bool> _fileExists = fileExists ?? File.Exists;

    internal bool IsInstalled() => _executablePaths().Any(_fileExists)
        || _installedProducts().Any(IsQuickLookProduct);

    internal QuickLookFailure? GetUnavailableReason(bool running) => running ? null
        : IsInstalled() ? QuickLookFailure.NotRunning : QuickLookFailure.NotInstalled;

    internal static bool IsQuickLookProduct(string name) =>
        name.Equals("QuickLook", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("QuickLook ", StringComparison.OrdinalIgnoreCase)
        || name.Contains(".QuickLook_", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> GetExecutablePaths()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Path.Combine(local, @"Programs\QuickLook\QuickLook.exe");
        yield return Path.Combine(local, @"Microsoft\WindowsApps\QuickLook.exe");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"QuickLook\QuickLook.exe");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"QuickLook\QuickLook.exe");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"scoop\apps\quicklook\current\QuickLook.exe");
        foreach (string segment in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(';'))
        {
            if (string.IsNullOrWhiteSpace(segment)) continue;
            string? candidate = null;
            try { candidate = Path.Combine(segment.Trim().Trim('"'), "QuickLook.exe"); }
            catch (ArgumentException ex) { AppLog.Debug(ex, nameof(QuickLookInstallation), "Ignoring an invalid PATH entry."); }
            if (candidate is not null) yield return candidate;
        }
    }

    private static IEnumerable<string> GetInstalledProducts()
    {
        var names = new List<string>();
        foreach (RegistryHive hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using RegistryKey root = RegistryKey.OpenBaseKey(hive, view);
                using RegistryKey? uninstall = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
                if (uninstall is not null)
                    foreach (string keyName in uninstall.GetSubKeyNames())
                    {
                        using RegistryKey? product = uninstall.OpenSubKey(keyName);
                        if (product?.GetValue("DisplayName") is string name && IsQuickLookProduct(name)) names.Add(name);
                    }
                using RegistryKey? packages = root.OpenSubKey(@"Software\Classes\ActivatableClasses\Package");
                if (packages is not null) names.AddRange(packages.GetSubKeyNames().Where(IsQuickLookProduct));
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                AppLog.Debug(ex, nameof(QuickLookInstallation), "Could not inspect one installation registry view.");
            }
        }
        return names;
    }
}
