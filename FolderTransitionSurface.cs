using System.Drawing.Imaging;
using System.ComponentModel;

namespace MultiExplorer;

/// <summary>Two viewport images, blended without repainting the underlying native list.</summary>
internal sealed class FolderTransitionSurface : Control
{
    private Bitmap? _previous, _next;
    private int _sourceTop;
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal float Progress { get; set; }
    internal bool HasFrame => _previous is not null;

    internal FolderTransitionSurface()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
        SetStyle(ControlStyles.Selectable, false);
    }

    internal void Hold(Bitmap frame, int sourceTop)
    {
        ArgumentNullException.ThrowIfNull(frame);
        Release();
        _previous = frame;
        _sourceTop = sourceTop;
        Progress = 0;
    }

    internal void Reveal(Bitmap frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        _next?.Dispose();
        _next = frame;
    }

    internal void Release()
    {
        _previous?.Dispose(); _previous = null;
        _next?.Dispose(); _next = null;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        if (_previous is null) return;
        Rectangle source = new(0, _sourceTop, _previous.Width, Math.Max(0, _previous.Height - _sourceTop));
        e.Graphics.DrawImage(_previous, new Rectangle(Point.Empty, source.Size), source, GraphicsUnit.Pixel);
        if (_next is null || Progress <= 0) return;
        using var attributes = new ImageAttributes();
        attributes.SetColorMatrix(new ColorMatrix { Matrix33 = Math.Clamp(Progress, 0, 1) });
        var nextSource = new Rectangle(0, _sourceTop, _next.Width, Math.Max(0, _next.Height - _sourceTop));
        e.Graphics.DrawImage(_next, new Rectangle(Point.Empty, nextSource.Size), nextSource.X, nextSource.Y,
            nextSource.Width, nextSource.Height, GraphicsUnit.Pixel, attributes);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x0084 /* WM_NCHITTEST */) { message.Result = -1; return; }
        base.WndProc(ref message);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Release();
        base.Dispose(disposing);
    }
}
