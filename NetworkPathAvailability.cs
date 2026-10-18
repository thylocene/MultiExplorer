namespace MultiExplorer;

/// <summary>
/// Bounds the time the UI waits for a network directory preflight. Windows file-system
/// calls cannot be cancelled once a network provider has entered them, so the
/// check runs on a worker thread and its result is ignored after the timeout.
/// Server roots are Shell share containers; their availability is determined by
/// the browser's navigation completion and timeout, rather than Directory.Exists.
/// </summary>
internal static class NetworkPathAvailability
{
    internal static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(2);

    internal static async Task<bool> CheckAsync(
        string path,
        CancellationToken cancellationToken = default,
        Func<string, bool>? directoryExists = null,
        TimeSpan? timeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();
        TimeSpan effectiveTimeout = timeout ?? ProbeTimeout;
        if (effectiveTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout));

        // A reachable \\server is not a filesystem directory. Let the Shell
        // attempt navigation, and do not later hide its share list when the
        // background monitor runs the same directory preflight again.
        if (IsUncServerRoot(path)) return true;

        directoryExists ??= Directory.Exists;
        try
        {
            Task<bool> check = Task.Run(
                () => directoryExists(path), cancellationToken);
            return await check.WaitAsync(effectiveTimeout, cancellationToken);
        }
        catch (TimeoutException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            AppLog.Debug(ex, nameof(NetworkPathAvailability),
                $"Could not check network location '{path}'.");
            return false;
        }
    }

    internal static bool IsUncServerRoot(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        ReadOnlySpan<char> server = path.AsSpan();
        if (server.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            server = server[8..];
        else if (server.StartsWith(@"\\", StringComparison.Ordinal))
            server = server[2..];
        else
            return false;

        server = server.TrimEnd('\\');
        return !server.IsEmpty && !server.ContainsAny('\\', '/')
            && !server.SequenceEqual("?") && !server.SequenceEqual(".");
    }
}
