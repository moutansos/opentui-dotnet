using System.Text;
using System.Text.RegularExpressions;

namespace Bbt.OpenTui.Keymap;

internal static partial class KeySyntax
{
    private static readonly string[] NamedKeys = ("""
        up down left right clear escape esc return linefeed enter tab backspace delete insert home end pageup pagedown space
        lt gt plus minus equal comma period slash backslash semicolon quote backquote leftbracket rightbracket
        capslock numlock scrolllock printscreen pause menu apps kp0 kp1 kp2 kp3 kp4 kp5 kp6 kp7 kp8 kp9
        kpdecimal kpdivide kpmultiply kpminus kpplus kpenter kpequal kpseparator kpleft kpright kpup kpdown
        kppageup kppagedown kphome kpend kpinsert kpdelete mediaplay mediapause mediaplaypause mediareverse
        mediastop mediafastforward mediarewind medianext mediaprev mediarecord volumedown volumeup mute
        leftshift leftctrl leftalt leftsuper lefthyper leftmeta rightshift rightctrl rightalt rightsuper righthyper rightmeta
        iso_level3_shift iso_level5_shift option alt meta super hyper control ctrl shift
        """).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).OrderByDescending(name => name.Length).ToArray();

    private static readonly (string Name, KeymapModifiers Modifier)[] Modifiers =
    [
        ("ctrl", KeymapModifiers.Control), ("control", KeymapModifiers.Control), ("shift", KeymapModifiers.Shift),
        ("alt", KeymapModifiers.Alt), ("option", KeymapModifiers.Alt), ("meta", KeymapModifiers.Meta),
        ("super", KeymapModifiers.Super), ("hyper", KeymapModifiers.Hyper),
    ];

    internal readonly record struct Part(KeyStroke Stroke, string? Token = null);
    internal sealed record Parsed(Part[] Parts, string? Display = null);

    internal static Parsed[] Parse(string text, bool comma, bool emacs, string? mod)
    {
        string[] expressions = comma && text.Contains(',') ? text.Split(',', StringSplitOptions.TrimEntries) : [text];
        if (expressions.Any(part => part.Length == 0)) throw new FormatException("Comma-separated bindings cannot contain empty entries.");
        return expressions.Select(expression => ParseSequence(expression, emacs, mod)).ToArray();
    }

    private static Parsed ParseSequence(string display, bool emacs, string? mod)
    {
        string text = mod is null ? display : ModAlias().Replace(display, match => match.Groups[1].Value + mod);
        string[] words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        Part[] parts;
        if (emacs && IsEmacsChord(words))
            parts = words.Select(word => new Part(ParseChord(word))).ToArray();
        else if (text.Contains('+') && text.Any(char.IsWhiteSpace) && !text.Contains('<'))
            parts = [new(ParseChord(text))];
        else
            parts = ParseCompact(text);
        return new(parts, display);
    }

    internal static bool IsEmacsChord(string[] words) => words.Length > 1 && words.Any(word => word.IndexOf('+') > 0 && !word.EndsWith('+'));

    private static Part[] ParseCompact(string text)
    {
        List<Part> parts = [];
        for (int index = 0; index < text.Length;)
        {
            int end = text[index] == '<' ? text.IndexOf('>', index + 1) : -1;
            if (end >= 0)
            {
                parts.Add(new(default, TokenName(text[(index + 1)..end])));
                index = end + 1;
                continue;
            }

            ReadOnlySpan<char> remaining = text.AsSpan(index);
            KeymapModifiers flags = KeymapModifiers.None;
            while (ReadModifier(remaining) is { } modifier)
            {
                flags |= modifier.Modifier;
                remaining = remaining[(modifier.Name.Length + 1)..];
            }

            if (remaining.IsEmpty) throw new FormatException($"Missing key name in '{text}'.");
            int length = KeyNameLength(remaining);
            parts.Add(new(new(CanonicalName(remaining[..length].ToString()), flags)));
            index = text.Length - remaining.Length + length;
        }
        return parts.ToArray();
    }

    private static KeyStroke ParseChord(string text)
    {
        ReadOnlySpan<char> remaining = text.AsSpan().Trim();
        KeymapModifiers flags = KeymapModifiers.None;
        while (remaining.IndexOf('+') is int plus && plus > 0)
        {
            string modifierName = remaining[..plus].Trim().ToString();
            var modifier = Array.Find(Modifiers, entry => entry.Name.Equals(modifierName, StringComparison.OrdinalIgnoreCase));
            if (modifier.Modifier == KeymapModifiers.None) throw new FormatException($"Invalid modifier '{modifierName}'.");
            flags |= modifier.Modifier;
            remaining = remaining[(plus + 1)..].Trim();
        }
        if (remaining.IsEmpty || remaining.Contains('+') && remaining.Length != 1 || remaining.ContainsAny(" \t\r\n"))
            throw new FormatException($"Invalid key chord '{text}'.");
        return new(CanonicalName(remaining.ToString()), flags);
    }

    private static (string Name, KeymapModifiers Modifier)? ReadModifier(ReadOnlySpan<char> text)
    {
        foreach (var modifier in Modifiers)
            if (text.Length > modifier.Name.Length && text[modifier.Name.Length] == '+' &&
                text.StartsWith(modifier.Name, StringComparison.OrdinalIgnoreCase)) return modifier;
        return null;
    }

    private static int KeyNameLength(ReadOnlySpan<char> text)
    {
        foreach (string name in NamedKeys)
            if (text.StartsWith(name, StringComparison.OrdinalIgnoreCase)) return name.Length;
        if (text.Length >= 2 && text[0] is 'f' or 'F' && char.IsAsciiDigit(text[1]))
            return text.Length >= 3 && char.IsAsciiDigit(text[2]) ? 3 : 2;
        return Rune.DecodeFromUtf16(text, out _, out int length) == System.Buffers.OperationStatus.Done
            ? length : throw new FormatException("A binding must contain valid Unicode.");
    }

    internal static string TokenName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        string normalized = name.Trim().ToLowerInvariant();
        if (normalized.Length == 0 || normalized.Any(character => char.IsWhiteSpace(character) || character is '<' or '>'))
            throw new ArgumentException("A token must have a non-empty name without whitespace or angle brackets.", nameof(name));
        return normalized;
    }

    internal static string CanonicalName(string key) => key.ToLowerInvariant() switch
    {
        " " => "space", "return" => "enter", "esc" => "escape", "lt" => "<", "gt" => ">", "plus" => "+",
        "minus" => "-", "equal" => "=", "comma" => ",", "period" => ".", "slash" => "/", "backslash" => "\\",
        "semicolon" => ";", "quote" => "'", "backquote" => "`", "leftbracket" => "[", "rightbracket" => "]",
        string name => name,
    };

    [GeneratedRegex(@"(^|[+,\s])mod(?=\s*\+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ModAlias();
}
