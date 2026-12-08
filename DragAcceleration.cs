using System.Diagnostics;

namespace TouchMyPad;

internal struct DragAcceleration
{
    private const double SlowSpeedMmPerSecond = 35;
    private const double FastSpeedMmPerSecond = 180;
    private const double MaximumBoost = 1.25;
    private const double SmoothingMs = 28;
    private const double MinimumVelocityWindowMs = 15;
    private const double ResetGapMs = 100;

    private PointF _previous;
    private long? _previousAt;
    private double _weightedDistance;
    private double _weightedTime;
    private double _gain;

    internal void Reset(PointF position, long timestamp)
    {
        _previous = position;
        _previousAt = timestamp;
        _weightedDistance = _weightedTime = 0;
        _gain = 1;
    }

    internal double GetGain(PointF position, long timestamp)
    {
        var elapsed = _previousAt is { } previousAt
            ? Stopwatch.GetElapsedTime(previousAt, timestamp).TotalMilliseconds
            : double.PositiveInfinity;
        if (elapsed >= ResetGapMs)
        {
            Reset(position, timestamp);
            return _gain;
        }

        // Batched HID frames can have almost identical arrival times. Measure across the next interval.
        if (elapsed < 1)
            return _gain;

        var decay = Math.Exp(-elapsed / SmoothingMs);
        _weightedDistance = _weightedDistance * decay + double.Hypot(position.X - _previous.X, position.Y - _previous.Y);
        _weightedTime = _weightedTime * decay + elapsed;
        _previous = position;
        _previousAt = timestamp;

        var speed = _weightedDistance * 1000 / Math.Max(MinimumVelocityWindowMs, _weightedTime);
        var fraction = Math.Clamp((speed - SlowSpeedMmPerSecond) / (FastSpeedMmPerSecond - SlowSpeedMmPerSecond), 0, 1);
        _gain = 1 + MaximumBoost * fraction * fraction * (3 - 2 * fraction);
        return _gain;
    }
}
