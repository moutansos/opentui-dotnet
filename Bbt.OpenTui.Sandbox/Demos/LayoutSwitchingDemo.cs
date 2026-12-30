using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Sandbox.Demos;

/// <summary>
/// Upstream's layout system example: one persistent tree rearranged through layout and visibility updates.
/// https://github.com/sst/opentui/blob/4954312d749f71e80664aa8b0e8a75384186eb99/packages/examples/src/simple-layout-example.ts
/// </summary>
public sealed class LayoutSwitchingDemo : IDemo
{
    public string Title => "Layout switching";
    public string Description => "The same panels switch between four flex layouts, with a movable overlay. Keys: Space next, Esc/Q back.";

    public void Run(DemoHost host)
    {
        if (!host.RequireSize(76, 20)) { Ui.WaitForExit(host); return; }

        if (host.IsInteractive)
        {
            host.RunTree(session =>
            {
                Scene scene = new(session.Context, session.Screen, host.Width, host.Height);
                IDisposable? frames = null;
                FollowAutoplay();
                session.KeyDown += (_, key) =>
                {
                    if ((key.Modifiers & ~KeyModifiers.Shift) != 0) return;
                    if (key.Key is "escape" or "q") session.Exit();
                    else scene.Press(key.Key);
                    FollowAutoplay();
                };

                // Without the callback a static screen draws no frames.
                void FollowAutoplay()
                {
                    if (scene.Autoplay) frames ??= session.Screen.AddFrameCallback(scene.Advance);
                    else { frames?.Dispose(); frames = null; }
                }
            });
            return;
        }

        using RenderContext context = new(host.Width, host.Height);
        Scene headless = new(context, context.Root, host.Width, host.Height);
        for (int frame = 1; host.NextFrame(TimeSpan.Zero); frame++)
        {
            // Each frame autoplays to the next layout; the same keys as in the terminal drive the overlay.
            if (frame > 1) headless.Advance(Scene.AutoplayInterval);
            if (frame == 2) { Press("d"); Press("s"); }
            if (frame is 3 or 4) Press("v");
            // Long moves stop at an edge. Moving back up keeps the footer and the anchored box in view.
            if (frame == 4) { Press("a", host.Width); Press("s", host.Height); Press("w", 4); }
            if (frame == 5) { Press("d", host.Width); Press("w", 5); }
            host.Render(context);
        }

        void Press(string key, int times = 1)
        {
            for (int i = 0; i < times; i++) headless.Press(key);
        }
    }

    private sealed class Scene
    {
        public static readonly TimeSpan AutoplayInterval = TimeSpan.FromSeconds(4);
        private const int OverlayWidth = 8, OverlayHeight = 3;

        private readonly RenderContext context;
        private readonly Renderable content;
        private readonly Panel sidebar, main, rightSidebar;
        private readonly BoxRenderable overlay;
        private readonly TextRenderable headerText, footerText;
        private readonly (string Name, string Description, Action Apply)[] modes;
        private int mode, width, height, overlayX, overlayY;
        private TimeSpan shown;

        public bool Autoplay { get; private set; } = true;

        public Scene(RenderContext context, Renderable root, int width, int height)
        {
            this.context = context;
            root.Layout = root.Layout with { Overflow = Overflow.Hidden };

            headerText = Text("", TextAttributes.Bold);
            footerText = Text("");
            content = new(context);
            root.Add(Bar(headerText, Color.Rgb(37, 99, 235)));
            root.Add(content);
            root.Add(Bar(footerText, Color.Rgb(30, 64, 175)));

            sidebar = new(this);
            main = new(this);
            rightSidebar = new(this);
            content.Add(Box("BOTTOM RIGHT", Color.Rgb(21, 128, 61), new()
            {
                Position = PositionType.Absolute, Inset = new() { Right = 1, Bottom = 1 }, Width = 20, Height = 3
            }));

            overlay = Box("MOVE", Color.Rgb(220, 38, 38), new()
            {
                Position = PositionType.Absolute, Width = OverlayWidth, Height = OverlayHeight
            });
            overlay.ZIndex = 1;
            root.Add(overlay);

            modes =
            [
                ("Horizontal", "sidebar left, main content right", ShowHorizontal),
                ("Vertical", "top bar above main content", ShowVertical),
                ("Centered", "one panel, centered both ways", ShowCentered),
                ("Three column", "sidebars around the center", ShowThreeColumns)
            ];

            this.width = width;
            this.height = height;
            overlayX = (width - OverlayWidth) / 2;
            overlayY = height * 2 / 3; // Below the panel labels.
            MoveOverlay(0, 0);
            ShowMode(0);

            // Geometry runs before paint, so the overlay is back in view in the first frame at a new size.
            // The panels need no handler: their percentages and limits resolve against the new size.
            root.GeometryChanged += (_, change) =>
            {
                if (!change.SizeChanged) return;
                this.width = change.Bounds.Width;
                this.height = change.Bounds.Height;
                MoveOverlay(0, 0);
            };
        }

        public void Advance(TimeSpan elapsed)
        {
            if (!Autoplay) return;
            shown += elapsed;
            if (shown >= AutoplayInterval) ShowMode((mode + 1) % modes.Length);
        }

        public void Press(string key)
        {
            switch (key)
            {
                case "space": ShowMode((mode + 1) % modes.Length); break;
                case "r": ShowMode(0); break;
                case "p":
                    Autoplay = !Autoplay;
                    shown = TimeSpan.Zero;
                    ShowStatus();
                    break;
                case "v":
                    overlay.Visible = !overlay.Visible;
                    ShowStatus();
                    break;
                case "w": MoveOverlay(0, -1); break;
                case "a": MoveOverlay(-1, 0); break;
                case "s": MoveOverlay(0, 1); break;
                case "d": MoveOverlay(1, 0); break;
            }
        }

