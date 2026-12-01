using System.Buffers.Text;
using Bbt.OpenTui.Input;

namespace Bbt.OpenTui.Runtime;

internal static class TerminalReply
{
    internal static bool IsDa1(ReadOnlySpan<byte> raw)
    {
        if (raw.Length < 4 || !raw.StartsWith("\x1b[?"u8) || raw[^1] != 'c') return false;
        foreach (byte b in raw[3..^1])
            if (!Digit(b) && b != ';') return false;
        return true;
    }

    internal static bool Digit(byte b) => b is >= (byte)'0' and <= (byte)'9';

    internal static bool IsPixelReport(ReadOnlySpan<byte> raw) => raw.Length >= 5 && raw.StartsWith("\x1b[4;"u8) && raw[^1] == 't';

    internal static PixelResolution? ReadPixelResolution(ReadOnlySpan<byte> raw)
    {
        if (!IsPixelReport(raw)) return null;
        ReadOnlySpan<byte> dimensions = raw[4..^1];
        int separator = dimensions.IndexOf((byte)';');
        if (separator < 0 || !ReadNumber(dimensions[..separator], out int height) ||
            !ReadNumber(dimensions[(separator + 1)..], out int width) || width == 0 || height == 0) return null;
        return new(width, height);
    }

    internal static bool IsThemeNotification(ReadOnlySpan<byte> raw) => raw.SequenceEqual("\x1b[?997;1n"u8) || raw.SequenceEqual("\x1b[?997;2n"u8);

    internal static bool ReadOscColor(ReadOnlySpan<byte> raw, out int command, out int index, out Color color)
    {
        command = index = -1;
        color = default;
        if (!raw.StartsWith("\x1b]"u8) || raw.Length < 5) return false;
        if (raw[^1] == 7) raw = raw[2..^1];
        else if (raw.EndsWith("\x1b\\"u8)) raw = raw[2..^2];
        else return false;

        int separator = raw.IndexOf((byte)';');
        if (separator < 0 || !ReadNumber(raw[..separator], out command)) return false;
        raw = raw[(separator + 1)..];
        if (command == 4)
        {
            separator = raw.IndexOf((byte)';');
            if (separator < 0 || !ReadNumber(raw[..separator], out index) || index > 255) return false;
            raw = raw[(separator + 1)..];
        }
        else if (!IsSpecialColor(command)) return false;

        if (raw.Length == 7 && raw[0] == '#' && Utf8Parser.TryParse(raw[1..], out uint hex, out int consumed, 'X') && consumed == 6)
        {
            color = Color.Rgb((byte)(hex >> 16), (byte)(hex >> 8), (byte)hex);
            return true;
        }
        if (!raw.StartsWith("rgb:"u8)) return false;
        raw = raw[4..];
        int redEnd = raw.IndexOf((byte)'/');
        if (redEnd < 0 || !ReadComponent(raw[..redEnd], out byte red)) return false;
        raw = raw[(redEnd + 1)..];
        int greenEnd = raw.IndexOf((byte)'/');
        if (greenEnd < 0 || !ReadComponent(raw[..greenEnd], out byte green) ||
            !ReadComponent(raw[(greenEnd + 1)..], out byte blue)) return false;
        color = Color.Rgb(red, green, blue);
        return true;
    }

    internal static bool IsSpecialColor(int command) => command is >= 10 and <= 17 or 19;

    internal static bool IsColorReplyPrefix(ReadOnlySpan<byte> body)
    {
        int delimiter = body.IndexOf((byte)';');
        if (delimiter < 0 && body.SequenceEqual("1"u8)) return true;
        return ReadNumber(delimiter < 0 ? body : body[..delimiter], out int number) && (number == 4 || IsSpecialColor(number));
    }

    private static bool ReadNumber(ReadOnlySpan<byte> bytes, out int value)
    {
        value = 0;
        return !bytes.IsEmpty && Digit(bytes[0]) && Utf8Parser.TryParse(bytes, out value, out int consumed) && consumed == bytes.Length;
    }

