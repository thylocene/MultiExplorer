using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace MultiExplorer;

/// <summary>A folder entry shown as a tile in picture mode.</summary>
internal sealed record PictureTile(string Path, string Name, bool IsDirectory, bool IsPicture, float Aspect, bool AspectKnown);

internal sealed class PictureDropEventArgs(IReadOnlyList<string> paths, bool move, string destination) : EventArgs
{
    internal IReadOnlyList<string> Paths { get; } = paths;
    internal bool Move { get; } = move;
    /// <summary>The folder that receives the items: a folder tile, or the shown folder.</summary>
    internal string Destination { get; } = destination;
}

/// <summary>
/// Picture mode: every item in a folder as a same-width tile in a masonry
/// layout, keeping each picture's aspect ratio. Names appear in a translucent
/// strip for folders and other files, and while the pointer is over pictures.
/// Ctrl+mouse wheel resizes tiles.
/// </summary>
internal sealed class PictureModeView : ScrollableControl
{
    internal const int MinimumTileWidth = 96;
    internal const int MaximumTileWidth = 512;
    internal const int DefaultTileWidth = 256;
    // Screen pixels, at every display scale.
    internal const int TileGap = 3;
    private const int TileWidthStep = 16;
    private const int ThumbnailWorkerCount = 3;
    private const long ThumbnailCachePixelBudget = 48L * 1024 * 1024;
    private static readonly int[] ThumbnailBuckets = [128, 192, 256, 384, 512, 768, 1024];
    private static readonly HashSet<string> PictureExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jfif", ".png", ".bmp", ".gif", ".tif", ".tiff", ".webp", ".heic", ".heif",
        ".ico", ".avif", ".jxr", ".wdp", ".dng", ".cr2", ".cr3", ".nef", ".arw", ".orf", ".rw2", ".raf",
    };

    private readonly Lock _cacheLock = new();
    private readonly Dictionary<string, LinkedListNode<CachedThumbnail>> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<CachedThumbnail> _cacheRecency = new();
    private readonly HashSet<string> _pendingThumbnails = new(StringComparer.OrdinalIgnoreCase);
    private readonly Channel<ThumbnailRequest> _thumbnailRequests =
        Channel.CreateUnbounded<ThumbnailRequest>(new UnboundedChannelOptions { SingleWriter = true });
    private readonly CancellationTokenSource _lifetime = new();
    private readonly HashSet<int> _selected = [];
    private readonly System.Windows.Forms.Timer _changeDebounce = new() { Interval = 300 };
    private readonly System.Windows.Forms.Timer _aspectRelayout = new() { Interval = 120 };
    private long _cachePixels;
    private bool _workersStarted;
    private PictureTile[] _tiles = [];
    private PictureModeLayout.Result _layout = new([], [], 1, 0);
    private string? _folder;
    private bool _showHidden;
    private int _generation;
    private CancellationTokenSource? _load;
    private FileSystemWatcher? _watcher;
    private string _status = string.Empty;
    private int _tileWidth = DefaultTileWidth;
    private int _anchor = -1;
    private int _focus = -1;
    private int _hover = -1;
    private Point _dragStart;
    private bool _dragCandidate;

    internal PictureModeView()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw
            | ControlStyles.Selectable, true);
        AutoScroll = true;
        AllowDrop = true;
        TabStop = true;
        BackColor = ThemeManager.Window;
        AccessibleName = "Pictures";
        AccessibleRole = AccessibleRole.List;
        _changeDebounce.Tick += (_, _) =>
        {
            _changeDebounce.Stop();
            if (_folder is { } folder) Reload(folder);
        };
        _aspectRelayout.Tick += (_, _) =>
        {
            _aspectRelayout.Stop();
            Relayout(keepTile: _focus);
        };
    }

    internal event EventHandler<string>? ItemActivated;
    internal event EventHandler<ManagedContextMenuEventArgs>? ItemContextMenuRequested;
    internal event EventHandler<ManagedBackgroundContextMenuEventArgs>? BackgroundContextMenuRequested;
    internal event EventHandler<CommandBar.Cmd>? CommandRequested;
    internal event EventHandler? SelectionChanged;
    internal event EventHandler? TileWidthChanged;
    internal event EventHandler<PictureDropEventArgs>? FilesDropped;
    internal event EventHandler<ManagedRenameEventArgs>? RenameRequested;
    internal event EventHandler<string>? PreviewRequested;

    internal string? FolderPath => _folder;
    internal IReadOnlyList<PictureTile> Tiles => _tiles;
    internal bool HasLoaded { get; private set; }

    /// <summary>Tile width in 96-DPI units, between 96 and 512.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal int TileWidth
    {
        get => _tileWidth;
        set
        {
            int width = Math.Clamp(value, MinimumTileWidth, MaximumTileWidth);
            if (width == _tileWidth) return;
            _tileWidth = width;
            Relayout(keepTile: _focus);
            TileWidthChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal IReadOnlyList<string> SelectedPaths =>
        [.. _selected.Order().Where(index => index < _tiles.Length).Select(index => _tiles[index].Path)];

    internal static bool IsPicture(string path) => PictureExtensions.Contains(Path.GetExtension(path));
    internal static bool ShouldAlwaysShowName(PictureTile tile) => !tile.IsPicture;

    /// <summary>Shows <paramref name="folder"/>; does nothing if it is already shown.</summary>
    internal void ShowFolder(string folder, bool showHidden)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        if (string.Equals(folder, _folder, StringComparison.OrdinalIgnoreCase) && showHidden == _showHidden)
            return;
        _folder = folder;
        _showHidden = showHidden;
        _selected.Clear();
        _anchor = _focus = _hover = -1;
        _tiles = [];
        HasLoaded = false;
        _status = "Loading pictures…";
        Relayout(keepTile: -1);
        AutoScrollPosition = Point.Empty;
        WatchFolder(folder);
        Reload(folder);
    }

    internal void RefreshFolder()
    {
        if (_folder is { } folder) Reload(folder);
    }

    internal void ApplyTheme()
    {
        BackColor = ThemeManager.Window;
        Invalidate();
    }

    private void Reload(string folder)
    {
        _load?.Cancel();
        _load?.Dispose();
        var load = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _load = load;
        int generation = ++_generation;
        bool showHidden = _showHidden;
        _ = LoadAsync(folder, showHidden, generation, load.Token);
    }

    private async Task LoadAsync(string folder, bool showHidden, int generation, CancellationToken cancellationToken)
    {
        try
        {
            PictureTile[] tiles = await Task.Run(() => ReadTiles(folder, showHidden, cancellationToken), cancellationToken);
            if (IsDisposed || generation != _generation) return;
            // Keep the selection by path across a refresh caused by file changes.
            HashSet<string> selectedPaths = [.. SelectedPaths];
            string? focusPath = (uint)_focus < (uint)_tiles.Length ? _tiles[_focus].Path : null;
            _tiles = tiles;
            _selected.Clear();
            _focus = -1;
            for (int index = 0; index < tiles.Length; index++)
            {
                if (selectedPaths.Contains(tiles[index].Path)) _selected.Add(index);
                if (focusPath is not null && string.Equals(tiles[index].Path, focusPath, StringComparison.OrdinalIgnoreCase))
                    _focus = index;
            }
            _status = tiles.Length == 0 ? "This folder is empty." : string.Empty;
            HasLoaded = true;
            Relayout(keepTile: _focus);
            ApplyPendingSelection();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            AppLog.Debug(nameof(PictureModeView), $"Stopped loading \"{folder}\".");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn(ex, nameof(PictureModeView), $"Could not read \"{folder}\" for picture mode.");
            if (generation != _generation || IsDisposed) return;
            _tiles = [];
            _status = "This folder could not be read.";
            HasLoaded = true;
            Relayout(keepTile: -1);
        }
    }

    internal static PictureTile[] ReadTiles(string folder, bool showHidden, CancellationToken cancellationToken)
    {
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = showHidden ? FileAttributes.System : FileAttributes.Hidden | FileAttributes.System,
        };
        var directory = new DirectoryInfo(folder);
        string[] folders = [.. directory.EnumerateDirectories("*", options).Select(entry => entry.FullName)];
        string[] files = [.. directory.EnumerateFiles("*", options).Select(entry => entry.FullName)];
        Comparison<string> natural = static (left, right) =>
            StrCmpLogicalW(Path.GetFileName(left), Path.GetFileName(right));
        Array.Sort(folders, natural);
        Array.Sort(files, natural);

        var tiles = new PictureTile[folders.Length + files.Length];
        for (int index = 0; index < folders.Length; index++)
            tiles[index] = new PictureTile(folders[index], Path.GetFileName(folders[index]), true, false, 1f, true);
        // Read picture sizes before the first layout so tiles do not jump as
        // thumbnails arrive. The Shell reads only each file's header.
        Parallel.For(0, files.Length, new ParallelOptions
        {
            CancellationToken = cancellationToken,
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 2, 6),
        }, index =>
        {
            string path = files[index];
            string name = Path.GetFileName(path);
            if (!IsPicture(path))
            {
                tiles[folders.Length + index] = new PictureTile(path, name, false, false, 1f, true);
                return;
            }
            Size? size = PictureThumbnails.TryGetDimensions(path);
            tiles[folders.Length + index] = size is { Width: > 0, Height: > 0 } known
                ? new PictureTile(path, name, false, true, known.Height / (float)known.Width, true)
                : new PictureTile(path, name, false, true, 0.75f, false);
        });
        return tiles;
    }

    private void WatchFolder(string folder)
    {
        _watcher?.Dispose();
        _watcher = null;
        try
        {
            _watcher = new FileSystemWatcher(folder)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                IncludeSubdirectories = false,
            };
            FileSystemEventHandler changed = (_, _) => QueueChangeReload();
            _watcher.Created += changed;
            _watcher.Deleted += changed;
            _watcher.Changed += changed;
            _watcher.Renamed += (_, _) => QueueChangeReload();
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or PlatformNotSupportedException)
        {
            AppLog.Debug(ex, nameof(PictureModeView), $"Could not watch \"{folder}\" for changes.");
        }
    }

    private void QueueChangeReload()
    {
        if (IsDisposed || !IsHandleCreated) return;
        BeginInvoke(() =>
        {
            if (IsDisposed) return;
            _changeDebounce.Stop();
            _changeDebounce.Start();
        });
    }

    // ── Layout ────────────────────────────────────────────────────────────

    private int ScaledTileWidth => (int)Math.Round(_tileWidth * DeviceDpi / 96d);
    private static int ScaledGap => TileGap;

    private void Relayout(int keepTile)
    {
        int? keepOffset = (uint)keepTile < (uint)_layout.Tiles.Length
            ? _layout.Tiles[keepTile].Top + AutoScrollPosition.Y
            : null;
        Span<float> aspects = _tiles.Length <= 4096 ? stackalloc float[_tiles.Length] : new float[_tiles.Length];
        for (int index = 0; index < _tiles.Length; index++) aspects[index] = _tiles[index].Aspect;
        int clientWidth = Math.Max(1, ClientSize.Width);
        _layout = PictureModeLayout.Compute(aspects, clientWidth, ScaledTileWidth, ScaledGap);
        AutoScrollMinSize = new Size(0, _layout.ContentHeight);
        // Keep the focused tile where it was on screen while the layout changes.
        if (keepOffset is { } offset && (uint)keepTile < (uint)_layout.Tiles.Length)
            AutoScrollPosition = new Point(0, Math.Max(0, _layout.Tiles[keepTile].Top - offset));
        Invalidate();
    }

    protected override void OnClientSizeChanged(EventArgs e)
    {
        base.OnClientSizeChanged(e);
        if (_layout.ColumnCount != ExpectedColumnCount()) Relayout(keepTile: _focus);
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        Relayout(keepTile: _focus);
    }

    private int ExpectedColumnCount()
    {
        int usable = Math.Max(ScaledTileWidth, ClientSize.Width - ScaledGap * 2);
        return Math.Max(1, (usable + ScaledGap) / (ScaledTileWidth + ScaledGap));
    }

    private Rectangle ScreenBounds(int index)
    {
        Rectangle tile = _layout.Tiles[index];
        tile.Offset(0, AutoScrollPosition.Y);
        return tile;
    }

    private int HitTest(Point client) =>
        PictureModeLayout.HitTest(_layout, new Point(client.X, client.Y - AutoScrollPosition.Y));

    // ── Painting ──────────────────────────────────────────────────────────

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics graphics = e.Graphics;
        graphics.Clear(ThemeManager.Window);
        if (_tiles.Length == 0 || _tiles.Length != _layout.Tiles.Length)
        {
            if (_status.Length > 0)
                TextRenderer.DrawText(graphics, _status, Font, ClientRectangle, ThemeManager.MutedText,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }

        graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        int scrollTop = -AutoScrollPosition.Y;
        var visible = new Rectangle(0, scrollTop + e.ClipRectangle.Top, ClientSize.Width, e.ClipRectangle.Height);
        ReadOnlySpan<Rectangle> tiles = _layout.Tiles;
        using var surface = new SolidBrush(ThemeManager.Surface);
        for (int index = 0; index < tiles.Length; index++)
        {
            if (!tiles[index].IntersectsWith(visible)) continue;
            DrawTile(graphics, index, ScreenBounds(index), surface);
        }
    }

    private void DrawTile(Graphics graphics, int index, Rectangle bounds, Brush surface)
    {
        PictureTile tile = _tiles[index];
        graphics.FillRectangle(surface, bounds);
        if (tile.IsPicture)
        {
            Bitmap? thumbnail = GetThumbnail(index, bounds, iconOnly: false);
            if (thumbnail is not null)
            {
                graphics.DrawImage(thumbnail, FitWithin(thumbnail.Size, bounds));
                if (!tile.AspectKnown) LearnAspect(index, thumbnail.Size);
            }
        }
        else
        {
            int iconSide = Math.Min(256, Math.Max(16, (int)(Math.Min(bounds.Width, bounds.Height) * 0.5)));
            Bitmap? icon = GetThumbnail(index, new Rectangle(0, 0, iconSide, iconSide), iconOnly: true);
            if (icon is not null)
                graphics.DrawImage(icon, FitWithin(icon.Size, new Rectangle(
                    bounds.Left + (bounds.Width - iconSide) / 2, bounds.Top + (bounds.Height - iconSide) / 2,
                    iconSide, iconSide)));
        }

        float scale = DeviceDpi / 96f;
        if (_selected.Contains(index))
        {
            using var tint = new SolidBrush(Color.FromArgb(70, ThemeManager.Accent));
            graphics.FillRectangle(tint, bounds);
            using var border = new Pen(ThemeManager.Accent, Math.Max(2f, 2f * scale)) { Alignment = PenAlignment.Inset };
            graphics.DrawRectangle(border, bounds);
        }
        else if (index == _focus && Focused)
        {
            using var border = new Pen(ThemeManager.AccentText, Math.Max(1f, scale)) { Alignment = PenAlignment.Inset };
            graphics.DrawRectangle(border, bounds);
        }

        if (ShouldAlwaysShowName(tile) || index == _hover)
            DrawNameOverlay(graphics, tile.Name, bounds, scale);
        if (index == _dropTarget)
        {
            // The folder that will receive a drop.
            using var highlight = new SolidBrush(Color.FromArgb(60, ThemeManager.Accent));
            graphics.FillRectangle(highlight, bounds);
            using var border = new Pen(ThemeManager.Accent, Math.Max(2f, 2f * scale)) { Alignment = PenAlignment.Inset };
            graphics.DrawRectangle(border, bounds);
            DrawNameOverlay(graphics, tile.Name, bounds, scale);
        }
    }

    private void DrawNameOverlay(Graphics graphics, string name, Rectangle bounds, float scale)
    {
        int height = Math.Min(bounds.Height, Font.Height + (int)Math.Round(10 * scale));
        var strip = new Rectangle(bounds.Left, bounds.Bottom - height, bounds.Width, height);
        using (var shade = new SolidBrush(Color.FromArgb(165, 0, 0, 0)))
            graphics.FillRectangle(shade, strip);
        int padding = (int)Math.Round(8 * scale);
        TextRenderer.DrawText(graphics, name, Font,
            Rectangle.Inflate(strip, -padding, 0), Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
            | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
    }

    internal static Rectangle FitWithin(Size image, Rectangle bounds)
    {
        if (image.Width <= 0 || image.Height <= 0) return bounds;
        float ratio = Math.Min(bounds.Width / (float)image.Width, bounds.Height / (float)image.Height);
        int width = Math.Max(1, (int)Math.Round(image.Width * ratio));
        int height = Math.Max(1, (int)Math.Round(image.Height * ratio));
        return new Rectangle(bounds.Left + (bounds.Width - width) / 2, bounds.Top + (bounds.Height - height) / 2,
            width, height);
    }

    private void LearnAspect(int index, Size thumbnail)
    {
        if (thumbnail.Width <= 0 || thumbnail.Height <= 0) return;
        // A format without readable dimensions gets its real shape from the
        // thumbnail; batch the relayouts that this causes.
        _tiles[index] = _tiles[index] with { Aspect = thumbnail.Height / (float)thumbnail.Width, AspectKnown = true };
        _aspectRelayout.Stop();
        _aspectRelayout.Start();
    }

    // ── Thumbnails ────────────────────────────────────────────────────────

    internal static int ThumbnailBucket(int side)
    {
        foreach (int bucket in ThumbnailBuckets)
            if (bucket >= side) return bucket;
        return ThumbnailBuckets[^1];
    }

    private Bitmap? GetThumbnail(int index, Rectangle bounds, bool iconOnly)
    {
        string path = _tiles[index].Path;
        int bucket = ThumbnailBucket(Math.Max(bounds.Width, bounds.Height));
        if (iconOnly) bucket = Math.Min(bucket, 256);
        string key = CacheKey(path, bucket, iconOnly);
        lock (_cacheLock)
        {
            if (_cache.TryGetValue(key, out LinkedListNode<CachedThumbnail>? node))
            {
                _cacheRecency.Remove(node);
                _cacheRecency.AddFirst(node);
                return node.Value.Bitmap;
            }
            if (!_pendingThumbnails.Add(key)) return SmallerCachedThumbnail(path, bucket, iconOnly);
        }
        EnsureWorkers();
        _thumbnailRequests.Writer.TryWrite(new ThumbnailRequest(key, path, bucket, iconOnly, _generation));
        lock (_cacheLock) return SmallerCachedThumbnail(path, bucket, iconOnly);
    }

    // While a larger thumbnail loads, draw a smaller one scaled up.
    private Bitmap? SmallerCachedThumbnail(string path, int bucket, bool iconOnly)
    {
        for (int index = Array.IndexOf(ThumbnailBuckets, bucket) - 1; index >= 0; index--)
            if (_cache.TryGetValue(CacheKey(path, ThumbnailBuckets[index], iconOnly), out LinkedListNode<CachedThumbnail>? node))
                return node.Value.Bitmap;
        return null;
    }

    private static string CacheKey(string path, int bucket, bool iconOnly) =>
        string.Concat(iconOnly ? "i" : "t", bucket.ToString(System.Globalization.CultureInfo.InvariantCulture), "|", path);

    private void EnsureWorkers()
    {
        if (_workersStarted) return;
        _workersStarted = true;
        for (int worker = 0; worker < ThumbnailWorkerCount; worker++)
            _ = Task.Run(() => RunThumbnailWorkerAsync(_lifetime.Token));
    }

    private async Task RunThumbnailWorkerAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (ThumbnailRequest request in _thumbnailRequests.Reader.ReadAllAsync(cancellationToken))
            {
                // Drop work for a folder that is no longer shown.
                if (request.Generation != Volatile.Read(ref _generation))
                {
                    lock (_cacheLock) _pendingThumbnails.Remove(request.Key);
                    continue;
                }
                Bitmap? bitmap = PictureThumbnails.TryGetImage(request.Path, request.Bucket, request.IconOnly);
                bool stored = false;
                lock (_cacheLock)
                {
                    _pendingThumbnails.Remove(request.Key);
                    if (bitmap is not null && !_lifetime.IsCancellationRequested && !_cache.ContainsKey(request.Key))
                    {
                        _cache[request.Key] = _cacheRecency.AddFirst(new CachedThumbnail(request.Key, bitmap));
                        _cachePixels += (long)bitmap.Width * bitmap.Height;
                        stored = true;
                    }
                }
                if (!stored)
                {
                    bitmap?.Dispose();
                    continue;
                }
                if (!IsDisposed && IsHandleCreated)
                    BeginInvoke(() =>
                    {
                        if (IsDisposed) return;
                        TrimCache();
                        Invalidate();
                    });
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            AppLog.Debug(nameof(PictureModeView), "The thumbnail worker stopped.");
        }
        catch (InvalidOperationException) when (IsDisposed)
        {
            AppLog.Debug(nameof(PictureModeView), "The thumbnail worker stopped with its view.");
        }
    }

    // Runs on the UI thread, so no bitmap being evicted can be mid-paint.
    private void TrimCache()
    {
        List<Bitmap> evicted = [];
        lock (_cacheLock)
        {
            while (_cachePixels > ThumbnailCachePixelBudget && _cacheRecency.Last is { } oldest)
            {
                _cacheRecency.RemoveLast();
                _cache.Remove(oldest.Value.Key);
                _cachePixels -= (long)oldest.Value.Bitmap.Width * oldest.Value.Bitmap.Height;
                evicted.Add(oldest.Value.Bitmap);
            }
        }
        foreach (Bitmap bitmap in evicted) bitmap.Dispose();
    }

    // ── Input ─────────────────────────────────────────────────────────────

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (ModifierKeys == Keys.Control)
        {
            int steps = e.Delta / 120;
            if (steps == 0) steps = Math.Sign(e.Delta);
            int anchor = HitTest(e.Location);
            int previousOffset = anchor >= 0 ? ScreenBounds(anchor).Top - e.Location.Y : 0;
            TileWidth = _tileWidth + steps * TileWidthStep;
            // Keep the tile under the pointer under the pointer.
            if (anchor >= 0 && (uint)anchor < (uint)_layout.Tiles.Length)
                AutoScrollPosition = new Point(0, Math.Max(0, _layout.Tiles[anchor].Top - e.Location.Y - previousOffset));
            if (e is HandledMouseEventArgs handled) handled.Handled = true;
            return;
        }
        base.OnMouseWheel(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int hover = HitTest(e.Location);
        if (hover != _hover)
        {
            InvalidateTile(_hover);
            _hover = hover;
            InvalidateTile(_hover);
        }
        if (_dragCandidate && e.Button == MouseButtons.Left
            && (Math.Abs(e.X - _dragStart.X) > SystemInformation.DragSize.Width / 2
                || Math.Abs(e.Y - _dragStart.Y) > SystemInformation.DragSize.Height / 2))
        {
            _dragCandidate = false;
            IReadOnlyList<string> paths = SelectedPaths;
            if (paths.Count > 0)
                DoDragDrop(new DataObject(DataFormats.FileDrop, paths.ToArray()),
                    DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        InvalidateTile(_hover);
        _hover = -1;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        int index = HitTest(e.Location);
        if (e.Button == MouseButtons.Left)
        {
            if (index < 0)
            {
                if (ModifierKeys == Keys.None) SetSelection([]);
                return;
            }
            if (ModifierKeys.HasFlag(Keys.Shift) && _anchor >= 0) SelectRange(_anchor, index, ModifierKeys.HasFlag(Keys.Control));
            else if (ModifierKeys.HasFlag(Keys.Control)) Toggle(index);
            else if (!_selected.Contains(index)) SetSelection([index], anchor: index);
            else { _focus = index; _anchor = index; }
            _dragCandidate = true;
            _dragStart = e.Location;
        }
        else if (e.Button == MouseButtons.Right && index >= 0 && !_selected.Contains(index))
            SetSelection([index], anchor: index);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        // A plain click on one of several selected tiles narrows the selection.
        if (_dragCandidate && e.Button == MouseButtons.Left && ModifierKeys == Keys.None)
        {
            int index = HitTest(e.Location);
            if (index >= 0 && _selected.Count > 1 && _selected.Contains(index)) SetSelection([index], anchor: index);
        }
        _dragCandidate = false;
        if (e.Button != MouseButtons.Right) return;
        int target = HitTest(e.Location);
        if (target >= 0)
            ItemContextMenuRequested?.Invoke(this, new ManagedContextMenuEventArgs(_tiles[target].Path, e.Location));
        else
            BackgroundContextMenuRequested?.Invoke(this, new ManagedBackgroundContextMenuEventArgs(e.Location));
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        int index = HitTest(e.Location);
        if (e.Button == MouseButtons.Left && index >= 0) ItemActivated?.Invoke(this, _tiles[index].Path);
    }

    protected override bool IsInputKey(Keys keyData) =>
        (keyData & Keys.KeyCode) is Keys.Up or Keys.Down or Keys.Left or Keys.Right
            or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown or Keys.Enter
        || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        bool shift = e.Shift;
        bool control = e.Control;
        switch (e.KeyCode)
        {
            case Keys.Left: MoveFocus(_focus - 1, shift); break;
            case Keys.Right: MoveFocus(_focus + 1, shift); break;
            case Keys.Up: MoveFocus(_focus < 0 ? 0 : PictureModeLayout.Vertical(_layout, _focus, down: false), shift); break;
            case Keys.Down: MoveFocus(_focus < 0 ? 0 : PictureModeLayout.Vertical(_layout, _focus, down: true), shift); break;
            case Keys.Home: MoveFocus(0, shift); break;
            case Keys.End: MoveFocus(_tiles.Length - 1, shift); break;
            case Keys.PageDown:
                AutoScrollPosition = new Point(0, -AutoScrollPosition.Y + ClientSize.Height);
                break;
            case Keys.PageUp:
                AutoScrollPosition = new Point(0, Math.Max(0, -AutoScrollPosition.Y - ClientSize.Height));
                break;
            case Keys.Enter when !control && !e.Alt:
                if (_selected.Count == 1) ItemActivated?.Invoke(this, _tiles[_selected.First()].Path);
                break;
            case Keys.A when control:
                SetSelection([.. Enumerable.Range(0, _tiles.Length)], anchor: _anchor);
                break;
            case Keys.Space when !control && !shift:
                if (_selected.Count == 1) PreviewRequested?.Invoke(this, _tiles[_selected.First()].Path);
                break;
            case Keys.Delete: Raise(CommandBar.Cmd.Delete); break;
            case Keys.F2: Raise(CommandBar.Cmd.Rename); break;
            case Keys.F5: RefreshFolder(); break;
            case Keys.Back: Raise(CommandBar.Cmd.GoToParent); break;
            case Keys.C when control && shift: Raise(CommandBar.Cmd.CopyPaths); break;
            case Keys.C when control: Raise(CommandBar.Cmd.Copy); break;
            case Keys.X when control: Raise(CommandBar.Cmd.Cut); break;
            case Keys.V when control: Raise(CommandBar.Cmd.Paste); break;
            case Keys.Apps:
            case Keys.F10 when shift:
                ShowKeyboardContextMenu();
                break;
            default: return;
        }
        e.Handled = true;
        e.SuppressKeyPress = true;

        void Raise(CommandBar.Cmd command) => CommandRequested?.Invoke(this, command);
    }

    private void ShowKeyboardContextMenu()
    {
        if ((uint)_focus < (uint)_tiles.Length && _selected.Contains(_focus))
        {
            Rectangle bounds = ScreenBounds(_focus);
            ItemContextMenuRequested?.Invoke(this, new ManagedContextMenuEventArgs(_tiles[_focus].Path,
                new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2)));
        }
        else BackgroundContextMenuRequested?.Invoke(this, new ManagedBackgroundContextMenuEventArgs(new Point(8, 8)));
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        InvalidateTile(_focus);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        InvalidateTile(_focus);
    }

    private void MoveFocus(int index, bool extend)
    {
        if (_tiles.Length == 0) return;
        if (index < 0 || index >= _tiles.Length) return;
        if (extend && _anchor >= 0) SelectRange(_anchor, index, additive: false);
        else SetSelection([index], anchor: index);
        EnsureVisible(index);
    }

    private void EnsureVisible(int index)
    {
        Rectangle bounds = _layout.Tiles[index];
        int top = -AutoScrollPosition.Y;
        int gap = ScaledGap;
        if (bounds.Top - gap < top) AutoScrollPosition = new Point(0, Math.Max(0, bounds.Top - gap));
        else if (bounds.Bottom + gap > top + ClientSize.Height)
            AutoScrollPosition = new Point(0, bounds.Bottom + gap - ClientSize.Height);
    }

    private void SetSelection(IEnumerable<int> indices, int anchor = -1)
    {
        _selected.Clear();
        foreach (int index in indices) _selected.Add(index);
        if (anchor >= 0) { _anchor = anchor; _focus = anchor; }
        Invalidate();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Toggle(int index)
    {
        if (!_selected.Remove(index)) _selected.Add(index);
        _anchor = _focus = index;
        Invalidate();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SelectRange(int from, int to, bool additive)
    {
        if (!additive) _selected.Clear();
        for (int index = Math.Min(from, to); index <= Math.Max(from, to); index++) _selected.Add(index);
        _focus = to;
        Invalidate();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void InvalidateTile(int index)
    {
        if ((uint)index < (uint)_layout.Tiles.Length) Invalidate(ScreenBounds(index));
    }

    // ── Selection commands and rename ─────────────────────────────────────

    private string? _pendingSelectionPath;
    private bool _pendingRename;
    private TextBox? _renameEditor;
    private int _renameIndex = -1;

    internal bool IsRenaming => _renameEditor is not null;

    internal void ChangeSelection(CommandBar.Cmd command)
    {
        switch (command)
        {
            case CommandBar.Cmd.SelectAll:
                SetSelection([.. Enumerable.Range(0, _tiles.Length)], anchor: _anchor);
                break;
            case CommandBar.Cmd.SelectNone:
                SetSelection([]);
                break;
            case CommandBar.Cmd.InvertSelection:
                SetSelection([.. Enumerable.Range(0, _tiles.Length).Where(index => !_selected.Contains(index))],
                    anchor: _anchor);
                break;
        }
    }

    /// <summary>Selects <paramref name="path"/> once the folder listing contains it.</summary>
    internal void SelectWhenShown(string path, bool rename = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _pendingSelectionPath = path;
        _pendingRename = rename;
        // Pick up a new item now rather than waiting for the folder watcher.
        if (!ApplyPendingSelection()) RefreshFolder();
    }

    internal void BeginRenameWhenShown(string path) => SelectWhenShown(path, rename: true);

    private bool ApplyPendingSelection()
    {
        if (_pendingSelectionPath is not { } path) return false;
        int index = Array.FindIndex(_tiles, tile => string.Equals(tile.Path, path, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return false;
        bool rename = _pendingRename;
        _pendingSelectionPath = null;
        _pendingRename = false;
        SetSelection([index], anchor: index);
        EnsureVisible(index);
        if (rename) BeginRename();
        return true;
    }

    /// <summary>Opens a name editor over the single selected tile.</summary>
    internal void BeginRename()
    {
        if (_selected.Count != 1 || IsRenaming) return;
        int index = _selected.First();
        if ((uint)index >= (uint)_tiles.Length) return;
        EnsureVisible(index);
        _renameIndex = index;
        string name = _tiles[index].Name;
        Rectangle bounds = ScreenBounds(index);
        int padding = Math.Max(2, (int)Math.Round(4 * DeviceDpi / 96d));
        var editor = new TextBox
        {
            Text = name,
            BorderStyle = BorderStyle.FixedSingle,
            Font = Font,
            BackColor = ThemeManager.Window,
            ForeColor = ThemeManager.Text,
        };
        int height = editor.PreferredHeight;
        editor.Bounds = new Rectangle(bounds.Left + padding, Math.Max(bounds.Top, bounds.Bottom - height - padding),
            Math.Max(1, bounds.Width - padding * 2), height);
        // Select the name without its extension, as File Explorer does.
        int extension = _tiles[index].IsDirectory ? -1 : name.LastIndexOf('.');
        editor.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; EndRename(commit: true); }
            else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; EndRename(commit: false); }
        };
        editor.LostFocus += (_, _) => EndRename(commit: true);
        _renameEditor = editor;
        Controls.Add(editor);
        ThemeManager.ApplyTo(editor);
        editor.Focus();
        editor.Select(0, extension > 0 ? extension : name.Length);
    }

    private async void EndRename(bool commit)
    {
        if (_renameEditor is not { } editor) return;
        _renameEditor = null;
        int index = _renameIndex;
        _renameIndex = -1;
        string newName = editor.Text.Trim();
        Controls.Remove(editor);
        editor.Dispose();
        Focus();
        if (!commit || (uint)index >= (uint)_tiles.Length || newName.Length == 0
            || string.Equals(newName, _tiles[index].Name, StringComparison.Ordinal))
            return;
        string path = _tiles[index].Path;
        try
        {
            var rename = new ManagedRenameEventArgs(path, newName);
            RenameRequested?.Invoke(this, rename);
            if (rename.Completion is { } completion) await completion;
            if (!IsDisposed && rename.RenamedPath is { } renamed) SelectWhenShown(renamed);
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(PictureModeView), $"Could not rename \"{path}\".");
        }
    }

    // ── Drop ──────────────────────────────────────────────────────────────

    protected override void OnDragEnter(DragEventArgs e)
    {
        base.OnDragEnter(e);
        UpdateDropTarget(e);
    }

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        UpdateDropTarget(e);
    }

    protected override void OnDragLeave(EventArgs e)
    {
        base.OnDragLeave(e);
        SetDropTarget(-1);
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        base.OnDragDrop(e);
        string? destination = DropDestination(e, out _);
        DragDropEffects effect = DropEffect(e, destination);
        SetDropTarget(-1);
        if (destination is null || effect == DragDropEffects.None
            || e.Data?.GetData(DataFormats.FileDrop) is not string[] paths) return;
        FilesDropped?.Invoke(this, new PictureDropEventArgs(paths, effect == DragDropEffects.Move, destination));
    }

    private int _dropTarget = -1;

    private void UpdateDropTarget(DragEventArgs e)
    {
        string? destination = DropDestination(e, out int folderTile);
        e.Effect = DropEffect(e, destination);
        SetDropTarget(e.Effect == DragDropEffects.None ? -1 : folderTile);
    }

    private void SetDropTarget(int index)
    {
        if (index == _dropTarget) return;
        InvalidateTile(_dropTarget);
        _dropTarget = index;
        InvalidateTile(_dropTarget);
    }

    /// <summary>
    /// A folder tile under the pointer receives the items; anywhere else the
    /// shown folder does. A dragged folder cannot be dropped onto itself.
    /// </summary>
    private string? DropDestination(DragEventArgs e, out int folderTile)
    {
        folderTile = -1;
        int index = HitTest(PointToClient(new Point(e.X, e.Y)));
        if ((uint)index < (uint)_tiles.Length && _tiles[index].IsDirectory
            && e.Data?.GetData(DataFormats.FileDrop) is string[] paths
            && !paths.Contains(_tiles[index].Path, StringComparer.OrdinalIgnoreCase))
        {
            folderTile = index;
            return _tiles[index].Path;
        }
        return _folder;
    }

    internal static DragDropEffects ChooseDropEffect(IReadOnlyList<string> paths, string destination,
        int keyState, DragDropEffects allowed)
    {
        if (paths.Count == 0) return DragDropEffects.None;
        string target = Path.TrimEndingDirectorySeparator(destination);
        // Dropping items into the folder that already holds them does nothing,
        // and a folder cannot be copied or moved into itself or its subfolders.
        if (paths.All(path => string.Equals(Path.GetDirectoryName(path), target, StringComparison.OrdinalIgnoreCase)))
            return DragDropEffects.None;
        if (paths.Any(path => string.Equals(target, path, StringComparison.OrdinalIgnoreCase)
                || target.StartsWith(Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase)))
            return DragDropEffects.None;
        bool shift = (keyState & 4) != 0;
        bool control = (keyState & 8) != 0;
        if (shift && allowed.HasFlag(DragDropEffects.Move)) return DragDropEffects.Move;
        if (control && allowed.HasFlag(DragDropEffects.Copy)) return DragDropEffects.Copy;
        // As in File Explorer: move within a drive, copy between drives.
        bool sameDrive = string.Equals(Path.GetPathRoot(paths[0]), Path.GetPathRoot(target), StringComparison.OrdinalIgnoreCase);
        if (sameDrive && allowed.HasFlag(DragDropEffects.Move)) return DragDropEffects.Move;
        return allowed.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private static DragDropEffects DropEffect(DragEventArgs e, string? destination) =>
        destination is not null && e.Data?.GetData(DataFormats.FileDrop) is string[] paths
            ? ChooseDropEffect(paths, destination, e.KeyState, e.AllowedEffect)
            : DragDropEffects.None;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _lifetime.Cancel();
            _thumbnailRequests.Writer.TryComplete();
            _load?.Cancel();
            _load?.Dispose();
            _watcher?.Dispose();
            _changeDebounce.Dispose();
            _aspectRelayout.Dispose();
            lock (_cacheLock)
            {
                foreach (CachedThumbnail cached in _cacheRecency) cached.Bitmap.Dispose();
                _cacheRecency.Clear();
                _cache.Clear();
                _cachePixels = 0;
            }
        }
        base.Dispose(disposing);
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string left, string right);

    private sealed record CachedThumbnail(string Key, Bitmap Bitmap);
    private readonly record struct ThumbnailRequest(string Key, string Path, int Bucket, bool IconOnly, int Generation);
}
