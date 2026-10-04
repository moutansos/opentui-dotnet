namespace Bbt.OpenTui.Input;

/// <summary>Limits for the single host input decoder. Overflow faults the run rather than truncating text.</summary>
public sealed record TerminalInputOptions
{
    /// <summary>Inactivity interval before a pending Escape/escape sequence is resolved.</summary>
    public TimeSpan EscapeTimeout { get; init; } = TimeSpan.FromMilliseconds(25);
    public int MaxSequenceBytes { get; init; } = 256;
    public int MaxPasteBytes { get; init; } = 1024 * 1024;

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(EscapeTimeout, TimeSpan.FromMilliseconds(1));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(EscapeTimeout, TimeSpan.FromSeconds(10));
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxSequenceBytes, 8);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxPasteBytes, 1);
    }
}
