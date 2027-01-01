using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Sandbox.Demos;

/// <summary>
/// Upstream's nested z-index example, scaled to a terminal-sized scene:
/// https://github.com/sst/opentui/blob/4954312d749f71e80664aa8b0e8a75384186eb99/packages/examples/src/nested-zindex-demo.ts
/// </summary>
public sealed class NestedZIndexDemo : IDemo
{
    public string Title => "Nested z-index";
    public string Description => "Three overlapping groups change their stacking order; child z-indices stay inside their parent. Keys: +/- speed, Esc/Q back.";

    public void Run(DemoHost host)
    {
        if (!host.RequireSize(76, 22)) { Ui.WaitForExit(host); return; }

        if (host.IsInteractive)
        {
            host.RunTree(session =>
            {
                Scene scene = new(session.Context, session.Screen);
                session.Screen.AddFrameCallback(scene.Advance);
                session.KeyDown += (_, key) =>
                {
                    if ((key.Modifiers & ~KeyModifiers.Shift) != 0) return;
                    if (key.Key is "escape" or "q") session.Exit();
                    else if (key.Key is "+" or "=") scene.SpeedUp();
                    else if (key.Key is "-" or "_") scene.SlowDown();
                };
            });
            return;
        }

        using RenderContext context = new(host.Width, host.Height);
        Scene headless = new(context, context.Root);
        for (int frame = 1; host.NextFrame(TimeSpan.Zero); frame++)
        {
            // Each frame shows the next phase; the third frame also exercises the speed control.
            if (frame > 1) headless.Advance(headless.Period);
            if (frame == 3) headless.SpeedUp();
            host.Render(context);
        }
    }

    private sealed class Scene
    {
        private const int DefaultPeriod = 2000, MinPeriod = 500, MaxPeriod = 5000, PeriodStep = 200;

        private static readonly (string Name, string Note, int A, int B, int C)[] Phases =
        [
            ("Original hierarchy", "C1 has the highest child z (30), but its parent C is at the bottom.", 100, 50, 20),
            ("C on top", "C covers A and B. A still covers B.", 50, 20, 100),
            ("B on top", "B2 (z=15) covers C1 (z=30), because parent B is above parent C.", 20, 100, 50),
            ("Equal parents", "Equal z-indices keep insertion order: A, then B, then C on top.", 60, 60, 60)
        ];

        private readonly RenderContext context;
        private readonly Group a, b, c;
        private readonly TextRenderable phaseLabel, noteLabel, speedLabel;
        private int period = DefaultPeriod, phase;
        private double progress;

        public TimeSpan Period => TimeSpan.FromMilliseconds(period);

        public Scene(RenderContext context, Renderable root)
        {
            this.context = context;
            root.Layout = root.Layout with { Overflow = Overflow.Hidden };
            root.Add(Text("Nested z-index · parents are stacked first, then children inside each parent", Color.Rgb(255, 255, 0), TextAttributes.Bold));

            Renderable stage = new(context)
            {
                Layout = new()
                {
                    FlexGrow = 1, FlexBasis = 0, AlignItems = Align.Center, JustifyContent = JustifyContent.Center, Overflow = Overflow.Hidden
                }
            };
            root.Add(stage);
            Renderable groups = new(context) { Layout = new() { Width = 74, Height = 17, FlexShrink = 0 } };
            stage.Add(groups);

            // The offsets overlap all three groups while keeping every label in view in every phase.
            a = new(this, "A", 0, 0, BorderStyle.Single, Color.Rgb(255, 68, 255),
                (10, Color.Rgb(34, 0, 68)), (5, Color.Rgb(68, 0, 68)));
            b = new(this, "B", 18, 3, BorderStyle.Double, Color.Rgb(68, 255, 68),
                (20, Color.Rgb(0, 68, 34)), (15, Color.Rgb(0, 68, 0)));
            c = new(this, "C", 36, 6, BorderStyle.Rounded, Color.Rgb(255, 255, 68),
                (30, Color.Rgb(68, 34, 0)), (25, Color.Rgb(68, 68, 0)));
            groups.Add(a.Parent);
            groups.Add(b.Parent);
            groups.Add(c.Parent);

            phaseLabel = Text("", Palette.Text, TextAttributes.Bold);
            noteLabel = Text("", Palette.Text);
            speedLabel = Text("", Palette.Text, TextAttributes.Bold);
            root.Add(phaseLabel);
            root.Add(noteLabel);
            root.Add(Text("A child's z-index only orders it among its siblings.", Palette.Muted));
            root.Add(speedLabel);

            ShowPhase(0);
            ShowSpeed();
        }

