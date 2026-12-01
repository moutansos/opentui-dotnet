using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.PostProcessing.PostProcessMath;

namespace Bbt.OpenTui.PostProcessing;

/// <summary>Adds an animated fire gradient to background colors.</summary>
public sealed class FlamesEffect(double scale = 0.03, double speed = 0.02, double intensity = 0.8, int? seed = null)
{
    private readonly PerlinNoise noise = new(seed);
    private double time;
    public double Scale { get; set; } = scale;
    public double Speed { get; set; } = speed;
    public double Intensity { get; set; } = intensity;

    public void Apply(FrameDrawingSurface surface, TimeSpan elapsed) => surface.WithColors(cells =>
    {
        double scale = Math.Max(.001, Finite(Scale)) % 512;
        double intensity = Math.Clamp(Finite(Intensity), 0, 1);
        time = Advance(time, Math.Max(0, elapsed.TotalMilliseconds), Math.Max(0, Finite(Speed)), 512);
        for (int y = 0; y < cells.Height; y++)
        {
            double heightFactor = 1 - y / (double)cells.Height;
            for (int x = 0; x < cells.Width; x++)
            {
                int index = y * cells.Width + x;
                if (cells.IsImage(index)) continue;
                double value = noise.Layered(x * scale * .5, (cells.Height - y) * scale, time * .5, time * 2, 3);
                double heat = value * heightFactor * intensity;
                if (heat <= 0) continue;
                var (r, g, b) = heat switch
                {
                    > .7 => (1d, 1d, .3 + (heat - .7) * 2.3),
                    > .4 => (1d, .5 + (heat - .4) * 1.67, 0d),
                    _ => (.3 + heat * 1.75, heat * .5, 0d)
                };
                Color bg = cells.Background[index];
                cells.Background[index] = Rgb(bg, Math.Max(bg.Red / 255d, r * heat),
                    Math.Max(bg.Green / 255d, g * heat), Math.Max(bg.Blue / 255d, b * heat));
            }
        }
    });
}
