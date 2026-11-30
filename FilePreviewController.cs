namespace MultiExplorer;

/// <summary>Owns a modeless built-in viewer and routes the configured preview provider.</summary>
internal sealed class FilePreviewController : IDisposable, IAsyncDisposable
{
    private readonly Func<string, CancellationToken, Task<QuickLookFailure?>> _quickLookPreview;
    private readonly IBuiltInFileViewer _builtInViewer;
    private readonly MarkdownPreviewCache _quickLookMarkdown;
    private readonly PreviewLinkServer _quickLookLinks;
    private readonly Func<string, CancellationToken, Task<QuickLookFailure?>> _quickLookNavigate;
    private Control? _owner;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _previewGate = new();
    private TaskCompletionSource? _previewCompletion;
    private readonly ViewerShutdownCoordinator? _shutdown;
    private readonly TaskCompletionSource _disposalCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _disposalStarted;

    internal FilePreviewController(
        Func<string, CancellationToken, Task<QuickLookFailure?>>? quickLookPreview = null,
        IBuiltInFileViewer? builtInViewer = null, IOfficeDocumentRenderer? officeRenderer = null,
        ViewerShutdownCoordinator? viewerShutdown = null,
        Func<string, CancellationToken, Task<QuickLookFailure?>>? quickLookNavigate = null,
        Func<bool>? allowMultipleViewerWindows = null)
    {
        _quickLookPreview = quickLookPreview
            ?? ((path, token) => Task.Run(() => ExplorerHost.InvokeQuickLook(path), token));
        _quickLookNavigate = quickLookNavigate
            ?? ((path, token) => Task.Run(() => ExplorerHost.InvokeQuickLook(path, navigate: true), token));
        _quickLookLinks = new PreviewLinkServer(QuickLookLinkRequested);
        _quickLookMarkdown = new MarkdownPreviewCache(_quickLookLinks.Register, _quickLookLinks.Retain);
        _builtInViewer = builtInViewer ?? new BuiltInFileViewerManager(allowMultipleViewerWindows ?? (() => false),
            () => new BundledFileViewerSession(officeRenderer: officeRenderer));
        _shutdown = viewerShutdown;
        _shutdown?.Register(this);
    }

    internal Task<QuickLookFailure?> ToggleAsync(Control owner, FileViewerMode mode,
        string path, CancellationToken cancellationToken = default)
        => PreviewAsync(owner, mode, path, null, navigate: false, cancellationToken);

    private async Task<QuickLookFailure?> PreviewAsync(Control owner, FileViewerMode mode,
        string path, string? fragment, bool navigate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();
        if (Volatile.Read(ref _disposalStarted) != 0 || owner.IsDisposed || owner.Disposing || mode == FileViewerMode.Disabled) return null;
        if (owner.InvokeRequired)
            throw new InvalidOperationException("File previews must be requested on the window's UI thread.");

        TaskCompletionSource completion;
        CancellationTokenSource loading;
        lock (_previewGate)
        {
            if (_previewCompletion is not null || Volatile.Read(ref _disposalStarted) != 0) return null;
            loading = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
            _previewCompletion = completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _owner = owner;
        }
        try
        {
            if (mode == FileViewerMode.BuiltIn)
            {
                await _builtInViewer.ToggleAsync(owner, path, loading.Token);
                return null;
            }
            if (navigate && !await Task.Run(() => File.Exists(path) || Directory.Exists(path), loading.Token))
            {
                AppLog.Debug(nameof(FilePreviewController), "The linked preview file is no longer available: " + path);
                return null;
            }
            if (!navigate) CloseBuiltInViewer();
            string previewPath = await _quickLookMarkdown.PrepareAsync(path, loading.Token, fragment);
            loading.Token.ThrowIfCancellationRequested();
            if (Volatile.Read(ref _disposalStarted) != 0 || owner.IsDisposed || owner.Disposing) return null;
            QuickLookFailure? failure = await (navigate ? _quickLookNavigate : _quickLookPreview)(previewPath, loading.Token);
            if (failure is null) await _quickLookMarkdown.SetActivePreviewAsync(previewPath, loading.Token);
            return failure;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return null; }
        finally
        {
            loading.Dispose();
            lock (_previewGate) _previewCompletion = null;
            completion.TrySetResult();
        }
    }

    internal void ApplyTheme()
    {
        _builtInViewer.ApplyTheme();
    }

    internal Task PrepareAsync(CancellationToken cancellationToken = default) => _builtInViewer.PrepareAsync(cancellationToken);

    private void QuickLookLinkRequested(string target)
    {
        Control? owner = _owner;
        if (Volatile.Read(ref _disposalStarted) != 0 || owner is not { IsDisposed: false, IsHandleCreated: true }) return;
        owner.BeginInvoke(new Action(async () =>
        {
            try
            {
                var uri = new Uri(target);
                QuickLookFailure? failure = await PreviewAsync(owner, FileViewerMode.QuickLook,
                    uri.LocalPath, uri.Fragment, navigate: true, CancellationToken.None);
                if (failure is not null) AppLog.Debug(nameof(FilePreviewController), "QuickLook could not preview the linked file: " + failure);
            }
            catch (Exception ex) { AppLog.Warn(ex, nameof(FilePreviewController), "Could not preview a QuickLook link."); }
        }));
    }

    internal void CloseBuiltInViewer()
    {
        _builtInViewer.Close();
    }

    public void Dispose() => _ = DisposeAsync();

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposalStarted, 1) == 0)
        {
            _lifetime.Cancel();
            _ = FinishDisposalAsync();
        }
        return new(_disposalCompleted.Task);
    }

    private async Task FinishDisposalAsync()
    {
        try
        {
            Task preview;
            lock (_previewGate)
            {
                _owner = null;
                preview = _previewCompletion?.Task ?? Task.CompletedTask;
            }
            try
            {
                try { await _builtInViewer.DisposeAsync(); }
                finally { await preview; }
            }
            finally
            {
                await _quickLookLinks.DisposeAsync();
                await _quickLookMarkdown.DisposeAsync();
            }
            _disposalCompleted.TrySetResult();
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(FilePreviewController), "Could not finish preview-controller cleanup.");
            _disposalCompleted.TrySetException(ex);
        }
        finally { _lifetime.Dispose(); _shutdown?.Unregister(this); }
    }
}
