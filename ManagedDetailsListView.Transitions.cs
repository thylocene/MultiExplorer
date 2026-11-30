using System.Drawing.Imaging;

namespace MultiExplorer;

internal sealed partial class ManagedDetailsListView
{
    private Direct3DScene? _navigationScene;
    private string? _navigationPresentationPath;
    private bool _navigationFrameLoading;
    private float _navigationReveal = 1;
    private SmoothScrollAnimation? _navigationAnimation;

    internal bool HasNavigationPresentation(string path) =>
        string.Equals(path, _navigationPresentationPath, StringComparison.OrdinalIgnoreCase)
        && (_navigationScene is not null || pnlFolderTransition?.HasFrame == true);

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible) FinishNavigationPresentation();
    }

    private Task EnsureNavigationPresentationAsync(string path, CancellationToken cancellationToken) =>
        RunOnUiThreadAsync(() =>
        {
            if (cancellationToken.IsCancellationRequested || _ownedResourcesDisposed
                || !string.Equals(path, _folderPath, StringComparison.OrdinalIgnoreCase)) return;
            if (_navigationFrameLoading) { _navigationPresentationPath = path; return; }
            if (!IsHandleCreated || !Visible || string.IsNullOrEmpty(_displayedDirectoryPath)
                || string.Equals(_displayedDirectoryPath, path, StringComparison.OrdinalIgnoreCase)
                || _renameInProgress) return;
            FinishNavigationPresentation();
            try
            {
                if (Direct3DRenderingActive && _direct3DOverlay is { } gpu)
                    _navigationScene = BuildDirect3DScene(gpu.Bounds);
                else
                {
                    Bitmap frame = CaptureNativeRows();
                    Rectangle rows = GetDirect3DSurfaceBounds();
                    pnlFolderTransition.Hold(frame, rows.Top);
                    pnlFolderTransition.BackColor = BackColor;
                    pnlFolderTransition.Bounds = rows;
                    pnlFolderTransition.Visible = true;
                    pnlFolderTransition.BringToFront();
                }
                if (_navigationScene is null && !pnlFolderTransition.HasFrame) return;
                _navigationPresentationPath = path;
                _navigationFrameLoading = true;
                _navigationReveal = 0;
                UseWaitCursor = true;
                // Keep the native count and scrollbar geometry while the frozen
                // frame is shown. Old paths become unavailable immediately.
                _entries = [];
                _displayEntries = [];
                _preparedRows = null;
                _virtualItemCache.Clear();
                _displayGeneration++;
                _contentColumnWidths = null;
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException
                or System.Runtime.InteropServices.ExternalException or OutOfMemoryException)
            {
                FinishNavigationPresentation();
                AppLog.Debug(error, nameof(EnsureNavigationPresentationAsync), "Could not retain the previous file-list frame.");
            }
        });

    private Bitmap CaptureNativeRows()
    {
        var bitmap = new Bitmap(Math.Max(1, ClientSize.Width), Math.Max(1, ClientSize.Height), PixelFormat.Format24bppRgb);
        try
        {
            using Graphics graphics = Graphics.FromImage(bitmap);
            graphics.Clear(BackColor);
            nint device = graphics.GetHdc();
            try
            {
                // Exclude child windows: the transition surface must never be
                // captured recursively into the new folder's completed frame.
                NativeMethods.SendMessageI(Handle, 0x0318 /* WM_PRINTCLIENT */, device, 0x0004 | 0x0008);
            }
            finally { graphics.ReleaseHdc(device); }
            return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }

    private void RevealNavigationPresentation(bool success)
    {
        if (!_navigationFrameLoading) return;
        _navigationFrameLoading = false;
        UseWaitCursor = false;
        if (!success || !Visible || !SmoothWheelMessageFilter.MotionEnabled)
        { FinishNavigationPresentation(); return; }
        try
        {
            if (pnlFolderTransition.HasFrame) pnlFolderTransition.Reveal(CaptureNativeRows());
            _navigationAnimation ??= new(value =>
            {
                if (!SmoothWheelMessageFilter.MotionEnabled) { FinishNavigationPresentation(); return; }
                _navigationReveal = (float)value;
                pnlFolderTransition.Progress = _navigationReveal;
                pnlFolderTransition.Invalidate();
                _direct3DOverlay?.Invalidate();
                if (value >= 1) FinishNavigationPresentation();
            }, () => !_ownedResourcesDisposed && IsHandleCreated);
            _navigationAnimation.Add(0, 1, 1);
            _direct3DOverlay?.Invalidate();
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException
            or System.Runtime.InteropServices.ExternalException or OutOfMemoryException)
        {
            FinishNavigationPresentation();
            AppLog.Debug(error, nameof(RevealNavigationPresentation), "Presenting the new folder without animation.");
        }
    }

    private void FinishNavigationPresentation()
    {
        _navigationAnimation?.Stop();
        _navigationFrameLoading = false;
        _navigationScene = null;
        _navigationPresentationPath = null;
        _navigationReveal = 1;
        UseWaitCursor = false;
        if (pnlFolderTransition is not null)
        {
            pnlFolderTransition.Visible = false;
            pnlFolderTransition.Release();
        }
        _direct3DOverlay?.Invalidate();
    }

    private bool HandleNavigationPresentationInput(ref Message message)
    {
        bool input = message.Msg is >= 0x0200 and <= 0x020E or >= 0x0100 and <= 0x0109
            or 0x007B or 0x0114 or 0x0115;
        if (!input) return false;
        if (!_navigationFrameLoading)
        {
            if (_navigationReveal < 1 && message.Msg != 0x0200 /* WM_MOUSEMOVE */) FinishNavigationPresentation();
            return false;
        }
        message.Result = 0;
        return true;
    }
}
