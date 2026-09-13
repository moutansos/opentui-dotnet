using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class RenderablesDemo : Demo
{
    public override string Title => "Persistent renderable tree";
    public override string Description => "Nested boxes and wrapped Unicode text: update properties and let Yoga lay out the tree.";

    public override void Run(DemoHost host)
    {
        using var context = new RenderContext();
        context.Root.Layout = new() { Padding = new(1), Gap = 1, Overflow = Overflow.Hidden };
        context.Root.Add(new TextRenderable(context)
        {
            Content = "Persistent renderables · any key returns", Foreground = Palette.Accent, Attributes = TextAttributes.Bold
        });
        var row = new Renderable(context) { Layout = new() { FlexDirection = FlexDirection.Row, FlexGrow = 1, Gap = 1 } };
        context.Root.Add(row);
        var sidebar = new BoxRenderable(context)
        {
            Title = " Sidebar ", BorderStyle = BorderStyle.Rounded, BorderColor = Palette.Border, BackgroundColor = Palette.Panel,
            Layout = new() { Width = LayoutValue.Percent(28), MinWidth = 12, Padding = new(1), Overflow = Overflow.Hidden }
        };
        row.Add(sidebar);
        sidebar.Add(new TextRenderable(context)
        {
            Content = "One native Yoga tree\n\nPercentage sizes\nMutable properties\nWrapped text\nResize the terminal",
            Foreground = Palette.Muted
        });
        var panel = new BoxRenderable(context)
        {
            Title = " Content ", BorderStyle = BorderStyle.Rounded, BorderColor = Palette.Accent, BackgroundColor = Palette.Panel,
            Layout = new() { FlexGrow = 1, Padding = new(1), Gap = 1, Overflow = Overflow.Hidden }
        };
        row.Add(panel);
        var text = new TextRenderable(context)
        {
            Content = "Boxes and text remain alive between frames. Yoga measures and wraps these words when the terminal changes size. Unicode stays native: 界 e\u0301 👩‍💻.",
            Foreground = Palette.Text
        };
        panel.Add(text);
        var nested = new BoxRenderable(context)
        {
            Title = " Nested opacity ", Border = BorderSides.All, BackgroundColor = Palette.Background, Opacity = .75f,
            Layout = new() { Padding = new(1) }
        };
        panel.Add(nested);
        var counter = new TextRenderable(context) { Foreground = Palette.Success };
        nested.Add(counter);
        int frame = 0;
        while (host.NextFrame(TimeSpan.FromMilliseconds(100)))
        {
            counter.Content = $"Property update #{++frame}\nNo manual element coordinates or repaint calls.";
            sidebar.Layout = sidebar.Layout with { Width = LayoutValue.Percent(28 + 4 * (float)Math.Sin(frame / 12.0)) };
            panel.BorderColor = frame % 20 < 10 ? Palette.Accent : Palette.Success;
            host.Render(context);
        }
    }
}
