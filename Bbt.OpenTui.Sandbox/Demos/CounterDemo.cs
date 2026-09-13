namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class CounterDemo : Demo
{
    public override string Title => "Live counter";
    public override string Description => "Rewrites one green line every 50 ms, the smallest possible live status display.";

    /// <summary>Upstream's counter example paints the line with #00FF00.</summary>
    private static readonly Color CounterGreen = Color.Rgb(0, 255, 0);

    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(50);

    public override void Run(DemoHost host)
    {
        if (!host.RequireSize(32, 6)) { Ui.WaitForExit(host); return; }

        // Local state, reset on every run: leaving and reentering starts from zero again.
        int count = 0;
        while (true)
        {
            int shown = count++;
            host.Render(buffer =>
            {
                Ui.Chrome(buffer, host, Title, "any key returns to the menu");
                // Redrawing the whole line keeps it correct as the count gains digits.
                buffer.DrawText(Ui.Fit($"{shown} tests passed...", host.Width - 2), 1, 2, CounterGreen);
                if (host.Height > 5)
                    buffer.DrawText(Ui.Fit($"one increment per frame, {Interval.TotalMilliseconds:0} ms apart", host.Width - 2), 1, 4, Palette.Muted);
            });

            // Any key ends the loop interactively; headless runs stop when the frame budget is spent.
            if (!host.NextFrame(Interval)) return;
        }
    }
}
