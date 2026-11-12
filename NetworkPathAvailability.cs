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
    private static readonly NetworkProbeScheduler SharedScheduler = new(maximumConcurrentProbes: 4);

    internal static async Task<bool> CheckAsync(
        string path,
        CancellationToken cancellationToken = default,
        Func<string, bool>? directoryExists = null,
        TimeSpan? timeout = null,
        NetworkProbeScheduler? scheduler = null)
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
            Task<bool>? check = (scheduler ?? SharedScheduler).TryStart(path, directoryExists);
            // Do not queue additional provider calls behind already blocked work.
            if (check is null) return false;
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

/// <summary>Owns probes until the synchronous provider call actually finishes.</summary>
internal sealed class NetworkProbeScheduler
{
    private readonly object _gate = new();
    private readonly int _maximumConcurrentProbes;
    private readonly Dictionary<(string Path, Func<string, bool> Probe), Task<bool>> _running = [];

    internal NetworkProbeScheduler(int maximumConcurrentProbes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumConcurrentProbes);
        _maximumConcurrentProbes = maximumConcurrentProbes;
    }

    internal Task<bool>? TryStart(string path, Func<string, bool> probe)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(probe);
        var key = (Path.TrimEndingDirectorySeparator(path).ToUpperInvariant(), probe);
        TaskCompletionSource<bool> completion;
        lock (_gate)
        {
            if (_running.TryGetValue(key, out Task<bool>? pending)) return pending;
            if (_running.Count >= _maximumConcurrentProbes) return null;
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _running.Add(key, completion.Task);
        }

        _ = Task.Run(() =>
        {
            bool available = false;
            Exception? failure = null;
            try { available = probe(path); }
            catch (Exception ex) { failure = ex; }
            finally { lock (_gate) _running.Remove(key); }

            if (failure is null) completion.TrySetResult(available);
            else
            {
                completion.TrySetException(failure);
                // All callers may have timed out; still observe the eventual fault.
                _ = completion.Task.Exception;
            }
        }, CancellationToken.None);
        return completion.Task;
    }
}
