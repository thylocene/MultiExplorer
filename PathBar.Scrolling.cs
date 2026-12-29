namespace MultiExplorer;

public sealed partial class PathBar
{
    private SmoothScrollAnimation? _wheelAnimation;
    private bool _applyingWheelAnimation;

    bool ISmoothWheelTarget.TrySmoothWheel(int delta, bool horizontal, Func<bool> motionEnabled)
    {
        if (_editing || _breadcrumbViewport.Width <= 0) return false;
        if (_revealCurrentFolder && IsHandleCreated) Refresh();
        int maximum = Math.Max(0, _totalBreadcrumbWidth - _breadcrumbViewport.Width);
        if (maximum == 0) return false;
        _revealCurrentFolder = false;
        _wheelAnimation ??= new(value =>
        {
            _applyingWheelAnimation = true;
            try { ScrollBreadcrumbs((int)Math.Round(value) - _scrollOffset); }
            finally { _applyingWheelAnimation = false; }
        }, () => !IsDisposed && IsHandleCreated && Visible && !_editing && motionEnabled());
        return _wheelAnimation.Add(_scrollOffset,
            delta / 120d * LogicalToDeviceUnits(96) * (horizontal ? 1 : -1), maximum);
    }

    void ISmoothWheelTarget.CancelSmoothWheel() => _wheelAnimation?.Stop();
}
