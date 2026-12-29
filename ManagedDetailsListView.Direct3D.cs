using System.Drawing;
using System.ComponentModel;
using System.Runtime.InteropServices;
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
    private bool _direct3DStartupDeferred;
    private bool _direct3DViewportRefreshPending;
    private int _direct3DInitGeneration;
    private int _iconCacheGeneration = 1;
    private bool _renameInProgress;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter,
        int x, int y, int width, int height, uint flags);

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

    internal void DeferDirect3DForStartup(bool deferred)
    {
        if (_direct3DStartupDeferred == deferred) return;
        _direct3DStartupDeferred = deferred;
        if (deferred)
            TearDownDirect3DOverlay();
        else
            TryStartDirect3D();
    }

    private void TryStartDirect3D()
    {
        if (!_direct3DRequested || _direct3DStartupDeferred || _direct3DOverlay is not null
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
        FinishNavigationPresentation();
        ResetSmoothWheel();
        _direct3DInitGeneration++;
        _direct3DViewportRefreshPending = false;
        Direct3DOverlay? overlay = _direct3DOverlay;
        _direct3DOverlay = null;
        overlay?.Dispose();
        if (IsHandleCreated) Invalidate(true);
    }

    private void QueueDirect3DViewportRefresh()
    {
        if (_direct3DViewportRefreshPending || !IsHandleCreated || Disposing || IsDisposed
            || _direct3DOverlay is not { SurfaceActive: true } overlay)
            return;

        _direct3DViewportRefreshPending = true;
        // Native paging can reuse existing pixels and paint during selection
        // notifications. Refresh the entire GPU surface after scrolling finishes,
        // when row positions and the selected range have both settled.
        BeginInvoke((MethodInvoker)(() =>
        {
            if (IsDisposed || Disposing || !IsHandleCreated
                || !ReferenceEquals(_direct3DOverlay, overlay))
                return;
            _direct3DViewportRefreshPending = false;
            SynchronizeDirect3DSurface();
        }));
    }

    /// <summary>
    /// Called after the list-view paints: keeps the overlay bounds in sync and
    /// queues the swap-chain repaint. The native name editor stays above the
    /// surface; only grouped views use the GDI drawing path.
    /// </summary>
    private void SynchronizeDirect3DSurface()
    {
        Direct3DOverlay? overlay = _direct3DOverlay;
        if (overlay is null || !_direct3DRequested) return;

        if (_groupColumn is not null || !IsHandleCreated)
        {
            overlay.SetSurfaceVisible(false);
            return;
        }

        Rectangle bounds = GetDirect3DSurfaceBounds();
        overlay.UpdateSurface(bounds);
        overlay.SetSurfaceVisible(true);
        IntPtr editor = NativeMethods.SendMessageI(Handle,
            NativeMethods.LVM_GETEDITCONTROL, IntPtr.Zero, IntPtr.Zero);
        if (editor != IntPtr.Zero && NativeMethods.GetWindow(Handle, 5 /* GW_CHILD */) != editor
            && !SetWindowPos(editor, IntPtr.Zero /* HWND_TOP */, 0, 0, 0, 0,
                0x0013 /* SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE */))
            AppLog.Debug(new Win32Exception(Marshal.GetLastWin32Error()),
                nameof(SynchronizeDirect3DSurface), "Could not keep the name editor above the Direct3D surface.");
        overlay.Invalidate();
    }

    /// <summary>Client rows area below the column header.</summary>
    private Rectangle GetDirect3DSurfaceBounds()
    {
        Rectangle viewport = GetRowsViewport();
        // Native scrollbars are outside the client area. Subtracting their
        // height again leaves the bottom rows uncovered by the GPU surface.
        int bottom = ClientSize.Height;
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

    /// <summary>
    /// Snapshots the visible rows into an immutable render model. Returns null
    /// when the list state does not map cleanly onto rows (column drift).
    /// </summary>
    internal Direct3DScene? BuildDirect3DScene(Rectangle surfaceBounds)
    {
        if (_navigationPresentation.IsLoadingFrame && _navigationPresentation.HeldScene is { } held) return held;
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
                    surfaceBounds, topIndex, itemCount, rowRect.Top - (float)_smoothPixelOffset, rowHeight, rows);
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
        float firstRowTop,
        float rowHeight,
        List<Direct3DRowScene> rows)
    {
        int lastRow = Math.Min(itemCount - 1, topIndex + CountPerPage + 1);
        int textInset = LogicalToDeviceUnits(6);
        int iconPadding = LogicalToDeviceUnits(IconPadding);
        int checkBoxInset = LogicalToDeviceUnits(4);
        int checkBoxSize = LogicalToDeviceUnits(LogicalCheckBoxSize);
        int focusedIndex = NativeMethods.SendMessageI(
            Handle, NativeMethods.LVM_GETNEXTITEM, new IntPtr(-1),
            new IntPtr(NativeMethods.LVNI_FOCUSED)).ToInt32();
        float originY = surfaceBounds.Top;
        // Column order and horizontal scroll position are shared by every row.
        // Query native column state once per frame instead of once per cell.
        Rectangle[] columnBounds = new Rectangle[Columns.Count];
        for (int columnIndex = 0; columnIndex < columnBounds.Length; columnIndex++)
            columnBounds[columnIndex] = GetColumnBounds(columnIndex);

        for (int index = topIndex; index <= lastRow; index++)
        {
            if (index >= _displayEntries.Count) break;
            ManagedFileItem entry = _displayEntries[index];
            // Read only the rows being drawn. Enumerating SelectedIndices
            // makes every repaint walk the entire selection after Ctrl+A.
            bool isSelected = (NativeMethods.SendMessageI(
                Handle, NativeMethods.LVM_GETITEMSTATE, (IntPtr)index,
                (IntPtr)NativeMethods.LVIS_SELECTED).ToInt64() & NativeMethods.LVIS_SELECTED) != 0;
            Color background = isSelected
                ? _hasInputFocus ? ThemeManager.ActiveSelection : ThemeManager.InactiveSelection
                : index == _hoveredItemIndex
                    ? ThemeManager.AccentHover
                    : ThemeManager.Window;
            Color foreground = !isSelected
                ? ThemeManager.FileItemText(entry.Attributes)
                : _hasInputFocus ? ThemeManager.ActiveSelectionText : ThemeManager.InactiveSelectionText;

            int contentLeft = columnBounds[0].Left;
            bool hasCheckbox = CheckBoxes;
            float checkboxX = contentLeft + checkBoxInset;
            if (hasCheckbox) contentLeft += checkBoxSize + checkBoxInset;

            int iconIndex = GetRowIconIndex(entry);
            if (iconIndex < 0 || iconIndex >= _rowHeightImageList.Images.Count)
                iconIndex = -1;

            var cells = new List<Direct3DCellScene>(Columns.Count);
            for (int columnIndex = 0; columnIndex < Columns.Count; columnIndex++)
            {
                Rectangle cellBounds = columnBounds[columnIndex];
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
                    index == _editingItemIndex && columnIndex == 0
                        ? string.Empty : entry.GetDisplayValue(_visibleColumns[columnIndex]),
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
            _renderedPixelSize = new Size(Math.Max(1, ClientSize.Width), Math.Max(1, ClientSize.Height));
            renderer.AttachSurface(
                Handle,
                _renderedPixelSize.Width,
                _renderedPixelSize.Height,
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
            Size pixelSize = ClientSize;
            if (pixelSize.Width < 1 || pixelSize.Height < 1) return;
            Direct3DScene? scene = _owner.BuildDirect3DScene(Bounds);
            if (scene is null) return;
            try
            {
                // Resize once for the frame we will actually draw. Multiple
                // native layout/column notifications can precede this paint;
                // reallocating GPU buffers for each one stalls divider input.
                if (_renderedPixelSize != pixelSize)
                {
                    _renderer.Resize(pixelSize.Width, pixelSize.Height, _owner.DeviceDpi);
                    _renderedPixelSize = pixelSize;
                }
                _renderer.Render(scene, _owner._navigationPresentation.IsLoadingFrame ? null : _owner._navigationPresentation.HeldScene,
                    _owner._navigationPresentation.Reveal);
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
            // The old frame is clipped/extended at 1:1 pixels by DXGI until
            // OnPaint catches up, so deferring buffer work cannot stretch text.
            Invalidate();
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
