// Adapted from OpenTUI qrcode.ts (MIT); see NOTICE.md.
using System.Globalization;
using System.Text;

namespace Bbt.OpenTui.QrCode;

/// <summary>The Model 2 mode indicators.</summary>
public enum QrMode
{
    Numeric = 1, Alphanumeric = 2, StructuredAppend = 3, Byte = 4,
    Fnc1First = 5, Eci = 7, Kanji = 8, Fnc1Second = 9,
}

/// <summary>An immutable segment of payload or control data.</summary>
public sealed partial class QrSegment
{
    private const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ $%*+-./:";
    private readonly QrBitBuffer data;
    private readonly byte[] originalBytes;

    private QrSegment(QrMode mode, int characterCount, QrBitBuffer data, byte[]? originalBytes = null)
    {
        Mode = mode;
        CharacterCount = characterCount;
        this.data = data;
        this.originalBytes = originalBytes ?? [];
    }

    public QrMode Mode { get; }
    /// <summary>Pair count in Kanji mode, byte count in byte mode, and zero for control segments.</summary>
    public int CharacterCount { get; }
    /// <summary>Payload length, excluding mode and character-count fields.</summary>
    public int BitLength => data.Length;
    /// <summary>A copy of the payload bits, high bit first and zero-padded to a whole byte.</summary>
    public byte[] GetDataBytes() => data.ToBytes();
    internal ReadOnlySpan<byte> OriginalBytes => originalBytes;

    public static bool IsNumeric(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (char character in text)
            if (!char.IsAsciiDigit(character)) return false;
        return true;
    }

    public static bool IsAlphanumeric(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (char character in text)
            if (!Alphabet.Contains(character)) return false;
        return true;
    }

    public static bool IsKanji(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (Rune character in text.EnumerateRunes())
            if (!QrByteEncoding.IsKanjiCode(QrByteEncoding.ShiftJisCode(character))) return false;
        return true;
    }

    public static QrSegment MakeNumeric(string digits)
    {
        if (!IsNumeric(digits)) throw new ArgumentException("Numeric mode accepts ASCII digits only.", nameof(digits));
        QrBitBuffer bits = new();
        for (int i = 0; i < digits.Length;)
        {
            int count = Math.Min(digits.Length - i, 3);
            bits.Append(int.Parse(digits.AsSpan(i, count), CultureInfo.InvariantCulture), count * 3 + 1);
            i += count;
        }
        return new(QrMode.Numeric, digits.Length, bits, Encoding.ASCII.GetBytes(digits));
    }

    public static QrSegment MakeAlphanumeric(string text)
    {
        if (!IsAlphanumeric(text)) throw new ArgumentException("Alphanumeric mode accepts only: 0–9, A–Z, space and $%*+-./:.", nameof(text));
        QrBitBuffer bits = new();
        int i = 0;
        for (; i + 1 < text.Length; i += 2)
            bits.Append(Alphabet.IndexOf(text[i]) * 45 + Alphabet.IndexOf(text[i + 1]), 11);
        if (i < text.Length) bits.Append(Alphabet.IndexOf(text[i]), 6);
        return new(QrMode.Alphanumeric, text.Length, bits, Encoding.ASCII.GetBytes(text));
    }

    public static QrSegment MakeBytes(ReadOnlySpan<byte> bytes) => MakeOwnedBytes(bytes.ToArray());

    public static QrSegment MakeBytesFromText(string text, ByteEncoding encoding = ByteEncoding.Utf8) =>
        MakeOwnedBytes(QrByteEncoding.Encode(text, encoding));

    private static QrSegment MakeOwnedBytes(byte[] bytes)
    {
        QrBitBuffer bits = new();
        foreach (byte value in bytes) bits.Append(value, 8);
        return new(QrMode.Byte, bytes.Length, bits, bytes);
    }

    public static QrSegment MakeKanji(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        byte[] bytes = new byte[checked(text.Length * 2)];
        int i = 0;
        foreach (Rune character in text.EnumerateRunes())
        {
            int value = QrByteEncoding.ShiftJisCode(character);
            if (!QrByteEncoding.IsKanjiCode(value))
                throw new ArgumentException($"Character U+{character.Value:X4} cannot be encoded in Kanji mode.", nameof(text));
            bytes[i++] = (byte)(value >> 8);
            bytes[i++] = (byte)value;
        }
        return MakeOwnedKanji(bytes);
    }

    public static QrSegment MakeKanjiFromShiftJis(ReadOnlySpan<byte> bytes) => MakeOwnedKanji(bytes.ToArray());

    private static QrSegment MakeOwnedKanji(byte[] bytes)
    {
        if (bytes.Length % 2 != 0) throw new ArgumentException("Kanji mode requires pairs of Shift-JIS bytes.", nameof(bytes));
        QrBitBuffer bits = new();
        for (int i = 0; i < bytes.Length; i += 2)
        {
            int value = (bytes[i] << 8) | bytes[i + 1];
            if (!QrByteEncoding.IsKanjiCode(value))
                throw new ArgumentException($"Shift-JIS value 0x{value:X4} is outside QR Kanji-mode ranges.", nameof(bytes));
            int offset = value - (value < 0xe040 ? 0x8140 : 0xc140);
            bits.Append((offset >> 8) * 0xc0 + (offset & 0xff), 13);
        }
        return new(QrMode.Kanji, bytes.Length / 2, bits, bytes);
    }

