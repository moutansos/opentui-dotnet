using System.Text;
using Bbt.OpenTui.Input;

namespace Bbt.OpenTui.Runtime;

/// <summary>Kitty keyboard (CSI … u, with event types) and xterm modifyOtherKeys (CSI 27;m;c ~) decoding.</summary>
internal static class EnhancedKeyDecoder
{
    private static readonly Dictionary<int, string> Functional = BuildFunctional();
    private const int FirstFunctional = 57344;
    private static readonly Dictionary<string, string> KeypadText = new()
    {
        ["kp0"] = "0", ["kp1"] = "1", ["kp2"] = "2", ["kp3"] = "3", ["kp4"] = "4", ["kp5"] = "5", ["kp6"] = "6", ["kp7"] = "7",
        ["kp8"] = "8", ["kp9"] = "9", ["kpdecimal"] = ".", ["kpdivide"] = "/", ["kpmultiply"] = "*", ["kpminus"] = "-",
        ["kpplus"] = "+", ["kpequal"] = "=", ["kpseparator"] = ",",
    };

    private static Dictionary<int, string> BuildFunctional()
    {
        Dictionary<int, string> keys = new() { [27] = "escape", [13] = "enter", [9] = "tab", [127] = "backspace", [8] = "backspace" };
        string[] names =
        [
            "escape", "enter", "tab", "backspace", "insert", "delete", "left", "right", "up", "down", "pageup", "pagedown",
            "home", "end", "capslock", "scrolllock", "numlock", "printscreen", "pause", "menu",
        ];
        for (int i = 0; i < names.Length; i++) keys[57344 + i] = names[i];
        for (int i = 1; i <= 35; i++) keys[57363 + i] = $"f{i}";
        string[] keypad =
        [
            "kp0", "kp1", "kp2", "kp3", "kp4", "kp5", "kp6", "kp7", "kp8", "kp9", "kpdecimal", "kpdivide", "kpmultiply",
            "kpminus", "kpplus", "kpenter", "kpequal", "kpseparator", "kpleft", "kpright", "kpup", "kpdown", "kppageup",
            "kppagedown", "kphome", "kpend", "kpinsert", "kpdelete", "clear", "mediaplay", "mediapause", "mediaplaypause",
            "mediareverse", "mediastop", "mediafastforward", "mediarewind", "medianext", "mediaprev", "mediarecord",
            "volumedown", "volumeup", "mute", "leftshift", "leftctrl", "leftalt", "leftsuper", "lefthyper", "leftmeta",
            "rightshift", "rightctrl", "rightalt", "rightsuper", "righthyper", "rightmeta", "iso_level3_shift", "iso_level5_shift",
        ];
        for (int i = 0; i < keypad.Length; i++) keys[57399 + i] = keypad[i];
        return keys;
    }

    internal static string? FunctionalName(int code) => Functional.GetValueOrDefault(code);

    // Canonical identities for Kitty event-type forms without a numeric key in the first field.
    internal static int? FunctionalCode(string name)
    {
        foreach ((int code, string key) in Functional)
            if (key == name && code is not (8 or >= FirstFunctional and < FirstFunctional + 4)) return code;
        return null;
    }

    /// <summary>Returns null when the sequence is not an enhanced key encoding (legacy decoding applies).</summary>
    internal static KeyEventArgs? Kitty(ReadOnlySpan<byte> raw)
    {
        string sequence = Encoding.ASCII.GetString(raw);
        char final = sequence[^1];
        string body = sequence[2..^1];
        if (sequence[1] != '[' || body.Length == 0 || !char.IsAsciiDigit(body[0])) return null;
        string[] fields = body.Split(';');
        if (final != 'u')
        {
            // CSI number ; modifiers : event (~ or A–Z). Without an event type it is an ordinary xterm sequence.
            if (fields.Length != 2 || !fields[1].Contains(':')) return null;
            string[] modifierField = fields[1].Split(':');
            if (modifierField.Length != 2 || !Modifiers(modifierField[0], out KeyModifiers modifiers, out KeyLocks locks) || !Kind(modifierField[1], out KeyEventKind kind))
                return Unknown(raw);
            KeyEventArgs? legacy = LegacyKeyDecoder.Decode(Encoding.ASCII.GetBytes($"\x1b[{fields[0]};{(int)modifiers + 1}{final}"), maxModifier: 64);
            if (legacy is null || legacy.Key == "unknown") return Unknown(raw);
            return new(legacy.Key, legacy.Modifiers, kind == KeyEventKind.Release ? null : legacy.Text, raw.ToArray(), kind,
                InputProtocol.KittyKeyboard, locks, FunctionalCode(legacy.Key), null);
        }

        if (fields.Length > 3) return Unknown(raw);
        string[] codes = fields[0].Split(':');
        if (codes.Length > 3 || !CodePoint(codes[0], allowZero: true, out int code)) return Unknown(raw);
        int shifted = 0;
        if (codes.Length > 1 && codes[1].Length > 0 && !CodePoint(codes[1], allowZero: false, out shifted)) return Unknown(raw);
        // A base-layout scalar is optional metadata, not part of the primary key identity.
        int? baseLayout = codes.Length > 2 && CodePoint(codes[2], allowZero: false, out int alternate) && Rune.IsValid(alternate)
            ? alternate : null;
        KeyModifiers mods = KeyModifiers.None;
        KeyLocks keyLocks = KeyLocks.None;
        KeyEventKind eventKind = KeyEventKind.Press;
        if (fields.Length > 1 && fields[1].Length > 0)
        {
            string[] modifierField = fields[1].Split(':');
            if (modifierField.Length > 2 || !Modifiers(modifierField[0], out mods, out keyLocks) ||
                (modifierField.Length == 2 && !Kind(modifierField[1], out eventKind)))
                return Unknown(raw);
        }
        string? text = null;
        if (fields.Length > 2 && fields[2].Length > 0)
        {
            StringBuilder builder = new();
            foreach (string value in fields[2].Split(':'))
            {
                if (!CodePoint(value, allowZero: false, out int scalar) || !Rune.IsValid(scalar)) return Unknown(raw);
                builder.Append(char.ConvertFromUtf32(scalar));
            }
            text = builder.ToString();
        }
        return Build(code, shifted, mods, keyLocks, eventKind, text, raw.ToArray(), InputProtocol.KittyKeyboard, baseLayout);
    }

