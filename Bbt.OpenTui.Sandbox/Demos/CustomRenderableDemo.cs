using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Sandbox.Demos;

/// <summary>
/// The custom drawing part of upstream's React extension example, as C# subclasses:
/// https://github.com/sst/opentui/blob/4954312d749f71e80664aa8b0e8a75384186eb99/packages/react/examples/extend-example.tsx
/// </summary>
public sealed class CustomRenderableDemo : IDemo
{
    public string Title => "Custom renderables";
    public string Description => "C# subclasses draw a label over a native box and a meter from scratch. Keys: Space next state, Esc/Q back.";

    public void Run(DemoHost host)
    {
        if (!host.RequireSize(60, 18)) { Ui.WaitForExit(host); return; }

        if (host.IsInteractive)
        {
            host.RunTree(session =>
            {
                Scene scene = new(session.Context, session.Screen);
                session.KeyDown += (_, key) =>
                {
                    if ((key.Modifiers & ~KeyModifiers.Shift) != 0) return;
                    if (key.Key is "escape" or "q") session.Exit();
                    else if (key.Key == "space") scene.Next();
                };
            });
            return;
        }

        using RenderContext context = new(host.Width, host.Height);
        Scene headless = new(context, context.Root);
        for (int frame = 1; host.NextFrame(TimeSpan.Zero); frame++)
        {
            if (frame > 1) headless.Next();
            host.Render(context);
        }
    }

    private sealed class Scene
    {
        private static readonly (string Label, double Progress)[] States =
            [("Build", 0.25), ("Publishing the new packages", 0.6), ("Done", 1)];

        private readonly RenderContext context;
        private readonly List<LabelBox> boxes = [];
        private readonly Meter meter;
        private readonly TextRenderable status;
        private int state;

        public Scene(RenderContext context, Renderable root)
        {
            this.context = context;
            root.Layout = root.Layout with { Overflow = Overflow.Hidden };
            root.Add(Text("Custom renderables · Space: next state · Esc/Q: back", Palette.Accent));

            root.Add(Text("LabelBox in a flex row · grow 1, 2, 1", Palette.Muted));
            Renderable flexible = Row(new() { FlexGrow = 1, FlexBasis = 0, MinHeight = 3 });
            foreach (int grow in new[] { 1, 2, 1 }) AddBox(flexible, new() { FlexGrow = grow, FlexBasis = 0 });

            root.Add(Text("LabelBox at small sizes · 14x3, 8x3, 4x3, 2x2, 14x2", Palette.Muted));
            Renderable small = Row(new() { Height = 3, FlexShrink = 0, AlignItems = Align.FlexStart });
            foreach ((int width, int height) in new[] { (14, 3), (8, 3), (4, 3), (2, 2), (14, 2) })
                AddBox(small, new() { Width = width, Height = height, FlexShrink = 0 });

            root.Add(Text("Meter · draws its whole body", Palette.Muted));
            meter = new(context) { Layout = new() { Height = 1, FlexShrink = 0 } };
            root.Add(meter);
            status = Text("", Palette.Text);
            root.Add(status);
            Show(0);

            Renderable Row(LayoutOptions layout)
            {
                Renderable row = new(context) { Layout = layout with { FlexDirection = FlexDirection.Row, ColumnGap = 1 } };
                root.Add(row);
                return row;
            }

            void AddBox(Renderable row, LayoutOptions layout)
            {
                LabelBox box = new(context) { BackgroundColor = Palette.Selection, BorderColor = Palette.Border, Layout = layout };
                boxes.Add(box);
                row.Add(box);
            }
        }

        public void Next() => Show((state + 1) % States.Length);

        private void Show(int index)
        {
            state = index;
            (string label, double progress) = States[state];
            foreach (LabelBox box in boxes) box.Label = label;
            meter.Value = progress;
            status.Content = $"State {state + 1}/{States.Length} · Label \"{label}\" · Value {progress:0.00}";
        }

        private TextRenderable Text(string content, Color foreground) => new(context)
        {
            Content = content, Foreground = foreground, Attributes = TextAttributes.Bold, WrapMode = WrapMode.None,
            Layout = new() { FlexShrink = 0 }
        };
    }

    /// <summary>A native box with a centered label. AfterRender keeps the native fill and border; a recorded body would replace them.</summary>
    private sealed class LabelBox : BoxRenderable
    {
        private string label = "";

        public LabelBox(RenderContext context) : base(context)
        {
            BorderStyle = BorderStyle.Single;
            AfterRender += (_, surface) => DrawLabel(surface);
        }

        /// <summary>One line of single-cell characters.</summary>
        public string Label
        {
            get => Read(() => label);
            set => Mutate(() =>
            {
                if (label == value) return;
                label = value;
                RequestRender();
            });
        }

        private void DrawLabel(RecordingSurface surface)
        {
            // The surface has this frame's bounds, in absolute cells. The label stays inside the border.
            CellRect bounds = surface.Bounds;
            int width = bounds.Width - 2, height = bounds.Height - 2;
            if (width <= 0 || height <= 0) return;
            int x = bounds.X + 1 + Math.Max(0, (width - label.Length) / 2), y = bounds.Y + 1 + (height - 1) / 2;
            surface.DrawTextFit(label, x, y, Math.Min(width, label.Length), Palette.Text, ellipsis: true, attributes: TextAttributes.Bold);
        }
    }

    /// <summary>A bar without a native body: recordSelf makes RenderSelf draw all of it.</summary>
    private sealed class Meter(RenderContext context) : Renderable(context, recordSelf: true)
    {
        private double progress;

        /// <summary>The filled share, from 0 to 1.</summary>
        public double Value
        {
            get => Read(() => progress);
            set => Mutate(() =>
            {
                double next = Math.Clamp(value, 0, 1);
                if (progress == next) return;
                progress = next;
                RequestRender();
            });
        }

        protected override void RenderSelf(RecordingSurface surface)
        {
            CellRect bounds = surface.Bounds;
            int filled = (int)Math.Round(bounds.Width * progress);
            surface.FillRect(bounds.X, bounds.Y, bounds.Width, bounds.Height, Palette.Panel);
            surface.FillRect(bounds.X, bounds.Y, filled, bounds.Height, Palette.Success);
        }
    }
}
