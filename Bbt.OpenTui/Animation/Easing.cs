namespace Bbt.OpenTui.Animation;

/// <summary>The numeric easing curves from OpenTUI 0.8.4.</summary>
public enum Easing
{
    Linear, InQuad, OutQuad, InOutQuad, InExpo, OutExpo, InOutSine, OutBounce,
    OutElastic, InBounce, InCirc, OutCirc, InOutCirc, InBack, OutBack, InOutBack,
}

internal static class EasingCurves
{
    private const double Back = 1.70158;
    private const double InOutBack = Back * 1.525;

    internal static double Evaluate(Easing easing, double t)
    {
        if (t <= 0) return 0;
        if (t >= 1) return 1;
        return easing switch
        {
            Easing.Linear => t,
            Easing.InQuad => t * t,
            Easing.OutQuad => t * (2 - t),
            Easing.InOutQuad => t < 0.5 ? 2 * t * t : 1 - Square(2 - 2 * t) / 2,
            Easing.InExpo => Math.Pow(2, 10 * (t - 1)),
            Easing.OutExpo => 1 - Math.Pow(2, -10 * t),
            Easing.InOutSine => (1 - Math.Cos(Math.PI * t)) / 2,
            Easing.OutBounce => Bounce(t),
            Easing.OutElastic => Math.Pow(2, -10 * t) * Math.Sin((t * 10 - 0.75) * (2 * Math.PI / 3)) + 1,
            Easing.InBounce => 1 - Bounce(1 - t),
            Easing.InCirc => 1 - Math.Sqrt(1 - Square(t)),
            Easing.OutCirc => Math.Sqrt(1 - Square(t - 1)),
            Easing.InOutCirc => t < 0.5 ? (1 - Math.Sqrt(1 - Square(2 * t))) / 2 : (Math.Sqrt(1 - Square(2 - 2 * t)) + 1) / 2,
            Easing.InBack => Square(t) * ((Back + 1) * t - Back),
            Easing.OutBack => Square(t - 1) * ((Back + 1) * (t - 1) + Back) + 1,
            Easing.InOutBack => t < 0.5
                ? Square(2 * t) * ((InOutBack + 1) * 2 * t - InOutBack) / 2
                : (Square(2 * t - 2) * ((InOutBack + 1) * (2 * t - 2) + InOutBack) + 2) / 2,
            _ => throw new ArgumentOutOfRangeException(nameof(easing)),
        };
    }

    private static double Square(double value) => value * value;

    private static double Bounce(double t)
    {
        const double scale = 7.5625, divisor = 2.75;
        if (t < 1 / divisor) return scale * Square(t);
        if (t < 2 / divisor) return scale * Square(t - 1.5 / divisor) + 0.75;
        if (t < 2.5 / divisor) return scale * Square(t - 2.25 / divisor) + 0.9375;
        return scale * Square(t - 2.625 / divisor) + 0.984375;
    }
}
