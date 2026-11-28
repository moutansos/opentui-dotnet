using Bbt.OpenTui.Interop;

namespace Bbt.OpenTui.Rendering;

/// <summary>Native-encoded Unicode owned by one Context. Draw glyphs by index; pooled IDs are private.</summary>
public sealed unsafe class EncodedUnicode : NativeResource
{
    private readonly IReadOnlyList<int> glyphWidths;

    /// <summary>Owned display widths in glyph order; an entry is neither a UTF-16 offset nor a cell index.</summary>
    public IReadOnlyList<int> GlyphWidths => Use(NativeOperation.Read, (_, _) => glyphWidths);

    private EncodedUnicode(ResourceContext owner, NativeRegistration registration) : base(owner, registration) =>
        glyphWidths = Use(NativeOperation.Read, CopyWidths);

    internal static EncodedUnicode Create(ResourceContext owner, byte[] utf8, WidthMethod widthMethod) =>
        owner.Native.CreateResource(NativeResourceKind.EncodedUnicode, (ot_context* context, ot_handle* result) =>
        {
            fixed (byte* text = utf8)
                return Native.ot_unicode_create(context, text, (uint)utf8.Length, (uint)widthMethod, result);
        }, registration => new EncodedUnicode(owner, registration));

    internal void ValidateIndex(int glyphIndex)
    {
        if ((uint)glyphIndex >= glyphWidths.Count) throw new ArgumentOutOfRangeException(nameof(glyphIndex));
    }

    private static IReadOnlyList<int> CopyWidths(NativeOwnerState owner, ot_handle handle)
    {
        uint count = 0;
        owner.Check(Native.ot_unicode_get(owner.Pointer, &handle, null, 0, &count), "ot_unicode_get count", handle);
        if (count == 0) return Array.Empty<int>();
        ot_unicode_char[] glyphs = new ot_unicode_char[checked((int)count)];
        uint written = 0;
        fixed (ot_unicode_char* records = glyphs)
            owner.Check(Native.ot_unicode_get(owner.Pointer, &handle, records, count, &written), "ot_unicode_get glyphs", handle);
        if (written != count) throw new InvalidDataException("Native Unicode glyph count changed during copy.");
        int[] widths = new int[glyphs.Length];
        for (int i = 0; i < widths.Length; i++) widths[i] = checked((int)glyphs[i].width);
        return Array.AsReadOnly(widths);
    }
}
