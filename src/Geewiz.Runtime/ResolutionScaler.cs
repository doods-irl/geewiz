namespace Geewiz;

/// <summary>
/// Picks how much of a window's pixels a game is drawn at, so it keeps up with the screen: when frames take longer than the target it draws
/// fewer pixels (cost follows the pixel count, so the scale drops by the square root of how late it is), and when there is room for a while it
/// slowly draws more again, waiting longer each time a rise made it late again. Feed it each frame's time; read <see cref="Scale"/>.
/// </summary>
public sealed class ResolutionScaler(float minimum = ResolutionScaler.DefaultMinimum, float maximum = 1f, float targetSeconds = 1f / 60)
{
    /// <summary>The smallest share of the pixels a built game is drawn at.</summary>
    public const float DefaultMinimum = 0.4f;

    /// <summary>How long frames are timed before a decision.</summary>
    public const float WindowSeconds = 0.5f;

    /// <summary>Frames slower than this many targets are too slow (a little slack, so a steady 60 fps isn't "late" by rounding).</summary>
    public const float SlowFactor = 1.12f;

    /// <summary>Quick enough to try a larger picture.</summary>
    // A 6% rise costs up to 12% more pixels. A 17.5 ms frame
    // already misses 60 Hz and cannot afford to grow again.
    public const float FastFactor = 1.01f;

    public float Minimum { get; } = minimum;
    public float Maximum { get; } = maximum;

    /// <summary>Share of the window's pixels to draw, between <see cref="Minimum"/> and <see cref="Maximum"/>.</summary>
    public float Scale { get; private set; } = maximum;

    const int BaseHoldWindows = 4, MaxHoldWindows = 16;

    float _time, _frames, _longest;
    int _goodWindows, _holdWindows = BaseHoldWindows, _sinceRise = int.MaxValue;

    /// <summary>Starts again at full size (a new scene or game).</summary>
    public void Reset()
    {
        _longest = 0;
        (Scale, _time, _frames, _goodWindows, _holdWindows, _sinceRise) = (Maximum, 0, 0, 0, BaseHoldWindows, int.MaxValue);
    }

    /// <summary>One frame took <paramref name="seconds"/> (from one frame to the next, so waiting for the screen counts).</summary>
    public void Frame(float seconds)
    {
        // A pause, or loading, isn't what the picture costs.
        if (!float.IsFinite(seconds) || seconds <= 0 || seconds > 0.25f) return;
        _longest = MathF.Max(_longest, seconds);
        _time += seconds;
        _frames++;
        if (_time < WindowSeconds) return;
        var average = _time / _frames;
        // A single shader compilation or streaming stall cannot be fixed by reducing
        // resolution. Keep recurring slow frames and sustained overload in the estimate.
        if (_frames >= 8 && _longest > 2 * average) average = (_time - _longest) / (_frames - 1);
        (_time, _frames, _longest) = (0, 0, 0);
        if (_sinceRise < int.MaxValue) _sinceRise++;

        if (average > targetSeconds * SlowFactor)
        {
            // Too slow: draw fewer pixels. Cost follows the pixels drawn, which follow the scale squared.
            var factor = Math.Clamp(MathF.Sqrt(targetSeconds / average), 0.7f, 0.97f);
            Scale = Math.Clamp(Scale * factor, Minimum, Maximum);
            if (_sinceRise <= 2) _holdWindows = Math.Min(_holdWindows * 2, MaxHoldWindows); // it was the rise that made it late: wait longer before the next try
            _goodWindows = 0;
        }
        else if (average < targetSeconds * FastFactor && Scale < Maximum)
        {
            if (_sinceRise is > 2 and < int.MaxValue) _holdWindows = Math.Max(BaseHoldWindows, _holdWindows - 1); // the last rise held: trust it a little more
            if (++_goodWindows >= _holdWindows)
            {
                Scale = Math.Min(Maximum, Scale * 1.06f);
                (_goodWindows, _sinceRise) = (0, 0);
            }
        }
        else _goodWindows = 0;
    }
}
