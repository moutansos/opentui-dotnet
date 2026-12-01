namespace Bbt.OpenTui.Animation;

internal static class AnimationTiming
{
    internal static double IntervalMilliseconds(double fps)
    {
        double interval = 1000 / fps;
        if (!(interval >= 1d / TimeSpan.TicksPerMillisecond && interval <= TimeSpan.MaxValue.TotalMilliseconds))
            throw new ArgumentOutOfRangeException(nameof(fps), "The rate must have a positive interval representable as a TimeSpan.");
        return interval;
    }
}
