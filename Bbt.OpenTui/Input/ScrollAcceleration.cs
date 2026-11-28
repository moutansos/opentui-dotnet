namespace Bbt.OpenTui.Input;

/// <summary>A per-container wheel policy. Called only for wheel reports that this container can consume.
/// Return a finite nonnegative multiplier. Keyboard/programmatic scrolling, direction changes and suspension reset it.
/// A time-based policy can own an application-supplied TimeProvider; the default has no timers or live frames.</summary>
public interface IScrollAcceleration
{
    double Tick();
    void Reset();
}

/// <summary>Predictable linear scrolling, matching upstream's default. A multiplier below 1 retains fractional cells.</summary>
public sealed class LinearScrollAcceleration : IScrollAcceleration
{
    public LinearScrollAcceleration(double multiplier = 1)
    {
        if (!double.IsFinite(multiplier) || multiplier <= 0) throw new ArgumentOutOfRangeException(nameof(multiplier));
        Multiplier = multiplier;
    }

    public double Multiplier { get; }
    public double Tick() => Multiplier;
    public void Reset() { }
}

/// <summary>Opt-in macOS-style wheel acceleration. Uses a rolling three-interval average;
/// reports less than 6 ms apart do not accelerate, and a pause over 150 ms starts a new streak.</summary>
public sealed class MacOSScrollAcceleration : IScrollAcceleration
{
    private readonly TimeProvider clock;
    private readonly double amplitude, timeConstant, maximum;
    private readonly double[] intervals = new double[3];
    private int count, next;
    private long? previous;

    public MacOSScrollAcceleration(TimeProvider? timeProvider = null, double amplitude = 0.8,
        double timeConstant = 3, double maximumMultiplier = 6)
    {
        if (!double.IsFinite(amplitude) || amplitude < 0) throw new ArgumentOutOfRangeException(nameof(amplitude));
        if (!double.IsFinite(timeConstant) || timeConstant <= 0) throw new ArgumentOutOfRangeException(nameof(timeConstant));
        if (!double.IsFinite(maximumMultiplier) || maximumMultiplier < 1) throw new ArgumentOutOfRangeException(nameof(maximumMultiplier));
        (clock, this.amplitude, this.timeConstant, maximum) = (timeProvider ?? TimeProvider.System, amplitude, timeConstant, maximumMultiplier);
    }

    public double Tick()
    {
        long now = clock.GetTimestamp();
        double elapsed = previous is { } last ? clock.GetElapsedTime(last, now).TotalMilliseconds : double.PositiveInfinity;
        if (elapsed > 150 || elapsed < 0)
        {
            Reset();
            previous = now;
            return 1;
        }
        if (elapsed < 6) return 1;
        previous = now;
        intervals[next] = elapsed;
        next = (next + 1) % intervals.Length;
        count = Math.Min(count + 1, intervals.Length);
        double average = 0;
        for (int i = 0; i < count; i++) average += intervals[i];
        average /= count;
        return amplitude == 0 ? 1 : Math.Min(maximum, 1 + amplitude * (Math.Exp(100 / average / timeConstant) - 1));
    }

    public void Reset() => (previous, count, next) = (null, 0, 0);
}
