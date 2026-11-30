namespace MultiExplorer;

public sealed partial class TabBar
{
    private SmoothScrollAnimation? _wheelAnimation;

    bool ISmoothWheelTarget.TrySmoothWheel(int delta, bool horizontal, Func<bool> motionEnabled)
    {
        int maximum = Math.Max(0, _totalTabWidth - _tabViewport.Width);
        if (maximum == 0) return false;
        _revealTabIndex = -1;
        _hovTab = _hovClose = -1;
        _lastTipTab = -2;
        _tabTip.Hide(this);
        _wheelAnimation ??= new(value =>
        {
            _scrollOffset = Math.Clamp((int)Math.Round(value), 0,
                Math.Max(0, _totalTabWidth - _tabViewport.Width));
            Refresh();
        }, () => !IsDisposed && IsHandleCreated && Visible && motionEnabled());
        return _wheelAnimation.Add(_scrollOffset,
            delta / 120d * LogicalToDeviceUnits(120) * (horizontal ? 1 : -1), maximum);
    }

    void ISmoothWheelTarget.CancelSmoothWheel() => _wheelAnimation?.Stop();
}
