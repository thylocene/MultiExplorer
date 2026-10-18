using System.Drawing;
using System.Windows.Forms;

namespace MultiExplorer;

/// <summary>
/// Optional Direct3D row renderer. When the "DirectX rendering" setting is on,
/// a transparent child window hosted inside the list-view paints the visible
/// rows through a D3D11 flip-model swap chain while the list-view itself keeps
/// hit-testing, selection, keyboard handling, and the column header. Any
/// failure (no device, device loss, missing surface) falls back to the normal
/// GDI owner-draw path by simply hiding the overlay.
/// </summary>
internal sealed partial class ManagedDetailsListView
{
    private const int WmPaint = 0x000F;
    private const int WmNcHitTest = 0x0084;
    private const int HtTransparent = -1;
    private const uint LvmGetCountPerPage = 0x1028; // LVM_FIRST + 40
    private const int WsChild = 0x40000000;
    private const int WsClipSiblings = 0x02000000;
    private const int WsExTransparent = 0x00000020;
    private const int WsExNoActivate = 0x08000000;
    private const int LogicalCheckBoxSize = 13;

    private Direct3DOverlay? _direct3DOverlay;
    private bool _direct3DRequested;
    private int _direct3DInitGeneration;
    private int _iconCacheGeneration = 1;
    private bool _renameInProgress;

    /// <summary>True while the Direct3D overlay owns row painting.</summary>
    internal bool Direct3DRenderingActive => _direct3DOverlay is { SurfaceActive: true };

    /// <summary>Enables or disables the Direct3D row renderer at runtime.</summary>
    internal void SetDirect3DRendering(bool enabled)
    {
        _direct3DRequested = enabled;
        if (!enabled)
        {
            TearDownDirect3DOverlay();
            return;
        }

        TryStartDirect3D();
    }

    private void TryStartDirect3D()
    {
        if (!_direct3DRequested || _direct3DOverlay is not null
            || !IsHandleCreated || Disposing)
        {
            return;
        }

        int generation = ++_direct3DInitGeneration;
        var overlay = new Direct3DOverlay(this);
        _direct3DOverlay = overlay;
        Controls.Add(overlay);
        _ = InitializeDirect3DAsync(overlay, generation);
    }

    private async Task InitializeDirect3DAsync(Direct3DOverlay overlay, int generation)
    {
        string? error = null;
        Direct3DPaneRenderer? renderer = null;
        try
        {
            renderer = await Task.Run(() => Direct3DPaneRenderer.TryCreateCore(out error));
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }

        // The swap chain binds a child window handle, so the attach must run on
        // the control's UI thread even when no ambient WinForms synchronization
        // context was captured by the await.
        if (IsDisposed) { renderer?.Dispose(); return; }
        if (InvokeRequired)
        {
            try
            {
                Invoke(new Action(() => CompleteDirect3DInitialization(overlay, generation, renderer, error)));
            }
            catch (InvalidOperationException)
            {
                // Handle went away while the device was being created.
                renderer?.Dispose();
            }
            return;
        }

        CompleteDirect3DInitialization(overlay, generation, renderer, error);
    }

