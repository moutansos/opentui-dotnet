// Adapted from OpenTUI qrcode.ts (MIT); see NOTICE.md.
using System.Text;

namespace Bbt.OpenTui.QrCode;

public sealed partial class QrSegment
{
    private readonly record struct InputCharacter(int Offset, int ByteCount, bool Numeric, bool Alphanumeric, bool Kanji);
    private readonly record struct SegmentStep(int Start, int UsedByteMode, QrMode Mode);

    /// <summary>Find the lowest-bit segment sequence for the version's character-count widths.</summary>
    public static IReadOnlyList<QrSegment> MakeOptimizedSegments(string text, int version, QrEncodeOptions? options = null)
    {
        QRCode.ValidateVersion(version);
        return Optimize(text, version, options ?? new(), int.MaxValue)!.AsReadOnly();
    }

    // The cost depends only on the character-count widths, which are shared by versions 1–9, 10–26 and 27–40.
    // Track paths with/without byte mode separately: ECI costs bits only on the first byte run.
    internal static List<QrSegment>? Optimize(string text, int version, QrEncodeOptions options, int capacity)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0) return [];
        if (!Enum.IsDefined(options.ByteEncoding)) throw new ArgumentOutOfRangeException(nameof(options), "Invalid QR byte encoding.");
        List<InputCharacter> characters = new(text.Length);
        int offset = 0;
        Span<byte> buffer = stackalloc byte[4];
        foreach (Rune character in text.EnumerateRunes())
        {
            // Measure byte mode eagerly, as upstream does, even if the optimizer may later select Kanji.
            int count = QrByteEncoding.Write(character, options.ByteEncoding, buffer);
            characters.Add(new(offset, count, character.IsAscii && char.IsAsciiDigit((char)character.Value),
                character.IsAscii && Alphabet.Contains((char)character.Value),
                options.Kanji && QrByteEncoding.IsKanjiCode(QrByteEncoding.ShiftJisCode(character))));
            offset += character.Utf16SequenceLength;
        }

        QrSegment? eci = options.EciAssignment is int assignment ? MakeEci(assignment) : null;
        int eciBits = eci is null ? 0 : 4 + eci.BitLength;
        int length = characters.Count;
        int[][] costs = [new int[length + 1], new int[length + 1]];
        foreach (int[] row in costs) Array.Fill(row, int.MaxValue);
        SegmentStep[][] previous = [new SegmentStep[length + 1], new SegmentStep[length + 1]];
        costs[0][0] = 0;

        int numericBits = CharacterCountBits(QrMode.Numeric, version);
        int alphanumericBits = CharacterCountBits(QrMode.Alphanumeric, version);
        int kanjiBits = CharacterCountBits(QrMode.Kanji, version);
        int byteBits = CharacterCountBits(QrMode.Byte, version);
        for (int i = 0; i < length; i++)
        for (int used = 0; used <= 1; used++)
        {
            if (costs[used][i] == int.MaxValue) continue;

            // Loop order and strict improvement preserve the pin's tie-breaking.
            for (int j = i; j < length && characters[j].Numeric; j++)
            {
                int count = j - i + 1;
                if (count >= 1 << numericBits || !Update(i, used, j + 1, used, QrMode.Numeric,
                    4 + numericBits + (count * 10 + 2) / 3)) break;
            }
            for (int j = i; j < length && characters[j].Alphanumeric; j++)
            {
                int count = j - i + 1;
                if (count >= 1 << alphanumericBits || !Update(i, used, j + 1, used, QrMode.Alphanumeric,
                    4 + alphanumericBits + (count * 11 + 1) / 2)) break;
            }
            for (int j = i; j < length && characters[j].Kanji; j++)
            {
                int count = j - i + 1;
                if (count >= 1 << kanjiBits || !Update(i, used, j + 1, used, QrMode.Kanji,
                    4 + kanjiBits + count * 13)) break;
            }
            int byteCount = 0;
            int byteHeader = 4 + byteBits + (used == 0 ? eciBits : 0);
            for (int j = i; j < length; j++)
            {
                byteCount += characters[j].ByteCount;
                if (byteCount >= 1 << byteBits || !Update(i, used, j + 1, 1, QrMode.Byte, byteHeader + byteCount * 8)) break;
            }
        }

        int finalUsed = costs[0][length] <= costs[1][length] ? 0 : 1;
        if (costs[finalUsed][length] == int.MaxValue) return null;
        List<QrSegment> result = [];
        for (int end = length, used = finalUsed; end > 0;)
        {
            SegmentStep step = previous[used][end];
            int startOffset = characters[step.Start].Offset;
            int endOffset = end == length ? text.Length : characters[end].Offset;
            string part = text[startOffset..endOffset];
            result.Add(step.Mode switch
            {
                QrMode.Numeric => MakeNumeric(part),
                QrMode.Alphanumeric => MakeAlphanumeric(part),
                QrMode.Kanji => MakeKanji(part),
                _ => MakeBytesFromText(part, options.ByteEncoding),
            });
            end = step.Start;
            used = step.UsedByteMode;
        }
        if (finalUsed == 1 && eci is not null) result.Add(eci);
        result.Reverse();
        return result;

        bool Update(int from, int fromUsed, int to, int toUsed, QrMode mode, int segmentCost)
        {
            int total = costs[fromUsed][from] + segmentCost;
            if (total > capacity) return false;
            if (total < costs[toUsed][to])
            {
                costs[toUsed][to] = total;
                previous[toUsed][to] = new(from, fromUsed, mode);
            }
            return true;
        }
    }
}
