using System.Runtime.InteropServices;

namespace MultiExplorer;

public sealed partial class ExplorerHost
{
    private IDisposable? _networkShortcutsWatchSubscription;
    private int _networkShortcutsRefreshPending;

    private bool TryRedirectNetworkShortcutNavigation(string? path)
    {
        string? target = NetworkShortcutNavigation.TryGetTarget(path, _networkShortcutsPath);
        if (target is null) return false;

        int generation = Interlocked.Increment(ref _navigationClickGeneration);
        void Navigate() => PostToUi(() =>
        {
            if (generation == Volatile.Read(ref _navigationClickGeneration))
                NavigateTo(target);
        });

        // Let the cancelled native browse finish before starting its replacement.
        // NavigateTo uses the normal bounded network availability checks.
        if (_browserThread is { } thread) thread.Post(Navigate);
        else Navigate();
        return true;
    }

    /// <summary>
    /// Sends a navigation that the Shell started itself (for example a
    /// navigation-pane click) into or out of a network folder through
    /// <see cref="NavigateTo"/>. Only that path checks a share and marks it
    /// available (which the managed file list requires), resets the network
    /// state when leaving one, and keeps the managed list in front while the
    /// new rows load; otherwise the Shell's own list shows.
    /// </summary>
    private bool TryRedirectShellNetworkNavigation(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        bool redirect = IsNetworkPath(path)
            ? !IsApplicationNetworkBrowse(path)
            : _networkPathStatus != NetworkPathStatus.NotNetwork
                && (Path.IsPathFullyQualified(path) || ShellLocation.IsVirtualFolder(path));
        if (!redirect) return false;

        int generation = Interlocked.Increment(ref _navigationClickGeneration);
        void Navigate() => PostToUi(() =>
        {
            if (generation == Volatile.Read(ref _navigationClickGeneration))
                NavigateTo(path);
        });

        // Let the cancelled native browse finish before starting its replacement.
        if (_browserThread is { } thread) thread.Post(Navigate);
        else Navigate();
        return true;
    }

    // A browse this host issued after its availability check (or a Shell
    // re-navigation of the share already shown as available).
    private bool IsApplicationNetworkBrowse(string path)
    {
        if (!PathsReferToSameFolder(path, _currentPath)) return false;
        if (_networkPathStatus == NetworkPathStatus.Available) return true;
        int browseGeneration = Volatile.Read(ref _networkBrowseGeneration);
        return _networkPathStatus == NetworkPathStatus.Checking
            && browseGeneration != 0
            && browseGeneration == Volatile.Read(ref _networkProbeGeneration);
    }

    private void StartNetworkLocationMonitoring()
    {
        if (string.IsNullOrEmpty(_networkShortcutsPath)
            || IsNetworkPath(_networkShortcutsPath)) return;
        CancellationToken token = _itemCountWorkerCancellation.Token;
        _networkShortcutsWatchSubscription ??= DirectorySnapshotCache.Watch(
            _networkShortcutsPath, () => QueueNetworkLocationsRefresh(token));
        QueueNetworkLocationsRefresh(token);
    }

    private void QueueNetworkLocationsRefresh(CancellationToken token)
    {
        if (token.IsCancellationRequested
            || Interlocked.CompareExchange(ref _networkShortcutsRefreshPending, 1, 0) != 0)
            return;
        _ = RefreshNetworkLocationsAsync(token);
    }

    private async Task RefreshNetworkLocationsAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(350, token).ConfigureAwait(false);
            if (_browserThread is not { IsStopping: false } thread) return;
            await thread.InvokeAsync(() =>
            {
                if (!ReferenceEquals(thread, _browserThread)) return;
                IntPtr root = Marshal.StringToHGlobalUni(_networkShortcutsPath);
                try
                {
                    NativeMethods.SHChangeNotify(0x1000 /* SHCNE_UPDATEDIR */,
                        0x2005 /* SHCNF_PATHW | SHCNF_FLUSHNOWAIT */, root, IntPtr.Zero);
                }
                finally { Marshal.FreeHGlobal(root); }

                if (NativeMethods.SHParseDisplayName(ThisPcFolderSource.RootPath, IntPtr.Zero,
                        out IntPtr thisPc, 0, out _) >= 0 && thisPc != IntPtr.Zero)
                {
                    try
                    {
                        NativeMethods.SHChangeNotify(0x1000 /* SHCNE_UPDATEDIR */,
                            0x2000 /* SHCNF_IDLIST | SHCNF_FLUSHNOWAIT */, thisPc, IntPtr.Zero);
                    }
                    finally { Marshal.FreeCoTaskMem(thisPc); }
                }
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Closing the host cancels its pending navigation refresh.
        }
        catch (Exception ex)
        {
            AppLog.Debug(ex, nameof(RefreshNetworkLocationsAsync),
                "Could not refresh network locations in the navigation pane.");
        }
        finally { Volatile.Write(ref _networkShortcutsRefreshPending, 0); }
    }
}
