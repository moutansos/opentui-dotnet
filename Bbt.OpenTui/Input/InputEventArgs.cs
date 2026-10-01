using System.Text;
using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Input;

/// <summary>Input cancellation flags are independent and monotonic for one delivery.</summary>
public abstract class InputEventArgs : EventArgs
{
    public bool DefaultPrevented { get; private set; }
    public bool PropagationStopped { get; private set; }
    public void PreventDefault() => DefaultPrevented = true;
    public void StopPropagation() => PropagationStopped = true;

    // Focus routing is added by the focus contract; host-only delivery has no target.
    public Renderable? Target { get; internal set; }
    public Renderable? CurrentTarget { get; internal set; }
    internal abstract InputEventArgs Copy();
}

[Flags]
public enum KeyModifiers { None = 0, Shift = 1, Alt = 2, Control = 4, Super = 8, Hyper = 16 }
public enum KeyEventKind { Press, Repeat, Release }
public enum InputProtocol { Legacy, BracketedPaste }

/// <summary>One normalized key. Text is a complete Unicode scalar when provided by legacy input;
/// key names are lower-case (enter, escape, up, pageup, f1, etc.). Legacy input has no releases.</summary>
public sealed class KeyEventArgs : InputEventArgs
{
    public KeyEventArgs(string key, KeyModifiers modifiers = KeyModifiers.None, string? text = null,
        ReadOnlyMemory<byte> rawBytes = default, KeyEventKind kind = KeyEventKind.Press,
        InputProtocol protocol = InputProtocol.Legacy)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        Key = key;
        Modifiers = modifiers;
        Text = text;
        RawBytes = rawBytes.ToArray();
        Kind = kind;
        Protocol = protocol;
    }

    public string Key { get; }
    public KeyModifiers Modifiers { get; }
    public string? Text { get; }
    public ReadOnlyMemory<byte> RawBytes { get; }
    public string RawSequence => Encoding.UTF8.GetString(RawBytes.Span);
    public KeyEventKind Kind { get; }
    public InputProtocol Protocol { get; }
    internal override InputEventArgs Copy() => new KeyEventArgs(Key, Modifiers, Text, RawBytes, Kind, Protocol);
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
