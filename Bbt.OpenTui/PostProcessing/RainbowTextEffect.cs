using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.PostProcessing.PostProcessMath;

namespace Bbt.OpenTui.PostProcessing;

/// <summary>Cycles white and near-white foregrounds through a diagonal HSV wave.</summary>
public sealed class RainbowTextEffect(double speed = 0.01, double saturation = 1, double value = 1, double repeats = 3)
{
    private const double Angle = 25 * Math.PI / 180;
    private double time;
    public double Speed { get; set; } = speed;
    public double Saturation { get; set; } = saturation;
    public double Value { get; set; } = value;
    public double Repeats { get; set; } = repeats;

    public void Apply(FrameDrawingSurface surface, TimeSpan elapsed) => surface.WithColors(cells =>
    {
        double repeats = Math.Max(.1, Finite(Repeats));
        double saturation = Math.Clamp(Finite(Saturation), 0, 1), value = Math.Clamp(Finite(Value), 0, 1);
        time = Advance(time, Math.Max(0, elapsed.TotalMilliseconds), Math.Max(0, Finite(Speed)), 10);
        double cos = Math.Cos(Angle), sin = Math.Sin(Angle);
        double maxProjection = cells.Width * cos + cells.Height * sin;
        for (int y = 0; y < cells.Height; y++)
        {
            int row = y * cells.Width, anchor = 0;
            for (int x = 0; x < cells.Width; x++)
            {
                int index = row + x;
                if (!cells.IsContinuation(index)) anchor = x;
                if (cells.IsImage(index)) continue;
                Color ink = cells.Foreground[index];
                if (ink.Red < 230 || ink.Green < 230 || ink.Blue < 230) continue;
                double projection = anchor * cos + y * sin;
                double hue = ((projection / maxProjection * repeats) % 1 + time * .1) % 1;
                cells.Foreground[index] = FrameColors.WithSamples(ink, Color.FromHsv(hue * 360, saturation, value, ink.Alpha / 255d));
            }
        }
    });
}
