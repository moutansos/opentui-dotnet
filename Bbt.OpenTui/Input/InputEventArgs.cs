using System.Text;
using System.Text.RegularExpressions;
using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Input;

/// <summary>Input cancellation flags are independent and monotonic for one delivery.</summary>
public abstract class InputEventArgs : EventArgs
{
    public bool DefaultPrevented { get; private set; }
    public bool PropagationStopped { get; private set; }
    public void PreventDefault() => DefaultPrevented = true;
    public void StopPropagation() => PropagationStopped = true;

    /// <summary>The focused node snapshotted for this keyboard or paste event, or null when nothing eligible was focused.
    /// Pointer targets are assigned by hit routing. A node focused while this event is being delivered is not the target.</summary>
    public Renderable? Target { get; internal set; }
    public Renderable? CurrentTarget { get; internal set; }
    internal abstract InputEventArgs Copy();
}

/// <summary>Bit values match the xterm/kitty modifier encoding (parameter minus one). Meta is only reported
/// by the kitty keyboard protocol. Lock keys are reported separately in <see cref="KeyEventArgs.Locks"/>.</summary>
[Flags]
public enum KeyModifiers { None = 0, Shift = 1, Alt = 2, Control = 4, Super = 8, Hyper = 16, Meta = 32 }

/// <summary>Lock state reported by the kitty keyboard protocol; not a modifier for shortcut matching.</summary>
[Flags]
public enum KeyLocks { None = 0, CapsLock = 1, NumLock = 2 }
public enum KeyEventKind { Press, Repeat, Release }

/// <summary>The wire encoding that produced an event.</summary>
public enum InputProtocol { Legacy, BracketedPaste, ModifyOtherKeys, KittyKeyboard, SgrMouse, X10Mouse, FocusReporting, SgrPixelMouse }

/// <summary>One normalized key. Text is a complete Unicode scalar when provided by legacy input;
/// key names are lower-case (enter, escape, up, pageup, f1, etc.). Legacy input has no releases;
/// repeats and releases require a negotiated kitty keyboard protocol with event types.</summary>
public sealed partial class KeyEventArgs : InputEventArgs
{
    public KeyEventArgs(string key, KeyModifiers modifiers = KeyModifiers.None, string? text = null,
        ReadOnlyMemory<byte> rawBytes = default, KeyEventKind kind = KeyEventKind.Press,
        InputProtocol protocol = InputProtocol.Legacy, KeyLocks locks = KeyLocks.None)
        : this(key, modifiers, text, rawBytes, kind, protocol, locks, null, null) { }

    public KeyEventArgs(string key, KeyModifiers modifiers, string? text, ReadOnlyMemory<byte> rawBytes,
        KeyEventKind kind, InputProtocol protocol, KeyLocks locks, int? keyCode, int? baseLayoutCode)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        Key = key;
        Modifiers = modifiers;
        Text = text;
        RawBytes = rawBytes.ToArray();
        Kind = kind;
        Protocol = protocol;
        Locks = locks;
        KeyCode = keyCode;
        BaseLayoutCode = baseLayoutCode;
        Code = TerminalCode();
    }

    public string Key { get; }
    public KeyModifiers Modifiers { get; }
    public string? Text { get; }
    public ReadOnlyMemory<byte> RawBytes { get; }
    public string RawSequence => Encoding.UTF8.GetString(RawBytes.Span);
    public KeyEventKind Kind { get; }
    public InputProtocol Protocol { get; }
    public KeyLocks Locks { get; }
    /// <summary>Numeric key identity in a Kitty report, not the shifted character or inserted text.</summary>
    public int? KeyCode { get; }
    /// <summary>Recognized terminal sequence code without modifier parameters or leading Escape, e.g. <c>[A</c>
    /// or <c>[57358u</c>. Ordinary text has no sequence code.</summary>
    public string? Code { get; }
    /// <summary>Optional Kitty base-layout Unicode scalar (e.g. the corresponding US-layout key).</summary>
    public int? BaseLayoutCode { get; }
    internal override InputEventArgs Copy() => new KeyEventArgs(Key, Modifiers, Text, RawBytes, Kind, Protocol, Locks, KeyCode, BaseLayoutCode);

    private string? TerminalCode()
    {
        ReadOnlySpan<byte> raw = RawBytes.Span;
        if (raw.Length < 3 || raw[0] != 27 || Key == "unknown") return null;
        if (Protocol == InputProtocol.KittyKeyboard)
            return raw[^1] == 'u' && KeyCode is 8 or 9 or 13 or 27 or 127 or >= 57344 and <= 57454 ? $"[{KeyCode}u" : null;
        if (Protocol != InputProtocol.Legacy) return null;
        Match match = LegacySequenceCode().Match(Encoding.ASCII.GetString(raw));
        return match.Success ? string.Concat(match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value, match.Groups[4].Value) : null;
    }

    [GeneratedRegex(@"^\x1b+(O|\[\[?)(?:(\d+)(?:;\d+)?([~^$])|(?:1;)?\d*([a-zA-Z]))$", RegexOptions.CultureInvariant)]
    private static partial Regex LegacySequenceCode();
}

