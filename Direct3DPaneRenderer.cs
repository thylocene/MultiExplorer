using System.Drawing;
using System.Drawing.Imaging;
using System.Numerics;
using Vortice.Direct2D1;
using Vortice.Direct3D11;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;
using Color = System.Drawing.Color;
using FontStyle = System.Drawing.FontStyle;
using HorizontalAlignment = System.Windows.Forms.HorizontalAlignment;
using ImageList = System.Windows.Forms.ImageList;
using Bitmap = System.Drawing.Bitmap;
using D2DFactoryType = Vortice.Direct2D1.FactoryType;
using D3DDriverType = Vortice.Direct3D.DriverType;
using DWriteFactoryType = Vortice.DirectWrite.FactoryType;

namespace MultiExplorer;

/// <summary>One text run inside a row, positioned in overlay client pixels.</summary>
internal sealed record Direct3DCellScene(
    string? Text,
    float TextX,
    float TextWidth,
    float RightEdge,
    HorizontalAlignment Alignment,
    Color Foreground);

/// <summary>One visible row snapshot handed to the Direct3D renderer each frame.</summary>
internal sealed record Direct3DRowScene(
    float Top,
    float Height,
    Color Background,
    int IconIndex,
    bool IconMuted,
    float IconX,
    bool HasCheckbox,
    bool CheckboxChecked,
    float CheckboxX,
    float CheckboxSize,
    bool Focused,
    Color Foreground,
    IReadOnlyList<Direct3DCellScene> Cells);

/// <summary>
/// Immutable per-frame description of the visible rows. Built on the UI thread
/// from the list-view state and consumed by <see cref="Direct3DPaneRenderer"/>.
/// </summary>
internal sealed record Direct3DScene(
    IReadOnlyList<Direct3DRowScene> Rows,
    Color BackColor,
    Color SeparatorColor,
    Color CheckboxFill,
    Color CheckboxBorder,
    ImageList Icons,
    int IconGeneration,
    string FontFamily,
    float FontSizeInPixels,
    FontStyle FontStyle);

/// <summary>
/// D3D11 flip-model swap chain + Direct2D/DirectWrite painter for the details
/// rows of <see cref="ManagedDetailsListView"/>. The core (device, factories)
/// may be created on a background thread; the swap chain and everything drawn
/// from it are UI-thread-only.
/// </summary>
internal sealed class Direct3DPaneRenderer : IDisposable
{
    private const float MutedIconOpacity = 0.42f; // matches the GDI cut-item tint
    internal const int MaximumCachedTextLayouts = 2048;

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _deviceContext;
    private readonly IDXGIFactory2 _dxgiFactory;
    private readonly ID2D1Factory _d2dFactory;
    private readonly IDWriteFactory _writeFactory;
    private readonly ID2D1StrokeStyle _solidStroke;
    private readonly ID2D1StrokeStyle _focusStroke;

    // Swap-chain-dependent resources; recreated on attach/resize.
    private IDXGISwapChain1? _swapChain;
    private ID3D11Texture2D? _backBuffer;
    private ID3D11RenderTargetView? _renderTargetView;
    private ID2D1RenderTarget? _renderTarget;
    private Color _surfaceBackColor;

    private readonly Dictionary<Color, ID2D1SolidColorBrush> _brushes = [];
    private readonly Dictionary<(string Family, float Size, FontStyle Style, TextAlignment Alignment), IDWriteTextFormat> _textFormats = [];
    private readonly Dictionary<TextLayoutKey, LinkedListNode<CachedTextLayout>> _textLayouts = [];
    private readonly LinkedList<CachedTextLayout> _textLayoutRecency = new();
    private readonly Dictionary<int, ID2D1Bitmap> _iconBitmaps = [];
    private int _lastIconGeneration = -1;
    private bool _disposed;