        private void ShowMode(int index)
        {
            mode = index;
            shown = TimeSpan.Zero;
            modes[mode].Apply();
            ShowStatus();
        }

        private void ShowStatus()
        {
            (string name, string description, _) = modes[mode];
            headerText.Content = $"{name} ({mode + 1}/{modes.Length}) · {description} · {(Autoplay ? "AUTO" : "MANUAL")}";
            footerText.Content = $"Space next · R restart · P auto {OnOff(Autoplay)} · V overlay {OnOff(overlay.Visible)} · WASD move · Esc back";

            static string OnOff(bool value) => value ? "on" : "off";
        }

        private void MoveOverlay(int x, int y)
        {
            overlayX = Math.Clamp(overlayX + x, 0, Math.Max(0, width - OverlayWidth));
            overlayY = Math.Clamp(overlayY + y, 0, Math.Max(0, height - OverlayHeight));
            overlay.Layout = overlay.Layout with { Inset = new() { Left = overlayX, Top = overlayY } };
        }

        private void ShowHorizontal()
        {
            Arrange(new() { FlexDirection = FlexDirection.Row });
            sidebar.Show("LEFT SIDEBAR", "basis 20%\nmin 15", Color.Rgb(71, 85, 105),
                new() { FlexBasis = LayoutValue.Percent(20), FlexShrink = 0, MinWidth = 15 });
            main.Show("MAIN CONTENT", "basis 0, grow 1\nmin 20", Color.Rgb(180, 83, 9),
                new() { FlexBasis = 0, FlexGrow = 1, MinWidth = 20 });
            rightSidebar.Hide();
        }

        private void ShowVertical()
        {
            Arrange(new() { FlexDirection = FlexDirection.Column });
            sidebar.Show("TOP BAR", "basis 20%, min 4", Color.Rgb(4, 120, 87),
                new() { FlexBasis = LayoutValue.Percent(20), FlexShrink = 0, MinHeight = 4 });
            main.Show("MAIN CONTENT", "basis 0, grow 1\nmin 5", Color.Rgb(180, 83, 9),
                new() { FlexBasis = 0, FlexGrow = 1, MinHeight = 5 });
            rightSidebar.Hide();
        }

        private void ShowCentered()
        {
            Arrange(new() { FlexDirection = FlexDirection.Row, JustifyContent = JustifyContent.Center, AlignItems = Align.Center });
            sidebar.Hide();
            main.Show("CENTERED CONTENT", "basis 60%, height 80%\nmin 30, max 80", Color.Rgb(109, 40, 217),
                new() { FlexBasis = LayoutValue.Percent(60), FlexShrink = 0, MinWidth = 30, MaxWidth = 80, Height = LayoutValue.Percent(80) });
            rightSidebar.Hide();
        }

        private void ShowThreeColumns()
        {
            LayoutOptions side = new() { FlexBasis = LayoutValue.Percent(15), FlexShrink = 0, MinWidth = 12 };
            Arrange(new() { FlexDirection = FlexDirection.Row });
            sidebar.Show("LEFT", "basis 15%\nmin 12", Color.Rgb(185, 28, 28), side);
            main.Show("CENTER", "basis 100%, shrink 1\nmin 20", Color.Rgb(4, 120, 87),
                new() { FlexBasis = LayoutValue.Percent(100), FlexShrink = 1, MinWidth = 20 });
            rightSidebar.Show("RIGHT", "basis 15%\nmin 12", Color.Rgb(109, 40, 217), side);
        }

        private void Arrange(LayoutOptions layout) =>
            content.Layout = layout with { FlexGrow = 1, FlexBasis = 0, Overflow = Overflow.Hidden };

        private BoxRenderable Bar(TextRenderable text, Color fill)
        {
            BoxRenderable bar = Box(fill, new() { Height = 3, FlexShrink = 0 });
            bar.Add(text);
            return bar;
        }

        private BoxRenderable Box(string label, Color fill, LayoutOptions layout)
        {
            BoxRenderable box = Box(fill, layout);
            box.Add(Text(label, TextAttributes.Bold));
            return box;
        }

        private BoxRenderable Box(Color fill, LayoutOptions layout) => new(context)
        {
            BorderStyle = BorderStyle.Single, BorderColor = Color.White, BackgroundColor = fill, Layout = CenterChildren(layout)
        };

        private static LayoutOptions CenterChildren(LayoutOptions layout) =>
            layout with { AlignItems = Align.Center, JustifyContent = JustifyContent.Center, Overflow = Overflow.Hidden };

        private TextRenderable Text(string content, TextAttributes attributes = TextAttributes.None) => new(context)
        {
            Content = content, Foreground = Color.White, Attributes = attributes, WrapMode = WrapMode.None,
            Layout = new() { FlexShrink = 0 }
        };

        /// <summary>A content panel that every layout reuses. Showing it replaces its whole layout, so no mode inherits another's limits.</summary>
        private sealed class Panel
        {
            private readonly BoxRenderable box;
            private readonly TextRenderable name, detail;

            public Panel(Scene scene)
            {
                name = scene.Text("", TextAttributes.Bold);
                detail = scene.Text("");
                box = scene.Box(Color.Transparent, new());
                box.Add(name);
                box.Add(detail);
                scene.content.Add(box);
            }

            public void Show(string label, string flex, Color fill, LayoutOptions layout)
            {
                name.Content = label;
                detail.Content = flex;
                box.BackgroundColor = fill;
                box.Layout = CenterChildren(layout);
                box.Visible = true;
            }

            public void Hide() => box.Visible = false;
        }
    }
}
