using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Renderables;

// Native line starts include logical newlines, but not soft-wrap separators. No string indexing
// or managed terminal-width calculation is involved in mapping frame cells to document offsets.
internal static class TextSelectionGeometry
{
    internal static uint OffsetAt(IReadOnlyList<TextLineInfo> lines, CellPoint point, uint length)
    {
        if (lines.Count == 0 || point.Y < 0) return 0;
        if (point.Y >= lines.Count) return length;
        TextLineInfo line = lines[point.Y];
        uint column = (uint)Math.Clamp(point.X, 0, (long)line.Width);
        if (column == line.Width && point.Y + 1 < lines.Count
            && lines[point.Y + 1].SourceLine == line.SourceLine)
            return Math.Min(length, lines[point.Y + 1].StartColumn);
        return Math.Min(length, line.StartColumn + column);
    }

    internal static CellRect Intersect(CellRect a, CellRect b)
    {
        int x = Math.Max(a.X, b.X), y = Math.Max(a.Y, b.Y);
        return new(x, y, Math.Max(0, Math.Min(a.X + a.Width, b.X + b.Width) - x),
            Math.Max(0, Math.Min(a.Y + a.Height, b.Y + b.Height) - y));
    }
}