    private Direct3DPaneRenderer(
        ID3D11Device device,
        ID3D11DeviceContext deviceContext,
        IDXGIFactory2 dxgiFactory,
        ID2D1Factory d2dFactory,
        IDWriteFactory writeFactory)
    {
        _device = device;
        _deviceContext = deviceContext;
        _dxgiFactory = dxgiFactory;
        _d2dFactory = d2dFactory;
        _writeFactory = writeFactory;
        _solidStroke = d2dFactory.CreateStrokeStyle(
            new StrokeStyleProperties { DashStyle = DashStyle.Solid });
        try
        {
            _focusStroke = d2dFactory.CreateStrokeStyle(
                new StrokeStyleProperties { DashStyle = DashStyle.Dot });
        }
        catch
        {
            _solidStroke.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Creates the device-independent core. Returns null (with a reason) when
    /// no Direct3D device is available so callers can keep the GDI fallback.
    /// </summary>
    internal static Direct3DPaneRenderer? TryCreateCore(out string? error)
    {
        error = null;
        ID3D11Device? device = null;
        ID3D11DeviceContext? context = null;
        IDXGIFactory2? dxgiFactory = null;
        ID2D1Factory? d2dFactory = null;
        IDWriteFactory? writeFactory = null;
        try
        {
            try
            {
                device = D3D11.D3D11CreateDevice(
                    D3DDriverType.Hardware, DeviceCreationFlags.BgraSupport, null!);
            }
            catch (SharpGen.Runtime.SharpGenException)
            {
                device = D3D11.D3D11CreateDevice(
                    D3DDriverType.Warp, DeviceCreationFlags.BgraSupport, null!);
            }

            dxgiFactory = DXGI.CreateDXGIFactory2<IDXGIFactory2>(false);
            // Multi-threaded: the factory is created on a worker thread while the
            // render target is driven from the UI thread.
            d2dFactory = D2D1.D2D1CreateFactory<ID2D1Factory>(
                D2DFactoryType.MultiThreaded, DebugLevel.None);
            writeFactory = DWrite.DWriteCreateFactory<IDWriteFactory>(
                DWriteFactoryType.Shared);
            context = device.ImmediateContext;
            return new Direct3DPaneRenderer(
                device, context, dxgiFactory, d2dFactory, writeFactory);
        }
        catch (Exception ex)
        {
            writeFactory?.Dispose();
            d2dFactory?.Dispose();
            dxgiFactory?.Dispose();
            context?.Dispose();
            device?.Dispose();
            error = ex.Message;
            return null;
        }
    }

    /// <summary>Creates the HWND-bound swap chain and its D2D painting target.</summary>
    internal void AttachSurface(IntPtr hwnd, int pixelWidth, int pixelHeight, float dpi)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (hwnd == IntPtr.Zero)
            throw new ArgumentException("A valid window handle is required.", nameof(hwnd));
        if (_swapChain is not null)
            throw new InvalidOperationException("The renderer surface is already attached.");

        // B8G8R8A8 + Ignore is the combination DXGI accepts for a standard
        // Win32 HWND with flip-model; the D2D surface render target below
        // must declare the same format and alpha mode.
        var description = new SwapChainDescription1(
            (uint)Math.Max(1, pixelWidth),
            (uint)Math.Max(1, pixelHeight),
            Format.B8G8R8A8_UNorm,
            false,
            Usage.Backbuffer | Usage.RenderTargetOutput,
            2,
            // Keep the previous frame at its original pixel scale while the
            // HWND changes size and the next paint resizes the back buffer.
            Scaling.None,
            SwapEffect.FlipSequential,
            AlphaMode.Ignore,
            SwapChainFlags.None)
        {
            SampleDescription = SampleDescription.Default,
        };

        _swapChain = _dxgiFactory.CreateSwapChainForHwnd(_device, hwnd, description, null, null!);
        _surfaceBackColor = ThemeManager.Window;
        _swapChain.BackgroundColor = ToColor4(_surfaceBackColor);
        _ = _dxgiFactory.MakeWindowAssociation(hwnd, WindowAssociationFlags.IgnoreAltEnter);
        CreateSurfaceResources(pixelWidth, pixelHeight, dpi);
    }

    /// <summary>Recreates the back buffer for a new surface size.</summary>
    internal void Resize(int pixelWidth, int pixelHeight, float dpi)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_swapChain is null) return;

