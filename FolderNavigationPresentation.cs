namespace MultiExplorer;

internal sealed partial class ManagedDetailsListView
{
    /// <summary>Owns readiness, retained visuals and cover lifetime for this list's current navigation.</summary>
    internal sealed class FolderNavigationPresentation : IDisposable
    {
        private readonly ManagedDetailsListView _owner;
        private string _targetPath = string.Empty;
        private CancellationToken _loadToken;
        private string _successfulPath = string.Empty;
        private string? _framePath;
        private SmoothScrollAnimation? _animation;
        private ExplorerHost? _coverHost;
        private string? _coverPath;
        private bool _disposed;

        internal FolderNavigationPresentation(ManagedDetailsListView owner)
        {
            ArgumentNullException.ThrowIfNull(owner);
            _owner = owner;
        }

        internal string CompletedPath { get; private set; } = string.Empty;
        internal string DisplayedPath { get; private set; } = string.Empty;
        internal bool IsLoadingFrame { get; private set; }
        internal float Reveal { get; private set; } = 1;
        internal Direct3DScene? HeldScene { get; private set; }

        internal bool HasCompletedLoad(string path) => Matches(path, CompletedPath);
        internal bool HasLoadedDirectory(string path) => Matches(path, _successfulPath);
        internal bool HasFrameFor(string path) => Matches(path, _framePath)
            && (HeldScene is not null || _owner.pnlFolderTransition?.HasFrame == true);
        internal bool IsLoadingDirectory(string path) => !_loadToken.IsCancellationRequested
            && Matches(path, _targetPath) && !HasCompletedLoad(path);

        internal void StartLoad(string path, CancellationToken cancellationToken)
        {
            VerifyAccess();
            if (IsLoadingFrame) _framePath = path;
            else EndFrame();
            _targetPath = path;
            _loadToken = cancellationToken;
            CompletedPath = string.Empty;
            // A same-folder refresh keeps its usable rows until replacement.
            if (!Matches(path, _successfulPath)) _successfulPath = string.Empty;
        }

        internal bool CanAccept(string path, CancellationToken cancellationToken) =>
            !_disposed && !_owner._ownedResourcesDisposed && !_owner.IsDisposed
            && !cancellationToken.IsCancellationRequested && cancellationToken == _loadToken
            && Matches(path, _targetPath);

        internal bool CompleteLoad(string path, CancellationToken cancellationToken, bool success)
        {
            VerifyAccess();
            if (!CanAccept(path, cancellationToken)) return false;
            if (success) _successfulPath = path;
            CompletedPath = path;
            return true;
        }

        internal void RowsBound(string path) => DisplayedPath = path;

        internal void Cancel()
        {
            VerifyAccess();
            EndFrame();
            _targetPath = string.Empty;
            _loadToken = default;
            CompletedPath = string.Empty;
            _successfulPath = string.Empty;
            ClearCover();
        }

        internal bool CanShowForHost(ExplorerHost? host, bool enabled)
        {
            if (!enabled || host is null) return false;
            string path = host.GetCurrentPath();
            return CanUseManagedList(host, path)
                && (HasLoadedDirectory(path) || HasFrameFor(path));
        }

        internal void RetainForHostTransition(string? previousPath, ExplorerHost host, bool enabled)
        {
            ArgumentNullException.ThrowIfNull(host);
            if (!enabled || previousPath is null || !_owner.Visible) return;
            string path = host.GetCurrentPath();
            if (!ExplorerHost.IsNetworkPath(path) && !ExplorerHost.IsNetworkPath(previousPath)) return;
            if (CanUseManagedList(host, path)) RetainFrame(path);
        }

        internal void BeginNetworkCover(ExplorerHost host, bool coverVisible, bool enabled)
        {
            ArgumentNullException.ThrowIfNull(host);
            string path = host.GetCurrentPath();
            if (!enabled || !coverVisible || host.NetworkStatus != NetworkPathStatus.Available
                || NetworkPathAvailability.IsUncServerRoot(path)) return;
            _coverHost = host;
            _coverPath = path;
        }

        internal bool KeepsNetworkCover(ExplorerHost host) => ReferenceEquals(host, _coverHost);

        internal bool CompleteLayout(ExplorerHost? host, bool enabled)
        {
            if (_coverHost is { } coverHost)
            {
                string path = host?.GetCurrentPath() ?? string.Empty;
                bool keep = enabled && ReferenceEquals(host, coverHost)
                    && ExplorerHost.PathsReferToSameFolder(path, _coverPath)
                    && coverHost.NetworkStatus == NetworkPathStatus.Available
                    && !_owner.Visible && !HasCompletedLoad(path);
                if (!keep) ClearCover();
            }
            return ReferenceEquals(host, _coverHost) && _coverHost is not null
                || host is { NetworkStatus: NetworkPathStatus.Checking or NetworkPathStatus.Unavailable };
        }

