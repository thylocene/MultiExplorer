using System.ComponentModel;

namespace MultiExplorer;

/// <summary>Displays an image fitted to the available area with a user controlled zoom factor.</summary>
internal sealed class ImageZoomView : Control
{
    private Image? _image;
    private double _zoom = 1;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Image? Image
    {
        get => _image;
        set
        {
            _image = value;
            Invalidate();
        }
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal double Zoom
    {
        get => _zoom;
        set
        {
            _zoom = Math.Clamp(value, 0.1, 8.0);
            Invalidate();
        }
    }

    internal ImageZoomView()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        TabStop = false;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_image is null || ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
        float fit = Math.Min((float)ClientSize.Width / _image.Width, (float)ClientSize.Height / _image.Height);
        float scale = fit * (float)_zoom;
        float width = _image.Width * scale;
        float height = _image.Height * scale;
        var destination = new RectangleF((ClientSize.Width - width) / 2, (ClientSize.Height - height) / 2, width, height);
        e.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        e.Graphics.DrawImage(_image, destination);
    }
}