        ReleaseSurfaceResources();
        _swapChain.ResizeBuffers(
            0, (uint)Math.Max(1, pixelWidth), (uint)Math.Max(1, pixelHeight),
            Format.Unknown, SwapChainFlags.None).CheckError();
        CreateSurfaceResources(pixelWidth, pixelHeight, dpi);
    }

    private void CreateSurfaceResources(int pixelWidth, int pixelHeight, float dpi)
    {
        if (_swapChain is null) return;

        _backBuffer = _swapChain.GetBuffer<ID3D11Texture2D>(0);
        _renderTargetView = _device.CreateRenderTargetView(_backBuffer, null);
        _deviceContext.OMSetRenderTargets(_renderTargetView, null);
        _deviceContext.RSSetViewport(new Viewport(0, 0, pixelWidth, pixelHeight));

        using IDXGISurface surface = _backBuffer.QueryInterface<IDXGISurface>();
        // 1 DIP = 1 pixel: every scene coordinate comes from the list-view in
        // device pixels, and font sizes are converted to pixels up front. The
        // alpha mode must match the swap chain's (Ignore for a Win32 HWND).
        _renderTarget = _d2dFactory.CreateDxgiSurfaceRenderTarget(
            surface,
            new RenderTargetProperties(
                RenderTargetType.Default,
                new Vortice.DCommon.PixelFormat(
                    Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Ignore),
                96f,
                96f,
                RenderTargetUsage.None,
                FeatureLevel.Default));
    }

    private void ReleaseSurfaceResources()
    {
        _renderTarget?.Dispose();
        _renderTarget = null;
        if (_renderTargetView is not null)
        {
            _deviceContext.OMSetRenderTargets(
                (ID3D11RenderTargetView)null!, (ID3D11DepthStencilView)null!);
            _renderTargetView.Dispose();
            _renderTargetView = null;
        }
        _backBuffer?.Dispose();
        _backBuffer = null;
        foreach (ID2D1SolidColorBrush brush in _brushes.Values) brush.Dispose();
        _brushes.Clear();
        foreach (ID2D1Bitmap bitmap in _iconBitmaps.Values) bitmap.Dispose();
        _iconBitmaps.Clear();
    }

    /// <summary>Paints one frame and queues the latest image for composition.</summary>
    internal void Render(Direct3DScene scene, Direct3DScene? previousScene = null, float reveal = 1)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(scene);
        if (_renderTarget is null || _swapChain is null)
            throw new InvalidOperationException("The renderer surface is not attached.");

        if (_surfaceBackColor != scene.BackColor)
        {
            // With Scaling.None, newly exposed space uses this colour until
            // the next frame covers it. Keep it consistent with theme changes.
            _swapChain.BackgroundColor = ToColor4(scene.BackColor);
            _surfaceBackColor = scene.BackColor;
        }

        float surfaceWidth = _renderTarget.PixelSize.Width;
        _renderTarget.BeginDraw();
        _renderTarget.Clear(ToColor4(scene.BackColor));

        if (previousScene is not null && reveal < 1)
        {
            DrawRows(previousScene, surfaceWidth);
            _renderTarget.PushLayer(new LayerParameters
            {
                ContentBounds = new Vortice.RawRectF(0, 0, surfaceWidth, _renderTarget.PixelSize.Height),
                MaskTransform = Matrix3x2.Identity,
                Opacity = Math.Clamp(reveal, 0, 1),
            }, null!);
            try
            {
                _renderTarget.FillRectangle(new Rect(0, 0, surfaceWidth, _renderTarget.PixelSize.Height), GetBrush(scene.BackColor));
                DrawRows(scene, surfaceWidth);
            }
            finally { _renderTarget.PopLayer(); }
        }
        else DrawRows(scene, surfaceWidth);

        _renderTarget.EndDraw().CheckError();
        _swapChain.Present(0, PresentFlags.None).CheckError();
    }

    private void DrawRows(Direct3DScene scene, float surfaceWidth)
    {
        if (_renderTarget is null) return;
        foreach (Direct3DRowScene row in scene.Rows)
        {
            _renderTarget.FillRectangle(
                new Rect(0, row.Top, surfaceWidth, row.Height), GetBrush(row.Background));
            foreach (Direct3DCellScene cell in row.Cells)
            {
                _renderTarget.FillRectangle(
                    new Rect(cell.RightEdge - 1f, row.Top, 1f, row.Height),
                    GetBrush(scene.SeparatorColor));
            }

            if (row.HasCheckbox) DrawCheckbox(scene, row);

            if (row.IconIndex >= 0
                && GetIconBitmap(scene, row.IconIndex) is { } icon)
            {
                var iconSize = icon.PixelSize;
                _renderTarget.DrawBitmap(
                    icon,
                    new Rect(row.IconX, row.Top, iconSize.Width, iconSize.Height),
                    row.IconMuted ? MutedIconOpacity : 1f,
                    BitmapInterpolationMode.Linear,
                    new Rect(0, 0, iconSize.Width, iconSize.Height));
            }

            foreach (Direct3DCellScene cell in row.Cells)
            {
                if (string.IsNullOrEmpty(cell.Text)) continue;
                _renderTarget.DrawTextLayout(
                    new Vector2(cell.TextX, row.Top),
                    GetTextLayout(scene, cell, row.Height),
                    GetBrush(cell.Foreground));
            }

            if (row.Focused)
            {
                // Dotted outline matching ControlPaint.DrawFocusRectangle.
                _renderTarget.DrawRectangle(
                    new Vortice.RawRectF(1.5f, row.Top + 0.5f, surfaceWidth - 1.5f, row.Top + row.Height - 0.5f),
                    GetBrush(row.Foreground),
                    1f,
                    _focusStroke);
            }
        }

    }

    private void DrawCheckbox(Direct3DScene scene, Direct3DRowScene row)
    {
        float boxTop = row.Top + Math.Max(0, (row.Height - row.CheckboxSize) / 2f);
        var box = new Rect(row.CheckboxX, boxTop, row.CheckboxSize, row.CheckboxSize);
        var rounded = new RoundedRectangle(
            new System.Drawing.RectangleF(box.X, box.Y, box.Width, box.Height), 2f, 2f);
        _renderTarget!.FillRoundedRectangle(rounded, GetBrush(scene.CheckboxFill));
        _renderTarget.DrawRoundedRectangle(rounded, GetBrush(scene.CheckboxBorder), 1f);
        if (!row.CheckboxChecked) return;

        ID2D1SolidColorBrush accent = GetBrush(ThemeManager.Accent);
        float centerX = box.X + box.Width / 2f;
        _renderTarget.DrawLine(
            new Vector2(box.X + 3f, box.Y + box.Height / 2f),
            new Vector2(centerX - 0.5f, box.Bottom - 4f),
            accent, 1.5f, _solidStroke);
        _renderTarget.DrawLine(
            new Vector2(centerX - 0.5f, box.Bottom - 4f),
            new Vector2(box.Right - 3f, box.Y + 3f),
            accent, 1.5f, _solidStroke);
    }

    private static Color4 ToColor4(Color color) =>
        new(color.R / 255f, color.G / 255f, color.B / 255f, 1f);

    private ID2D1SolidColorBrush GetBrush(Color color)
    {
        if (_brushes.TryGetValue(color, out ID2D1SolidColorBrush? existing)) return existing;
        ID2D1SolidColorBrush brush = _renderTarget!.CreateSolidColorBrush(ToColor4(color), null);
        _brushes[color] = brush;
        return brush;
    }

    private IDWriteTextFormat GetTextFormat(Direct3DScene scene, HorizontalAlignment alignment)
    {
        var key = (scene.FontFamily, scene.FontSizeInPixels, scene.FontStyle, ToTextAlignment(alignment));
        if (_textFormats.TryGetValue(key, out IDWriteTextFormat? existing)) return existing;

        bool bold = scene.FontStyle.HasFlag(FontStyle.Bold);
        bool italic = scene.FontStyle.HasFlag(FontStyle.Italic);
        IDWriteTextFormat format = _writeFactory.CreateTextFormat(
            scene.FontFamily,
            null,
            bold ? FontWeight.Bold : FontWeight.Normal,
            italic ? Vortice.DirectWrite.FontStyle.Italic : Vortice.DirectWrite.FontStyle.Normal,
            FontStretch.Normal,
            scene.FontSizeInPixels,
            "en-us");
        format.TextAlignment = ToTextAlignment(alignment);
        format.ParagraphAlignment = ParagraphAlignment.Center;
        format.WordWrapping = WordWrapping.NoWrap;
        format.SetTrimming(
            new Trimming { Granularity = TrimmingGranularity.Character }, null);
        _textFormats[key] = format;
        return format;
    }

    private static TextAlignment ToTextAlignment(HorizontalAlignment alignment) =>
        alignment switch
        {
            HorizontalAlignment.Center => TextAlignment.Center,
            HorizontalAlignment.Right => TextAlignment.Trailing,
            _ => TextAlignment.Leading,
        };

    private readonly record struct TextLayoutKey(
        string Text, IDWriteTextFormat Format, float Width, float Height);

    private sealed record CachedTextLayout(TextLayoutKey Key, IDWriteTextLayout Layout);

    private IDWriteTextLayout GetTextLayout(Direct3DScene scene, Direct3DCellScene cell, float height)
    {
        // DrawText repeats DirectWrite's analysis/layout on every repaint.
        // Selection, hover and scrolling only change position/colour, so reuse
        // those layouts. Width, row height, font and DPI remain part of the key.
        var key = new TextLayoutKey(cell.Text!, GetTextFormat(scene, cell.Alignment), cell.TextWidth, height);
        if (_textLayouts.TryGetValue(key, out LinkedListNode<CachedTextLayout>? cached))
        {
            _textLayoutRecency.Remove(cached);
            _textLayoutRecency.AddFirst(cached);
            return cached.Value.Layout;
        }

        IDWriteTextLayout layout = _writeFactory.CreateTextLayout(key.Text, key.Format, key.Width, key.Height);
        if (_textLayouts.Count == MaximumCachedTextLayouts)
        {
            LinkedListNode<CachedTextLayout> oldest = _textLayoutRecency.Last!;
            _textLayoutRecency.RemoveLast();
            _textLayouts.Remove(oldest.Value.Key);
            oldest.Value.Layout.Dispose();
        }
        _textLayouts.Add(key, _textLayoutRecency.AddFirst(new CachedTextLayout(key, layout)));
        return layout;
    }

    private ID2D1Bitmap? GetIconBitmap(Direct3DScene scene, int imageIndex)
    {
        if (_lastIconGeneration != scene.IconGeneration)
        {
            foreach (ID2D1Bitmap bitmap in _iconBitmaps.Values) bitmap.Dispose();
            _iconBitmaps.Clear();
            _lastIconGeneration = scene.IconGeneration;
        }

        if (_iconBitmaps.TryGetValue(imageIndex, out ID2D1Bitmap? existing)) return existing;
        if (imageIndex < 0 || imageIndex >= scene.Icons.Images.Count) return null;

        using var source = new Bitmap(scene.Icons.Images[imageIndex]);
        BitmapData data = source.LockBits(
            new System.Drawing.Rectangle(0, 0, source.Width, source.Height),
            ImageLockMode.ReadOnly,
            PixelFormat.Format32bppArgb);
        try
        {
            ID2D1Bitmap d2dBitmap = _renderTarget!.CreateBitmap(
                new SizeI(source.Width, source.Height),
                data.Scan0,
                (uint)Math.Abs(data.Stride),
                new BitmapProperties(
                    new Vortice.DCommon.PixelFormat(
                        Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied),
                    96f,
                    96f));
            _iconBitmaps[imageIndex] = d2dBitmap;
            return d2dBitmap;
        }
        finally
        {
            source.UnlockBits(data);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseSurfaceResources();
        _swapChain?.Dispose();
        _swapChain = null;
        foreach (CachedTextLayout cached in _textLayoutRecency) cached.Layout.Dispose();
        _textLayoutRecency.Clear();
        _textLayouts.Clear();
        foreach (IDWriteTextFormat format in _textFormats.Values) format.Dispose();
        _textFormats.Clear();
        _focusStroke.Dispose();
        _solidStroke.Dispose();
        _writeFactory.Dispose();
        _d2dFactory.Dispose();
        _dxgiFactory.Dispose();
        _deviceContext.Dispose();
        _device.Dispose();
    }
}
