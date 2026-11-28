namespace Bbt.OpenTui.Input;

/// <summary>Kitty keyboard progressive-enhancement flags. Applied only after the terminal reports support.</summary>
[Flags]
public enum KittyKeyboardFlags : byte
{
    None = 0,
    /// <summary>Unambiguous Escape, Alt and Ctrl combinations.</summary>
    Disambiguate = 1,
    /// <summary>Report repeat and release events.</summary>
    EventTypes = 2,
    /// <summary>Report shifted and base-layout key codes.</summary>
    AlternateKeys = 4,
    /// <summary>Report every key, including text keys, as an escape code.</summary>
    AllKeysAsEscapeCodes = 8,
    /// <summary>Report the text produced by a key (requires AllKeysAsEscapeCodes).</summary>
    AssociatedText = 16,
}

public enum TerminalInputParserMode
{
    Managed,
    /// <summary>Experimental checked Session parser.</summary>
    Native,
    /// <summary>Deliver Managed events and compare them with the checked Session parser.</summary>
    Shadow,
}

/// <summary>An ordered observation from Shadow mode; null denotes an unmatched event on that side.</summary>
public sealed record InputParserDifference(string? Managed, string? Native);

/// <summary>A bounded snapshot of observations and the number evicted since the last drain.</summary>
public sealed record InputParserDifferences(IReadOnlyList<InputParserDifference> Differences, long Dropped);

/// <summary>Dimensions of one terminal cell in pixels, supplied by the input source.</summary>
public readonly record struct MousePixelCellSize(int Width, int Height);

/// <summary>Limits and protocol requests for the single host input decoder. Overflow faults the run rather than truncating text.</summary>
public sealed record TerminalInputOptions
{
    public TerminalInputParserMode ParserMode { get; init; } = TerminalInputParserMode.Managed;

    /// <summary>Managed Escape inactivity interval. The pinned native parser uses its own 20 ms deadline.</summary>
    public TimeSpan EscapeTimeout { get; init; } = TimeSpan.FromMilliseconds(25);
    public int MaxSequenceBytes { get; init; } = 256;
    public int MaxPasteBytes { get; init; } = 1024 * 1024;

    /// <summary>Request mouse reporting at startup (SGR encoding with button/drag tracking). Defaults to true.</summary>
    public bool UseMouse { get; init; } = true;

    /// <summary>Also report motion without a pressed button. Defaults to true.</summary>
    public bool MouseMovement { get; init; } = true;

    /// <summary>Set only for a source already sending DEC 1016 SGR pixels. These are the dimensions of
    /// one cell in pixels; X10 stays cell-based. This does not request or detect DEC 1016.</summary>
    public MousePixelCellSize? SgrPixelCellSize { get; init; }

    /// <summary>Kitty keyboard flags pushed when the terminal reports support. None keeps xterm modifyOtherKeys.
    /// Defaults to Disambiguate | AlternateKeys; add EventTypes for repeat/release events.</summary>
    public KittyKeyboardFlags KittyKeyboard { get; init; } = KittyKeyboardFlags.Disambiguate | KittyKeyboardFlags.AlternateKeys;

    /// <summary>Backstop after setup delivery if DA1 never answers. Zero disables startup expectations.</summary>
    public TimeSpan CapabilityTimeout { get; init; } = TimeSpan.FromSeconds(5);

    internal void Validate()
    {
        if (!Enum.IsDefined(ParserMode)) throw new ArgumentOutOfRangeException(nameof(ParserMode));
        if (SgrPixelCellSize is { } size && (size.Width < 1 || size.Height < 1))
            throw new ArgumentOutOfRangeException(nameof(SgrPixelCellSize));
        ArgumentOutOfRangeException.ThrowIfLessThan(EscapeTimeout, TimeSpan.FromMilliseconds(1));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(EscapeTimeout, TimeSpan.FromSeconds(10));
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxSequenceBytes, 8);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxPasteBytes, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan((byte)KittyKeyboard, (byte)31, nameof(KittyKeyboard));
        ArgumentOutOfRangeException.ThrowIfLessThan(CapabilityTimeout, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(CapabilityTimeout, TimeSpan.FromMinutes(1));
    }
}
