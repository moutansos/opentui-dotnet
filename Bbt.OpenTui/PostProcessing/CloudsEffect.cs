using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.PostProcessing.PostProcessMath;

namespace Bbt.OpenTui.PostProcessing;

/// <summary>Darkens backgrounds with animated procedural cloud shadows.</summary>
public sealed class CloudsEffect(double scale = 0.02, double speed = 0.5, double density = 0.6,
    double darkness = 0.7, int? seed = null)
{
    private readonly PerlinNoise noise = new(seed);
    private double time;
    public double Scale { get; set; } = scale;
    public double Speed { get; set; } = speed;
    public double Density { get; set; } = density;
    public double Darkness { get; set; } = darkness;

    public void Apply(FrameDrawingSurface surface, TimeSpan elapsed) => surface.WithColors(cells =>
    {
        double scale = Math.Max(.001, Finite(Scale)) % 512;
        double threshold = 1 - Math.Clamp(Finite(Density), 0, 1);
        double darkness = Math.Clamp(Finite(Darkness), 0, 1);
        time = Advance(time, Math.Max(0, elapsed.TotalMilliseconds), Math.Max(0, Finite(Speed)), 2560);
        float[] mask = new float[checked(cells.Count * 3)];
        int offset = 0;
        for (int y = 0; y < cells.Height; y++)
        for (int x = 0; x < cells.Width; x++)
        {
            double value = noise.Layered(x * scale * .5, y * scale * .5, time * .5, time * .3, 4);
            AddMaskCell(mask, ref offset, x, y, (float)(Math.Max(0, value - threshold) * darkness));
        }
        cells.ApplyMatrix(ColorMatrices.Zero, mask, true, 1, ColorMatrixChannel.Background);
    });
}
