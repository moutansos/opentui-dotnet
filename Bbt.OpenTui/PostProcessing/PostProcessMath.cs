using System.Runtime.CompilerServices;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.PostProcessing;

internal static class PostProcessMath
{
    internal static double Finite(double value, [CallerArgumentExpression(nameof(value))] string? name = null) =>
        double.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(name);

    internal static double Luminance(Color color) => (0.299 * color.Red + 0.587 * color.Green + 0.114 * color.Blue) / 255;

    internal static Color Rgb(Color color, double red, double green, double blue) =>
        FrameColors.WithSamples(color, Color.FromValues(red, green, blue, color.Alpha / 255d));

    internal static Color Multiply(Color color, double scale) =>
        Rgb(color, color.Red * scale / 255, color.Green * scale / 255, color.Blue * scale / 255);

    internal static Color Add(Color color, double amount) =>
        Rgb(color, color.Red / 255d + amount, color.Green / 255d + amount, color.Blue / 255d + amount);

    // Animated effect instances use a bounded phase so repeated large elapsed times cannot
    // overflow. Each caller supplies the repeat period in animation-coordinate units.
    internal static double Advance(double phase, double elapsed, double speed, double period) =>
        (phase + (speed == 0 ? 0 : elapsed % (period / Math.Abs(speed)) * speed)) % period;

    internal static void AddMaskCell(Span<float> mask, ref int offset, int x, int y, float weight)
    {
        mask[offset++] = x;
        mask[offset++] = y;
        mask[offset++] = weight;
    }
}
