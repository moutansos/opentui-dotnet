using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Runtime;

namespace Bbt.OpenTui.Testing;

public enum TestKeyboardMode { Legacy, ModifyOtherKeys, Kitty }

/// <summary>Encodes mock keyboard input for the renderer's production parser and focus dispatcher.</summary>
public sealed class TestKeyboard
{
    private static readonly IReadOnlyDictionary<string, string> NamedKeys = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["enter"] = "\r", ["linefeed"] = "\n", ["tab"] = "\t", ["backspace"] = "\x7f", ["escape"] = "\x1b", ["space"] = " ",
        ["up"] = "\x1b[A", ["down"] = "\x1b[B", ["right"] = "\x1b[C", ["left"] = "\x1b[D", ["home"] = "\x1b[H", ["end"] = "\x1b[F",
        ["insert"] = "\x1b[2~", ["delete"] = "\x1b[3~", ["pageup"] = "\x1b[5~", ["pagedown"] = "\x1b[6~",
        ["f1"] = "\x1bOP", ["f2"] = "\x1bOQ", ["f3"] = "\x1bOR", ["f4"] = "\x1bOS",
        ["f5"] = "\x1b[15~", ["f6"] = "\x1b[17~", ["f7"] = "\x1b[18~", ["f8"] = "\x1b[19~",
        ["f9"] = "\x1b[20~", ["f10"] = "\x1b[21~", ["f11"] = "\x1b[23~", ["f12"] = "\x1b[24~",
    };

    private readonly TestRenderer renderer;
    public TestKeyboardMode Mode { get; }

    internal TestKeyboard(TestRenderer renderer, TestKeyboardMode mode)
    {
        this.renderer = renderer;
        Mode = mode;
    }

    /// <summary>Reports a named key (e.g. left, enter, f1) or one Unicode scalar. Repeat and release require Kitty mode.</summary>
    public async Task PressKeyAsync(string key, KeyModifiers modifiers = KeyModifiers.None, KeyEventKind kind = KeyEventKind.Press)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        if ((uint)modifiers > 63) throw new ArgumentOutOfRangeException(nameof(modifiers));
        string name = key.ToLowerInvariant();
        if (name == "return") name = "enter";
        string? legacy = NamedKeys.GetValueOrDefault(name);
        bool isScalar = Rune.TryGetRuneAt(key, 0, out Rune scalar) && scalar.Utf16SequenceLength == key.Length;
        int? code = legacy is { Length: 1 } ? legacy[0] : isScalar ? scalar.Value : null;

        string sequence;
        if (Mode == TestKeyboardMode.Kitty)
        {
            code = EnhancedKeyDecoder.FunctionalCode(name) ?? code;
            if (code is null) throw new ArgumentException("Expected a named key or one Unicode scalar.", nameof(key));
            if (code == '\n') code = '\r'; // Kitty uses the Enter identity for linefeed.
            sequence = kind == KeyEventKind.Press
                ? FormattableString.Invariant($"\x1b[{code};{(int)modifiers + 1}u")
                : FormattableString.Invariant($"\x1b[{code};{(int)modifiers + 1}:{(int)kind + 1}u");
        }
        else
        {
            if (kind != KeyEventKind.Press) throw new ArgumentException("Repeat and release require Kitty mode.", nameof(kind));
            if (modifiers.HasFlag(KeyModifiers.Meta)) throw new ArgumentException("Meta requires Kitty mode; use Alt for xterm.", nameof(modifiers));
            if (legacy is null && !isScalar) throw new ArgumentException("Expected a named key or one Unicode scalar.", nameof(key));
            sequence = EncodeLegacy(legacy ?? key, code, modifiers);
        }

        await renderer.SendInputAsync(Encoding.UTF8.GetBytes(sequence));
        // A complete key operation also separates a lone legacy Escape from the next report.
        if (sequence == "\x1b") await renderer.AdvanceAsync(new TerminalInputOptions().EscapeTimeout);
    }

    /// <summary>Sends literal UTF-8 through terminal input. Use PasteAsync for text containing terminal control characters.</summary>
    public Task TypeTextAsync(string text) => renderer.SendInputAsync(Encoding.UTF8.GetBytes(text));

    /// <summary>Sends one bracketed paste. The payload must not contain the closing bracketed-paste delimiter.</summary>
    public Task PasteAsync(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Contains("\x1b[201~", StringComparison.Ordinal))
            throw new ArgumentException("Text contains the closing bracketed-paste delimiter.", nameof(text));
        return TypeTextAsync($"\x1b[200~{text}\x1b[201~");
    }

    private string EncodeLegacy(string wire, int? code, KeyModifiers modifiers)
    {
        if (modifiers == KeyModifiers.None) return wire;
        int parameter = (int)modifiers + 1;
        if (code is null) // A named CSI or SS3 key; use xterm's modified CSI form.
        {
            string prefix = wire[^1] == '~' ? wire[2..^1] : "1";
            return FormattableString.Invariant($"\x1b[{prefix};{parameter}{wire[^1]}");
        }

        if (Mode == TestKeyboardMode.Legacy)
        {
            if (wire == "\t" && modifiers == KeyModifiers.Shift) return "\x1b[Z";
            if (wire.Length == 1 && char.IsAsciiLetter(wire[0]))
            {
                char letter = wire[0];
                if (modifiers is KeyModifiers.Control or (KeyModifiers.Control | KeyModifiers.Alt))
                {
                    char control = (char)(char.ToUpperInvariant(letter) - '@');
                    if (control is not ('\b' or '\t' or '\n' or '\r'))
                        return modifiers.HasFlag(KeyModifiers.Alt) ? "\x1b" + control : control.ToString();

                    // These C0 bytes name other keys. Send the unshifted letter with explicit modifiers instead.
                    code = char.ToLowerInvariant(letter);
                }
                if (modifiers == KeyModifiers.Shift) return char.ToUpperInvariant(letter).ToString();
            }
            if (modifiers == KeyModifiers.Alt && wire is not ("\x1b" or "[" or "O" or "]" or "P" or "_" or "^"))
                return "\x1b" + wire;
        }

        // Preserve combinations which cannot be expressed as an unambiguous legacy character (e.g. Ctrl+Backspace).
        if (code == '\n') code = '\r';
        if (code == '\b') code = 127;
        return FormattableString.Invariant($"\x1b[27;{parameter};{code}~");
    }
}
