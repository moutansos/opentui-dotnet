using System.Text;
using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.PostProcessing.PostProcessMath;

namespace Bbt.OpenTui.PostProcessing;

/// <summary>Filters for a finished native frame.</summary>
public static class PostProcessFilters
{
    public const string AsciiRamp = " .'`^\"\",:;Il!i><~+_-?][}{1)(|\\/tfjrxnuvczXYUJCLQ0OZmwqpdbkhao*#MW&8%B@$";

    /// <summary>Multiplies every nth row's background; the first row is row zero.</summary>
    public static void ApplyScanlines(FrameDrawingSurface surface, float strength = 0.8f, int step = 2)
    {
        ArgumentNullException.ThrowIfNull(surface);
        Finite(strength);
        if (strength == 1 || step < 1) return;
        surface.WithColors(cells =>
        {
            float[] mask = new float[checked(3 * cells.Width * (1 + (cells.Height - 1) / step))];
            int offset = 0;
            for (long y = 0; y < cells.Height; y += step)
                for (int x = 0; x < cells.Width; x++) AddMaskCell(mask, ref offset, x, (int)y, 1);
            cells.ApplyMatrix(ColorMatrices.Gain(strength), mask, true, 1, ColorMatrixChannel.Background);
        });
    }

    public static void ApplyInvert(FrameDrawingSurface surface, float strength = 1)
    {
        ArgumentNullException.ThrowIfNull(surface);
        surface.ApplyColorMatrix(ColorMatrices.Invert, strength);
    }

    /// <summary>Adds independent gain noise per cell. A seed repeats the same pattern on each call.</summary>
    public static void ApplyNoise(FrameDrawingSurface surface, float strength = 0.1f, int? seed = null)
    {
        ArgumentNullException.ThrowIfNull(surface);
        Finite(strength);
        if (strength == 0) return;
        Random random = seed is { } value ? new(value) : Random.Shared;
        surface.WithColors(cells =>
        {
            float[] mask = new float[checked(cells.Count * 3)];
            int offset = 0;
            for (int y = 0; y < cells.Height; y++)
                for (int x = 0; x < cells.Width; x++) AddMaskCell(mask, ref offset, x, y, (float)(random.NextDouble() * 2 - 1));
            cells.ApplyMatrix(ColorMatrices.Gain(1 + strength), mask, true, 1, ColorMatrixChannel.Both);
        });
    }

    /// <summary>Samples red and blue foreground channels at opposing horizontal offsets.</summary>
    public static void ApplyChromaticAberration(FrameDrawingSurface surface, double strength = 1)
    {
        ArgumentNullException.ThrowIfNull(surface);
        Finite(strength);
        if (strength == 0) return;
        surface.WithColors(cells =>
        {
            double centerX = cells.Width / 2d, centerY = cells.Height / 2d;
            double scale = strength / Math.Max(centerX, centerY);
            Color[] row = new Color[cells.Width];
            for (int y = 0; y < cells.Height; y++)
            {
                int start = y * cells.Width;
                Span<Color> fg = cells.Foreground.Slice(start, cells.Width);
                fg.CopyTo(row);
                double dy = y - centerY;
                int anchor = 0;
                for (int x = 0; x < fg.Length; x++)
                {
                    if (!cells.IsContinuation(start + x)) anchor = x;
                    if (cells.IsImage(start + x)) continue;
                    double dx = anchor - centerX;
                    double offset = Math.Floor(Math.Sqrt(dx * dx + dy * dy) * scale + .5);
                    int red = (int)Math.Clamp(anchor - offset, 0, fg.Length - 1);
                    int blue = (int)Math.Clamp(anchor + offset, 0, fg.Length - 1);
                    fg[x] = FrameColors.WithSamples(row[x], Color.Rgb(row[red].Red, row[anchor].Green, row[blue].Blue, row[x].Alpha));
                }
            }
        });
    }

    /// <summary>Maps background luminance to a printable ASCII ramp. Tagged and linked cells keep their glyphs.</summary>
    public static void ApplyAsciiArt(FrameDrawingSurface surface, string ramp = AsciiRamp,
        Color? foreground = null, Color? background = null)
    {
        ArgumentNullException.ThrowIfNull(surface);
        ArgumentException.ThrowIfNullOrEmpty(ramp);
        foreach (char c in ramp)
            if (c is < ' ' or > '~') throw new ArgumentException("The ramp must contain printable ASCII characters.", nameof(ramp));
        Color ink = foreground ?? Color.White, paper = background ?? Color.Black;
        surface.WithColors(cells =>
        {
            for (int y = 0; y < cells.Height; y++)
            for (int x = 0; x < cells.Width; x++)
            {
                int index = y * cells.Width + x;
                if (!cells.IsUnlinkedScalar(index)) continue;
                int tone = Math.Min(ramp.Length - 1, (int)(Luminance(cells.Background[index]) * ramp.Length));
                cells.SetCell(x, y, new Rune(ramp[tone]), cells.Foreground[index], cells.Background[index], cells.Attributes(index));
            }
            cells.ApplyMatrix(SolidColor(ink), default, false, 1, ColorMatrixChannel.Foreground);
            cells.ApplyMatrix(SolidColor(paper), default, false, 1, ColorMatrixChannel.Background);
        });
    }

    private static float[] SolidColor(Color color) =>
        [0, 0, 0, color.Red / 255f, 0, 0, 0, color.Green / 255f, 0, 0, 0, color.Blue / 255f, 0, 0, 0, 1];

    /// <summary>Adds brightness times alpha to each RGB sample.</summary>
    public static void ApplyBrightness(FrameDrawingSurface surface, float brightness = 0, ReadOnlySpan<float> mask = default)
    {
        ArgumentNullException.ThrowIfNull(surface);
        Finite(brightness);
        if (brightness == 0) return;
        ReadOnlySpan<float> matrix = [1, 0, 0, brightness, 0, 1, 0, brightness, 0, 0, 1, brightness, 0, 0, 0, 1];
        ApplyOptionalMask(surface, matrix, mask);
    }

    public static void ApplyGain(FrameDrawingSurface surface, float gain = 1, ReadOnlySpan<float> mask = default)
    {
        ArgumentNullException.ThrowIfNull(surface);
        Finite(gain);
        if (gain != 1) ApplyOptionalMask(surface, ColorMatrices.Gain(Math.Max(0, gain)), mask);
    }

    /// <summary>Adjusts saturation. As in OpenTUI 0.8.4, zero and one are no-ops; use the grayscale matrix explicitly.</summary>
    public static void ApplySaturation(FrameDrawingSurface surface, float strength = 1, ReadOnlySpan<float> mask = default)
    {
        ArgumentNullException.ThrowIfNull(surface);
        Finite(strength);
        if (strength is 0 or 1) return;
        float s = Math.Max(0, strength);
        float r = .299f * (1 - s), g = .587f * (1 - s), b = .114f * (1 - s);
        ReadOnlySpan<float> matrix = [r + s, g, b, 0, r, g + s, b, 0, r, g, b + s, 0, 0, 0, 0, 1];
        ApplyOptionalMask(surface, matrix, mask);
    }

    private static void ApplyOptionalMask(FrameDrawingSurface surface, ReadOnlySpan<float> matrix, ReadOnlySpan<float> mask)
    {
        if (mask.IsEmpty) surface.ApplyColorMatrix(matrix);
        else surface.ApplyColorMatrix(matrix, mask);
    }
}
