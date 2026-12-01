using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.PostProcessing.PostProcessMath;

namespace Bbt.OpenTui.PostProcessing;

/// <summary>Brightens a horizontal band as it rolls across the frame.</summary>
public sealed class CrtRollingBarEffect(double speed = 0.5, double height = 0.15, double intensity = 0.3, double fadeDistance = 0.3)
{
    private double position;
    public double Speed { get; set; } = speed;
    public double Height { get; set; } = height;
    public double Intensity { get; set; } = intensity;
    public double FadeDistance { get; set; } = fadeDistance;

    public void Apply(FrameDrawingSurface surface, TimeSpan elapsed) => surface.WithColors(cells =>
    {
        double barHeight = Math.Clamp(Finite(Height), .01, .5) * cells.Height;
        double fade = Math.Clamp(Finite(FadeDistance), 0, 1) * barHeight;
        double intensity = Math.Clamp(Finite(Intensity), 0, 1);
        double cycle = cells.Height + barHeight * 2;
        double seconds = Math.Max(0, elapsed.TotalSeconds), speed = Finite(Speed);
        double next = position + seconds * speed;
        // Like the pin, take the signed remainder after adding the movement to the old position.
        // Reduce the movement first only when a finite speed overflows the intermediate result.
        position = double.IsFinite(next) ? next % cycle : Advance(position, seconds, speed, cycle);
        double center = position - fade, half = barHeight / 2 + fade;
        for (int y = 0; y < cells.Height; y++)
        {
            double normalizedDistance = Math.Abs(y - center) / half;
            if (normalizedDistance >= 1) continue;
            double factor = Math.Cos(normalizedDistance * Math.PI / 2);
            if (factor <= .001) continue;
            double gain = 1 + intensity * factor;
            for (int x = 0; x < cells.Width; x++)
            {
                int index = y * cells.Width + x;
                if (cells.IsImage(index)) continue;
                cells.Foreground[index] = Multiply(cells.Foreground[index], gain);
                cells.Background[index] = Multiply(cells.Background[index], gain);
            }
        }
    });
}
