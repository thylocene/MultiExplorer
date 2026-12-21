using System.Drawing.Imaging;

namespace MultiExplorer;

internal sealed partial class ManagedDetailsListView
{
    internal FolderNavigationPresentation NavigationPresentation => _navigationPresentation;

    internal bool HasNavigationPresentation(string path) => _navigationPresentation.HasFrameFor(path);

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible) _navigationPresentation?.EndFrame();
    }

    private Task EnsureNavigationPresentationAsync(string path, CancellationToken cancellationToken) =>
        RunOnUiThreadAsync(() =>
        {
            if (_navigationPresentation.CanAccept(path, cancellationToken))
                _navigationPresentation.RetainFrame(path);
        });

    internal bool HoldFrameForNavigation(string path) => _navigationPresentation.RetainFrame(path);

    private void FinishNavigationPresentation() => _navigationPresentation.EndFrame();

    private bool HandleNavigationPresentationInput(ref Message message) =>
        _navigationPresentation.HandleInput(ref message);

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
}