        public void Advance(TimeSpan elapsed)
        {
            // Accumulating phases, not time, keeps the current phase when the speed changes.
            progress = (progress + elapsed.TotalMilliseconds / period) % Phases.Length;
            if ((int)progress != phase) ShowPhase((int)progress);
        }

        public void SpeedUp() => SetPeriod(period - PeriodStep);
        public void SlowDown() => SetPeriod(period + PeriodStep);

        private void SetPeriod(int value)
        {
            period = Math.Clamp(value, MinPeriod, MaxPeriod);
            ShowSpeed();
        }

        private void ShowSpeed() =>
            speedLabel.Content = $"+/- speed: {period} ms per phase ({MinPeriod}-{MaxPeriod}) · Esc/Q: back";

        private void ShowPhase(int index)
        {
            phase = index;
            var (name, note, zA, zB, zC) = Phases[phase];
            a.SetZIndex(zA);
            b.SetZIndex(zB);
            c.SetZIndex(zC);
            phaseLabel.Content = $"Phase {phase + 1}/{Phases.Length}: {name} · parent z-indices A={zA} B={zB} C={zC}";
            noteLabel.Content = note;
        }

        private TextRenderable Text(string content, Color foreground, TextAttributes attributes = TextAttributes.None) => new(context)
        {
            Content = content, Foreground = foreground, Attributes = attributes, WrapMode = WrapMode.None,
            Layout = new() { FlexShrink = 0 }
        };

        /// <summary>An undecorated parent with two overlapping boxes. The first box has the higher z-index, so it covers the second.</summary>
        private sealed class Group
        {
            private readonly string name;
            private readonly BoxRenderable first;

            public Renderable Parent { get; }

            public Group(Scene scene, string name, int left, int top, BorderStyle border, Color color,
                (int ZIndex, Color Fill) front, (int ZIndex, Color Fill) back)
            {
                this.name = name;
                Parent = new(scene.context) { Layout = At(new() { Left = left, Top = top }, 38, 11) };
                first = Box(new() { Left = 0, Top = 0 }, 28, 6, border, front);
                Label($"{name}1 z={front.ZIndex}", new() { Left = 20, Top = 1 }, front.ZIndex);
                Box(new() { Left = 14, Top = 4 }, 24, 7, BorderStyle.Single, back);
                Label($"{name}2 z={back.ZIndex}", new() { Left = 15, Top = 9 }, back.ZIndex);

                BoxRenderable Box(LayoutEdges inset, int width, int height, BorderStyle style, (int ZIndex, Color Fill) layer)
                {
                    BoxRenderable box = new(scene.context)
                    {
                        BorderStyle = style, BorderColor = color, BackgroundColor = layer.Fill, ZIndex = layer.ZIndex,
                        TitleAlignment = TitleAlignment.Right, Layout = At(inset, width, height)
                    };
                    Parent.Add(box);
                    return box;
                }

                // A label is its box's sibling with the same z-index. It stays visible because it is added later.
                void Label(string content, LayoutEdges inset, int zIndex)
                {
                    TextRenderable label = scene.Text(content, color, TextAttributes.Bold);
                    label.ZIndex = zIndex;
                    label.Layout = new() { Position = PositionType.Absolute, Inset = inset };
                    Parent.Add(label);
                }
            }

            public void SetZIndex(int value)
            {
                Parent.ZIndex = value;
                first.Title = $"Parent {name} (z={value})";
            }

            private static LayoutOptions At(LayoutEdges inset, int width, int height) =>
                new() { Position = PositionType.Absolute, Inset = inset, Width = width, Height = height };
        }
    }
}
