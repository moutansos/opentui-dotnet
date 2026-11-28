using System.Text;
using Bbt.OpenTui.Interop;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Rendering;

/// <summary>Consecutive cells with the same packed colors and base text attributes.</summary>
public readonly record struct CellSpan(string Text, int Width, Color Foreground, Color Background, TextAttributes Attributes);

public sealed unsafe partial class OptimizedBuffer
{
    /// <summary>Overwrite one cell, respecting clip but without applying opacity or alpha blending.</summary>
    public void SetCell(int x, int y, Rune character, Color foreground, Color background,
        TextAttributes attributes = TextAttributes.None) => DrawCell(OT_BUFFER_DRAW_CELL, x, y, character, foreground, background, attributes);

    /// <summary>Write one scalar using native clip, opacity and alpha blending.</summary>
    public void SetCellWithAlphaBlending(int x, int y, Rune character, Color foreground, Color background,
        TextAttributes attributes = TextAttributes.None) => DrawCell(OT_BUFFER_DRAW_CELL_BLEND, x, y, character, foreground, background, attributes);

    /// <summary>Draw one scalar with native clipping and blending. Use DrawText or an encoded glyph for a wide cluster.</summary>
    public void DrawChar(Rune character, int x, int y, Color foreground, Color background,
        TextAttributes attributes = TextAttributes.None) => DrawCell(OT_BUFFER_DRAW_CHAR, x, y, character, foreground, background, attributes);

    private void DrawCell(uint operation, int x, int y, Rune character, Color foreground, Color background, TextAttributes attributes)
    {
        var draw = BufferDrawing.CellRecord(operation, x, y, character, foreground, background, attributes);
        Use(NativeOperation.Mutation, (owner, handle) => { BufferDrawing.CellCore(owner, handle, draw); return 0; });
    }

    /// <summary>Encode up to 65,536 UTF-8 bytes into an independently disposable same-Context glyph resource.</summary>
    public EncodedUnicode EncodeUnicode(string text)
    {
        byte[] utf8 = Encode(text, nameof(text));
        return Use(NativeOperation.Mutation, (_, _) => EncodedUnicode.Create(ResourceContext, utf8, widthMethod));
    }

    /// <summary>Draw one glyph from a live same-Context Unicode resource. A wide glyph clips as a whole.</summary>
    public void DrawChar(EncodedUnicode text, int glyphIndex, int x, int y, Color foreground, Color background,
        TextAttributes attributes = TextAttributes.None)
    {
        ArgumentNullException.ThrowIfNull(text);
        RequireSameContext(text);
        BufferDrawing.ValidateStyle(foreground, background, attributes);
        Use(NativeOperation.Mutation, (owner, handle) => text.Use(NativeOperation.Read, (_, source) =>
        {
            text.ValidateIndex(glyphIndex);
            ot_handle target = handle;
            ushort* fg = stackalloc ushort[4];
            ushort* bg = stackalloc ushort[4];
            Pack(fg, foreground);
            Pack(bg, background);
            owner.Check(Native.ot_buffer_draw_unicode(owner.Pointer, &target, null, &source, (uint)glyphIndex,
                x, y, fg, bg, (uint)attributes), "ot_buffer_draw_unicode", handle);
            return 0;
        }));
    }

    /// <summary>Fit by native display cells, clipping before the first glyph that would not fit.
    /// Width zero draws nothing; ellipsis is drawn only when text is truncated.</summary>
    public void DrawTextFit(string text, int x, int y, int width, Color foreground, Color? background = null,
        bool ellipsis = false, TextAttributes attributes = TextAttributes.None)
    {
        var draw = TextFitRecord(x, y, width, foreground, background, ellipsis, attributes);
        ArgumentNullException.ThrowIfNull(text);
        byte[] utf8 = width == 0 ? [] : Encode(text, nameof(text));
        Use(NativeOperation.Mutation, (owner, handle) =>
        {
            if (width != 0) TextCore(owner, handle, null, draw, utf8);
            return 0;
        });
    }

    /// <summary>Draw a grid at strictly increasing absolute cell offsets, including each trailing boundary.
    /// Custom characters are TL, TR, BL, BR, horizontal, vertical, top T, bottom T, left T, right T, cross.</summary>
    public void DrawGrid(ReadOnlySpan<int> columns, ReadOnlySpan<int> rows, Color foreground, Color background,
        bool drawInner = true, bool drawOuter = true, BorderStyle borderStyle = BorderStyle.Single,
        ReadOnlySpan<Rune> borderCharacters = default)
    {
        var options = BufferDrawing.GridOptions(columns, rows, foreground, background, drawInner, drawOuter,
            borderStyle, borderCharacters, ResourceContext.Native.State.RenderCellsMax);
        int[] ownedColumns = columns.ToArray(), ownedRows = rows.ToArray();
        Use(NativeOperation.Mutation, (owner, handle) =>
        {
            BufferDrawing.GridCore(owner, handle, options, ownedColumns, ownedRows);
            return 0;
        });
    }

