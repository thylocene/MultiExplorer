using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using MultiExplorer.ViewerHost;

namespace MultiExplorer;

internal interface IBuiltInFileViewer : IDisposable, IAsyncDisposable
{
    Task ToggleAsync(Control owner, string path, CancellationToken cancellationToken = default);
    Task PrepareAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    void ApplyTheme();
    void Close();
    ValueTask IAsyncDisposable.DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
}

/// <summary>Owns only the private renderer process started by this viewer session.</summary>
internal sealed class BundledFileViewerSession : IBuiltInFileViewer
{
    private readonly string _directory;
    private readonly string _stateDirectory;
    private readonly bool _offscreen;
    private readonly bool _ownsStateDirectory;
    private readonly SemaphoreSlim _commands = new(1, 1);
    private readonly SemaphoreSlim _previews = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<ViewerHostMessage>> _pending = new();
    private readonly CancellationTokenSource _lifetime = new();
    private NamedPipeServerStream? _pipe;
    private StreamWriter? _writer;
    private Process? _process;
    private TaskCompletionSource<ViewerHostMessage>? _ready;
    private Task? _readerTask;
    private CancellationTokenSource? _readerLifetime;
    private RendererProcessJob? _processJob;
    private volatile bool _workerHealthy;
    private readonly TimeSpan _requestTimeout;
    private readonly TaskCompletionSource _disposalCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _disposalStarted;
    private int _nextRequest;
    private int _activeOpenRequest;
    private bool? _rendererBusy;
    private bool _disposed;
    private string? _path;
    private BuiltInFileViewerForm? _window;
    private readonly IOfficeDocumentRenderer _officeRenderer;
    private readonly bool _ownsOfficeRenderer;
    private OfficeDocumentPreview? _officePreview;
    private readonly MarkdownPreviewCache _markdown;
    private readonly bool _prepareMarkdown;
    private readonly PreviewLinkServer _links;
    private readonly List<(string Path, string Fragment)> _history = [];
    private int _historyIndex = -1;
    private string _fragment = string.Empty;
    private bool _navigationPending;
    private CancellationTokenSource? _previewLoad;
    private int _resizeVersion;
    private bool _resizeQueued;
    private string? _rendererLog;
    private string? _nextFilePath;
    private string? _previousFilePath;

    internal ViewerHostMessage? CurrentPreview { get; private set; }
    internal string[] AvailablePlugins { get; private set; } = [];
    internal BuiltInFileViewerForm? PreviewWindow => _window;
    internal event EventHandler? Closed;
    internal string StateDirectory => _stateDirectory;
    internal int? ProcessId => _process is { HasExited: false } process ? process.Id : null;

    internal BundledFileViewerSession(string? directory = null, string? stateDirectory = null, bool offscreen = false,
        IOfficeDocumentRenderer? officeRenderer = null, TimeSpan? requestTimeout = null, bool prepareMarkdown = true)
    {
        _directory = directory ?? Path.Combine(AppContext.BaseDirectory, "BuiltInViewer");
        _ownsStateDirectory = stateDirectory is null;
        _stateDirectory = stateDirectory ?? Path.Combine(Path.GetTempPath(), "MultiExplorer.Viewer." + Guid.NewGuid().ToString("N"));
        _offscreen = offscreen;
        _ownsOfficeRenderer = officeRenderer is null;
        _officeRenderer = officeRenderer ?? new OfficeDocumentRenderer(Path.Combine(_directory, "OfficeRenderer"));
        _requestTimeout = requestTimeout ?? TimeSpan.FromSeconds(30);
        _prepareMarkdown = prepareMarkdown;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(_requestTimeout, TimeSpan.Zero);
        _links = new PreviewLinkServer(LinkRequested);
        _markdown = new MarkdownPreviewCache(_links.Register, _links.Retain);
    }

    public async Task ToggleAsync(Control owner, string path, CancellationToken cancellationToken = default)
        => await ShowAsync(owner, path, string.Empty, resetHistory: true, historyIndex: null, cancellationToken);

