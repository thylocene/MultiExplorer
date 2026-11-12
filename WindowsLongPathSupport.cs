using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using Microsoft.Win32;

namespace MultiExplorer;

internal interface IWindowsLongPathSupport
{
    Task<bool> IsEnabledAsync(CancellationToken cancellationToken);
    Task<bool> SetEnabledAsync(bool enabled, CancellationToken cancellationToken);
}

internal sealed class WindowsLongPathSupport : IWindowsLongPathSupport
{
    internal const string EnableArgument = "--enable-windows-long-paths";
    internal const string DisableArgument = "--disable-windows-long-paths";
    private const string RegistryPath = @"SYSTEM\CurrentControlSet\Control\FileSystem";
    private const string ValueName = "LongPathsEnabled";

    public Task<bool> IsEnabledAsync(CancellationToken cancellationToken) =>
        Task.Run(ReadEnabled, cancellationToken);

    public async Task<bool> SetEnabledAsync(bool enabled, CancellationToken cancellationToken)
    {
        if (await IsEnabledAsync(cancellationToken).ConfigureAwait(false) == enabled) return true;
        string executable = Path.Combine(AppContext.BaseDirectory, "MultiExplorer.exe");
        using Process? process = await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return Process.Start(CreateConfigurationStartInfo(executable, enabled)); }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                // Declining Windows' administrator prompt leaves the setting alone.
                return null;
            }
        }, cancellationToken).ConfigureAwait(false);
        if (process is null) return false;
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        if (process.ExitCode != 0)
            throw new IOException("Windows could not change long-path support. Administrator permission or your organisation's policy may prevent the change.");
        if (await IsEnabledAsync(cancellationToken).ConfigureAwait(false) != enabled)
            throw new IOException("Windows did not retain the long-path setting.");
        return true;
    }

    internal static ProcessStartInfo CreateConfigurationStartInfo(string executable, bool enabled)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        if (!Path.IsPathFullyQualified(executable))
            throw new ArgumentException("The application executable must have an absolute path.", nameof(executable));
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        startInfo.ArgumentList.Add(enabled ? EnableArgument : DisableArgument);
        return startInfo;
    }

    internal static bool TryGetConfigurationCommand(IReadOnlyList<string> arguments, out bool enabled)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        enabled = arguments.Count == 1 && string.Equals(arguments[0], EnableArgument, StringComparison.OrdinalIgnoreCase);
        return enabled || arguments.Count == 1 && string.Equals(arguments[0], DisableArgument, StringComparison.OrdinalIgnoreCase);
    }

    internal static int SetEnabledForThisMachine(bool enabled)
    {
        try
        {
            using RegistryKey key = Registry.LocalMachine.OpenSubKey(RegistryPath, writable: true)
                ?? throw new IOException("The Windows filesystem settings key is unavailable.");
            key.SetValue(ValueName, enabled ? 1 : 0, RegistryValueKind.DWord);
            return ReadEnabled() == enabled ? 0 : 1;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            AppLog.Warn(ex, nameof(SetEnabledForThisMachine), "Could not change Windows long-path support.");
            return 1;
        }
    }

    private static bool ReadEnabled()
    {
        using RegistryKey? key = Registry.LocalMachine.OpenSubKey(RegistryPath);
        return key?.GetValue(ValueName) is int value && value == 1;
    }
}
