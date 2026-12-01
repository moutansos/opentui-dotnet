using System.Text;
using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.PostProcessing.PostProcessMath;

namespace Bbt.OpenTui.PostProcessing;

/// <summary>Glitches rows by shifting, flipping or recoloring them. Movement is limited to printable, unlinked ASCII rows.</summary>
public sealed class DistortionEffect(int? seed = null)
{
    private readonly Random random = seed is { } value ? new(value) : new();
    private readonly List<Glitch> active = [];
    private double durationRemaining;

    public double GlitchChancePerSecond { get; set; } = .5;
    public int MaxGlitchLines { get; set; } = 3;
    public TimeSpan MinGlitchDuration { get; set; } = TimeSpan.FromSeconds(.05);
    public TimeSpan MaxGlitchDuration { get; set; } = TimeSpan.FromSeconds(.2);
    public int MaxShiftAmount { get; set; } = 10;
    public double ShiftFlipRatio { get; set; } = .6;
    public double ColorGlitchChance { get; set; } = .2;

    public void Apply(FrameDrawingSurface surface, TimeSpan elapsed) => surface.WithColors(cells =>
    {
        double seconds = Math.Max(0, elapsed.TotalSeconds);
        durationRemaining -= seconds;
        if (durationRemaining <= 0) active.Clear();

        double chance = Math.Max(0, Finite(GlitchChancePerSecond));
        if (active.Count == 0 && MaxGlitchLines > 0 && random.NextDouble() < chance * seconds)
            StartGlitch(cells.Height);

        RowCell[]? row = null;
        foreach (Glitch glitch in active)
        {
            if (glitch.Row >= cells.Height) continue;
            if (glitch.Kind == GlitchKind.Color)
            {
                Recolor(cells, glitch.Row);
                continue;
            }
            int start = glitch.Row * cells.Width;
            int end = start + cells.Width;
            int index = start;
            // Checked scalar draws can preserve the colors and styles of a plain row. They
            // cannot reconstruct arbitrary pooled identities, and a wrap/flip can split a glyph.
            while (index < end && cells.IsPlainAscii(index)) index++;
            if (index != end) continue;
            row ??= new RowCell[cells.Width];
            for (int x = 0; x < row.Length; x++)
                row[x] = new(cells.PlainCharacter(start + x), cells.Foreground[start + x],
                    cells.Background[start + x], cells.Attributes(start + x));

            int shift = glitch.Shift % row.Length;
            for (int x = 0; x < row.Length; x++)
            {
                long source = glitch.Kind == GlitchKind.Flip ? row.Length - 1 - x : ((long)x - shift + row.Length) % row.Length;
                RowCell cell = row[(int)source];
                cells.SetCell(x, glitch.Row, cell.Character, cell.Foreground, cell.Background, cell.Style);
            }
        }
    });

    private void StartGlitch(int height)
    {
        double min = Math.Max(0, MinGlitchDuration.TotalSeconds);
        double max = Math.Max(min, MaxGlitchDuration.TotalSeconds);
        double colorChance = Math.Clamp(Finite(ColorGlitchChance), 0, 1);
        double shiftChance = Math.Clamp(Finite(ShiftFlipRatio), 0, 1);
        int maxShift = Math.Max(0, MaxShiftAmount);

        durationRemaining = min + random.NextDouble() * (max - min);
        int count = 1 + (int)(random.NextDouble() * Math.Min(MaxGlitchLines, height));
        HashSet<int> lines = [];
        for (int i = 0; i < count; i++)
        {
            int y = (int)(random.NextDouble() * height);
            double roll = random.NextDouble();
            GlitchKind kind;
            int shift = 0;
            if (roll < colorChance) kind = GlitchKind.Color;
            else if ((roll - colorChance) / (1 - colorChance) < shiftChance)
            {
                kind = GlitchKind.Shift;
                shift = (int)Math.Floor((random.NextDouble() * 2 - 1) * maxShift);
            }
            else kind = GlitchKind.Flip;
            if (lines.Add(y)) active.Add(new(y, kind, shift));
        }
    }

    private void Recolor(FrameColors cells, int y)
    {
        int start = (int)(random.NextDouble() * cells.Width);
        int length = 1 + (int)(random.NextDouble() * (cells.Width - start));
        if (random.NextDouble() < .2) length = 1 + (int)(random.NextDouble() * (cells.Width / 4d));
        int row = y * cells.Width;
        for (int x = start; x < start + Math.Min(length, cells.Width - start); x++)
        {
            int index = row + x;
            if (cells.IsImage(index)) continue;
            var (fg, bg) = GlitchColors();
            cells.Foreground[index] = FrameColors.WithSamples(cells.Foreground[index], fg with { PackedAlpha = cells.Foreground[index].Alpha });
            cells.Background[index] = FrameColors.WithSamples(cells.Background[index], bg with { PackedAlpha = cells.Background[index].Alpha });
        }
    }

    private (Color Foreground, Color Background) GlitchColors()
    {
        double mode = random.NextDouble();
        if (mode < .33) return (RandomColor(), RandomColor());
        if (mode >= .66)
        {
            byte r = Contrast(), g = Contrast(), b = Contrast();
            return (Color.Rgb(r, g, b), Color.Rgb((byte)(255 - r), (byte)(255 - g), (byte)(255 - b)));
        }

        double emphasis = random.NextDouble();
        var (red, green, blue) = emphasis switch
        {
            < .25 => (random.NextDouble(), 0d, 0d),
            < .5 => (0d, random.NextDouble(), 0d),
            < .75 => (0d, 0d, random.NextDouble()),
            _ => random.NextDouble() switch
            {
                < .33 => (1d, 0d, 1d),
                < .66 => (0d, 1d, 1d),
                _ => (1d, 1d, 0d)
            }
        };
        Color fg = Color.FromValues(red, green, blue);
        Color bg = random.NextDouble() < .5 ? Color.FromValues(1 - red, 1 - green, 1 - blue)
            : Color.FromValues(red * Darken(), green * Darken(), blue * Darken());
        return (fg, bg);
    }

    private Color RandomColor() => Color.FromValues(random.NextDouble(), random.NextDouble(), random.NextDouble());
    private byte Contrast() => random.NextDouble() > .5 ? (byte)255 : (byte)0;
    private double Darken() => random.NextDouble() * .5 + .2;

    private enum GlitchKind { Shift, Flip, Color }
    private readonly record struct Glitch(int Row, GlitchKind Kind, int Shift);
    private readonly record struct RowCell(Rune Character, Color Foreground, Color Background, TextAttributes Style);
}
