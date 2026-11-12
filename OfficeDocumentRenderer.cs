using System.Buffers;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiExplorer;

internal interface IOfficeDocumentRenderer
{
    bool CanRender(string path);
    Task<OfficeDocumentPreview> RenderAsync(string path, CancellationToken cancellationToken = default);
    Task WarmUpAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>Reuses a private Office engine and a bounded cache of unchanged documents.</summary>
internal sealed class OfficeDocumentRenderer(string directory) : IOfficeDocumentRenderer, IAsyncDisposable
{
    private const int MaximumCachedDocuments = 8;
    private const long MaximumCacheBytes = 64 * 1024 * 1024;
    private readonly string _directory = directory ?? throw new ArgumentNullException(nameof(directory));
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<string, CacheEntry> _cache = new(StringComparer.Ordinal);
    private Process? _worker;
    private RendererProcessJob? _job;
    private string? _workspace;
    private string? _engineDirectory;
    private int _disposed;

    internal int? ProcessId => _worker is { HasExited: false } process ? process.Id : null;
    internal int ConversionCount { get; private set; }
    internal int CacheHitCount { get; private set; }
    internal int RecoveryCount { get; private set; }
    internal int? EngineProcessId { get; private set; }

    public bool CanRender(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return ExportFilter(Path.GetExtension(path)) is not null;
    }

    private static string? ExportFilter(string extension) => extension.ToLowerInvariant() switch
    {
        ".doc" or ".docx" or ".docm" or ".dot" or ".dotx" or ".dotm" or ".odt" or ".ott" => "writer_pdf_Export",
        ".xls" or ".xlsx" or ".xlsm" or ".xlsb" or ".xlt" or ".xltx" or ".xltm" or ".ods" or ".ots" => "calc_pdf_Export",
        ".ppt" or ".pptx" or ".pptm" or ".pot" or ".potx" or ".potm" or ".pps" or ".ppsx" or ".ppsm" or ".odp" or ".otp" => "impress_pdf_Export",
        ".vsd" or ".vsdx" or ".vss" or ".vst" or ".odg" => "draw_pdf_Export",
        _ => null,
    };

