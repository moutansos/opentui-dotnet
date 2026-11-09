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
