using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class BoxesDemo : IDemo
{
    public string Title => "Boxes and buffer composition";
    public string Description => "Draws native boxes, then composes a separate offscreen buffer into the frame like a sprite.";

    public void Run(DemoHost host)
    {
        if (!host.RequireSize(48, 16))
        {
            Ui.WaitForExit(host);
            return;
        }

        // An independent native buffer, drawn once and composed into each frame.
        using OptimizedBuffer badge = new(host.TextResourceOwner, 18, 5, respectAlpha: true);
        badge.Clear(Color.Transparent);
        badge.DrawBox(0, 0, 18, 5, Palette.Success, Color.Rgb(20, 60, 40), title: " sprite ");
        badge.DrawText("composed", 2, 2, Palette.Success, Color.Rgb(20, 60, 40), TextAttributes.Bold);

        host.Render(buffer =>
        {
            Ui.Chrome(buffer, host, Title, "any key returns to the menu");
            int width = Math.Min(host.Width - 2, 44);
            buffer.DrawBox(1, 2, width, host.Height - 4, Palette.Border, Palette.Panel, title: " outer ");
            buffer.DrawBox(3, 4, width - 4, 6, Palette.Accent, Color.Rgb(24, 40, 60), title: " inner ");
            buffer.DrawText("Boxes are one native operation:", 5, 5, Palette.Text, Color.Rgb(24, 40, 60));
            buffer.DrawText("borders, fill and title together.", 5, 6, Palette.Muted, Color.Rgb(24, 40, 60));
            buffer.Compose(badge, width - 20, host.Height - 8);
        });
        Ui.WaitForExit(host);
    }
}
