using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class RenderablesDemo : IDemo
{
    public string Title => "Persistent renderable tree";
    public string Description => "Nested boxes and wrapped Unicode text: update properties and let Yoga lay out the tree.";

    public void Run(DemoHost host)
    {
        if (host.IsInteractive)
        {
            host.RunTree(session =>
            {
                var update = Build(session.Context, session.Screen);
                session.KeyDown += (_, _) => session.Exit();
                TimeSpan sinceUpdate = TimeSpan.FromMilliseconds(100);
                session.Screen.AddFrameCallback(elapsed =>
                {
                    sinceUpdate += elapsed;
                    if (sinceUpdate < TimeSpan.FromMilliseconds(100)) return;
                    sinceUpdate = TimeSpan.Zero;
                    update();
                });
                update();
            });
            return;
        }

        using RenderContext context = new(host.Width, host.Height);
        var advance = Build(context, context.Root);
        while (host.NextFrame(TimeSpan.FromMilliseconds(100)))
        {
            advance();
            host.Render(context);
        }
    }

    private static Action Build(RenderContext context, Renderable parent)
    {
        parent.Layout = parent.Layout with
        {
            Padding = new(1),
            Gap = 1,
            Overflow = Overflow.Hidden
        };
        parent.Add(new TextRenderable(context)
        {
            Content = "Persistent renderables · any key returns",
            Foreground = Palette.Accent,
            Attributes = TextAttributes.Bold
        });

        Renderable row = new(context)
        {
            Layout = new()
            {
                FlexDirection = FlexDirection.Row,
                FlexGrow = 1,
                Gap = 1
            }
        };
        parent.Add(row);

        BoxRenderable sidebar = new(context)
        {
            Title = " Sidebar ",
            BorderStyle = BorderStyle.Rounded,
            BorderColor = Palette.Border,
            BackgroundColor = Palette.Panel,
            Layout = new()
            {
                Width = LayoutValue.Percent(28),
                MinWidth = 12,
                Padding = new(1),
                Overflow = Overflow.Hidden
            }
        };
        row.Add(sidebar);
        sidebar.Add(new TextRenderable(context)
        {
            Content = "One native Yoga tree\n\nPercentage sizes\nMutable properties\nWrapped text\nResize the terminal",
            Foreground = Palette.Muted
        });

        BoxRenderable panel = new(context)
        {
            Title = " Content ",
            BorderStyle = BorderStyle.Rounded,
            BorderColor = Palette.Accent,
            BackgroundColor = Palette.Panel,
            Layout = new()
            {
                FlexGrow = 1,
                Padding = new(1),
                Gap = 1,
                Overflow = Overflow.Hidden
            }
        };
        row.Add(panel);

        TextRenderable text = new(context)
        {
            Content = "Boxes and text remain alive between frames. Yoga measures and wraps these words when the terminal changes size. Unicode stays native: 界 e\u0301 👩‍💻.",
            Foreground = Palette.Text
        };
        panel.Add(text);

        BoxRenderable nested = new(context)
        {
            Title = " Nested opacity ",
            Border = BorderSides.All,
            BackgroundColor = Palette.Background,
            Opacity = .75f,
            Layout = new() { Padding = new(1) }
        };
        panel.Add(nested);

        TextRenderable counter = new(context) { Foreground = Palette.Success };
        nested.Add(counter);

        int frame = 0;
        return () =>
        {
            counter.Content = $"Property update #{++frame}\nNo manual element coordinates or repaint calls.";
            sidebar.Layout = sidebar.Layout with { Width = LayoutValue.Percent(28 + 4 * (float)Math.Sin(frame / 12.0)) };
            panel.BorderColor = frame % 20 < 10 ? Palette.Accent : Palette.Success;
        };
    }
}
