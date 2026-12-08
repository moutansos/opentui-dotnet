// Adapted from OpenTUI qrcode.ts (MIT); see NOTICE.md.
namespace Bbt.OpenTui.QrCode;

internal sealed class QrBitBuffer
{
    private readonly List<byte> bits = [];
    internal int Length => bits.Count;

    internal void Append(int value, int count)
    {
        for (int index = count - 1; index >= 0; index--)
            bits.Add((byte)((value >> index) & 1));
    }

    internal void Append(QrBitBuffer other) => bits.AddRange(other.bits);

    internal byte[] ToBytes()
    {
        byte[] bytes = new byte[(Length + 7) / 8];
        for (int i = 0; i < Length; i++)
            bytes[i / 8] |= (byte)(bits[i] << (7 - i % 8));
        return bytes;
    }
}
