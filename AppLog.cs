using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MultiExplorer;

public enum LogSeverity { Debug, Warn, Error }

public sealed class LogEntry
{
    public LogSeverity Severity  { get; }
    public string      Context   { get; }
    public string      Message   { get; }
    public Exception?  Exception { get; }
    public DateTime    Timestamp { get; }

    internal LogEntry(LogSeverity severity, string context, string message, Exception? ex)
    {
        Severity  = severity;
        Context   = context;
        Message   = string.IsNullOrEmpty(message) && ex != null ? ex.Message : message;
        Exception = ex;
        Timestamp = DateTime.Now;
    }

    /// <summary>One-line summary suitable for a status bar.</summary>
    public string ShortMessage =>
        string.IsNullOrEmpty(Message) ? Context : $"{Context} — {Message}";

    public override string ToString()
    {
        var sb = new StringBuilder();
        sb.Append($"[{Timestamp:yyyy-MM-dd HH:mm:ss}] [{Severity,-5}] {Context}");
        if (!string.IsNullOrEmpty(Message)) sb.Append($": {Message}");
        if (Exception != null)
            sb.Append($"\n  {Exception.GetType().Name}: {Exception.Message}");
        if (Exception?.InnerException != null)
            sb.Append($"\n  Inner: {Exception.InnerException.Message}");
        return sb.ToString();
    }
}

/// <summary>
/// Lightweight application logger.
/// Debug entries go only to the VS Output window and the log file.
/// Warn and Error entries additionally fire <see cref="MessageLogged"/> so the
/// status bar (subscribed in MainForm) can show them to the user.
/// File writes are performed by a dedicated background writer thread, so
/// logging never blocks the calling (often UI) thread on disk access.
/// </summary>
public static class AppLog
{
    private static readonly string _logDir =
        ApplicationDataPath.MultiExplorerDirectory;

    private static readonly string _logPath = Path.Combine(_logDir, "app.log");

    private const long LogFileCapacityBytes = 512 * 1024;
    private static readonly TimeSpan OpenRetryInterval = TimeSpan.FromSeconds(5);

    // Entries are enqueued by callers and drained in batches by the writer
    // thread; SemaphoreSlim carries the wake-up so the writer sleeps for free
    // between batches instead of polling.
    private sealed record LogWriteRequest(LogEntry? Entry, TaskCompletionSource? Clear = null);
    private static readonly ConcurrentQueue<LogWriteRequest> _pendingEntries = new();
    private static readonly SemaphoreSlim _pendingSignal = new(0);
    private static readonly object _writerGate = new();
    private static Task? _writerTask;
    private static volatile bool _stopping;
    private static LogEntry? _latestUserMessage;

    /// <summary>
    /// Raised for Warn/Error entries only.
    /// Fired on whichever thread called the log method — subscribers must
    /// marshal to the UI thread themselves if needed.
    /// </summary>
    public static event Action<LogEntry>? MessageLogged;

    public static string LogFilePath => _logPath;

    /// <summary>Clears the log on its writer thread, ordered with pending entries.</summary>
    public static async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingEntries.Enqueue(new(null, completed));
        EnsureWriter();
        _pendingSignal.Release();
        await completed.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static LogEntry? TakeLatestUserMessage() =>
        Interlocked.Exchange(ref _latestUserMessage, null);

    // ── Logging API ───────────────────────────────────────────────────────────

    /// <summary>Expected / benign failure — log file and debug output only, never status bar.</summary>
    public static void Debug(Exception? ex, string context, string message = "")
        => Log(LogSeverity.Debug, context, message, ex);

    /// <inheritdoc cref="Debug(Exception?,string,string)"/>
    public static void Debug(string context, string message = "")
        => Log(LogSeverity.Debug, context, message, null);

    /// <summary>Unexpected but recoverable failure — shown in the status bar.</summary>
    public static void Warn(Exception? ex, string context, string message = "")
        => Log(LogSeverity.Warn, context, message, ex);

    /// <summary>Significant failure that impacts functionality — shown persistently in the status bar.</summary>
    public static void Error(Exception? ex, string context, string message = "")
        => Log(LogSeverity.Error, context, message, ex);

    /// <summary>Opens the log file in the system default text editor.</summary>
    public static void OpenLogFile()
    {
        try
        {
            if (File.Exists(_logPath))
            {
                using Process? viewer = Process.Start(new ProcessStartInfo(_logPath)
                {
                    UseShellExecute = true,
                });
            }
        }
        catch (Exception ex)
        {
            Warn(ex, nameof(OpenLogFile),
                "Could not open the application log.");
        }
    }

    // ── Internal ──────────────────────────────────────────────────────────────

    private static void Log(LogSeverity severity, string context, string message, Exception? ex)
    {
        var entry = new LogEntry(severity, context, message, ex);

        // Always write to the VS Output window
        System.Diagnostics.Debug.WriteLine(entry.ToString());

        // Hand the entry to the background writer; file I/O must never run on
        // the calling thread.
        _pendingEntries.Enqueue(new(entry));
        EnsureWriter();
        _pendingSignal.Release();

        // Notify UI subscribers for Warn and above
        if (severity >= LogSeverity.Warn)
        {
            Volatile.Write(ref _latestUserMessage, entry);
            MessageLogged?.Invoke(entry);
        }
    }

