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

/// <summary>Limits and protocol requests for the single host input decoder. Overflow faults the run rather than truncating text.</summary>
public sealed record TerminalInputOptions
{
    /// <summary>Inactivity interval before a pending Escape/escape sequence is resolved.</summary>
    public TimeSpan EscapeTimeout { get; init; } = TimeSpan.FromMilliseconds(25);
    public int MaxSequenceBytes { get; init; } = 256;
    public int MaxPasteBytes { get; init; } = 1024 * 1024;

    /// <summary>Request mouse reporting at startup (SGR encoding with button/drag tracking). Defaults to true.</summary>
    public bool UseMouse { get; init; } = true;

    /// <summary>Also report motion without a pressed button. Defaults to true.</summary>
    public bool MouseMovement { get; init; } = true;

    /// <summary>Kitty keyboard flags pushed when the terminal reports support. None keeps xterm modifyOtherKeys.
    /// Defaults to Disambiguate | AlternateKeys; add EventTypes for repeat/release events.</summary>
    public KittyKeyboardFlags KittyKeyboard { get; init; } = KittyKeyboardFlags.Disambiguate | KittyKeyboardFlags.AlternateKeys;

    /// <summary>How long startup cursor-position replies are expected before CSI 1;n R is treated as a key again.</summary>
    public TimeSpan CapabilityTimeout { get; init; } = TimeSpan.FromSeconds(5);

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(EscapeTimeout, TimeSpan.FromMilliseconds(1));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(EscapeTimeout, TimeSpan.FromSeconds(10));
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxSequenceBytes, 8);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxPasteBytes, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan((byte)KittyKeyboard, (byte)31, nameof(KittyKeyboard));
        ArgumentOutOfRangeException.ThrowIfLessThan(CapabilityTimeout, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(CapabilityTimeout, TimeSpan.FromMinutes(1));
    }
}
