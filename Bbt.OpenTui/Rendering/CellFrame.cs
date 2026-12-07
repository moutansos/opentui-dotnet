using System.Collections.ObjectModel;

namespace Bbt.OpenTui.Rendering;

public readonly record struct Cell(string Text, Color Foreground, Color Background, TextAttributes Attributes, bool IsContinuation)
{
    /// <summary>Context-local link ID, or zero. A copied cell does not retain the URL's native lifetime.</summary>
    public uint LinkId => (uint)Attributes >> 8;

    /// <summary>The captured native buffer marks this cell as an image placement. Text is its native
    /// resolved glyph (often a space before encoding). No pixel data or terminal upload state is captured.</summary>
    public bool IsImage { get; init; }
}

/// <summary>Immutable managed copy, independent of native lifetime.</summary>
public sealed class CellFrame
{
    public int Width { get; }
    public int Height { get; }
    public string NativeVersion { get; }
    public string Rid { get; }
    public WidthMethod WidthMethod { get; }
    public ReadOnlyCollection<Cell> Cells { get; }

    internal CellFrame(int width, int height, Cell[] cells, string nativeVersion, string rid, WidthMethod widthMethod)
    {
        OptimizedBuffer.Dimensions(width, height);
        if (cells.Length != checked(width * height)) throw new ArgumentException("Cell count must match dimensions.", nameof(cells));
        Width = width; Height = height; Cells = Array.AsReadOnly(cells);
        NativeVersion = nativeVersion; Rid = rid; WidthMethod = widthMethod;
    }

    public Cell this[int x, int y]
    {
        get
        {
            if ((uint)x >= Width || (uint)y >= Height) throw new ArgumentOutOfRangeException(nameof(x), "Cell is outside the frame.");
            return Cells[y * Width + x];
        }
    }

    public string GetText(int x, int y, int width)
    {
        if (width < 0 || x < 0 || x > Width || width > Width - x || (uint)y >= Height) throw new ArgumentOutOfRangeException(nameof(width));
        return string.Concat(Enumerable.Range(x, width).Select(column => this[column, y].Text));
    }

    public string ToPlainText(bool trimTrailingSpaces = false) =>
        string.Join("\n", Enumerable.Range(0, Height)
                .Select(y => trimTrailingSpaces ? GetText(0, y, Width).TrimEnd(' ') : GetText(0, y, Width)));
}
