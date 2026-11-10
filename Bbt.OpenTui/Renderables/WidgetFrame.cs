using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Renderables;

/// <summary>Native text/fill origins are unsigned. Trim fills and omit text starting outside the frame,
/// rather than slicing strings at guessed display columns. The buffer retains inherited clip and opacity.</summary>
internal readonly record struct WidgetFrame(OptimizedBuffer Buffer, int Width, int Height)
{
    internal void Fill(int x, int y, int width, int height, Color color)
    {
        if (color.Alpha == 0) return;
        int left = Math.Max(0, x), top = Math.Max(0, y);
        int right = (int)Math.Min((long)x + width, Width), bottom = (int)Math.Min((long)y + height, Height);
        if (right > left && bottom > top) Buffer.FillRect(left, top, right - left, bottom - top, color);
    }

    internal void Text(string text, int x, int y, Color color, Color? background = null)
    {
        if (text.Length > 0 && x >= 0 && y >= 0 && x < Width && y < Height) Buffer.DrawText(text, x, y, color, background);
    }
}