    private static bool ReadComponent(ReadOnlySpan<byte> bytes, out byte component)
    {
        component = 0;
        if (bytes.Length is < 1 or > 4 || !Utf8Parser.TryParse(bytes, out ushort value, out int consumed, 'X') || consumed != bytes.Length)
            return false;
        int max = (1 << (bytes.Length * 4)) - 1;
        component = (byte)((value * 255 + max / 2) / max);
        return true;
    }

    internal static bool BeginsReply(byte introducer, byte b) => introducer switch
    {
        (byte)'[' => b == '?' || Digit(b),
        (byte)']' => Digit(b),
        (byte)'P' => b == '>' || Digit(b),
        (byte)'_' => b == 'G',
        _ => false,
    };

    // A deferred startup prefix may continue only as a reply, not consume a later ordinary key
    // as an arbitrary CSI final or as the first character of a control-string body.
    internal static bool ContinuesStartupReply(ReadOnlySpan<byte> raw, byte next, bool cursorExpected)
    {
        ReadOnlySpan<byte> body = raw[2..];
        if (body.IsEmpty) return BeginsReply(raw[1], next);
        switch (raw[1])
        {
            case (byte)'[':
                if (body[0] == '?')
                {
                    ReadOnlySpan<byte> parameters = body[^1] == '$' ? body[1..^1] : body[1..];
                    foreach (byte b in parameters)
                        if (!Digit(b) && b != ';') return false;
                    if (body[^1] == '$') return next == 'y';
                    if (Digit(next) || next == ';') return true;
                    if (next == '$') return Digit(body[^1]) && body.Contains((byte)';');
                    return next switch
                    {
                        (byte)'c' => Digit(body[^1]) || body.Contains((byte)';'),
                        (byte)'n' or (byte)'u' => Digit(body[^1]),
                        _ => false,
                    };
                }
                if (!Digit(body[0])) return false;
                int fields = 1;
                foreach (byte b in body)
                {
                    if (b == ';') fields++;
                    else if (!Digit(b)) return false;
                }
                bool pixelSize = fields > 1 && body.StartsWith("4;"u8);
                if (fields > (pixelSize ? 3 : 2)) return false;
                return Digit(next) || (next == ';' && Digit(body[^1]) && (fields == 1 || (fields == 2 && pixelSize))) ||
                    (Digit(body[^1]) && ((next == 'R' && cursorExpected && fields == 2) || (next == 't' && pixelSize && fields == 3)));

            case (byte)']':
                int delimiter = body.IndexOf((byte)';');
                if (delimiter == 0) return false;
                foreach (byte digit in delimiter < 0 ? body : body[..delimiter])
                    if (!Digit(digit)) return false;
                return delimiter > 0 || Digit(next) || next == ';';

            case (byte)'P':
                if (body[0] == '>') return body.Length == 1 ? next == '|' : body[1] == '|';
                if (!Digit(body[0])) return false;
                if (body.Length == 1) return next is (byte)'+' or (byte)'$';
                if (body[1] is not ((byte)'+' or (byte)'$')) return false;
                return body.Length == 2 ? next == 'r' : body[2] == 'r';

            case (byte)'_':
                if (body[0] != 'G') return false;
                if (body.Length == 1) return char.IsAsciiLetter((char)next);
                if (!char.IsAsciiLetter((char)body[1])) return false;
                return body.Length == 2 ? next == '=' : body[2] == '=';

            default: return false;
        }
    }

    internal static TerminalReplyKind Classify(ReadOnlySpan<byte> raw)
    {
        if (raw.StartsWith("\x1b[?"u8) && raw.Length >= 4 &&
            (raw[^1] is (byte)'u' or (byte)'c' || (raw[^1] == 'y' && raw[^2] == '$')) ||
            raw.StartsWith("\x1bP>|"u8) || raw.StartsWith("\x1bP0+r"u8) || raw.StartsWith("\x1bP1+r"u8) ||
            raw.StartsWith("\x1b_G"u8) || raw.StartsWith("\x1b]99;"u8) || raw.StartsWith("\x1b]1337;Capabilities="u8) ||
            raw.StartsWith("\x1b]7501;"u8)) return TerminalReplyKind.Capability;
        return TerminalReplyKind.Other;
    }
}
