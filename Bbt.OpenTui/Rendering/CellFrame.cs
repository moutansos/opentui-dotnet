using System.Collections.ObjectModel;

namespace Bbt.OpenTui.Rendering;

public readonly record struct Cell(string Text, Color Foreground, Color Background, TextAttributes Attributes, bool IsContinuation);

/// <summary>Immutable managed copy, independent of native lifetime.</summary>
public sealed class CellFrame
{
    public int Width { get; }
    public int Height { get; }
    public ReadOnlyCollection<Cell> Cells { get; }

    internal CellFrame(int width, int height, Cell[] cells)
    {
        Width = width; Height = height; Cells = Array.AsReadOnly(cells);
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
