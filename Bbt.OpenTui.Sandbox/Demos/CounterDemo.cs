namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class CounterDemo : Demo
{
    public override string Title => "Live counter";
    public override string Description => "Redraws one green line with a rising count, ported from the upstream React counter example.";

    /// <summary>Upstream's counter example paints the line with #00FF00.</summary>
    private static readonly Color CounterGreen = Color.Rgb(0, 255, 0);

    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(50);

    public override void Run(DemoHost host)
    {
        if (!host.RequireSize(30, 4)) { Ui.WaitForExit(host); return; }

        // Local state, so leaving the demo and reentering counts from zero again.
        int count = 0;
        while (host.NextFrame(Interval))
        {
            host.Render(buffer =>
            {
                Ui.Chrome(buffer, host, Title, "any key returns to the menu");
                // Redrawing the whole line keeps it correct as the count gains digits.
                buffer.DrawText(Ui.Fit($"{count} tests passed...", host.Width - 2), 1, 2, CounterGreen);
            });
            count++;
        }
    }
}