    private async Task ShowAsync(Control owner, string path, string fragment, bool resetHistory,
        int? historyIndex, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (owner.IsDisposed || owner.Disposing) return;
        if (owner.InvokeRequired) throw new InvalidOperationException("Previews must be requested on the UI thread.");
        using var loading = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        // Native content must not queue behind background renderer startup.
        // Keep display requests serialized separately from renderer commands.
        await _previews.WaitAsync(loading.Token);
        bool commandsHeld = false;
        _previewLoad = loading;
        Task<OfficeDocumentPreview>? conversion = null;
        Task? firstPage = null;
        using var firstPageLifetime = CancellationTokenSource.CreateLinkedTokenSource(loading.Token);
        try
        {
            if (CurrentPreview is not null && ProcessId is not null && string.Equals(path, _path, StringComparison.OrdinalIgnoreCase)
                && fragment == _fragment)
            {
                if (!_offscreen && _window is { IsDisposed: false } existing)
                {
                    if (existing.WindowState == FormWindowState.Minimized)
                        existing.WindowState = FormWindowState.Normal;
                    existing.Activate();
                }
                return;
            }
            BuiltInFileViewerForm window = EnsureWindow(owner);
            CurrentPreview = null;
            _activeOpenRequest = 0;
            window.SetFile(path);
            ( _previousFilePath, _nextFilePath) = await FindAdjacentSameTypeAsync(path, loading.Token);
            window.SetPreviousFileAvailable(_previousFilePath is not null);
            window.SetNextFileAvailable(_nextFilePath is not null);
            _path = path;
            _fragment = fragment;
            string? text = await SmallTextPreview.TryReadAsync(path, loading.Token);
            if (text is not null) window.ShowTextPreview(text);
            else if (await SmallImagePreview.TryReadAsync(path, loading.Token) is { } image)
                window.ShowImagePreview(image);
            if (Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                firstPage = ShowFirstPdfPageAsync(window, path, path, firstPageLifetime.Token);
            loading.Token.ThrowIfCancellationRequested();
            if (_officeRenderer.CanRender(path))
            {
                window.SetLoading(true, "Rendering document…");
                conversion = _officeRenderer.RenderAsync(path, loading.Token);
            }
            await _commands.WaitAsync(loading.Token);
            commandsHeld = true;
            try
            {
                // Preserve background startup and loaded rendering resources across files.
                // EnsureWorkerAsync replaces a disconnected or failed renderer when needed.
                await EnsureWorkerAsync(loading.Token);
                _path = path;
                if (window.IsDisposed) { await CloseWorkerAsync(); return; }
                await RequestAsync(new() { Type = "Clear" }, loading.Token);
                await DisposeOfficePreviewAsync();
                string renderedPath = path;
                if (conversion is not null)
                {
                    Task<OfficeDocumentPreview> pendingConversion = conversion;
                    conversion = null;
                    _officePreview = await pendingConversion;
                    renderedPath = _officePreview.Path;
                    firstPage = ShowFirstPdfPageAsync(window, renderedPath, path, firstPageLifetime.Token);
                }
                else if (_prepareMarkdown) renderedPath = await _markdown.PrepareAsync(path, loading.Token);
                NativeMethods.AllowSetForegroundWindow(_process!.Id);
                _rendererBusy = null;
                CurrentPreview = await RequestAsync(new()
                {
                    Type = "Open", Path = renderedPath, SourcePath = path, Fragment = fragment, OwnerHandle = window.Handle.ToInt64(),
                    ParentHandle = window.PreviewHandle.ToInt64(),
                    Width = window.ViewportSize.Width, Height = window.ViewportSize.Height,
                    Dark = ThemeManager.IsDark, Offscreen = _offscreen,
                }, loading.Token);
                await _markdown.SetActivePreviewAsync(renderedPath, loading.Token);
            }
            catch (Exception ex) when (window.HasNativePreview && ex is IOException or TimeoutException
                && !loading.IsCancellationRequested)
            {
                await CloseWorkerAsync(closeWindow: false);
                _path = path;
                _activeOpenRequest = 0;
                _rendererBusy = false;
                CurrentPreview = new() { Type = "Opened", Path = path,
                    Renderer = window.HasImagePreview ? "MultiExplorer.ImagePreview" : "MultiExplorer.TextPreview",
                    ImageZoomAvailable = window.HasImagePreview };
                AppLog.Debug(ex, nameof(BundledFileViewerSession), "Keeping the native preview after the renderer failed.");
            }
            if (resetHistory)
            {
                _history.Clear();
                _history.Add((path, fragment));
                _historyIndex = 0;
            }
            else if (historyIndex is int index) _historyIndex = index;
            else
            {
                if (_historyIndex + 1 < _history.Count)
                    _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
                _history.Add((path, fragment));
                _historyIndex = _history.Count - 1;
            }
            bool busy = _rendererBusy ?? CurrentPreview.IsBusy;
            window.SetImageZoomAvailable(CurrentPreview.ImageZoomAvailable || CurrentPreview.Renderer == "MultiExplorer.ImagePreview",
                CurrentPreview.ImageCopyAvailable, CurrentPreview.ImageInfoAvailable);
            if (CurrentPreview.Renderer is not ("MultiExplorer.TextPreview" or "MultiExplorer.ImagePreview"))
            {
                if (!busy) window.ShowRenderedPreview();
            }
            if (!busy && CurrentPreview.Renderer?.Contains("ImageViewer", StringComparison.OrdinalIgnoreCase) == true)
                window.SetLoading(false, ImageDetails(path));
            else
                window.SetLoading(busy, busy ? "Loading preview." : "Esc closes this preview.");
            if (!_offscreen) window.Activate();
        }
        catch (OperationCanceledException) when ((loading.IsCancellationRequested || _lifetime.IsCancellationRequested) && !cancellationToken.IsCancellationRequested)
        {
            if (commandsHeld) await CloseWorkerAsync();
        }
        catch (Exception ex)
        {
            if (commandsHeld && (ex is RendererConnectionException or OperationCanceledException || !_workerHealthy))
                await CloseWorkerAsync(closeWindow: false);
            _path = null;
            _activeOpenRequest = 0;
            CurrentPreview = null;
            _window?.SetLoading(false, "Could not display the preview: " + ex.Message);
            throw;
        }
        finally
        {
            firstPageLifetime.Cancel();
            if (firstPage is not null)
            {
                try { await firstPage; }
                catch (OperationCanceledException) when (firstPageLifetime.IsCancellationRequested)
                { Debug.WriteLine("Initial PDF page rendering ended with the preview request."); }
                catch (Exception ex)
                { AppLog.Debug(ex, nameof(ShowFirstPdfPageAsync), "The interactive document renderer retains this preview."); }
            }
            if (conversion is not null)
            {
                loading.Cancel();
                try { await (await conversion).DisposeAsync(); }
                catch (Exception ex) { Debug.WriteLine($"Discarding an unused Office preview: {ex}"); }
            }
            _previewLoad = null;
            if (commandsHeld) _commands.Release();
            _previews.Release();
        }
    }

    private async Task ShowFirstPdfPageAsync(BuiltInFileViewerForm window, string pdf, string sourcePath,
        CancellationToken cancellationToken)
    {
        Bitmap? image = await FirstPdfPagePreview.TryReadAsync(pdf, window.ViewportSize, cancellationToken);
        if (image is null) return;
        if (cancellationToken.IsCancellationRequested || !ReferenceEquals(_window, window)
            || !string.Equals(_path, sourcePath, StringComparison.OrdinalIgnoreCase))
        {
            image.Dispose();
            return;
        }
        window.ShowImagePreview(image);
    }

    private BuiltInFileViewerForm EnsureWindow(Control owner)
    {
        if (_window is { IsDisposed: false }) return _window;
        var window = new BuiltInFileViewerForm(owner);
        window.FormClosed += ViewerClosed;
        window.ViewportChanged += ViewportChanged;
        window.PreviousFileRequested += PreviousFileRequested;
        window.NextFileRequested += NextFileRequested;
        window.ZoomRequested += ZoomRequested;
        window.ImageActionRequested += ImageActionRequested;
        if (_offscreen)
        {
            window.StartPosition = FormStartPosition.Manual;
            window.Location = new Point(-30000, -30000);
        }
        _window = window;
        if (owner.FindForm() is { } form) window.Show(form);
        else window.Show();
        return window;
    }

    private void ZoomRequested(object? sender, int percent)
    {
        _ = SendZoomAsync(percent);
    }

    private static string ImageDetails(string path)
    {
        try
        {
            using var image = System.Drawing.Image.FromFile(path);
            return $"{Path.GetFileName(path)} — {image.Width} x {image.Height}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Path.GetFileName(path);
        }
    }

    private async Task SendZoomAsync(int percent)
    {
        if (_disposed || !_workerHealthy) return;
        try
        {
            await WriteNotificationAsync(new() { Type = "Zoom", ZoomPercent = percent });
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            AppLog.Debug(ex, nameof(BundledFileViewerSession), "Could not send the zoom update to the renderer.");
        }
    }

    private void ImageActionRequested(object? sender, string action)
    {
        if (string.Equals(action, "copy", StringComparison.OrdinalIgnoreCase))
        {
            _ = CopyImageFileToClipboardAsync();
            return;
        }
        _ = SendImageActionAsync(action);
    }

    private async Task CopyImageFileToClipboardAsync()
    {
        if (string.IsNullOrWhiteSpace(_path) || !File.Exists(_path))
        {
            _window?.SetStatus("The image could not be copied.");
            return;
        }
        var sharing = new FileSharingService();
        bool copied = await sharing.CopyFilesAsync([_path], _lifetime.Token);
        _window?.SetStatus(copied
            ? "Image copied to clipboard."
            : "The image could not be copied.");
    }

    private async Task SendImageActionAsync(string action)
    {
        if (_disposed || !_workerHealthy) return;
        try
        {
            await WriteNotificationAsync(new() { Type = "ImageAction", ImageAction = action });
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            AppLog.Debug(ex, nameof(BundledFileViewerSession), "Could not send the image action.");
        }
    }

    private void LinkRequested(string target)
    {
        BuiltInFileViewerForm? window = _window;
        if (_disposed || window is not { IsDisposed: false, IsHandleCreated: true }) return;
        window.BeginInvoke(new Action(async () =>
        {
            try
            {
                var uri = new Uri(target);
                await NavigateAsync(uri.LocalPath, uri.Fragment.TrimStart('#'), historyIndex: null);
            }
            catch (Exception ex) { ReportNavigationFailure(ex); }
        }));
    }

    private async void PreviousFileRequested(object? sender, EventArgs e)
    {
        try
        {
            if (_previousFilePath is { } previous) await NavigateAsync(previous, string.Empty, historyIndex: null);
        }
        catch (Exception ex) { ReportNavigationFailure(ex); }
    }

    private async void NextFileRequested(object? sender, EventArgs e)
    {
        try
        {
            if (_nextFilePath is { } next) await NavigateAsync(next, string.Empty, historyIndex: null);
        }
        catch (Exception ex) { ReportNavigationFailure(ex); }
    }

    private static Task<(string? Previous, string? Next)> FindAdjacentSameTypeAsync(string path, CancellationToken cancellationToken)
        => Task.Run(() =>
        {
            string? directory = Path.GetDirectoryName(path);
            string extension = Path.GetExtension(path);
            if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(extension)) return ((string?)null, null);
            try
            {
                string[] matches = Directory.EnumerateFiles(directory)
                    .Where(candidate => string.Equals(Path.GetExtension(candidate), extension, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(candidate => Path.GetFileName(candidate), StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                int current = Array.FindIndex(matches, candidate => string.Equals(candidate, path, StringComparison.OrdinalIgnoreCase));
                cancellationToken.ThrowIfCancellationRequested();
                AppLog.Debug(nameof(FindAdjacentSameTypeAsync),
                    $"Extension '{extension}' sibling scan found {matches.Length} matching files; current index={current}.");
                return (current > 0 ? matches[current - 1] : null,
                    current >= 0 && current + 1 < matches.Length ? matches[current + 1] : null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Debug(ex, nameof(FindAdjacentSameTypeAsync),
                    $"Could not enumerate same-extension files for extension '{extension}'.");
                return ((string?)null, null);
            }
        }, cancellationToken);

    internal async Task GoBackAsync() => await NavigateHistoryAsync(-1);
    internal async Task GoForwardAsync() => await NavigateHistoryAsync(1);

    private async Task NavigateHistoryAsync(int direction)
    {
        int index = _historyIndex + direction;
        if (index < 0 || index >= _history.Count) return;
        (string path, string fragment) = _history[index];
        await NavigateAsync(path, fragment, index);
    }

    private async Task NavigateAsync(string path, string fragment, int? historyIndex)
    {
        if (_navigationPending || _disposed || _window is not { IsDisposed: false } window) return;
        _navigationPending = true;
        try
        {
            bool exists = await Task.Run(() => File.Exists(path) || Directory.Exists(path), _lifetime.Token);
            if (!exists) { window.SetLoading(false, "The linked file could not be found: " + path); return; }
            await ShowAsync(window.Owner ?? (Control)window, path, fragment, resetHistory: false, historyIndex, _lifetime.Token);
        }
        finally { _navigationPending = false; }
    }

    private void ReportNavigationFailure(Exception error)
    {
        _window?.SetLoading(false, "Could not preview the linked file: " + error.Message);
        AppLog.Warn(error, nameof(BundledFileViewerSession), "Could not preview a document link.");
    }

    public async Task PrepareAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var preparation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        await _commands.WaitAsync(preparation.Token);
        try { await Task.WhenAll(EnsureWorkerAsync(preparation.Token), FirstPdfPagePreview.PrepareAsync(preparation.Token)); }
        finally { _commands.Release(); }
    }

    private void ViewerClosed(object? sender, FormClosedEventArgs e)
    {
        _previewLoad?.Cancel();
        Close();
        Closed?.Invoke(this, EventArgs.Empty);
    }
    private void ViewportChanged(object? sender, EventArgs e)
    {
        unchecked { _resizeVersion++; }
        QueueResize();
    }

    // Viewport notifications and their continuations run on the owner UI thread.
    // One pending notification reads the latest size after other commands finish.
    private void QueueResize()
    {
        if (_resizeQueued || _disposed || _window is not { IsDisposed: false }) return;
        _resizeQueued = true;
        _ = ResizeAsync();
    }

    private async Task ResizeAsync()
    {
        int processedVersion = _resizeVersion;
        try
        {
            await _commands.WaitAsync(_lifetime.Token);
            try
            {
                processedVersion = _resizeVersion;
                if (_window is { IsDisposed: false } window && _workerHealthy)
                    await WriteNotificationAsync(new()
                    { Type = "Resize", Width = window.ViewportSize.Width, Height = window.ViewportSize.Height });
            }
            finally { _commands.Release(); }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        { AppLog.Debug(ex, nameof(ResizeAsync), "The preview closed during resizing."); }
        finally
        {
            _resizeQueued = false;
            if (processedVersion != _resizeVersion) QueueResize();
        }
    }

    private void CloseWindow()
    {
        BuiltInFileViewerForm? window = _window;
        _window = null;
        if (window is null || window.IsDisposed) return;
        void Close()
        {
            window.FormClosed -= ViewerClosed;
            window.ViewportChanged -= ViewportChanged;
            window.PreviousFileRequested -= PreviousFileRequested;
            window.Close();
            window.Dispose();
        }
        if (window.InvokeRequired) window.BeginInvoke((Action)Close);
        else Close();
    }

    private async Task EnsureWorkerAsync(CancellationToken cancellationToken)
    {
        if (_workerHealthy && _readerTask is { IsCompleted: false } &&
            _process is { HasExited: false } && _pipe is { IsConnected: true }) return;
        if (_process is not null || _pipe is not null)
            await CloseWorkerAsync(closeWindow: false);
        string executable = Path.Combine(_directory, "MultiExplorer.ViewerHost.exe");
        if (!File.Exists(executable)) throw new FileNotFoundException("The bundled file renderer is missing. Rebuild or reinstall MultiExplorer.", executable);
        await Task.Run(() => Directory.CreateDirectory(_stateDirectory), cancellationToken);
        string pipeName = $"MultiExplorer.Viewer.{Environment.ProcessId}.{Guid.NewGuid():N}";
        var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        _pipe = pipe;
        _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        string log = Path.Combine(_stateDirectory, $"renderer-{Guid.NewGuid():N}.log");
        _rendererLog = log;
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, WorkingDirectory = _directory, CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        foreach (string argument in new[] { "--pipe", pipeName, "--state", _stateDirectory, "--log", log }) start.ArgumentList.Add(argument);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        string startupStage = "starting the renderer";
        try
        {
            _processJob = new RendererProcessJob("file renderer");
            _process = Process.Start(start) ?? throw new IOException("The bundled renderer could not be started.");
            _processJob.Add(_process);
            NativeMethods.AllowSetForegroundWindow(_process.Id);
            startupStage = "connecting to the renderer";
            Task connected = pipe.WaitForConnectionAsync(timeout.Token);
            Task exited = _process.WaitForExitAsync(timeout.Token);
            if (await Task.WhenAny(connected, exited) == exited)
            {
                string error = File.Exists(log) ? await File.ReadAllTextAsync(log, cancellationToken) : "The renderer exited before connecting.";
                throw new IOException(error);
            }
            await connected;
            _writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
            _readerLifetime = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _workerHealthy = true;
            _readerTask = ReadMessagesAsync(pipe, _ready, _readerLifetime.Token);
            startupStage = "discovering the bundled preview plug-ins";
            ViewerHostMessage ready = await _ready.Task.WaitAsync(timeout.Token);
            AvailablePlugins = ready.Plugins ?? [];
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested
            && !_lifetime.IsCancellationRequested)
        {
            try
            {
                string diagnostics;
                try
                {
                    diagnostics = await File.ReadAllTextAsync(log, CancellationToken.None);
                }
                catch (Exception readError) when (readError is IOException or UnauthorizedAccessException)
                {
                    diagnostics = "The renderer startup log could not be read: " + readError.Message;
                }
                AppLog.Warn(ex, nameof(EnsureWorkerAsync),
                    $"Preview startup timed out while {startupStage}. Renderer log: {log}{Environment.NewLine}{diagnostics}");
            }
            finally { await CloseWorkerAsync(closeWindow: false); }
            throw new TimeoutException($"The built-in viewer timed out while {startupStage}. See the application log for details.", ex);
        }
        catch
        {
            await CloseWorkerAsync(closeWindow: false);
            throw;
        }
    }

    internal async Task<ViewerHostMessage> InspectAsync(string? capturePath = null, CancellationToken cancellationToken = default)
    {
        await _commands.WaitAsync(cancellationToken);
        try { return await RequestAsync(new() { Type = "Inspect", CapturePath = capturePath }, cancellationToken); }
        finally { _commands.Release(); }
    }

    internal async Task ActivateLinkAsync(string text, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        await _commands.WaitAsync(cancellationToken);
        try { await RequestAsync(new() { Type = "ActivateLink", LinkText = text }, cancellationToken); }
        finally { _commands.Release(); }
    }

    private async Task<ViewerHostMessage> RequestAsync(ViewerHostMessage message, CancellationToken cancellationToken)
    {
        NamedPipeServerStream? pipe = _pipe;
        if (!_workerHealthy || pipe is not { IsConnected: true } || _writer is null)
            throw new RendererConnectionException("The preview renderer connection is unavailable. Press Space to try again.");
        message.RequestId = Interlocked.Increment(ref _nextRequest);
        if (message.Type == "Open") _activeOpenRequest = message.RequestId;
        var completed = new TaskCompletionSource<ViewerHostMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[message.RequestId] = completed;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        timeout.CancelAfter(_requestTimeout);
        try
        {
            try { await _writer.WriteLineAsync(JsonSerializer.Serialize(message).AsMemory(), timeout.Token); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                var failure = new RendererConnectionException("The preview renderer connection was lost. Press Space to try again.", ex);
                MarkWorkerFailed(pipe, failure);
                throw failure;
            }
            return await completed.Task.WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested && !_lifetime.IsCancellationRequested)
        {
            await LogRendererTimeoutAsync(message.Type);
            var failure = new RendererConnectionException("The preview renderer did not respond in time. Press Space to try again.", ex);
            MarkWorkerFailed(pipe, failure);
            throw failure;
        }
        finally
        {
            _pending.TryRemove(message.RequestId, out _);
            if (completed.Task.IsFaulted) _ = completed.Task.Exception;
        }
    }

    private async Task LogRendererTimeoutAsync(string command)
    {
        string diagnostics;
        try
        {
            diagnostics = _rendererLog is { } log
                ? await File.ReadAllTextAsync(log, CancellationToken.None)
                : "No renderer log was created.";
            if (diagnostics.Length > 16384) diagnostics = diagnostics[^16384..];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            diagnostics = "The renderer log could not be read: " + ex.Message;
        }
        AppLog.Debug(nameof(BundledFileViewerSession), $"Renderer timed out during {command}. Renderer progress:{Environment.NewLine}{diagnostics}");
    }

    private async Task WriteNotificationAsync(ViewerHostMessage message)
    {
        NamedPipeServerStream? pipe = _pipe;
        StreamWriter? writer = _writer;
        if (!_workerHealthy || pipe is not { IsConnected: true } || writer is null) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        timeout.CancelAfter(_requestTimeout);
        try { await writer.WriteLineAsync(JsonSerializer.Serialize(message).AsMemory(), timeout.Token); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            if (!_lifetime.IsCancellationRequested)
                MarkWorkerFailed(pipe, new RendererConnectionException("The preview renderer stopped accepting updates. Press Space to try again.", ex));
            throw;
        }
    }

    private async Task ReadMessagesAsync(NamedPipeServerStream pipe,
        TaskCompletionSource<ViewerHostMessage> ready, CancellationToken cancellationToken)
    {
        try
        {
            using var reader = new StreamReader(pipe, Encoding.UTF8, true, 4096, leaveOpen: true);
            while (await reader.ReadLineAsync(cancellationToken) is { } line)
            {
                ViewerHostMessage? message = JsonSerializer.Deserialize<ViewerHostMessage>(line);
                if (message is null) continue;
                if (message.Type == "Ready") ready.TrySetResult(message);
                else if (message.Type == "Closed")
                {
                    if (ReferenceEquals(_pipe, pipe) && _activeOpenRequest != 0 && message.RequestId == _activeOpenRequest)
                    { _path = null; CurrentPreview = null; CloseWindow(); Close(); }
                }
                else if (message.Type == "Status")
                {
                    if (ReferenceEquals(_pipe, pipe) && string.Equals(_path, message.Path, StringComparison.OrdinalIgnoreCase)
                        && (message.RequestId == 0 || message.RequestId == _activeOpenRequest))
                    {
                        _rendererBusy = message.IsBusy;
                        bool busy = message.IsBusy;
                        _window?.SetImageZoomAvailability(message.ImageZoomAvailable);
                        if (!busy && CurrentPreview?.Renderer is not ("MultiExplorer.TextPreview" or "MultiExplorer.ImagePreview"))
                            _window?.ShowRenderedPreview();
                        _window?.SetLoading(busy, busy ? "Loading preview."
                            : string.IsNullOrWhiteSpace(message.DocumentText) ? "Esc closes this preview." : message.DocumentText);
                    }
                }
                else if (message.Type == "ZoomChanged")
                {
                    if (ReferenceEquals(_pipe, pipe)) _window?.DisplayZoomPercent(message.ZoomPercent);
                }
                else if (message.Type == "ImageInfo")
                {
                    if (ReferenceEquals(_pipe, pipe) && !string.IsNullOrWhiteSpace(message.ImageInfo))
                        _window?.ShowImageInfo(message.ImageInfo);
                }
                else if (message.Type == "Error")
                {
                    var error = new IOException(message.Error ?? "The file could not be rendered.");
                    if (message.RequestId == 0 && !ready.Task.IsCompleted) ready.TrySetException(error);
                    else if (_pending.TryGetValue(message.RequestId, out var failed)) failed.TrySetException(error);
                    else if (message.RequestId == 0 || message.RequestId == _activeOpenRequest)
                    {
                        _window?.SetLoading(false, "Could not display the preview: " + error.Message);
                        AppLog.Warn(error, "File preview", "The file preview could not be rendered.");
                    }
                }
                else if (_pending.TryGetValue(message.RequestId, out var completed)) completed.TrySetResult(message);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or JsonException)
        { Debug.WriteLine($"The private renderer connection closed: {ex}"); }
        finally
        {
            var failure = new RendererConnectionException("The preview renderer connection closed. Press Space to try again.");
            ready.TrySetException(failure);
            MarkWorkerFailed(pipe, failure);
        }
    }

    private void MarkWorkerFailed(NamedPipeServerStream pipe, RendererConnectionException failure)
    {
        if (!ReferenceEquals(_pipe, pipe) || !_workerHealthy) return;
        _workerHealthy = false;
        CurrentPreview = null;
        _path = null;
        _activeOpenRequest = 0;
        foreach (var pending in _pending.Values) pending.TrySetException(failure);
        if (!_disposed) _window?.SetLoading(false, _window.HasNativePreview ? "Esc closes this preview." : failure.Message);
        _ = CloseFailedWorkerAsync(pipe);
    }

    private async Task CloseFailedWorkerAsync(NamedPipeServerStream failedPipe)
    {
        try
        {
            await _commands.WaitAsync(_lifetime.Token);
            try
            {
                if (ReferenceEquals(_pipe, failedPipe)) await CloseWorkerAsync(closeWindow: false);
            }
            finally { _commands.Release(); }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        { AppLog.Debug(ex, nameof(CloseFailedWorkerAsync), "The failed renderer was already stopped."); }
    }

    public void ApplyTheme()
    {
        _window?.ApplyTheme();
        _ = ApplyThemeAsync();
    }

    public void Close() => _ = CloseAsync();

    private async Task CloseAsync()
    {
        try
        {
            await _previews.WaitAsync();
            try
            {
                await _commands.WaitAsync();
                try
                {
                    if (_disposed) await CloseWorkerAsync();
                    else await ClosePreviewAsync();
                }
                finally { _commands.Release(); }
            }
            finally { _previews.Release(); }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { AppLog.Debug(ex, nameof(CloseAsync), "The private renderer was already stopped."); }
    }

    private async Task ApplyThemeAsync()
    {
        try
        {
            await _commands.WaitAsync(_lifetime.Token);
            try
            {
                await WriteNotificationAsync(new() { Type = "Theme", Dark = ThemeManager.IsDark });
            }
            finally { _commands.Release(); }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        { AppLog.Debug(ex, nameof(ApplyTheme), "The renderer closed during a theme change."); }
    }

    private async Task ClosePreviewAsync()
    {
        _activeOpenRequest = 0;
        _path = null;
        CurrentPreview = null;
        if (_process is { HasExited: false } && _pipe is { IsConnected: true })
        {
            try { await RequestAsync(new() { Type = "Reset" }, _lifetime.Token); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException)
            {
                AppLog.Debug(ex, nameof(ClosePreviewAsync), "Restarting the renderer after preview closure.");
                await CloseWorkerAsync();
                return;
            }
        }
        CloseWindow();
        _history.Clear();
        _historyIndex = -1;
        _fragment = string.Empty;
        await DisposeOfficePreviewAsync();
        await _markdown.SetActivePreviewAsync(null);
    }

    private async Task CloseWorkerAsync(bool closeWindow = true)
    {
        Process? process = _process;
        NamedPipeServerStream? pipe = _pipe;
        StreamWriter? writer = _writer;
        Task? reader = _readerTask;
        CancellationTokenSource? readerLifetime = _readerLifetime;
        RendererProcessJob? job = _processJob;
        bool requestShutdown = _workerHealthy && reader is { IsCompleted: false }
            && process is { HasExited: false } && pipe is { IsConnected: true };
        _workerHealthy = false;
        _process = null;
        _pipe = null;
        _writer = null;
        _readerTask = null;
        _readerLifetime = null;
        _processJob = null;
        _path = null;
        _activeOpenRequest = 0;
        CurrentPreview = null;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            if (requestShutdown && writer is not null)
            {
                try { await writer.WriteLineAsync(JsonSerializer.Serialize(new ViewerHostMessage { Type = "Close" }).AsMemory(), timeout.Token); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
                { Debug.WriteLine($"The renderer closed before accepting shutdown: {ex}"); }
            }
            // Disposing a writer flushes its buffer. Do that while its pipe is
            // still open, before cancelling reads or disposing the transport.
            if (writer is not null)
            {
                Task disposingWriter = writer.DisposeAsync().AsTask();
                try { await disposingWriter.WaitAsync(timeout.Token); }
                catch (OperationCanceledException) when (timeout.IsCancellationRequested)
                {
                    pipe?.Dispose();
                    try { await disposingWriter.WaitAsync(TimeSpan.FromSeconds(2)); }
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException or TimeoutException or InvalidOperationException)
                    { Debug.WriteLine($"The disconnected renderer writer stopped during cleanup: {ex}"); }
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
                { Debug.WriteLine($"The renderer writer was disconnected during cleanup: {ex}"); }
                writer = null;
            }
            readerLifetime?.Cancel();
            pipe?.Dispose();
            if (process is not null)
            {
                try { await process.WaitForExitAsync(timeout.Token); }
                catch (OperationCanceledException) when (timeout.IsCancellationRequested)
                {
                    job?.Dispose();
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                    using var forced = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await process.WaitForExitAsync(forced.Token);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { Debug.WriteLine($"The renderer was already closed: {ex}"); }
        finally
        {
            job?.Dispose();
            readerLifetime?.Cancel();
            pipe?.Dispose();
            if (reader is not null)
            {
                try { await reader.WaitAsync(TimeSpan.FromSeconds(2)); }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException or ObjectDisposedException)
                { Debug.WriteLine($"The renderer response reader stopped during cleanup: {ex}"); }
            }
            if (writer is not null)
            {
                try { await writer.DisposeAsync(); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
                { Debug.WriteLine($"The renderer output stream was already closed: {ex}"); }
            }
            if (closeWindow) CloseWindow();
            readerLifetime?.Dispose();
            process?.Dispose();
            await DisposeOfficePreviewAsync();
        }
    }

    private async Task DisposeOfficePreviewAsync()
    {
        OfficeDocumentPreview? preview = _officePreview;
        _officePreview = null;
        if (preview is not null) await preview.DisposeAsync();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposalStarted, 1) != 0) return;
        _disposed = true;
        _lifetime.Cancel();
        _ = FinishDisposalAsync();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return new(_disposalCompleted.Task);
    }

    private async Task FinishDisposalAsync()
    {
        try
        {
            await CloseAsync();
            await _links.DisposeAsync();
            await _markdown.DisposeAsync();
            if (_ownsOfficeRenderer && _officeRenderer is IAsyncDisposable renderer)
                await renderer.DisposeAsync();
            if (_ownsStateDirectory) await DeleteStateDirectoryAsync();
            _disposalCompleted.TrySetResult();
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(FinishDisposalAsync), "Could not finish file viewer cleanup.");
            _disposalCompleted.TrySetException(ex);
        }
        finally { _lifetime.Dispose(); }
    }

    private async Task DeleteStateDirectoryAsync()
    {
        string full = Path.GetFullPath(_stateDirectory);
        string prefix = Path.Combine(Path.GetFullPath(Path.GetTempPath()), "MultiExplorer.Viewer.");
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return;
        for (int attempt = 0; attempt < 40; attempt++)
        {
            try { await Task.Run(() => { if (Directory.Exists(full)) Directory.Delete(full, recursive: true); }); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 39) AppLog.Debug(ex, nameof(FinishDisposalAsync), "Renderer cache files are still in use.");
                else await Task.Delay(250);
            }
        }
    }

    private sealed class RendererConnectionException(string message, Exception? inner = null) : IOException(message, inner);
}
