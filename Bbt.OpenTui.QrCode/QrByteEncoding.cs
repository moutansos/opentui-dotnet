// Adapted from OpenTUI qrcode.encoding.ts (MIT); see NOTICE.md.
using System.Globalization;
using System.Text;

namespace Bbt.OpenTui.QrCode;

internal static class QrByteEncoding
{
    private static readonly Lazy<Dictionary<char, ushort>> ShiftJis = new(LoadShiftJis);

    private static Dictionary<char, ushort> LoadShiftJis()
    {
        using Stream data = typeof(QrByteEncoding).Assembly.GetManifestResourceStream("Bbt.OpenTui.QrCode.ShiftJis.tsv")
            ?? throw new InvalidDataException("Missing QR Shift-JIS table.");
        using StreamReader reader = new(data, Encoding.UTF8);
        Dictionary<char, ushort> codes = new();
        while (reader.ReadLine() is { } line)
            codes.Add((char)ushort.Parse(line.AsSpan(0, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                ushort.Parse(line.AsSpan(5), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        return codes;
    }

    internal static int ShiftJisCode(Rune character) => character.IsAscii ? character.Value :
        character.IsBmp && ShiftJis.Value.TryGetValue((char)character.Value, out ushort code) ? code : -1;

    internal static bool IsKanjiCode(int code) => code is >= 0x8140 and <= 0x9ffc or >= 0xe040 and <= 0xebbf;

    internal static ByteEncoding? ForEci(int assignment) => assignment switch
    {
        EciAssignment.Iso88591 => ByteEncoding.Iso88591,
        EciAssignment.ShiftJis => ByteEncoding.ShiftJis,
        EciAssignment.Utf8 => ByteEncoding.Utf8,
        _ => null,
    };

    internal static int Write(Rune character, ByteEncoding encoding, Span<byte> destination)
    {
        switch (encoding)
        {
            case ByteEncoding.Utf8:
                return character.EncodeToUtf8(destination);
            case ByteEncoding.Iso88591 when character.Value <= 0xff:
                destination[0] = (byte)character.Value;
                return 1;
            case ByteEncoding.ShiftJis:
                int code = ShiftJisCode(character);
                if (code < 0) break;
                if (code > 0xff)
                {
                    destination[0] = (byte)(code >> 8);
                    destination[1] = (byte)code;
                    return 2;
                }
                destination[0] = (byte)code;
                return 1;
        }
        throw new ArgumentException($"Character U+{character.Value:X4} cannot be encoded as {encoding}.", nameof(character));
    }

    internal static byte[] Encode(string text, ByteEncoding encoding)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!Enum.IsDefined(encoding)) throw new ArgumentOutOfRangeException(nameof(encoding));
        if (encoding == ByteEncoding.Utf8) return Encoding.UTF8.GetBytes(text);
        List<byte> result = new(text.Length);
        Span<byte> bytes = stackalloc byte[4];
        foreach (Rune character in text.EnumerateRunes())
        {
            int count = Write(character, encoding, bytes);
            result.AddRange(bytes[..count]);
        }
        return result.ToArray();
    }
}
