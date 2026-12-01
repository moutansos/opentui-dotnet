using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.PostProcessing.PostProcessMath;

namespace Bbt.OpenTui.PostProcessing;

/// <summary>Spreads brightness from luminous cells into nearby foregrounds and backgrounds.</summary>
public sealed class BloomEffect(double threshold = 0.8, double strength = 0.2, int radius = 2)
{
    public double Threshold { get; set; } = threshold;
    public double Strength { get; set; } = strength;
    public int Radius { get; set; } = radius;

    public void Apply(FrameDrawingSurface surface) => surface.WithColors(cells =>
    {
        double threshold = Math.Clamp(Finite(Threshold), 0, 1);
        double strength = Math.Max(0, Finite(Strength));
        int radius = Math.Max(0, Radius);
        if (radius <= 1 || strength == 0) return;
        double radiusSquared = (double)radius * radius;
        List<(int X, int Y, double Intensity)> bright = [];
        for (int y = 0; y < cells.Height; y++)
        for (int x = 0; x < cells.Width; x++)
        {
            int index = y * cells.Width + x;
            if (cells.IsImage(index)) continue;
            double light = Math.Max(Luminance(cells.Foreground[index]), Luminance(cells.Background[index]));
            if (light > threshold) bright.Add((x, y, (light - threshold) / (1 - threshold + 1e-6)));
        }

        foreach (var source in bright)
        {
            // Clip the loop to the frame first, even for a radius larger than the frame.
            int bottom = (int)Math.Min(cells.Height - 1, (long)source.Y + radius);
            int right = (int)Math.Min(cells.Width - 1, (long)source.X + radius);
            for (int y = Math.Max(0, source.Y - radius); y <= bottom; y++)
            for (int x = Math.Max(0, source.X - radius); x <= right; x++)
            {
                double dx = x - source.X, dy = y - source.Y;
                double distanceSquared = dx * dx + dy * dy;
                if (distanceSquared == 0 || distanceSquared >= radiusSquared) continue;
                int index = y * cells.Width + x;
                if (cells.IsImage(index)) continue;
                double amount = source.Intensity * strength * (1 - distanceSquared / radiusSquared);
                cells.Foreground[index] = Add(cells.Foreground[index], amount);
                cells.Background[index] = Add(cells.Background[index], amount);
            }
        }
    });
}
