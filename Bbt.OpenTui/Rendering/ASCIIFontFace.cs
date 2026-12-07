using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Rendering;

/// <summary>An immutable, reusable bitmap font face for single-run terminal art.</summary>
public sealed partial class ASCIIFontFace
{
    private readonly record struct Ink(int X, int Y, Rune Scalar, int Band);
    private sealed record Glyph(int Width, int InkWidth, Ink[] Cells);

    private readonly Dictionary<char, Glyph> glyphs = new();
    private readonly int spacing, fallbackWidth;

    /// <summary>The height of every glyph in cells.</summary>
    public int Height { get; }

    /// <summary>Creates a face from glyph rows, which are read once and not retained.
    /// Each glyph has exactly <paramref name="height"/> rows. The first row sets its
    /// width and must occupy at least one cell. Use single-cell BMP characters for ink,
    /// ASCII spaces for empty cells, and optional <c>&lt;c2&gt;ink&lt;/c2&gt;</c> tags for
    /// one-based palette bands (plain ink uses band 1). Tags must close on the same row.
    /// Keys are matched by uppercase UTF-16 unit. The required space glyph supplies the
    /// width of unknown units, which draw no ink and get no additional letter spacing.</summary>
    public ASCIIFontFace(int height, int letterSpacing, IReadOnlyDictionary<char, string[]> glyphs)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegative(letterSpacing);
        ArgumentNullException.ThrowIfNull(glyphs);
        Height = height;
        spacing = letterSpacing;
        foreach ((char key, string[] rows) in glyphs)
        {
            if (char.IsSurrogate(key) || rows is null || rows.Length != height)
                throw new ArgumentException("Each glyph must have a single BMP key and the specified number of rows.", nameof(glyphs));
            Glyph glyph = ParseGlyph(rows);
            if (glyph.Width > int.MaxValue - spacing)
                throw new ArgumentException("A glyph width plus letter spacing exceeds the supported cell count.", nameof(glyphs));
            if (!this.glyphs.TryAdd(Uppercase(key), glyph))
                throw new ArgumentException("Glyph keys must be unique when uppercased.", nameof(glyphs));
        }
        if (!this.glyphs.TryGetValue(' ', out Glyph? space))
            throw new ArgumentException("A space glyph is required to measure unknown characters.", nameof(glyphs));
        fallbackWidth = space.Width;
    }

    private static Glyph ParseGlyph(string[] rows)
    {
        List<Ink> cells = [];
        int width = 0, inkWidth = 0;
        for (int y = 0; y < rows.Length; y++)
        {
            string source = rows[y] ?? throw new ArgumentException("Glyph rows cannot be null.", "glyphs");
            int previous = 0, x = 0;
            foreach (Match match in ColorTag().Matches(source))
            {
                if (!int.TryParse(match.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int band) || band == 0)
                    throw new ArgumentException("Glyph palette bands must be positive integers.", "glyphs");
                Add(source.AsSpan(previous, match.Index - previous), 0);
                Add(match.Groups[2].ValueSpan, band - 1);
                previous = match.Index + match.Length;
            }
            Add(source.AsSpan(previous), 0);
            if (y == 0) width = x;

            void Add(ReadOnlySpan<char> text, int band)
            {
                foreach (char scalar in text)
                {
                    if (char.IsSurrogate(scalar) || char.IsControl(scalar))
                        throw new ArgumentException("Glyph rows must use single-cell BMP ink or ASCII spaces.", "glyphs");
                    if (scalar != ' ')
                    {
                        cells.Add(new(x, y, new Rune(scalar), band));
                        inkWidth = Math.Max(inkWidth, x + 1);
                    }
                    x++;
                }
            }
        }
        // The upstream format measures the first row, even when later rows have more ink.
        if (width == 0) throw new ArgumentException("A glyph's first row must occupy at least one cell.", "glyphs");
        return new(width, inkWidth, cells.ToArray());
    }

    // The upstream renderer uppercases one UTF-16 unit at a time. Invariant .NET casing preserves dotless i.
    private static char Uppercase(char character) => character == '\u0131' ? 'I' : char.ToUpperInvariant(character);

    private Glyph? Find(char character) => glyphs.GetValueOrDefault(Uppercase(character));

    internal int Advance(char character, bool hasNext) => Advance(Find(character), hasNext);

    private int Advance(Glyph? glyph, bool hasNext) => glyph is null ? fallbackWidth : glyph.Width + (hasNext ? spacing : 0);

    // The rectangle comes from the buffer dimensions or the native recording slot. This only
    // culls commands; checked scalar draw still owns scissor, opacity and composition.
    internal void Draw(string text, int x, int y, CellRect clip, IReadOnlyList<Color> palette, Color background,
        Action<int, int, Rune, Color, Color> draw, ASCIIFont.Highlight? highlight = null, CellPoint? reserved = null)
    {
        long right = (long)clip.X + clip.Width, bottom = (long)clip.Y + clip.Height;
        if (clip.Width <= 0 || clip.Height <= 0 || y >= bottom || (long)y + Height <= clip.Y) return;
        long column = x;
        for (int index = 0; index < text.Length && column < right; index++)
        {
            Glyph? glyph = Find(text[index]);
            if (glyph is not null && column + glyph.InkWidth > clip.X)
            {
                ASCIIFont.Highlight? selected = highlight is { } h && index >= h.Start && index < h.End ? h : null;
                Color paper = selected?.Background ?? background;
                foreach (Ink ink in glyph.Cells)
                {
                    long inkX = column + ink.X, inkY = (long)y + ink.Y;
                    if (inkX < clip.X || inkX >= right || inkY < clip.Y || inkY >= bottom) continue;
                    if (reserved is { } cell && inkX == cell.X && inkY == cell.Y) continue;
                    Color foreground = selected?.Foreground ?? palette[ink.Band < palette.Count ? ink.Band : 0];
                    draw((int)inkX, (int)inkY, ink.Scalar, foreground, paper);
                }
            }
            column += Advance(glyph, index + 1 < text.Length);
        }
    }

    [GeneratedRegex("<c([0-9]+)>(.*?)</c[0-9]+>", RegexOptions.CultureInvariant)]
    private static partial Regex ColorTag();
}
