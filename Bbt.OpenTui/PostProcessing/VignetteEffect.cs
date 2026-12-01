using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.PostProcessing.PostProcessMath;

namespace Bbt.OpenTui.PostProcessing;

/// <summary>Darkens colors toward the edges of the frame.</summary>
public sealed class VignetteEffect(float strength = 0.5f)
{
    public float Strength { get; set; } = strength;

    public void Apply(FrameDrawingSurface surface) => surface.WithColors(cells =>
    {
        float strength = (float)Math.Max(0, Finite(Strength));
        double cx = cells.Width / 2d, cy = cells.Height / 2d;
        double maxDistanceSquared = cx * cx + cy * cy;
        float[] mask = new float[checked(cells.Count * 3)];
        int offset = 0;
        for (int y = 0; y < cells.Height; y++)
        {
            double dy = y - cy;
            for (int x = 0; x < cells.Width;)
            {
                int end = x + 1;
                // As in the pin, keep adjacent pooled text at one attenuation to
                // avoid introducing terminal style boundaries inside a shaped run.
                if (cells.IsGrapheme(y * cells.Width + x))
                    while (end < cells.Width && cells.IsGrapheme(y * cells.Width + end)) end++;
                double dx = x + (end - x) / 2 - cx;
                float weight = (float)((dx * dx + dy * dy) / maxDistanceSquared * strength);
                while (x < end) AddMaskCell(mask, ref offset, x++, y, weight);
            }
        }
        cells.ApplyMatrix(ColorMatrices.Zero, mask, true, 1, ColorMatrixChannel.Both);
    });
}
