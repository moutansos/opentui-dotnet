// Adapted from OpenTUI qrcode.ts (MIT); see NOTICE.md.
namespace Bbt.OpenTui.QrCode;

public sealed partial class QRCode
{
    private void DrawFunctionPatterns(bool[][] function)
    {
        for (int i = 0; i < Size; i++)
        {
            SetFunction(function, i, 6, i % 2 == 0);
            SetFunction(function, 6, i, i % 2 == 0);
        }
        DrawFinder(3, 3);
        DrawFinder(Size - 4, 3);
        DrawFinder(3, Size - 4);

        int[] positions = AlignmentPositions();
        foreach (int y in positions)
        foreach (int x in positions)
        {
            if ((x == 6 && (y == 6 || y == Size - 7)) || (x == Size - 7 && y == 6)) continue;
            for (int dy = -2; dy <= 2; dy++)
            for (int dx = -2; dx <= 2; dx++)
                SetFunction(function, x + dx, y + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
        }
        DrawFormatBits(0, function);
        DrawVersionBits(function);

        void DrawFinder(int centerX, int centerY)
        {
            for (int dy = -4; dy <= 4; dy++)
            for (int dx = -4; dx <= 4; dx++)
            {
                int x = centerX + dx, y = centerY + dy;
                if ((uint)x < Size && (uint)y < Size)
                    SetFunction(function, x, y, Math.Max(Math.Abs(dx), Math.Abs(dy)) is not (2 or 4));
            }
        }
    }

    private int[] AlignmentPositions()
    {
        if (Version == 1) return [];
        int count = Version / 7 + 2;
        int divisor = 2 * count - 2;
        int step = Version == 32 ? 26 : ((Version * 4 + 4 + divisor - 1) / divisor) * 2;
        int[] result = new int[count];
        result[0] = 6;
        for (int i = count - 1, position = Size - 7; i > 0; i--, position -= step) result[i] = position;
        return result;
    }

    private void DrawFormatBits(int mask, bool[][] function)
    {
        int level = ErrorCorrectionLevel switch
        {
            ErrorCorrectionLevel.L => 0b01,
            ErrorCorrectionLevel.M => 0b00,
            ErrorCorrectionLevel.Q => 0b11,
            _ => 0b10,
        };
        int data = (level << 3) | mask;
        int remainder = data;
        for (int i = 0; i < 10; i++) remainder = (remainder << 1) ^ ((remainder >> 9) * 0x537);
        int bits = ((data << 10) | remainder) ^ 0x5412;

        for (int i = 0; i <= 5; i++) SetFunction(function, 8, i, GetBit(bits, i));
        SetFunction(function, 8, 7, GetBit(bits, 6));
        SetFunction(function, 8, 8, GetBit(bits, 7));
        SetFunction(function, 7, 8, GetBit(bits, 8));
        for (int i = 9; i < 15; i++) SetFunction(function, 14 - i, 8, GetBit(bits, i));
        for (int i = 0; i < 8; i++) SetFunction(function, Size - 1 - i, 8, GetBit(bits, i));
        for (int i = 8; i < 15; i++) SetFunction(function, 8, Size - 15 + i, GetBit(bits, i));
        SetFunction(function, 8, Size - 8, true);
    }

    private void DrawVersionBits(bool[][] function)
    {
        if (Version < 7) return;
        int remainder = Version;
        for (int i = 0; i < 12; i++) remainder = (remainder << 1) ^ ((remainder >> 11) * 0x1f25);
        int bits = (Version << 12) | remainder;
        for (int i = 0; i < 18; i++)
        {
            int a = Size - 11 + i % 3, b = i / 3;
            SetFunction(function, a, b, GetBit(bits, i));
            SetFunction(function, b, a, GetBit(bits, i));
        }
    }

    private void DrawCodewords(byte[] data, bool[][] function)
    {
        int index = 0;
        for (int right = Size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5; // Skip the timing column.
            bool upward = ((right + 1) & 2) == 0;
            for (int vertical = 0; vertical < Size; vertical++)
            {
                int y = upward ? Size - 1 - vertical : vertical;
                for (int x = right; x >= right - 1; x--)
                {
                    if (function[y][x]) continue;
                    if (index < data.Length * 8) modules[y][x] = GetBit(data[index / 8], 7 - index % 8);
                    index++;
                }
            }
        }
        if (index != RawDataModules(Version)) throw new InvalidOperationException("QR data placement count mismatch.");
    }

    private void SetFunction(bool[][] function, int x, int y, bool dark)
    {
        modules[y][x] = dark;
        function[y][x] = true;
    }

    private static bool GetBit(int value, int index) => ((value >> index) & 1) != 0;

    /// <summary>Whether the mask toggles a data module at a nonnegative symbol coordinate.</summary>
    public static bool MaskCondition(int mask, int x, int y) => mask switch
    {
        0 => (x + y) % 2 == 0,
        1 => y % 2 == 0,
        2 => x % 3 == 0,
        3 => (x + y) % 3 == 0,
        4 => (y / 2 + x / 3) % 2 == 0,
        5 => x * y % 2 + x * y % 3 == 0,
        6 => (x * y % 2 + x * y % 3) % 2 == 0,
        7 => ((x + y) % 2 + x * y % 3) % 2 == 0,
        _ => throw new ArgumentOutOfRangeException(nameof(mask)),
    };

    private void ApplyMask(int mask, bool[][] function)
    {
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
                if (!function[y][x] && MaskCondition(mask, x, y)) modules[y][x] = !modules[y][x];
    }

    private int FindBestMask(bool[][] function)
    {
        int bestMask = 0, bestPenalty = int.MaxValue;
        for (int mask = 0; mask < 8; mask++)
        {
            ApplyMask(mask, function);
            DrawFormatBits(mask, function);
            int penalty = PenaltyScore();
            if (penalty < bestPenalty) { bestMask = mask; bestPenalty = penalty; }
            ApplyMask(mask, function);
        }
        return bestMask;
    }

    private int PenaltyScore()
    {
        int result = 0, dark = 0;
        for (int y = 0; y < Size; y++)
        {
            result += LinePenalty(y, vertical: false) + LinePenalty(y, vertical: true);
            for (int x = 0; x < Size; x++)
            {
                bool color = modules[y][x];
                if (color) dark++;
                if (x + 1 < Size && y + 1 < Size && color == modules[y][x + 1] &&
                    color == modules[y + 1][x] && color == modules[y + 1][x + 1]) result += 3;
            }
        }
        int total = Size * Size;
        int deviation = Math.Abs(dark * 20 - total * 10);
        return result + ((deviation + total - 1) / total - 1) * 10;
    }

    private int LinePenalty(int line, bool vertical)
    {
        int result = 0, run = 0, bits = 0;
        bool previous = false;
        for (int i = 0; i < Size; i++)
        {
            bool color = vertical ? modules[i][line] : modules[line][i];
            run = color == previous ? run + 1 : 1;
            previous = color;
            if (run == 5) result += 3;
            else if (run > 5) result++;
            bits = ((bits << 1) & 0x7ff) | (color ? 1 : 0);
            if (i >= 10 && bits is 0x05d or 0x5d0) result += 40;
        }
        return result;
    }
}
