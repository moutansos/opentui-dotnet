using System.Globalization;
using System.Text;
using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Renderables;

internal static class OptionLabel
{
    private const int ByteLimit = (int)OT_BUFFER_TEXT_BYTES_MAX;

    internal static void Draw(RecordingSurface surface, string value, int x, int y, int width,
        Color color, string prefix = "", bool tabLabel = false)
    {
        if (!surface.TextIntersectsClip(x, y, width)) return;

        // UTF-8 uses at least one byte per UTF-16 unit, including replacement fallback.
        // Two units of lookahead let grapheme breaking see the next complete scalar at the byte cut.
        ReadOnlySpan<char> text = value.AsSpan(0, Math.Min(value.Length, ByteLimit + 2));
        if (tabLabel)
        {
            int lineEnd = text.IndexOfAny("\r\n\v\f\u0085\u2028\u2029");
            if (lineEnd >= 0) text = text[..lineEnd];
            if (text.Contains('\t')) text = text.ToString().Replace('\t', ' ');
        }

        Encoding utf8 = Encoding.UTF8;
        int prefixBytes = utf8.GetByteCount(prefix);
        int textBytes = utf8.GetByteCount(text);
        ReadOnlySpan<byte> endMarker = default;
        if (textBytes > ByteLimit - prefixBytes)
        {
            if (tabLabel) endMarker = "…"u8;
            int budget = ByteLimit - prefixBytes - endMarker.Length;
            int kept = 0;
            textBytes = 0;
            while (kept < text.Length)
            {
                int length = StringInfo.GetNextTextElementLength(text[kept..]);
                int bytes = utf8.GetByteCount(text.Slice(kept, length));
                if (bytes > budget - textBytes) break;
                kept += length;
                textBytes += bytes;
            }
            text = text[..kept];
        }

        int byteCount = prefixBytes + textBytes + endMarker.Length;
        if (byteCount == 0) return;
        byte[] encoded = new byte[byteCount];
        utf8.GetBytes(prefix.AsSpan(), encoded);
        utf8.GetBytes(text, encoded.AsSpan(prefixBytes));
        endMarker.CopyTo(encoded.AsSpan(prefixBytes + textBytes));
        // Native still decides display width, whole-glyph fitting and viewport clipping.
        surface.DrawTextFit(encoded, x, y, width, color, ellipsis: tabLabel);
    }
}
