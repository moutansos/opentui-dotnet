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
        if (body.IsEmpty) return true;
        int delimiter = body.IndexOf((byte)';');
        if (delimiter < 0 && body[^1] == 27) body = body[..^1];
        if (delimiter < 0 && body.SequenceEqual("1"u8)) return true;
        return ReadNumber(delimiter < 0 ? body : body[..delimiter], out int number) && (number == 4 || IsSpecialColor(number));
    }

    internal static bool IsPixelReplyPrefix(ReadOnlySpan<byte> body) =>
        body.IsEmpty || body.SequenceEqual("4"u8) || body.StartsWith("4;"u8) && DigitsAndSeparators(body);

    internal static bool IsKittyImageReplyPrefix(ReadOnlySpan<byte> apcBody) => apcBody.IsEmpty || apcBody[0] == 'G';

    // ESC remains part of ST or begins a new escape sequence. Other C0 bytes
    // and DEL are not graphics reply payload and should reach the key decoder.
    internal static bool InterruptsKittyImageReply(byte value) => value is < 0x20 and not 0x1b or 0x7f;

    // The pin's sentinel recognizes APC G<letter>= as a reply after an already delivered Escape.
    internal static bool HasRecoveredKittyImageHeader(ReadOnlySpan<byte> wire) =>
        wire.Length >= 4 && wire.StartsWith("_G"u8) && char.IsAsciiLetter((char)wire[2]) && wire[3] == '=';

    internal static bool IsNumericOscCommand(ReadOnlySpan<byte> command)
    {
        if (command.IsEmpty) return false;
        foreach (byte b in command)
            if (!Digit(b)) return false;
        return true;
    }

    private static bool DigitsAndSeparators(ReadOnlySpan<byte> body)
    {
        foreach (byte b in body)
            if (!Digit(b) && b != ';') return false;
        return true;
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
                ReadOnlySpan<byte> command = delimiter < 0 ? body : body[..delimiter];
                if (delimiter < 0 && command[^1] == 27) command = command[..^1];
                if (command.IsEmpty) return false;
                foreach (byte digit in command)
                    if (!Digit(digit)) return false;
                // Semicolonless OSC commands also end in BEL or ST. Let the string
                // parser handle its terminator or resynchronize on a fresh Escape.
                return delimiter > 0 || body[^1] == 27 || Digit(next) || next is (byte)';' or 7 or 27;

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
        return IsCapabilityReply(raw) ? TerminalReplyKind.Capability : TerminalReplyKind.Other;
    }

    // Follow the pin's Core probe signatures before handing opaque input to the
    // native capability scanner, which searches for values even inside other protocols.
    private static bool IsCapabilityReply(ReadOnlySpan<byte> raw)
    {
        if (raw.Length < 4 || raw[0] != 27) return false;
        if (raw[1] == '[')
        {
            if (raw[2] != '?') return false;
            if (raw[^1] == 'c') return IsDa1(raw);
            ReadOnlySpan<byte> parameters = raw[3..^1];
            int separator = parameters.IndexOf((byte)';');
            if (raw[^1] == 'u') return separator < 0 ? ReadNumber(parameters, out _) :
                ReadNumber(parameters[..separator], out _) && ReadNumber(parameters[(separator + 1)..], out _);
            return raw[^1] == 'y' && parameters.EndsWith("$"u8) && separator >= 0 &&
                ReadNumber(parameters[..separator], out int mode) && mode is 1004 or 1016 or 2004 or 2026 or 2027 or 2031 &&
                ReadNumber(parameters[(separator + 1)..^1], out int status) && status <= 4;
        }

        ReadOnlySpan<byte> body;
        if (raw[1] == ']' && raw[^1] == 7) body = raw[2..^1];
        else if (raw.EndsWith("\x1b\\"u8)) body = raw[2..^2];
        else return false;
        foreach (byte b in body)
            if (b is < 0x20 or > 0x7e) return false;

        return raw[1] switch
        {
            (byte)']' => IsOscCapability(body),
            (byte)'P' => body.Length > 2 && body.StartsWith(">|"u8) || IsXtGetTcapReply(body),
            (byte)'_' => body.StartsWith("G"u8) && body.IndexOf((byte)';') > 1,
            _ => false,
        };
    }

    private static bool IsOscCapability(ReadOnlySpan<byte> body)
    {
        if (body.StartsWith("1337;Capabilities="u8)) return true;
        if (body.StartsWith("7501;"u8))
        {
            ReadOnlySpan<byte> status = body[5..];
            int colon = status.IndexOf((byte)':');
            return (colon < 0 ? status : status[..colon]).Trim((byte)' ').SequenceEqual("?"u8);
        }
        if (!body.StartsWith("99;"u8)) return false;

        ReadOnlySpan<byte> metadata = body[3..];
        int end = metadata.IndexOf((byte)';');
        if (end >= 0) metadata = metadata[..end];
        bool notificationQuery = false, queryPayload = false;
        foreach (Range range in metadata.Split((byte)':'))
        {
            ReadOnlySpan<byte> parameter = metadata[range];
            notificationQuery |= parameter.SequenceEqual("i=opentui-notifications"u8);
            queryPayload |= parameter.SequenceEqual("p=?"u8);
        }
        return notificationQuery && queryPayload;
    }

    private static bool IsXtGetTcapReply(ReadOnlySpan<byte> body)
    {
        bool success = body.StartsWith("1+r"u8) || body.StartsWith("1+R"u8);
        if (!success && !body.StartsWith("0+r"u8) && !body.StartsWith("0+R"u8)) return false;
        ReadOnlySpan<byte> result = body[3..];
        if (!success && result.IsEmpty) return true;
        int separator = result.IndexOf((byte)'=');
        ReadOnlySpan<byte> name = separator < 0 ? result : result[..separator];
        // Only Ms, RGB and Tc are queried by Core. Hex names may use lowercase.
        if (!name.SequenceEqual("4d73"u8) && !name.SequenceEqual("4D73"u8) &&
            !name.SequenceEqual("524742"u8) && !name.SequenceEqual("5463"u8)) return false;
        if (separator < 0) return true;
        if (!success || (result.Length - separator - 1) % 2 != 0) return false;
        foreach (byte b in result[(separator + 1)..])
            if (!char.IsAsciiHexDigit((char)b)) return false;
        return true;
    }
}
