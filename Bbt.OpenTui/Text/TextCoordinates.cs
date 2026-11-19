using System.Globalization;
using System.Text;

namespace Bbt.OpenTui.Text;

public enum WrapMode : byte { None, Character, Word }

/// <summary>Exact string/byte and .NET text-element conversions, never terminal-width estimates.
/// Display columns must come from native measurement, ranges or line information.</summary>
public static class TextCoordinates
{
    internal static readonly UTF8Encoding Utf8 = new(false, true);

    public static int Utf16ToUtf8(string text, int index)
    {
        ArgumentNullException.ThrowIfNull(text);
        if ((uint)index > text.Length) throw new ArgumentOutOfRangeException(nameof(index));
        _ = Utf8.GetByteCount(text); // Reject malformed strings, including an unmatched trailing surrogate.
        return Utf8.GetByteCount(text.AsSpan(0, index));
    }

    public static int Utf8ToUtf16(string text, int byteOffset)
    {
        ArgumentNullException.ThrowIfNull(text);
        byte[] bytes = Utf8.GetBytes(text);
        if ((uint)byteOffset > bytes.Length) throw new ArgumentOutOfRangeException(nameof(byteOffset));
        return Utf8.GetCharCount(bytes.AsSpan(0, byteOffset));
    }

    public static int GraphemeToUtf16(string text, int graphemeIndex)
    {
        ArgumentNullException.ThrowIfNull(text);
        _ = Utf8.GetByteCount(text);
        int[] starts = StringInfo.ParseCombiningCharacters(text);
        if ((uint)graphemeIndex > starts.Length) throw new ArgumentOutOfRangeException(nameof(graphemeIndex));
        return graphemeIndex == starts.Length ? text.Length : starts[graphemeIndex];
    }

    public static int Utf16ToGrapheme(string text, int index)
    {
        _ = Utf16ToUtf8(text, index);
        if (index == text.Length) return StringInfo.ParseCombiningCharacters(text).Length;
        int result = Array.BinarySearch(StringInfo.ParseCombiningCharacters(text), index);
        if (result < 0) throw new ArgumentException("Index is inside a .NET grapheme.", nameof(index));
        return result;
    }
}
