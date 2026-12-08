// Adapted from OpenTUI qrcode.ts (MIT); see NOTICE.md.
namespace Bbt.OpenTui.QrCode;

public sealed partial class QRCode
{
    // Indexed by L/M/Q/H, then version. Index 0 is unused in each row.
    private static readonly int[][] EccCodewordsPerBlock =
    [
        [-1, 7, 10, 15, 20, 26, 18, 20, 24, 30, 18, 20, 24, 26, 30, 22, 24, 28, 30, 28, 28, 28, 28, 30, 30, 26, 28, 30, 30,
            30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30],
        [-1, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26, 26, 28, 28, 28, 28, 28, 28,
            28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28],
        [-1, 13, 22, 18, 26, 18, 24, 18, 22, 20, 24, 28, 26, 24, 20, 30, 24, 28, 28, 26, 30, 28, 30, 30, 30, 30, 28, 30,
            30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30],
        [-1, 17, 28, 22, 16, 22, 28, 26, 26, 24, 28, 24, 28, 22, 24, 24, 30, 28, 28, 26, 28, 30, 24, 30, 30, 30, 30, 30,
            30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30],
    ];

    private static readonly int[][] ErrorCorrectionBlocks =
    [
        [-1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 4, 4, 4, 4, 4, 6, 6, 6, 6, 7, 8, 8, 9, 9, 10, 12, 12, 12, 13, 14, 15, 16, 17, 18,
            19, 19, 20, 21, 22, 24, 25],
        [-1, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16, 17, 17, 18, 20, 21, 23, 25, 26, 28, 29, 31,
            33, 35, 37, 38, 40, 43, 45, 47, 49],
        [-1, 1, 1, 2, 2, 4, 4, 6, 6, 8, 8, 8, 10, 12, 16, 12, 17, 16, 18, 21, 20, 23, 23, 25, 27, 29, 34, 34, 35, 38, 40,
            43, 45, 48, 51, 53, 56, 59, 62, 65, 68],
        [-1, 1, 1, 2, 4, 4, 4, 5, 6, 8, 8, 11, 11, 16, 16, 18, 16, 19, 21, 25, 25, 25, 34, 30, 32, 35, 37, 40, 42, 45, 48,
            51, 54, 57, 60, 63, 66, 70, 74, 77, 81],
    ];

    private static int DataCapacityBits(int version, ErrorCorrectionLevel level) =>
        (RawDataModules(version) / 8 - EccCodewordsPerBlock[(int)level][version] * ErrorCorrectionBlocks[(int)level][version]) * 8;

    private static int RawDataModules(int version)
    {
        int result = (16 * version + 128) * version + 64;
        if (version >= 2)
        {
            int alignments = version / 7 + 2;
            result -= (25 * alignments - 10) * alignments - 55;
            if (version >= 7) result -= 36;
        }
        return result;
    }

    private static byte[] AddEccAndInterleave(byte[] data, int version, ErrorCorrectionLevel level)
    {
        int blockCount = ErrorCorrectionBlocks[(int)level][version];
        int eccLength = EccCodewordsPerBlock[(int)level][version];
        int rawCodewords = RawDataModules(version) / 8;
        int shortBlockCount = blockCount - rawCodewords % blockCount;
        int shortDataLength = rawCodewords / blockCount - eccLength;
        byte[] divisor = ComputeDivisor(eccLength);
        byte[][] blocks = new byte[blockCount][];
        byte[][] corrections = new byte[blockCount][];
        int offset = 0;
        for (int i = 0; i < blockCount; i++)
        {
            int length = shortDataLength + (i < shortBlockCount ? 0 : 1);
            blocks[i] = data[offset..(offset + length)];
            corrections[i] = ComputeRemainder(blocks[i], divisor);
            offset += length;
        }

        byte[] result = new byte[rawCodewords];
        int index = 0;
        for (int i = 0; i <= shortDataLength; i++)
            foreach (byte[] block in blocks)
                if (i < block.Length) result[index++] = block[i];
        for (int i = 0; i < eccLength; i++)
            foreach (byte[] block in corrections) result[index++] = block[i];
        return result;
    }

    // Reed–Solomon over GF(256), using the Model 2 field polynomial 0x11d.
    private static byte[] ComputeDivisor(int length)
    {
        byte[] divisor = new byte[length];
        divisor[^1] = 1;
        byte root = 1;
        for (int i = 0; i < length; i++)
        {
            for (int j = 0; j < length; j++)
            {
                divisor[j] = Multiply(divisor[j], root);
                if (j + 1 < length) divisor[j] ^= divisor[j + 1];
            }
            root = Multiply(root, 2);
        }
        return divisor;
    }

    private static byte[] ComputeRemainder(byte[] block, byte[] divisor)
    {
        byte[] remainder = new byte[divisor.Length];
        foreach (byte value in block)
        {
            byte factor = (byte)(value ^ remainder[0]);
            for (int i = 0; i < remainder.Length - 1; i++)
                remainder[i] = (byte)(remainder[i + 1] ^ Multiply(divisor[i], factor));
            remainder[^1] = Multiply(divisor[^1], factor);
        }
        return remainder;
    }

    private static byte Multiply(byte x, byte y)
    {
        int product = 0;
        for (int i = 7; i >= 0; i--)
        {
            product = (product << 1) ^ ((product >> 7) * 0x11d);
            if (GetBit(y, i)) product ^= x;
        }
        return (byte)product;
    }
}
