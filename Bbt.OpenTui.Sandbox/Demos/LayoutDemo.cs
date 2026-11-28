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

        using LayoutTree tree = new();
        tree.Root.SetFlexDirection(FlexDirection.Row);
        LayoutNode sidebar = tree.Root.AddChild();
        sidebar.SetWidth(22, LayoutUnit.Percent);
        sidebar.SetHeight(100, LayoutUnit.Percent);
        LayoutNode content = tree.Root.AddChild();
        content.SetHeight(100, LayoutUnit.Percent);
        LayoutNode aside = tree.Root.AddChild();
        aside.SetWidth(30, LayoutUnit.Percent);
        aside.SetHeight(70, LayoutUnit.Percent);

        int frame = 0;
        while (host.NextFrame(TimeSpan.FromMilliseconds(90)))
        {
            int areaWidth = Math.Max(0, host.Width - 2), areaHeight = Math.Max(0, host.Height - 4);
            tree.Root.SetWidth(areaWidth);
            tree.Root.SetHeight(areaHeight);
            // The middle panel breathes; standalone Yoga supplies rectangles for this drawing.
            float middle = 26 + 14 * (float)Math.Sin(frame++ / 8.0);
            content.SetWidth(Math.Max(10, middle));
            tree.Calculate(areaWidth, areaHeight);
            LayoutRect sidebarRect = sidebar.Layout, contentRect = content.Layout, asideRect = aside.Layout;
            host.Render(buffer =>
            {
                Ui.Chrome(buffer, host, Title, "any key returns to the menu");
                DrawPanel(buffer, sidebarRect, "sidebar", Palette.Border);
                DrawPanel(buffer, contentRect, "content", Palette.Accent);
                DrawPanel(buffer, asideRect, "aside", Palette.Success);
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
