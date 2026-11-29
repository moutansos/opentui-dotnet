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
            raw.StartsWith("\x1bP"u8) || raw.StartsWith("\x1b_"u8) ||
            raw.StartsWith("\x1b]99;"u8) || raw.StartsWith("\x1b]1337;"u8) ||
            raw.StartsWith("\x1b]7501;"u8)) return TerminalReplyKind.Capability;
        return TerminalReplyKind.Other;
    }
}
