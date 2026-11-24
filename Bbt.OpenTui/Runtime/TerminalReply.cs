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

    internal static TerminalReplyKind Classify(ReadOnlySpan<byte> raw)
    {
        if (raw.StartsWith("\x1b[?"u8) && raw.Length >= 4 &&
            (raw[^1] is (byte)'u' or (byte)'c' || (raw[^1] == 'y' && raw[^2] == '$')) ||
            raw.StartsWith("\x1bP"u8) || raw.StartsWith("\x1b_"u8) ||
            raw.StartsWith("\x1b]99;"u8) || raw.StartsWith("\x1b]1337;"u8)) return TerminalReplyKind.Capability;
        return TerminalReplyKind.Other;
    }
}