    public async Task WarmUpAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(50));
        await _gate.WaitAsync(timeout.Token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            await EnsureWorkerAsync(timeout.Token).ConfigureAwait(false);
        }
        catch
        {
            await StopWorkerAsync(graceful: false).ConfigureAwait(false);
            throw;
        }
        finally { _gate.Release(); }
    }

    public async Task<OfficeDocumentPreview> RenderAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        string filter = ExportFilter(Path.GetExtension(path))
            ?? throw new NotSupportedException("This is not a supported Office document type.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        string root = await Task.Run(() => Directory.CreateTempSubdirectory("MultiExplorer.OfficePreview.").FullName, timeout.Token).ConfigureAwait(false);
        var preview = new OfficeDocumentPreview(root, Path.Combine(root, "output", Path.GetFileNameWithoutExtension(path) + ".pdf"));
        try
        {
            string snapshot = Path.Combine(root, "input", Path.GetFileName(path));
            string key = await Task.Run(async () =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(snapshot)!);
                Directory.CreateDirectory(Path.GetDirectoryName(preview.Path)!);
                return await CreateSnapshotAsync(path, snapshot, timeout.Token).ConfigureAwait(false);
            }, timeout.Token).ConfigureAwait(false);
            await _gate.WaitAsync(timeout.Token).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                if (_cache.TryGetValue(key, out CacheEntry? cached) && File.Exists(cached.Path))
                {
                    await CopyFileAsync(cached.Path, preview.Path, timeout.Token).ConfigureAwait(false);
                    cached.LastUsed = Stopwatch.GetTimestamp();
                    CacheHitCount++;
                    return preview;
                }
                await ConvertWithRecoveryAsync(snapshot, preview.Path, filter, timeout.Token).ConfigureAwait(false);
                ConversionCount++;
                string cachePath = Path.Combine(_workspace!, "cache", key + ".pdf");
                long length = new FileInfo(preview.Path).Length;
                if (length <= MaximumCacheBytes)
                {
                    await CopyFileAsync(preview.Path, cachePath, timeout.Token).ConfigureAwait(false);
                    _cache[key] = new(cachePath, length);
                    TrimCache();
                }
                return preview;
            }
            finally { _gate.Release(); }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !_lifetime.IsCancellationRequested)
        {
            await preview.DisposeAsync().ConfigureAwait(false);
            throw new TimeoutException("The Office document took too long to render. Close the preview and try a smaller document.");
        }
        catch
        {
            await preview.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task ConvertWithRecoveryAsync(string snapshot, string output, string filter, CancellationToken cancellationToken)
    {
        for (int attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await EnsureWorkerAsync(cancellationToken).ConfigureAwait(false);
                await _worker!.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new
                {
                    Type = "Render", Input = snapshot, Output = output, Filter = filter,
                }).AsMemory(), cancellationToken).ConfigureAwait(false);
                await ReadResponseAsync("Rendered", cancellationToken).ConfigureAwait(false);
                if (!File.Exists(output)) throw new IOException("The Office renderer did not produce a document preview.");
                return;
            }
            catch (Exception ex) when (attempt == 0 && !cancellationToken.IsCancellationRequested &&
                (ex is IOException and not FileNotFoundException and not DirectoryNotFoundException or JsonException))
            {
                RecoveryCount++;
                AppLog.Debug(ex, nameof(OfficeDocumentRenderer),
                    "Restarting the private Office engine and retrying the same document once.");
                await StopWorkerAsync(graceful: false).ConfigureAwait(false);
                if (File.Exists(output)) File.Delete(output);
            }
            catch
            {
                // Cancellation and a second failure must stop this request's native work.
                await StopWorkerAsync(graceful: false).ConfigureAwait(false);
                throw;
            }
        }
    }

    private async Task EnsureWorkerAsync(CancellationToken cancellationToken)
    {
        if (_worker is { HasExited: false }) return;
        await StopWorkerAsync(graceful: false).ConfigureAwait(false);
        string program = Path.Combine(_directory, "program");
        string? pythonHome = Directory.Exists(program)
            ? Directory.EnumerateDirectories(program, "python-core-*").SingleOrDefault() : null;
        string executable = Path.Combine(pythonHome ?? program, "bin", "python.exe");
        string script = Path.Combine(_directory, "office_preview.py");
        if (!File.Exists(executable) || !File.Exists(script))
            throw new FileNotFoundException("The bundled Office renderer is missing. Rebuild or reinstall MultiExplorer.");
        if (_workspace is null)
        {
            _workspace = await Task.Run(() => Directory.CreateTempSubdirectory("MultiExplorer.OfficeRenderer.").FullName, cancellationToken).ConfigureAwait(false);
            Directory.CreateDirectory(Path.Combine(_workspace, "cache"));
        }
        _engineDirectory = Directory.CreateDirectory(Path.Combine(_workspace, "engine-" + Guid.NewGuid().ToString("N"))).FullName;
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = program, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        start.Environment["PATH"] = program + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        start.Environment["PYTHONHOME"] = pythonHome;
        start.Environment["PYTHONPATH"] = program;
        start.Environment["PYTHONNOUSERSITE"] = "1";
        start.Environment["SAL_DISABLESKIA"] = "1";
        start.Environment["SAL_DISABLE_OPENCL"] = "1";
        foreach (string argument in new[] { "-B", "-u", "-s", script, program, _engineDirectory }) start.ArgumentList.Add(argument);
        _job = new RendererProcessJob("Office renderer");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            _worker = Process.Start(start) ?? throw new IOException("The bundled Office renderer could not be started.");
            _job.Add(_worker);
            _worker.StandardInput.AutoFlush = true;
            _ = LogWorkerErrorsAsync(_worker);
            await _worker.StandardInput.WriteLineAsync("{\"Type\":\"Initialize\"}".AsMemory(), cancellationToken).ConfigureAwait(false);
            WorkerResponse ready = await ReadResponseAsync("Ready", cancellationToken).ConfigureAwait(false);
            EngineProcessId = ready.EngineProcessId;
        }
        catch
        {
            await StopWorkerAsync(graceful: false).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<WorkerResponse> ReadResponseAsync(string expected, CancellationToken cancellationToken)
    {
        string? line = await _worker!.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false);
        WorkerResponse? response = line is null ? null : JsonSerializer.Deserialize<WorkerResponse>(line);
        if (response?.Type != expected)
        {
            AppLog.Debug(nameof(OfficeDocumentRenderer), "Office renderer response: " + (response?.Error ?? line ?? "process exited"));
            throw new IOException(response?.Type == "Error"
                ? "The Office preview engine could not load or convert this document. Press Space to try again."
                : "The Office preview engine connection was lost. Press Space to try again.");
        }
        return response;
    }

    private static async Task LogWorkerErrorsAsync(Process worker)
    {
        try
        {
            while (await worker.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
                AppLog.Debug(nameof(OfficeDocumentRenderer), "Office worker: " + (line.Length > 1500 ? line[..1500] : line));
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        { AppLog.Debug(ex, nameof(OfficeDocumentRenderer), "The private Office worker error stream closed."); }
    }

    private void TrimCache()
    {
        long bytes = _cache.Values.Sum(entry => entry.Length);
        while (_cache.Count > MaximumCachedDocuments || bytes > MaximumCacheBytes)
        {
            var oldest = _cache.MinBy(entry => entry.Value.LastUsed);
            File.Delete(oldest.Value.Path);
            bytes -= oldest.Value.Length;
            _cache.Remove(oldest.Key);
        }
    }

    private static async Task CopyFileAsync(string source, string destination, CancellationToken cancellationToken)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<string> CreateSnapshotAsync(string path, string snapshot, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshot);
        cancellationToken.ThrowIfCancellationRequested();
        var sourceInfo = new FileInfo(path);
        long length = sourceInfo.Length;
        DateTime written = sourceInfo.LastWriteTimeUtc;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
        await using (var output = new FileStream(snapshot, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            // Hash the exact bytes being copied instead of reading the snapshot again.
            const int bufferSize = 128 * 1024;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(bufferSize);
            try
            {
                int read;
                while ((read = await input.ReadAsync(buffer.AsMemory(0, bufferSize), cancellationToken).ConfigureAwait(false)) != 0)
                {
                    hash.AppendData(buffer.AsSpan(0, read));
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }
            }
            finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
        }
        sourceInfo.Refresh();
        if (sourceInfo.Length != length || sourceInfo.LastWriteTimeUtc != written)
            throw new IOException("The document changed while its preview was being prepared. Press Space to try again.");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            Path.GetFullPath(path) + "\0" + Convert.ToHexString(hash.GetHashAndReset()))));
    }

    private async Task StopWorkerAsync(bool graceful)
    {
        Process? worker = _worker;
        RendererProcessJob? job = _job;
        string? engineDirectory = _engineDirectory;
        _worker = null;
        _job = null;
        _engineDirectory = null;
        EngineProcessId = null;
        try
        {
            if (worker is not null)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try
                {
                    if (graceful && !worker.HasExited)
                        await worker.StandardInput.WriteLineAsync("{\"Type\":\"Close\"}".AsMemory(), timeout.Token).ConfigureAwait(false);
                    else job?.Dispose();
                    await worker.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidOperationException)
                { AppLog.Debug(ex, nameof(OfficeDocumentRenderer), "Stopping the private Office worker."); }
            }
        }
        finally
        {
            job?.Dispose();
            if (worker is not null)
            {
                try
                {
                    if (!worker.HasExited) worker.Kill(entireProcessTree: true);
                    using var stopped = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    await worker.WaitForExitAsync(stopped.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException)
                { AppLog.Debug(ex, nameof(OfficeDocumentRenderer), "The private Office process was already stopped."); }
            }
            worker?.Dispose();
            if (engineDirectory is not null) await DeleteWorkspaceAsync(engineDirectory).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _lifetime.Cancel();
        _job?.Dispose();
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopWorkerAsync(graceful: true).ConfigureAwait(false);
            _cache.Clear();
            if (_workspace is not null) await DeleteWorkspaceAsync(_workspace).ConfigureAwait(false);
        }
        finally { _gate.Release(); _lifetime.Dispose(); }
    }

    private static async Task DeleteWorkspaceAsync(string directory)
    {
        string full = Path.GetFullPath(directory);
        string prefix = Path.Combine(Path.GetFullPath(Path.GetTempPath()), "MultiExplorer.OfficeRenderer.");
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Office renderer cleanup must remain in its private temporary directory.");
        for (int attempt = 0; attempt < 20; attempt++)
        {
            try { await Task.Run(() => { if (Directory.Exists(full)) Directory.Delete(full, recursive: true); }).ConfigureAwait(false); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 19) AppLog.Debug(ex, nameof(OfficeDocumentRenderer), "Office renderer cache files are still in use.");
                else await Task.Delay(100).ConfigureAwait(false);
            }
        }
    }

    private sealed class CacheEntry(string path, long length)
    {
        internal string Path { get; } = path;
        internal long Length { get; } = length;
        internal long LastUsed { get; set; } = Stopwatch.GetTimestamp();
    }

    private sealed class WorkerResponse
    {
        public string? Type { get; set; }
        public string? Error { get; set; }
        public int? EngineProcessId { get; set; }
    }
}

internal sealed class OfficeDocumentPreview(string directory, string path) : IAsyncDisposable
{
    private readonly string _directory = directory ?? throw new ArgumentNullException(nameof(directory));
    internal string Path { get; } = path ?? throw new ArgumentNullException(nameof(path));

    public async ValueTask DisposeAsync()
    {
        string full = System.IO.Path.GetFullPath(_directory);
        string prefix = System.IO.Path.Combine(System.IO.Path.GetFullPath(System.IO.Path.GetTempPath()), "MultiExplorer.OfficePreview.");
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Office preview cleanup must remain in its private temporary directory.");
        for (int attempt = 0; attempt < 10; attempt++)
        {
            try { await Task.Run(() => { if (Directory.Exists(full)) Directory.Delete(full, recursive: true); }).ConfigureAwait(false); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 9) AppLog.Debug(ex, nameof(OfficeDocumentPreview), "Office preview cache files are still in use.");
                else await Task.Delay(100).ConfigureAwait(false);
            }
        }
    }
}
