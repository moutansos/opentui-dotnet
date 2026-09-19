using Bbt.OpenTui.Layout;

namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class LayoutDemo : IDemo
{
    public string Title => "Native flex layout";
    public string Description => "Yoga computes a row of panels each frame; the sandbox draws boxes at the returned rectangles.";

    public void Run(DemoHost host)
    {
        if (!host.RequireSize(52, 16)) 
        { 
            Ui.WaitForExit(host); 
            return; 
        }

        int frame = 0;
        while (host.NextFrame(TimeSpan.FromMilliseconds(90)))
        {
            int step = frame++;
            host.Render(buffer =>
            {
                Ui.Chrome(buffer, host, Title, "any key returns to the menu");
                int areaWidth = host.Width - 2, areaHeight = host.Height - 4;

                using LayoutTree tree = new();
                tree.Root.SetFlexDirection(FlexDirection.Row);
                tree.Root.SetWidth(areaWidth);
                tree.Root.SetHeight(areaHeight);

                // The middle panel breathes; Yoga redistributes the remaining width.
                float middle = 26 + 14 * (float)Math.Sin(step / 8.0);
                LayoutNode sidebar = tree.Root.AddChild();
                sidebar.SetWidth(22, LayoutUnit.Percent);
                sidebar.SetHeight(100, LayoutUnit.Percent);
                LayoutNode content = tree.Root.AddChild();
                content.SetWidth(Math.Max(10, middle));
                content.SetHeight(100, LayoutUnit.Percent);
                LayoutNode aside = tree.Root.AddChild();
                aside.SetWidth(30, LayoutUnit.Percent);
                aside.SetHeight(70, LayoutUnit.Percent);
                tree.Calculate(areaWidth, areaHeight);

                DrawPanel(buffer, sidebar.Layout, "sidebar", Palette.Border);
                DrawPanel(buffer, content.Layout, "content", Palette.Accent);
                DrawPanel(buffer, aside.Layout, "aside", Palette.Success);
            });
        }

        static void DrawPanel(Rendering.OptimizedBuffer buffer, LayoutRect rect, string title, Color border)
        {
            // Layout units are native points; the sandbox maps them to whole cells.
            int x = 1 + (int)Math.Round(rect.Left), y = 2 + (int)Math.Round(rect.Top);
            int width = (int)Math.Round(rect.Width), height = (int)Math.Round(rect.Height);
            if (width < 2 || height < 2) return;
            buffer.DrawBox(x, y, width, height, border, Palette.Panel, title: $" {title} ");
            buffer.DrawText(Ui.Fit($"{width}x{height}", width - 2), x + 1, y + 1, Palette.Muted, Palette.Panel);
        }
    }
}