    /// <summary>CSI 27 ; modifiers ; code ~ and the formatOtherKeys=1 form CSI code ; modifiers u. Presses only.</summary>
    internal static KeyEventArgs? ModifyOtherKeys(ReadOnlySpan<byte> raw)
    {
        string sequence = Encoding.ASCII.GetString(raw);
        string[] fields = sequence[2..^1].Split(';');
        string codeField, modifierField;
        if (sequence[^1] == '~' && fields.Length == 3 && fields[0] == "27") (modifierField, codeField) = (fields[1], fields[2]);
        else if (sequence[^1] == 'u' && fields.Length == 2) (codeField, modifierField) = (fields[0], fields[1]);
        else return null;
        if (!CodePoint(codeField, allowZero: false, out int code) || !Modifiers(modifierField, out KeyModifiers modifiers, out _) || (int)modifiers > 31)
            return Unknown(raw);
        return Build(code, 0, modifiers, KeyLocks.None, KeyEventKind.Press, null, raw.ToArray(), InputProtocol.ModifyOtherKeys);
    }

    private static KeyEventArgs Build(int code, int shifted, KeyModifiers modifiers, KeyLocks locks, KeyEventKind kind,
        string? text, byte[] raw, InputProtocol protocol, int? baseLayout = null)
    {
        string key;
        bool printable = false;
        if (Functional.TryGetValue(code, out string? name))
        {
            key = name;
            text ??= KeypadText.GetValueOrDefault(name);
        }
        else if (code == 0)
        {
            if (string.IsNullOrEmpty(text)) return new("unknown", modifiers, null, raw, kind, protocol, locks);
            key = text;
        }
        else if (code < 32 || code is >= 0x7f and < 0xa0 || !Rune.IsValid(code)) return new("unknown", modifiers, null, raw, kind, protocol, locks);
        else
        {
            printable = true;
            key = code == 32 ? "space" : char.ConvertFromUtf32(code);
            if (code is >= 'A' and <= 'Z') { key = key.ToLowerInvariant(); modifiers |= KeyModifiers.Shift; }
        }
        if (printable && text is null) text = SynthesizePrintableText(code, shifted, modifiers, locks);
        return new(key, modifiers, kind == KeyEventKind.Release ? null : text, raw, kind, protocol, locks,
            protocol == InputProtocol.KittyKeyboard ? code : null, printable ? baseLayout : null);
    }

    internal static string? SynthesizePrintableText(int code, int shifted, KeyModifiers modifiers, KeyLocks locks)
    {
        if ((modifiers & (KeyModifiers.Control | KeyModifiers.Super | KeyModifiers.Hyper)) != 0) return null;
        bool shift = modifiers.HasFlag(KeyModifiers.Shift);
        if (shift && shifted != 0 && Rune.IsValid(shifted)) return char.ConvertFromUtf32(shifted);
        string text = char.ConvertFromUtf32(code);
        return shift != locks.HasFlag(KeyLocks.CapsLock) ? text.ToUpperInvariant() : text;
    }

    private static KeyEventArgs Unknown(ReadOnlySpan<byte> raw) => new("unknown", rawBytes: raw.ToArray());

    private static bool CodePoint(string value, bool allowZero, out int code)
    {
        code = 0;
        return value.Length is > 0 and <= 7 && value.All(char.IsAsciiDigit) && int.TryParse(value, out code) &&
            code <= 0x10ffff && (allowZero || code > 0);
    }

    private static bool Modifiers(string value, out KeyModifiers modifiers, out KeyLocks locks)
    {
        modifiers = KeyModifiers.None;
        locks = KeyLocks.None;
        if (value.Length == 0) return true;
        if (value.Length > 3 || !value.All(char.IsAsciiDigit) || !int.TryParse(value, out int mask) || mask is < 1 or > 256) return false;
        modifiers = (KeyModifiers)((mask - 1) & 63);
        locks = (KeyLocks)((mask - 1) >> 6);
        return true;
    }

    private static bool Kind(string value, out KeyEventKind kind)
    {
        kind = value switch { "" or "1" => KeyEventKind.Press, "2" => KeyEventKind.Repeat, "3" => KeyEventKind.Release, _ => (KeyEventKind)(-1) };
        return kind >= 0;
    }
}
