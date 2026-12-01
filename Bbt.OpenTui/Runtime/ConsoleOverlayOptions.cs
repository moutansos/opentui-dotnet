namespace Bbt.OpenTui;

public enum ConsoleMode { Disabled, Overlay }
public enum ConsolePosition { Top, Right, Bottom, Left }

public sealed record ConsoleOverlayOptions
{
    public ConsolePosition Position { get; init; } = ConsolePosition.Bottom;
    /// <summary>Percentage of the height (top/bottom) or width (left/right), 10–100.</summary>
    public int SizePercent { get; init; } = 30;
    public bool StartVisible { get; init; }
    /// <summary>Attempt a final diagnostic frame on an unhandled host failure, when output is still usable.</summary>
    public bool OpenOnError { get; init; } = true;
    /// <summary>Time a delivered failure frame stays on a real terminal before restoration (0–30 seconds).</summary>
    public TimeSpan ErrorDisplayDuration { get; init; } = TimeSpan.FromSeconds(2);

    internal void Validate()
    {
        if (!Enum.IsDefined(Position)) throw new ArgumentOutOfRangeException(nameof(Position));
        ArgumentOutOfRangeException.ThrowIfLessThan(SizePercent, 10);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(SizePercent, 100);
        ArgumentOutOfRangeException.ThrowIfLessThan(ErrorDisplayDuration, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ErrorDisplayDuration, TimeSpan.FromSeconds(30));
    }
}
