namespace Bbt.OpenTui;

public enum PaletteDetectionStatus { Idle, Detecting, Cached }

public enum ThemeMode { Dark = 1, Light }

/// <summary>The full terminal window size in pixels, independent of its viewport in cells.</summary>
public sealed record PixelResolution(int Width, int Height);

/// <summary>Terminal color replies. A null entry means the terminal did not report that color.</summary>
public sealed class TerminalPalette
{
    private readonly Color?[] special;

    internal TerminalPalette(Color?[] palette, Color?[] special)
    {
        Palette = Array.AsReadOnly(palette);
        this.special = special;
    }

    public IReadOnlyList<Color?> Palette { get; }
    public Color? DefaultForeground => special[10];
    public Color? DefaultBackground => special[11];
    public Color? CursorColor => special[12];
    public Color? MouseForeground => special[13];
    public Color? MouseBackground => special[14];
    public Color? TekForeground => special[15];
    public Color? TekBackground => special[16];
    public Color? HighlightBackground => special[17];
    public Color? HighlightForeground => special[19];

    internal TerminalPalette ForSize(int count) => count == Palette.Count ? this : new(Palette.Take(count).ToArray(), special);
}