    private void CompleteDirect3DInitialization(
        Direct3DOverlay overlay,
        int generation,
        Direct3DPaneRenderer? renderer,
        string? error)
    {
        if (generation != _direct3DInitGeneration || _direct3DOverlay != overlay
            || !_direct3DRequested || Disposing)
        {
            renderer?.Dispose();
            return;
        }

        if (renderer is null)
        {
            AppLog.Warn(null, nameof(CompleteDirect3DInitialization),
                $"Direct3D is unavailable ({error}); keeping GDI row rendering.");
            _direct3DOverlay = null;
            overlay.Dispose();
            return;
        }

        try
        {
            overlay.AttachRenderer(renderer);
            SynchronizeDirect3DSurface();
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(CompleteDirect3DInitialization),
                "Direct3D surface creation failed; keeping GDI row rendering.");
            renderer.Dispose();
            _direct3DOverlay = null;
            overlay.Dispose();
            Invalidate(true);
        }
    }

    private void TearDownDirect3DOverlay()
    {
        _direct3DInitGeneration++;
        Direct3DOverlay? overlay = _direct3DOverlay;
        _direct3DOverlay = null;
        overlay?.Dispose();
        if (IsHandleCreated) Invalidate(true);
    }

    /// <summary>
    /// Called after the list-view paints: keeps the overlay bounds in sync and
    /// queues the swap-chain repaint. Also gates the surface off while the
    /// inline editor is open or grouping is active.
    /// </summary>
    private void SynchronizeDirect3DSurface()
    {
        Direct3DOverlay? overlay = _direct3DOverlay;
        if (overlay is null || !_direct3DRequested) return;

        if (_renameInProgress || _groupColumn is not null || !IsHandleCreated)
        {
            overlay.SetSurfaceVisible(false);
            return;
        }

        Rectangle bounds = GetDirect3DSurfaceBounds();
        overlay.UpdateSurface(bounds);
        overlay.SetSurfaceVisible(true);
        overlay.Invalidate();
    }

    /// <summary>Rows area below the column header, minus the horizontal-scrollbar strip.</summary>
    private Rectangle GetDirect3DSurfaceBounds()
    {
        Rectangle viewport = GetRowsViewport();
        int bottom = ClientSize.Height;
        if (ColumnsOverflowHorizontally())
            bottom -= LogicalToDeviceUnits(SystemInformation.HorizontalScrollBarHeight);
        int top = Math.Clamp(viewport.Top, 0, Math.Max(0, bottom - 1));
        return Rectangle.FromLTRB(0, top, Math.Max(1, ClientSize.Width), Math.Max(top + 1, bottom));
    }

    /// <summary>Native row capacity of the current viewport (one extra row when partially visible).</summary>
    private int CountPerPage => NativeMethods.SendMessageI(
        Handle, LvmGetCountPerPage, IntPtr.Zero, IntPtr.Zero).ToInt32();

    /// <summary>
    /// Column position in list-view client space. WinForms exposes no bounds
    /// for ColumnHeader, so the left edge is rebuilt from display order and the
    /// current horizontal scroll offset — the same layout the native control uses.
    /// </summary>
    private Rectangle GetColumnBounds(int columnIndex)
    {
        ColumnHeader column = Columns[columnIndex];
        int left = 0;
        foreach (ColumnHeader other in Columns)
        {
            if (other.DisplayIndex < column.DisplayIndex) left += other.Width;
        }

        left -= NativeMethods.GetScrollPos(Handle, NativeMethods.SB_HORZ);
        return new Rectangle(left, 0, column.Width, 0);
    }

    private bool ColumnsOverflowHorizontally()
    {
        int total = 0;
        foreach (ColumnHeader column in Columns) total += column.Width;
        return total > ClientSize.Width;
    }

    /// <summary>
    /// Snapshots the visible rows into an immutable render model. Returns null
    /// when the list state does not map cleanly onto rows (column drift).
    /// </summary>
    internal Direct3DScene? BuildDirect3DScene(Rectangle surfaceBounds)
    {
        if (!IsHandleCreated || Columns.Count == 0
            || Columns.Count != _visibleColumns.Count)
        {
            return null;
        }

        var rows = new List<Direct3DRowScene>();
        int itemCount = VirtualMode ? VirtualListSize : Items.Count;
        if (itemCount > 0 && _displayEntries.Count > 0)
        {
            int topIndex = Math.Clamp(
                NativeMethods.GetScrollPos(Handle, NativeMethods.SB_VERT),
                0, itemCount - 1);
            NativeMethods.RECT rowRect = default;
            IntPtr measured = NativeMethods.SendMessageLvRect(
                Handle, NativeMethods.LVM_GETITEMRECT, (IntPtr)topIndex, ref rowRect);
            float rowHeight = measured == IntPtr.Zero ? 0 : rowRect.Bottom - rowRect.Top;
            if (rowHeight > 0)
            {
                BuildVisibleRowScenes(
                    surfaceBounds, topIndex, itemCount, rowRect.Top, rowHeight, rows);
            }
        }

        return new Direct3DScene(
            rows,
            ThemeManager.Window,
            BlendColors(ThemeManager.Border, ThemeManager.Window, 0.55f),
            ThemeManager.Surface,
            ThemeManager.Border,
            _rowHeightImageList,
            _iconCacheGeneration,
            Font.FontFamily.Name,
            Font.SizeInPoints * DeviceDpi / 72f,
            Font.Style);
    }

    private void BuildVisibleRowScenes(
        Rectangle surfaceBounds,
        int topIndex,
        int itemCount,
        int firstRowTop,
        float rowHeight,
        List<Direct3DRowScene> rows)
    {
        int lastRow = Math.Min(itemCount - 1, topIndex + CountPerPage + 1);
        int textInset = LogicalToDeviceUnits(6);
        int iconPadding = LogicalToDeviceUnits(IconPadding);
        int checkBoxInset = LogicalToDeviceUnits(4);
        int checkBoxSize = LogicalToDeviceUnits(LogicalCheckBoxSize);
        var selected = new HashSet<int>();
        foreach (int selectedIndex in SelectedIndices) selected.Add(selectedIndex);
        int focusedIndex = NativeMethods.SendMessageI(
            Handle, NativeMethods.LVM_GETNEXTITEM, new IntPtr(-1),
            new IntPtr(NativeMethods.LVNI_FOCUSED)).ToInt32();
        float originY = surfaceBounds.Top;

        for (int index = topIndex; index <= lastRow; index++)
        {
            if (index >= _displayEntries.Count) break;
            ManagedFileItem entry = _displayEntries[index];
            bool isSelected = selected.Contains(index);
            Color background = isSelected
                ? _hasInputFocus ? ThemeManager.ActiveSelection : ThemeManager.InactiveSelection
                : index == _hoveredItemIndex
                    ? ThemeManager.AccentHover
                    : ThemeManager.Window;
            Color foreground = !isSelected
                ? ThemeManager.FileItemText(entry.Attributes)
                : _hasInputFocus ? Color.White : ThemeManager.InactiveSelectionText;

            int contentLeft = GetColumnBounds(0).Left;
            bool hasCheckbox = CheckBoxes;
            float checkboxX = contentLeft + checkBoxInset;
            if (hasCheckbox) contentLeft += checkBoxSize + checkBoxInset;

            int iconIndex = GetRowIconIndex(entry);
            if (iconIndex < 0 || iconIndex >= _rowHeightImageList.Images.Count)
                iconIndex = -1;

            var cells = new List<Direct3DCellScene>(Columns.Count);
            for (int columnIndex = 0; columnIndex < Columns.Count; columnIndex++)
            {
                Rectangle cellBounds = GetColumnBounds(columnIndex);
                float textX;
                float textWidth;
                if (columnIndex == 0)
                {
                    // Same leading offsets as the GDI owner-draw path.
                    textX = contentLeft + _rowHeightImageList.ImageSize.Width + iconPadding;
                    textWidth = Math.Max(1, cellBounds.Right - textInset - textX);
                }
                else
                {
                    textX = cellBounds.Left + textInset;
                    textWidth = Math.Max(1, cellBounds.Width - textInset * 2);
                }

                cells.Add(new Direct3DCellScene(
                    _displayEntries[index].GetDisplayValue(_visibleColumns[columnIndex]),
                    textX,
                    textWidth,
                    cellBounds.Right,
                    _visibleColumns[columnIndex].Alignment,
                    foreground));
            }

            rows.Add(new Direct3DRowScene(
                firstRowTop + (index - topIndex) * rowHeight - originY,
                rowHeight,
                background,
                iconIndex,
                ClipboardCutState.Contains(entry.FullPath),
                contentLeft,
                hasCheckbox,
                isSelected,
                checkboxX,
                checkBoxSize,
                index == focusedIndex && isSelected,
                foreground,
                cells));
        }
    }

    private static Color BlendColors(Color from, Color to, float amount) => Color.FromArgb(
        (int)Math.Round(from.R + (to.R - from.R) * amount),
        (int)Math.Round(from.G + (to.G - from.G) * amount),
        (int)Math.Round(from.B + (to.B - from.B) * amount));

    /// <summary>Disables the overlay after a device failure; GDI resumes on the next paint.</summary>
    private void HandleDirect3DFailure() => TearDownDirect3DOverlay();

    /// <summary>
    /// Transparent, non-activating child window whose only job is to host the
    /// swap chain and repaint it whenever the list-view paints.
    /// </summary>
    private sealed class Direct3DOverlay : Control
    {
        private readonly ManagedDetailsListView _owner;
        private Direct3DPaneRenderer? _renderer;
        private Size _renderedPixelSize;

        internal bool SurfaceActive => _renderer is not null && Visible;

        internal Direct3DOverlay(ManagedDetailsListView owner)
        {
            _owner = owner;
            SetStyle(ControlStyles.Opaque | ControlStyles.UserPaint
                | ControlStyles.AllPaintingInWmPaint, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Visible = false;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams parameters = base.CreateParams;
                parameters.Style |= WsChild | WsClipSiblings;
                parameters.ExStyle |= WsExTransparent | WsExNoActivate;
                return parameters;
            }
        }

        internal void AttachRenderer(Direct3DPaneRenderer renderer)
        {
            ArgumentNullException.ThrowIfNull(renderer);
            _ = Handle; // force child-window creation before the swap chain binds
            _renderer = renderer;
            _renderedPixelSize = Size;
            renderer.AttachSurface(
                Handle,
                Math.Max(1, Size.Width),
                Math.Max(1, Size.Height),
                _owner.DeviceDpi);
        }

        internal void UpdateSurface(Rectangle bounds)
        {
            if (Bounds != bounds) Bounds = bounds;
        }

        internal void SetSurfaceVisible(bool visible)
        {
            if (Visible == visible) return;
            Visible = visible;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // The swap chain owns every pixel; erasing would flash GDI through.
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (_renderer is null || Disposing) return;
            Direct3DScene? scene = _owner.BuildDirect3DScene(Bounds);
            if (scene is null) return;
            try
            {
                _renderer.Render(scene);
            }
            catch (SharpGen.Runtime.SharpGenException ex)
            {
                AppLog.Warn(ex, nameof(Direct3DOverlay),
                    "The Direct3D device was lost; reverting to GDI row rendering.");
                _owner.HandleDirect3DFailure();
            }
            catch (InvalidOperationException ex)
            {
                AppLog.Warn(ex, nameof(Direct3DOverlay),
                    "Direct3D rendering failed; reverting to GDI row rendering.");
                _owner.HandleDirect3DFailure();
            }
        }

        protected override void WndProc(ref Message m)
        {
            // Never let the overlay swallow mouse hit-testing; the list-view
            // underneath must keep its selection and context-menu behaviour.
            if (m.Msg == WmNcHitTest)
            {
                m.Result = new IntPtr(HtTransparent);
                return;
            }

            base.WndProc(ref m);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (_renderer is null || Size.Width < 1 || Size.Height < 1
                || _renderedPixelSize == Size)
            {
                return;
            }

            try
            {
                _renderer.Resize(Size.Width, Size.Height, _owner.DeviceDpi);
                _renderedPixelSize = Size;
            }
            catch (SharpGen.Runtime.SharpGenException ex)
            {
                AppLog.Warn(ex, nameof(Direct3DOverlay),
                    "The Direct3D device was lost while resizing; reverting to GDI row rendering.");
                _owner.HandleDirect3DFailure();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Direct3DPaneRenderer? renderer = _renderer;
                _renderer = null;
                renderer?.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