    /// <summary>Draw native-endian 48-byte cells: four background floats, four foreground floats,
    /// a Unicode scalar as u32, and twelve padding bytes. Dimensions are source cells.</summary>
    public void DrawPackedBuffer(ReadOnlySpan<byte> data, int x, int y, int width, int height)
    {
        byte[] owned = BufferDrawing.PackedCells(data, width, height).ToArray();
        Use(NativeOperation.Mutation, (owner, handle) =>
        {
            BufferDrawing.PackedCore(owner, handle, owned, x, y, width, height);
            return 0;
        });
    }

    /// <summary>Draw 2×2 pixels per output cell. The whole row stride, including padding, is sampled.</summary>
    public void DrawSupersampleBuffer(ReadOnlySpan<byte> pixels, int x, int y, SupersampleFormat format, int bytesPerRow)
    {
        BufferDrawing.ValidateSupersample(pixels, format, bytesPerRow);
        byte[] owned = pixels.ToArray();
        Use(NativeOperation.Mutation, (owner, handle) =>
        {
            BufferDrawing.SupersampleCore(owner, handle, owned, x, y, format, bytesPerRow);
            return 0;
        });
    }

    /// <summary>Draw one grayscale sample per cell, or average complete 2×2 sample groups in supersampled mode.
    /// Width and height are source samples. Null colors use native defaults.</summary>
    public void DrawGrayscaleBuffer(ReadOnlySpan<float> intensities, int x, int y, int width, int height,
        Color? foreground = null, Color? background = null, bool supersampled = false)
    {
        float[] owned = BufferDrawing.GrayscaleSamples(intensities, width, height, foreground, background).ToArray();
        Use(NativeOperation.Mutation, (owner, handle) =>
        {
            BufferDrawing.GrayscaleCore(owner, handle, owned, x, y, width, height, foreground, background, supersampled);
            return 0;
        });
    }

    /// <summary>Transform the whole buffer regardless of clip or opacity.</summary>
    public void ApplyColorMatrix(ReadOnlySpan<float> matrix, float strength = 1, ColorMatrixChannel channel = ColorMatrixChannel.Both) =>
        ApplyMatrix(matrix, default, false, strength, channel);

    /// <summary>Transform cells selected by (x,y,weight) float triples regardless of clip or opacity.
    /// An empty mask selects no cells; native ignores incomplete triples and invalid coordinates.</summary>
    public void ApplyColorMatrix(ReadOnlySpan<float> matrix, ReadOnlySpan<float> mask, float strength = 1,
        ColorMatrixChannel channel = ColorMatrixChannel.Both) => ApplyMatrix(matrix, mask, true, strength, channel);

    private void ApplyMatrix(ReadOnlySpan<float> matrix, ReadOnlySpan<float> mask, bool hasMask, float strength, ColorMatrixChannel channel)
    {
        BufferDrawing.ValidateMatrix(matrix, mask, strength, channel, ResourceContext.Native.State.RenderCellsMax);
        float[] coefficients = matrix.ToArray(), cells = mask.ToArray();
        Use(NativeOperation.Mutation, (owner, target) =>
        {
            BufferDrawing.MatrixCore(owner, target, null, coefficients, cells, hasMask, strength, channel);
            return 0;
        });
    }

    /// <summary>Set whether this buffer's translucent cells blend when it is used as a composition source.</summary>
    public void SetRespectAlpha(bool enabled) => Use(NativeOperation.Mutation, (owner, handle) =>
    {
        ot_buffer_draw_alpha draw = ot_buffer_draw_alpha.Init();
        draw.header.operation = OT_BUFFER_DRAW_RESPECT_ALPHA;
        draw.enabled = enabled ? 1u : 0u;
        owner.Check(Native.ot_buffer_draw(owner.Pointer, &handle, null, &draw.header, null, null, 0, null, 0),
            "ot_buffer_draw respect alpha", handle);
        return 0;
    });

    /// <summary>Copy row-local style runs with display-cell widths. Continuations add width but no text.
    /// Uses native text fallback for images; link IDs are omitted from the base attributes.</summary>
    public IReadOnlyList<IReadOnlyList<CellSpan>> GetSpanLines()
    {
        CellFrame frame = Use(NativeOperation.Mutation, (owner, handle) => BufferCapture.Copy(owner, handle, widthMethod, rejectImages: false));
        IReadOnlyList<CellSpan>[] lines = new IReadOnlyList<CellSpan>[frame.Height];
        for (int y = 0; y < frame.Height; y++)
        {
            List<CellSpan> spans = [];
            StringBuilder text = new();
            int x = 0;
            while (x < frame.Width)
            {
                int start = x;
                Cell first = frame[x, y];
                TextAttributes attributes = BaseAttributes(first);
                text.Clear();
                do { text.Append(frame[x++, y].Text); }
                while (x < frame.Width && SameStyle(first, frame[x, y]));
                spans.Add(new(text.ToString(), x - start, first.Foreground, first.Background, attributes));
            }
            lines[y] = spans.AsReadOnly();
        }
        return Array.AsReadOnly(lines);
    }

    private static TextAttributes BaseAttributes(Cell cell) => (TextAttributes)((uint)cell.Attributes & 255u);

    private static bool SameStyle(Cell first, Cell second) => first.Foreground == second.Foreground &&
        first.Background == second.Background && BaseAttributes(first) == BaseAttributes(second);
}
