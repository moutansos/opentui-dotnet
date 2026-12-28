using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Sandbox.Demos;

/// <summary>
/// Upstream's relative positioning example, scaled to a terminal-sized scene:
/// https://github.com/sst/opentui/blob/4954312d749f71e80664aa8b0e8a75384186eb99/packages/examples/src/relative-positioning-demo.ts
/// </summary>
public sealed class RelativePositioningDemo : IDemo
{
    public string Title => "Relative positioning";
    public string Description => "Moving a parent's inset carries its flex children along. Keys: +/- speed, Esc/Q back.";

    public void Run(DemoHost host)
    {
        if (!host.RequireSize(74, 22)) { Ui.WaitForExit(host); return; }

        if (host.IsInteractive)
        {
            host.RunTree(session =>
            {
                Scene scene = new(session.Context, session.Screen);
                session.Screen.AddFrameCallback(scene.Advance);
                session.KeyDown += (_, key) =>
                {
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
            // Fixed steps keep frames reproducible; the third frame also exercises the speed control.
            if (frame > 1) headless.Advance(TimeSpan.FromMilliseconds(500));
            if (frame == 3) headless.SpeedUp();
            host.Render(context);
        }
    }

    private sealed class Scene
    {
        private const int DefaultPeriod = 4000, MinPeriod = 500, MaxPeriod = 8000, PeriodStep = 300;
        private const int ParentAWidth = 35, ParentAHeight = 6, ParentBWidth = 32, ParentBHeight = 7;

        private readonly RenderContext context;
        private readonly BoxRenderable parentA, parentB;
        private readonly TextRenderable insetLabel, speedLabel;
        private int period = DefaultPeriod;
        private double cycles;

        public Scene(RenderContext context, Renderable root)
        {
            this.context = context;
            root.Layout = root.Layout with { Overflow = Overflow.Hidden };
            root.Add(Text("Relative positioning · children are placed relative to their parent", Color.Rgb(255, 255, 0), TextAttributes.Bold));

            Renderable stage = new(context)
            {
                Layout = new() { FlexGrow = 1, FlexBasis = 0, FlexDirection = FlexDirection.Row, ColumnGap = 2, Overflow = Overflow.Hidden }
            };
            root.Add(stage);
            Renderable left = new(context) { Layout = new() { FlexGrow = 1, FlexBasis = 0 } };
            Renderable right = new(context) { Layout = new() { Width = ParentBWidth } };
            stage.Add(left);
            stage.Add(right);

            parentA = new(context)
            {
                BorderStyle = BorderStyle.Double,
                BorderColor = Color.Rgb(255, 68, 255),
                BackgroundColor = Color.Rgb(34, 0, 68),
                Title = "Parent A (moves in circle)",
                TitleAlignment = TitleAlignment.Center,
                Layout = new()
                {
                    Position = PositionType.Absolute, Width = ParentAWidth, Height = ParentAHeight,
                    FlexDirection = FlexDirection.Row, Overflow = Overflow.Hidden
                }
            };
            Color[] fills = [Color.Rgb(68, 0, 102), Color.Rgb(102, 0, 68), Color.Rgb(68, 0, 68)];
            for (int i = 0; i < fills.Length; i++)
            {
                BoxRenderable child = new(context)
                {
                    BorderStyle = BorderStyle.Single,
                    BorderColor = Color.Rgb(255, 136, 255),
                    BackgroundColor = fills[i],
                    Title = $"Child {i + 1}",
                    TitleAlignment = TitleAlignment.Center,
                    Layout = new() { FlexGrow = 1, FlexShrink = 1, FlexBasis = 0, MinWidth = 8, Overflow = Overflow.Hidden }
                };
                child.Add(Text("grow 1\nmin 8", Palette.Text));
                parentA.Add(child);
            }
            left.Add(TravelArea(parentA, ParentAWidth, ParentAHeight));

            BoxRenderable still = new(context)
            {
                BorderStyle = BorderStyle.Single,
                BorderColor = Color.Rgb(255, 255, 68),
                BackgroundColor = Color.Rgb(68, 34, 0),
                Title = "Static parent (doesn't move)",
                TitleAlignment = TitleAlignment.Center,
                Layout = new() { Width = ParentAWidth, Height = 4, Overflow = Overflow.Hidden }
            };
            Color stillText = Color.Rgb(255, 255, 136);
            still.Add(Text("Child at (1,1) never moves", stillText));
            still.Add(Text("Child at (1,2) clips at the parent's border", stillText));
            left.Add(still);

            parentB = new(context)
            {
                BorderStyle = BorderStyle.Rounded,
                BorderColor = Color.Rgb(68, 255, 68),
                BackgroundColor = Color.Rgb(0, 68, 34),
                Title = "Parent B (moves vertically)",
                TitleAlignment = TitleAlignment.Center,
                Layout = new()
                {
                    Position = PositionType.Absolute, Width = ParentBWidth, Height = ParentBHeight,
                    Padding = new(1), JustifyContent = JustifyContent.SpaceBetween, Overflow = Overflow.Hidden
                }
            };
            insetLabel = Text("", Color.Rgb(68, 255, 68), TextAttributes.Bold);
            parentB.Add(insetLabel);
            parentB.Add(Text("Child at (2,3) in parent", Color.Rgb(136, 255, 136)));
            parentB.Add(Text("Child at (2,4) in parent", Color.Rgb(136, 255, 136)));
            right.Add(TravelArea(parentB, ParentBWidth, ParentBHeight));

            root.Add(Text("Only the insets of A and B change. Yoga places every child.", Palette.Muted));
            root.Add(Text("A's children share its width in a flex row, wherever it moves.", Palette.Muted));
            speedLabel = Text("", Palette.Text, TextAttributes.Bold);
            root.Add(speedLabel);

            Place();
            ShowSpeed();
        }

        public void Advance(TimeSpan elapsed)
        {
            // Accumulating cycles keeps the parents in place when the speed changes. Both paths repeat after three.
            cycles = (cycles + elapsed.TotalMilliseconds / period) % 3;
            Place();
        }

        public void SpeedUp() => SetPeriod(period - PeriodStep);
        public void SlowDown() => SetPeriod(period + PeriodStep);

        private void SetPeriod(int value)
        {
            period = Math.Clamp(value, MinPeriod, MaxPeriod);
            ShowSpeed();
        }

        private void ShowSpeed() =>
            speedLabel.Content = $"+/- speed: {period} ms per circle ({MinPeriod}-{MaxPeriod}) · Esc/Q: back";

        private void Place()
        {
            double circle = cycles * Math.Tau, vertical = circle / 1.5;
            LayoutValue top = Along(Math.Sin(vertical));
            parentA.Layout = parentA.Layout with { Inset = new() { Left = Along(Math.Cos(circle)), Top = Along(Math.Sin(circle)) } };
            parentB.Layout = parentB.Layout with { Inset = new() { Top = top } };
            insetLabel.Content = $"Parent inset: top {top.Value:0}%";
        }

        /// <summary>Maps -1..1 to a percentage of the travel area.</summary>
        private static LayoutValue Along(double wave) => LayoutValue.Percent((float)(50 + 50 * wave));

        /// <summary>
        /// The margin reserves the parent's own size, so insets of 0-100% keep it inside the
        /// stage whenever the stage is large enough to hold it.
        /// </summary>
        private Renderable TravelArea(BoxRenderable parent, int width, int height)
        {
            Renderable area = new(context)
            {
                Layout = new() { FlexGrow = 1, FlexBasis = 0, Margin = new() { Right = width, Bottom = height } }
            };
            area.Add(parent);
            return area;
        }

        private TextRenderable Text(string content, Color foreground, TextAttributes attributes = TextAttributes.None) => new(context)
        {
            Content = content, Foreground = foreground, Attributes = attributes, WrapMode = WrapMode.None,
            Layout = new() { FlexShrink = 0 }
        };
    }
}
