namespace Bbt.OpenTui.Animation;

public sealed record TimelineOptions
{
    /// <summary>The timeline cutoff, independent of the duration of its items.</summary>
    public TimeSpan Duration { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>Requested update rate. Rates at or above the host target update every paced frame.</summary>
    public double FrameRate { get; init; } = 60;
    public bool Loop { get; init; }
    public Action? OnComplete { get; init; }
    public Action? OnPause { get; init; }
}

public sealed record AnimationOptions
{
    public required TimeSpan Duration { get; init; }
    public Easing Easing { get; init; }
    /// <summary>Total number of cycles, including the first. Null repeats until the timeline cutoff.</summary>
    public int? Iterations { get; init; } = 1;
    public TimeSpan LoopDelay { get; init; }
    /// <summary>Reverse the assignment on alternating cycles.</summary>
    public bool Alternate { get; init; }
    public Action? OnStart { get; init; }
    public Action<AnimationProgress>? OnUpdate { get; init; }
    public Action? OnLoop { get; init; }
    public Action? OnComplete { get; init; }
}

/// <summary>Current timeline time, elapsed time evaluated, and eased forward progress before alternate reverses it.</summary>
public readonly record struct AnimationProgress(TimeSpan CurrentTime, TimeSpan Elapsed, double Progress);