/// <summary>One owned paste, never synthetic keys. Invalid UTF-8 is decoded with replacement characters.
/// IsComplete is false when EOF arrives without the closing bracketed-paste delimiter.</summary>
public sealed class PasteEventArgs : InputEventArgs
{
    public PasteEventArgs(ReadOnlyMemory<byte> bytes, bool isComplete = true)
    {
        Bytes = bytes.ToArray();
        Text = Encoding.UTF8.GetString(Bytes.Span);
        IsComplete = isComplete;
    }

    public ReadOnlyMemory<byte> Bytes { get; }
    public string Text { get; }
    public bool IsComplete { get; }
    public InputProtocol Protocol => InputProtocol.BracketedPaste;
    internal override InputEventArgs Copy() => new PasteEventArgs(Bytes, IsComplete);
}

public enum MouseEventKind { Down, Up, Move, Drag, Scroll }
public enum MouseButton { None, Left, Middle, Right, Button8 = 8, Button9, Button10, Button11 }
public enum ScrollDirection { None, Up, Down, Left, Right }
public readonly record struct MousePixelPosition(int X, int Y);

/// <summary>One terminal mouse report in zero-based terminal cells. Coordinates are reported as sent and
/// are not clamped to the current size. Drag means motion while the decoder has an unreleased button.</summary>
public sealed class MouseEventArgs : InputEventArgs
{
    public MouseEventArgs(MouseEventKind kind, int x, int y, MouseButton button = MouseButton.None,
        KeyModifiers modifiers = KeyModifiers.None, ScrollDirection scroll = ScrollDirection.None,
        ReadOnlyMemory<byte> rawBytes = default, InputProtocol protocol = InputProtocol.SgrMouse, double scrollDelta = 1)
        : this(kind, x, y, button, modifiers, scroll, rawBytes, protocol, scrollDelta, null) { }

    public MouseEventArgs(MouseEventKind kind, int x, int y, MouseButton button,
        KeyModifiers modifiers, ScrollDirection scroll, ReadOnlyMemory<byte> rawBytes,
        InputProtocol protocol, double scrollDelta, MousePixelPosition? pixels)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(x);
        ArgumentOutOfRangeException.ThrowIfNegative(y);
        if ((kind == MouseEventKind.Scroll) != (scroll != ScrollDirection.None))
            throw new ArgumentException("Scroll events require a direction; other kinds must not have one.", nameof(scroll));
        if (!double.IsFinite(scrollDelta) || scrollDelta < 0) throw new ArgumentOutOfRangeException(nameof(scrollDelta));
        if ((pixels is not null) != (protocol == InputProtocol.SgrPixelMouse) || pixels is { X: < 0 } or { Y: < 0 })
            throw new ArgumentException("Pixel reports require nonnegative pixel coordinates.", nameof(pixels));
        Kind = kind;
        X = x;
        Y = y;
        Button = button;
        Modifiers = modifiers;
        Scroll = scroll;
        ScrollDelta = kind == MouseEventKind.Scroll ? scrollDelta : 0;
        RawBytes = rawBytes.ToArray();
        Protocol = protocol;
        Pixels = pixels;
    }

    public MouseEventKind Kind { get; }
    public int X { get; }
    public int Y { get; }
    public MouseButton Button { get; }
    /// <summary>Shift, Alt and Control only; terminals reserve other modifiers.</summary>
    public KeyModifiers Modifiers { get; }
    public ScrollDirection Scroll { get; }
    /// <summary>Nonnegative wheel magnitude. Terminal reports have magnitude 1; normalized input may be fractional.
    /// Zero for reports other than scrolling.</summary>
    public double ScrollDelta { get; }
    public ReadOnlyMemory<byte> RawBytes { get; }
    public InputProtocol Protocol { get; }
    /// <summary>Original zero-based pixels for a DEC 1016 report. X/Y remain zero-based cells.</summary>
    public MousePixelPosition? Pixels { get; }
    internal override InputEventArgs Copy() => new MouseEventArgs(Kind, X, Y, Button, Modifiers, Scroll, RawBytes, Protocol, ScrollDelta, Pixels);
}

/// <summary>Terminal window focus (DEC mode 1004). This is not widget focus.</summary>
public sealed class TerminalFocusEventArgs : InputEventArgs
{
    public TerminalFocusEventArgs(bool isFocused, ReadOnlyMemory<byte> rawBytes = default)
    {
        IsFocused = isFocused;
        RawBytes = rawBytes.ToArray();
    }

    public bool IsFocused { get; }
    public ReadOnlyMemory<byte> RawBytes { get; }
    public InputProtocol Protocol => InputProtocol.FocusReporting;
    internal override InputEventArgs Copy() => new TerminalFocusEventArgs(IsFocused, RawBytes);
}

internal enum TerminalReplyKind { Capability, CursorPosition, Other, Fragment }

/// <summary>A parser-classified reply or fragment; the host decides whether to consume it.</summary>
internal sealed class TerminalReplyEventArgs(TerminalReplyKind kind, byte[] bytes) : InputEventArgs
{
    internal TerminalReplyKind Kind { get; } = kind;
    internal byte[] Bytes { get; } = bytes;
    internal override InputEventArgs Copy() => new TerminalReplyEventArgs(Kind, Bytes.ToArray());
}
