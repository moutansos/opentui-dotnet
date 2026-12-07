using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Renderables;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Rendering;

/// <summary>Measure and draw a single run of bitmap glyphs in terminal cells.</summary>
public static class ASCIIFont
{
    /// <summary>Returns the unclipped cell dimensions. Empty text has zero width and the face's height.</summary>
    public static (int Width, int Height) MeasureText(string text, ASCIIFontFace font)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(font);
        int width = 0;
        for (int i = 0; i < text.Length; i++)
            width = checked(width + font.Advance(text[i], i + 1 < text.Length));
        return (width, font.Height);
    }

    /// <summary>Draws the ink cells with native clipping and alpha blending, leaving gaps untouched.
    /// The palette defaults to white; missing bands use its first color. The default ink background is black.</summary>
    public static void Draw(OptimizedBuffer buffer, string text, ASCIIFontFace font, int x = 0, int y = 0,
        IReadOnlyList<Color>? colors = null, Color? background = null)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(font);
        Color[] palette = colors is null || colors.Count == 0 ? [Color.White] : [.. colors];
        foreach (Color color in palette) color.ValidatePacked(nameof(colors));
        Color paper = background ?? Color.Black;
        paper.ValidatePacked(nameof(background));
        DrawBuffer(buffer, font, text, x, y, palette, paper);
    }

    internal static unsafe void DrawBuffer(OptimizedBuffer buffer, ASCIIFontFace face, string text, int x, int y, IReadOnlyList<Color> colors,
        Color background, Highlight? highlight = null) => buffer.Use(NativeOperation.Mutation, (owner, handle) =>
    {
        face.Draw(text, x, y, new(0, 0, buffer.Width, buffer.Height), colors, background,
            (column, row, scalar, fg, bg) => BufferDrawing.CellCore(owner, handle,
                BufferDrawing.CellRecord(OT_BUFFER_DRAW_CELL_BLEND, column, row, scalar, fg, bg, TextAttributes.None)), highlight);
        return 0;
    });

    internal readonly record struct Highlight(int Start, int End, Color? Foreground, Color? Background);
}
