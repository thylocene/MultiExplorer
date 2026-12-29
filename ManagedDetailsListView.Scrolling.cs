namespace MultiExplorer;

internal sealed partial class ManagedDetailsListView
{
    private SmoothScrollAnimation? _smoothWheel;
    private double _smoothPixelOffset;
    private bool _applyingSmoothWheel;
    private Point? _smoothContextMenuLocation;
    private Point? _smoothContextMenuHitLocation;

    bool ISmoothWheelTarget.TrySmoothWheel(int delta, bool horizontal, Func<bool> motionEnabled)
    {
        if (_navigationPresentation.IsLoadingFrame) return true;
        if (_navigationPresentation.Reveal < 1) FinishNavigationPresentation();
        if (horizontal || Control.ModifierKeys != Keys.None || !Direct3DRenderingActive
            || _groupColumn is not null || IsInlineRenameActive() || _displayEntries.Count == 0) return false;
        int height = SmoothRowHeight();
        if (height <= 0) return false;
        int page = Math.Max(1, CountPerPage);
        double maximum = Math.Max(0, _displayEntries.Count - page) * (double)height;
        double lines = SystemInformation.MouseWheelScrollLines;
        double distance = -delta / 120d * (lines < 0 ? page : lines) * height;
        double position = NativeMethods.GetScrollPos(Handle, NativeMethods.SB_VERT) * (double)height + _smoothPixelOffset;
        _smoothWheel ??= new(ApplySmoothWheel, () => !_ownedResourcesDisposed
            && IsHandleCreated && Visible && Enabled && Direct3DRenderingActive && motionEnabled());
        return _smoothWheel.Add(position, distance, maximum);
    }

    void ISmoothWheelTarget.CancelSmoothWheel()
    {
        _smoothWheel?.Stop();
        if (!_navigationPresentation.IsLoadingFrame && _navigationPresentation.Reveal < 1) FinishNavigationPresentation();
    }

    private void ApplySmoothWheel(double position)
    {
        int height = SmoothRowHeight();
        if (height <= 0) return;
        int desired = (int)Math.Floor(position / height);
        int current = NativeMethods.GetScrollPos(Handle, NativeMethods.SB_VERT);
        _applyingSmoothWheel = true;
        try
        {
            if (desired != current)
                NativeMethods.SendMessageI(Handle, NativeMethods.LVM_SCROLL, 0, (desired - current) * height);
        }
        finally { _applyingSmoothWheel = false; }
        int actual = NativeMethods.GetScrollPos(Handle, NativeMethods.SB_VERT);
        _smoothPixelOffset = Math.Clamp(position - actual * height, 0, height - 0.001);
        _direct3DOverlay?.Invalidate();
    }

    private void ResetSmoothWheel()
    {
        _smoothWheel?.Stop();
        if (_smoothPixelOffset == 0) return;
        _smoothPixelOffset = 0;
        _direct3DOverlay?.Invalidate();
    }

    private int SmoothRowHeight()
    {
        NativeMethods.RECT bounds = default;
        return IsHandleCreated && NativeMethods.SendMessageLvRect(Handle,
            NativeMethods.LVM_GETITEMRECT, 0, ref bounds) != 0
                ? Math.Max(1, bounds.Bottom - bounds.Top) : _rowHeightImageList.ImageSize.Height;
    }

    private void PrepareSmoothWheelInput(ref Message message)
    {
        if (message.Msg is 0x0204 or 0x0205 /* WM_RBUTTONDOWN / WM_RBUTTONUP */)
        {
            int x = unchecked((short)(message.LParam.ToInt64() & 0xffff));
            int y = unchecked((short)(message.LParam.ToInt64() >> 16));
            _smoothContextMenuLocation = new(x, y);
            _smoothContextMenuHitLocation = new(x, y + (int)Math.Round(_smoothPixelOffset));
        }
        if (_smoothPixelOffset == 0 && _smoothWheel?.Active != true) return;
        if (message.Msg is >= 0x0200 and <= 0x0209 && _smoothPixelOffset != 0)
        {
            // Hit testing must follow the pixels being displayed, including a
            // click that interrupts an animation between native row boundaries.
            int x = unchecked((short)(message.LParam.ToInt64() & 0xffff));
            int y = unchecked((short)(message.LParam.ToInt64() >> 16));
            int adjusted = Math.Clamp(y + (int)Math.Round(_smoothPixelOffset), short.MinValue, short.MaxValue);
            message.LParam = (nint)((adjusted << 16) | (x & 0xffff));
        }
        if (message.Msg is 0x0100 or 0x0005 or 0x02E3 or 0x0114 or 0x0115
            || message.Msg == NativeMethods.LVM_SCROLL && !_applyingSmoothWheel)
            ResetSmoothWheel();
    }
}
