namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class ClipOpacityDemo : IDemo
{
    public string Title => "Animated clipping and opacity";
    public string Description => "Multi-frame loop: a moving scissor rect and an opacity stack blended by the native buffer.";

    public void Run(DemoHost host)
    {
        if (!host.RequireSize(52, 16))
        {
            Ui.WaitForExit(host);
            return;
        }

        int frame = 0;
        while (host.NextFrame(TimeSpan.FromMilliseconds(70)))
        {
            int step = frame++;
            host.Render(buffer =>
            {
                Ui.Chrome(buffer, host, Title, "any key returns to the menu");
                int panelWidth = Math.Min(host.Width - 2, 48);
                int panelHeight = Math.Min(host.Height - 5, 9);
                buffer.DrawBox(1, 2, panelWidth, panelHeight, Palette.Border, Palette.Panel, title: " clipped ");

                int windowWidth = Math.Max(6, panelWidth / 3);
                int travel = Math.Max(1, panelWidth - 2 - windowWidth);
                int offset = Math.Abs((step % (travel * 2)) - travel);
                buffer.PushClip(2 + offset, 3, windowWidth, panelHeight - 2);
                for (int row = 0; row < panelHeight - 2; row++)
                    buffer.DrawText(new string('▒', Math.Max(0, panelWidth - 2)), 2, 3 + row, Palette.Accent, Palette.Panel);
                buffer.PopClip();
                buffer.DrawText("scissor rect follows the highlight", 3, 2 + panelHeight, Palette.Muted);

                int fadeTop = 3 + panelHeight;
                if (fadeTop + 3 < host.Height)
                {
                    float opacity = 0.15f + 0.85f * (float)((Math.Sin(step / 6.0) + 1) / 2);
                    buffer.DrawText($"opacity {opacity:0.00}", 1, fadeTop, Palette.Muted);
                    buffer.PushOpacity(opacity);
                    buffer.FillRect(1, fadeTop + 1, Math.Min(host.Width - 2, 46), 2, Palette.Accent);
                    buffer.DrawText(" blended through the native opacity stack ", 2, fadeTop + 1, Palette.Background, Palette.Accent);
                    buffer.PopOpacity();
                }
            });
        }
    }
}