    private static void EnsureWriter()
    {
        if (_writerTask is not null) return;
        lock (_writerGate)
        {
            if (_writerTask is null)
            {
                Application.ApplicationExit += (_, _) => StopAndFlushWriter();
                _writerTask = Task.Run(WritePendingEntriesAsync);
            }
        }
    }

    private static async Task WritePendingEntriesAsync()
    {
        StreamWriter? writer = TryOpenWriter(out long writtenLength);
        try
        {
            while (true)
            {
                await _pendingSignal.WaitAsync(CancellationToken.None).ConfigureAwait(false);

                if (writer is null)
                {
                    // Opening failed earlier (e.g. a transient lock) — retry,
                    // but at most once per OpenRetryInterval.
                    if (DateTime.UtcNow - _lastOpenAttemptUtc >= OpenRetryInterval
                        || _pendingEntries.Any(request => request.Clear is not null))
                        writer = TryOpenWriter(out writtenLength);
                    if (writer is null)
                    {
                        DropPendingEntries();
                        if (_stopping) break;
                        continue;
                    }
                }

                try
                {
                    while (_pendingEntries.TryDequeue(out LogWriteRequest? request))
                    {
                        if (request.Clear is { } completed)
                        {
                            try
                            {
                                // Append-mode streams cannot seek behind their
                                // starting position. Reopen before clearing.
                                StreamWriter previous = writer;
                                writer = null;
                                writer = ClearLogWriter(previous, _logPath);
                                writtenLength = 0;
                                completed.TrySetResult();
                            }
                            catch (Exception ex)
                            {
                                completed.TrySetException(ex);
                                throw;
                            }
                            continue;
                        }
                        string line = request.Entry + Environment.NewLine;
                        writer.Write(line);
                        writtenLength += Encoding.UTF8.GetByteCount(line);
                    }

                    if (writtenLength > LogFileCapacityBytes)
                    {
                        // Cap the file at ~512 KB by dropping the first half.
                        writer.Dispose();
                        writer = TrimAndReopen();
                        writtenLength = writer is null ? 0 : new FileInfo(_logPath).Length;
                    }
                    else
                    {
                        writer.Flush();
                    }
                }
                catch (Exception ioEx)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"AppLog file write failed: {ioEx}");
                    StreamWriter? failedWriter = writer;
                    writer = null;
                    try { failedWriter?.Dispose(); }
                    catch (Exception closeError) when (closeError is IOException or ObjectDisposedException)
                    { System.Diagnostics.Debug.WriteLine($"AppLog writer cleanup failed: {closeError}"); }
                }

                // Swallow the signals the batch above already satisfied, but
                // keep a wake-up if an entry was queued while the queue was
                // being drained.
                while (_pendingSignal.Wait(0)) { }
                if (!_pendingEntries.IsEmpty) _pendingSignal.Release();

                if (_stopping) break;
            }
        }
        finally
        {
            try { writer?.Dispose(); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            { System.Diagnostics.Debug.WriteLine($"AppLog final flush failed: {ex}"); }
            DropPendingEntries();
        }
    }

    // Only touched from the writer thread.
    private static DateTime _lastOpenAttemptUtc = DateTime.MinValue;

    private static StreamWriter? TryOpenWriter(out long writtenLength)
    {
        writtenLength = 0;
        _lastOpenAttemptUtc = DateTime.UtcNow;
        try
        {
            Directory.CreateDirectory(_logDir);
            writtenLength = File.Exists(_logPath)
                ? new FileInfo(_logPath).Length
                : 0;
            return OpenLogWriter(_logPath);
        }
        catch (Exception ioEx)
        {
            System.Diagnostics.Debug.WriteLine(
                $"AppLog could not open the log file: {ioEx}");
            return null;
        }
    }

    internal static StreamWriter OpenLogWriter(string path, bool truncate = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        return new StreamWriter(path, append: !truncate,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { AutoFlush = false };
    }

    internal static StreamWriter ClearLogWriter(StreamWriter writer, string path)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.Dispose();
        return OpenLogWriter(path, truncate: true);
    }

    private static StreamWriter? TrimAndReopen()
    {
        try
        {
            string[] lines = File.ReadAllLines(_logPath);
            File.WriteAllLines(_logPath, lines[(lines.Length / 2)..]);
            return TryOpenWriter(out _);
        }
        catch (Exception ioEx)
        {
            System.Diagnostics.Debug.WriteLine(
                $"AppLog could not trim the log file: {ioEx}");
            return null;
        }
    }

    private static void DropPendingEntries()
    {
        while (_pendingEntries.TryDequeue(out LogWriteRequest? request))
            request.Clear?.TrySetException(new IOException("The application log is not writable."));
    }

    /// <summary>Writes queued entries before the process ends without normal teardown.</summary>
    internal static void FlushForExit() => StopAndFlushWriter();

    private static void StopAndFlushWriter()
    {
        Task? writer;
        lock (_writerGate)
        {
            _stopping = true;
            writer = _writerTask;
        }
        if (writer is null) return;

        _pendingSignal.Release();
        try
        {
            // Bounded wait: the writer only drains the queue and flushes
            // buffered text, so this returns almost immediately; the cap
            // guards against a stalled volume while the process exits.
            writer.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // The exit flush is best-effort; losing buffered entries at
            // shutdown is preferable to hanging the exit path.
        }
    }
}
