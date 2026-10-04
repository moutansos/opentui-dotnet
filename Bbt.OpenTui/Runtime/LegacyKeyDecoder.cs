using System.Text;
using Bbt.OpenTui.Input;

namespace Bbt.OpenTui.Runtime;

internal static class LegacyKeyDecoder
{
    internal static KeyEventArgs Character(Rune rune, byte[] raw, KeyModifiers modifiers = KeyModifiers.None)
    {
        int value = rune.Value;
        string? text = null;
        string key;
        switch (value)
        {
            case 13: key = "enter"; break;
            case 10: key = "linefeed"; break;
            case 9: key = "tab"; break;
            case 8 or 127: key = "backspace"; break;
            case 27: key = "escape"; break;
            case 0: key = "space"; modifiers |= KeyModifiers.Control; break;
            case >= 1 and <= 26: key = ((char)('a' + value - 1)).ToString(); modifiers |= KeyModifiers.Control; break;
            case >= 28 and <= 31: key = ((char)(value + 64)).ToString(); modifiers |= KeyModifiers.Control; break;
            default:
                text = rune.ToString();
                key = value == 32 ? "space" : text;
                if (value is >= 'A' and <= 'Z') { key = key.ToLowerInvariant(); modifiers |= KeyModifiers.Shift; }
                break;
        }
        return new(key, modifiers, text, raw);
    }

    internal static KeyEventArgs? Decode(ReadOnlySpan<byte> raw, int maxModifier = 32)
    {
        string sequence = Encoding.ASCII.GetString(raw);
        char final = sequence[^1];
        string body = sequence[2..^1];
        bool ss3 = sequence[1] == 'O';
        // Responses, focus and mouse reports are consumed, never simulated text keys.
        if (!ss3 && (body.StartsWith('?') || body.StartsWith('>') || body.StartsWith('<') ||
            (final == 'c' && body != "") || final is 't' or 'y' or 'u' || (final == 'R' && body != "" && !body.StartsWith("1;")) ||
            (body == "" && final is 'I' or 'O') || (final == '~' && body == "201"))) return null;

        string[] parameters = body.Split(';');
        KeyModifiers modifiers = KeyModifiers.None;
        if (parameters.Length > 1)
        {
            if (parameters.Length != 2 || !int.TryParse(parameters[1], out int modifier) || modifier < 1 || modifier > maxModifier)
                return new("unknown", rawBytes: raw.ToArray());
            modifiers = (KeyModifiers)(modifier - 1);
        }
        string first = parameters[0];
        string? key = null, text = null;
        if (body == "[" && final is >= 'A' and <= 'E') key = $"f{final - 'A' + 1}";
        else if (final is '~' or '$' or '^')
        {
            key = first switch
            {
                "1" or "7" => "home", "2" => "insert", "3" => "delete", "4" or "8" => "end",
                "5" or "[5" => "pageup", "6" or "[6" => "pagedown", "11" => "f1", "12" => "f2", "13" => "f3", "14" => "f4",
                "15" => "f5", "17" => "f6", "18" => "f7", "19" => "f8", "20" => "f9", "21" => "f10", "23" => "f11", "24" => "f12", "29" => "menu", "57427" => "clear", _ => null
            };
            if (final == '$') modifiers |= KeyModifiers.Shift;
            if (final == '^') modifiers |= KeyModifiers.Control;
        }
        else if (first is "" or "1")
        {
            key = char.ToUpperInvariant(final) switch
            {
                'A' => "up", 'B' => "down", 'C' => "right", 'D' => "left", 'E' => "clear", 'F' => "end", 'H' => "home",
                'P' => "f1", 'Q' => "f2", 'R' => "f3", 'S' => "f4", 'Z' => "tab", _ => null
            };
            if (final == 'Z') modifiers |= KeyModifiers.Shift;
            if (final is >= 'a' and <= 'e') modifiers |= ss3 ? KeyModifiers.Control : KeyModifiers.Shift;
            if (ss3 && body == "")
            {
                text = final switch
                {
                    >= 'p' and <= 'y' => ((char)('0' + final - 'p')).ToString(),
                    'j' => "*", 'k' => "+", 'l' => ",", 'm' => "-", 'n' => ".", 'o' => "/", 'X' => "=", _ => null
                };
                if (text is not null) key = text;
                if (final == 'M') key = "enter";
            }
        }
        return new(key ?? "unknown", modifiers, text, raw.ToArray());
    }
}