    public static QrSegment MakeEci(int assignment)
    {
        if (assignment is < 0 or >= 1_000_000) throw new ArgumentOutOfRangeException(nameof(assignment));
        QrBitBuffer bits = new();
        if (assignment < 128) bits.Append(assignment, 8);
        else if (assignment < 16384) bits.Append(0x8000 | assignment, 16);
        else bits.Append(0xc00000 | assignment, 24);
        return new(QrMode.Eci, 0, bits);
    }

    public static QrSegment MakeFnc1FirstPosition() => new(QrMode.Fnc1First, 0, new());

    public static QrSegment MakeFnc1SecondPosition(int applicationIndicator)
    {
        if (applicationIndicator is < 0 or > 99) throw new ArgumentOutOfRangeException(nameof(applicationIndicator));
        return MakeFnc1Second(applicationIndicator);
    }

    public static QrSegment MakeFnc1SecondPosition(string applicationIndicator)
    {
        ArgumentNullException.ThrowIfNull(applicationIndicator);
        if (applicationIndicator.Length == 2 && IsNumeric(applicationIndicator))
            return MakeFnc1Second(int.Parse(applicationIndicator, CultureInfo.InvariantCulture));
        if (applicationIndicator.Length == 1 && char.IsAsciiLetter(applicationIndicator[0]))
            return MakeFnc1Second(applicationIndicator[0] + 100);
        throw new ArgumentException("Use two ASCII digits or one ASCII letter.", nameof(applicationIndicator));
    }

    private static QrSegment MakeFnc1Second(int indicator)
    {
        QrBitBuffer bits = new();
        bits.Append(indicator, 8);
        return new(QrMode.Fnc1Second, 0, bits);
    }

    public static QrSegment MakeStructuredAppendHeader(StructuredAppendInfo header)
    {
        if (header.Total is < 2 or > 16 || header.Position < 1 || header.Position > header.Total)
            throw new ArgumentOutOfRangeException(nameof(header), "Use 2–16 symbols and a one-based position within that range.");
        QrBitBuffer bits = new();
        bits.Append(((header.Position - 1) << 4) | (header.Total - 1), 8);
        bits.Append(header.Parity, 8);
        return new(QrMode.StructuredAppend, 0, bits);
    }

    public static IReadOnlyList<QrSegment> MakeSegments(string text, QrEncodeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        options ??= new();
        if (text.Length == 0) return [];
        if (IsNumeric(text)) return [MakeNumeric(text)];
        if (IsAlphanumeric(text)) return [MakeAlphanumeric(text)];
        if (options.Kanji && IsKanji(text)) return [MakeKanji(text)];
        QrSegment bytes = MakeBytesFromText(text, options.ByteEncoding);
        return options.EciAssignment is int assignment ? [MakeEci(assignment), bytes] : [bytes];
    }

    public static IReadOnlyList<QrSegment> MakeEciSegmentsFromEscapedText(string escapedText,
        ByteEncoding defaultEncoding = ByteEncoding.Iso88591)
    {
        ArgumentNullException.ThrowIfNull(escapedText);
        if (!Enum.IsDefined(defaultEncoding)) throw new ArgumentOutOfRangeException(nameof(defaultEncoding));
        List<QrSegment> segments = [];
        StringBuilder pending = new();
        ByteEncoding encoding = defaultEncoding;
        for (int i = 0; i < escapedText.Length; i++)
        {
            char character = escapedText[i];
            if (character != '\\') { pending.Append(character); continue; }
            if (i + 1 < escapedText.Length && escapedText[i + 1] == '\\') { pending.Append(character); i++; continue; }
            if (escapedText.Length - i <= 6 || escapedText.AsSpan(i + 1, 6).IndexOfAnyExceptInRange('0', '9') >= 0)
                throw new ArgumentException("A backslash must be followed by six ASCII digits or another backslash.", nameof(escapedText));
            Flush();
            int assignment = int.Parse(escapedText.AsSpan(i + 1, 6), CultureInfo.InvariantCulture);
            segments.Add(MakeEci(assignment));
            encoding = QrByteEncoding.ForEci(assignment) ?? encoding;
            i += 6;
        }
        Flush();
        return segments.AsReadOnly();

        void Flush()
        {
            if (pending.Length > 0) segments.Add(MakeBytesFromText(pending.ToString(), encoding));
            pending.Clear();
        }
    }

    /// <summary>Encoded length including the header, or null if the count does not fit this version.</summary>
    public int? GetTotalBits(int version)
    {
        QRCode.ValidateVersion(version);
        int countBits = CharacterCountBits(Mode, version);
        return CharacterCount >= 1 << countBits ? null : 4 + countBits + BitLength;
    }

    internal void AppendTo(QrBitBuffer output, int version)
    {
        output.Append((int)Mode, 4);
        output.Append(CharacterCount, CharacterCountBits(Mode, version));
        output.Append(data);
    }

    private static int CharacterCountBits(QrMode mode, int version)
    {
        int group = (version + 7) / 17;
        return mode switch
        {
            QrMode.Numeric => 10 + 2 * group,
            QrMode.Alphanumeric => 9 + 2 * group,
            QrMode.Byte => group == 0 ? 8 : 16,
            QrMode.Kanji => 8 + 2 * group,
            _ => 0,
        };
    }
}
