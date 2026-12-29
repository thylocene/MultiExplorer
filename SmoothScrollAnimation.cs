using System.Diagnostics;

namespace MultiExplorer;

internal interface ISmoothWheelTarget
{
    bool TrySmoothWheel(int delta, bool horizontal, Func<bool> motionEnabled);
    void CancelSmoothWheel();
}

/// <summary>Elapsed-time motion: wheel bursts accumulate, reversals respond immediately.</summary>
internal sealed class ScrollMotion
{
    internal const double DurationMilliseconds = 120;
    private double _origin, _started;
    internal double Position { get; private set; }
    internal double Target { get; private set; }
    internal bool Active { get; private set; }

    internal bool Add(double current, double distance, double maximum, double now)
    {
        if (!double.IsFinite(current) || !double.IsFinite(distance)
            || !double.IsFinite(maximum) || maximum < 0) return false;
        if (Active) Advance(now);
        else Position = Math.Clamp(current, 0, maximum);
        Position = Math.Clamp(Position, 0, maximum);
        double basis = Active && Math.Sign(distance) == Math.Sign(Target - Position)
            ? Target : Position;
        _origin = Position;
        Target = Math.Clamp(basis + distance, 0, maximum);
        _started = now;
        Active = Math.Abs(Target - Position) > 0.001;
        return Active;
    }

    internal double Advance(double now)
    {
        if (!Active) return Position;
        double progress = Math.Clamp((now - _started) / DurationMilliseconds, 0, 1);
        Position = _origin + (Target - _origin) * (1 - Math.Pow(1 - progress, 3));
        if (progress >= 1) { Position = Target; Active = false; }
        return Position;
    }

    internal void Stop() => Active = false;
}

internal sealed class SmoothScrollAnimation(Action<double> apply, Func<bool> available) : IDisposable
{
    private readonly Action<double> _apply = apply ?? throw new ArgumentNullException(nameof(apply));
    private readonly Func<bool> _available = available ?? throw new ArgumentNullException(nameof(available));
    private readonly ScrollMotion _motion = new();
    private System.Windows.Forms.Timer? _timer;
    private bool _disposed;
    internal bool Active => _motion.Active;
    private static double Now => Stopwatch.GetTimestamp() * 1000d / Stopwatch.Frequency;

    internal bool Add(double current, double distance, double maximum)
    {
        if (_disposed || !_available()) return false;
        if (!_motion.Add(current, distance, maximum, Now)) { _timer?.Stop(); return false; }
        if (_timer is null)
        {
            _timer = new System.Windows.Forms.Timer { Interval = 15 };
            _timer.Tick += OnTick;
        }
        _timer.Start();
        return true;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_disposed || !_available()) { Stop(); return; }
        try { _apply(_motion.Advance(Now)); }
        catch (Exception error) when (error is ObjectDisposedException or InvalidOperationException
            or ArgumentOutOfRangeException)
        {
            Stop();
            Trace.WriteLine($"Scrolling stopped after the view changed: {error}");
        }
        if (!_motion.Active) _timer?.Stop();
    }

    internal void Stop() { _motion.Stop(); _timer?.Stop(); }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _motion.Stop();
        if (_timer is not null) { _timer.Stop(); _timer.Tick -= OnTick; _timer.Dispose(); }
        _timer = null;
    }
}