        internal bool RetainFrame(string path)
        {
            VerifyAccess();
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            if (_disposed || _owner._ownedResourcesDisposed) return false;
            if (IsLoadingFrame)
            {
                _framePath = path;
                return HasFrameFor(path);
            }
            if (!_owner.IsHandleCreated || !_owner.Visible || string.IsNullOrEmpty(DisplayedPath)
                || Matches(DisplayedPath, path) || _owner._renameInProgress) return false;
            EndFrame();
            try
            {
                if (_owner.Direct3DRenderingActive && _owner._direct3DOverlay is { } gpu)
                    HeldScene = _owner.BuildDirect3DScene(gpu.Bounds);
                else
                {
                    Rectangle rows = _owner.GetDirect3DSurfaceBounds();
                    Bitmap frame = _owner.CaptureNativeRows();
                    _owner.pnlFolderTransition.Hold(frame, rows.Top);
                    _owner.pnlFolderTransition.BackColor = _owner.BackColor;
                    _owner.pnlFolderTransition.Bounds = rows;
                    _owner.pnlFolderTransition.Visible = true;
                    _owner.pnlFolderTransition.BringToFront();
                }
                if (HeldScene is null && !_owner.pnlFolderTransition.HasFrame) return false;
                _framePath = path;
                IsLoadingFrame = true;
                Reveal = 0;
                _owner.UseWaitCursor = true;
                // Retain native row geometry, but make old paths unavailable.
                _owner._entries = [];
                _owner._displayEntries = [];
                _owner._preparedRows = null;
                _owner._virtualItemCache.Clear();
                return true;
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException
                or System.Runtime.InteropServices.ExternalException or OutOfMemoryException)
            {
                EndFrame();
                AppLog.Debug(error, nameof(FolderNavigationPresentation), "Could not retain the previous file-list frame.");
                return false;
            }
        }

        internal void RevealFrame()
        {
            VerifyAccess();
            if (!IsLoadingFrame) return;
            IsLoadingFrame = false;
            _owner.UseWaitCursor = false;
            if (!HasLoadedDirectory(_targetPath) || !_owner.Visible || !SmoothWheelMessageFilter.MotionEnabled)
            {
                EndFrame();
                return;
            }
            try
            {
                if (_owner.pnlFolderTransition.HasFrame)
                    _owner.pnlFolderTransition.Reveal(_owner.CaptureNativeRows());
                _animation ??= new(value =>
                {
                    if (!SmoothWheelMessageFilter.MotionEnabled) { EndFrame(); return; }
                    Reveal = (float)value;
                    _owner.pnlFolderTransition.Progress = Reveal;
                    _owner.pnlFolderTransition.Invalidate();
                    _owner._direct3DOverlay?.Invalidate();
                    if (value >= 1) EndFrame();
                }, () => !_owner._ownedResourcesDisposed && _owner.IsHandleCreated);
                _animation.Add(0, 1, 1);
                _owner._direct3DOverlay?.Invalidate();
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException
                or System.Runtime.InteropServices.ExternalException or OutOfMemoryException)
            {
                EndFrame();
                AppLog.Debug(error, nameof(FolderNavigationPresentation), "Presenting the new folder without animation.");
            }
        }

        internal void EndFrame()
        {
            VerifyAccess();
            _animation?.Stop();
            IsLoadingFrame = false;
            HeldScene = null;
            _framePath = null;
            Reveal = 1;
            _owner.UseWaitCursor = false;
            if (_owner.pnlFolderTransition is { } transition)
            {
                transition.Visible = false;
                transition.Release();
            }
            _owner._direct3DOverlay?.Invalidate();
        }

        internal bool HandleInput(ref Message message)
        {
            bool input = message.Msg is >= 0x0200 and <= 0x020E or >= 0x0100 and <= 0x0109
                or 0x007B or 0x0114 or 0x0115;
            if (!input) return false;
            if (!IsLoadingFrame)
            {
                if (Reveal < 1 && message.Msg != 0x0200 /* WM_MOUSEMOVE */) EndFrame();
                return false;
            }
            message.Result = 0;
            return true;
        }

        private static bool CanUseManagedList(ExplorerHost host, string path) =>
            ExplorerHost.IsNetworkPath(path)
                ? !NetworkPathAvailability.IsUncServerRoot(path) && host.NetworkStatus == NetworkPathStatus.Available
                : Path.IsPathFullyQualified(path);

        private static bool Matches(string? path, string? other) => !string.IsNullOrWhiteSpace(path)
            && string.Equals(path, other, StringComparison.OrdinalIgnoreCase);

        private void ClearCover()
        {
            _coverHost = null;
            _coverPath = null;
        }

        private void VerifyAccess()
        {
            if (_owner.InvokeRequired)
                throw new InvalidOperationException("Folder presentation must be updated on its owning UI thread.");
        }

        public void Dispose()
        {
            if (_disposed) return;
            Cancel();
            _animation?.Dispose();
            _disposed = true;
        }
    }
}
