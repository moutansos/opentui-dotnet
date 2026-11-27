using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Sandbox.Demos;

/// <summary>Representative thin/thick horizontal and vertical controls from upstream slider-demo.</summary>
public sealed class SliderDemo : IDemo
{
    public string Title => "Slider";
    public string Description => "Click/drag ranges; 1-4 focus; hold a scrollbar arrow; R resets the sliders.";

    public void Run(DemoHost host) => host.RunTree(Build);

    private static void Build(TreeSession session)
    {
        RenderContext context = session.Context;
        session.Screen.BackgroundColor = Color.Rgb(0x1a, 0x1b, 0x26);
        session.Screen.Layout = session.Screen.Layout with { Padding = new(1), Gap = 1 };
        SliderRenderable h1 = new(context, id: "horizontal-1")
        {
            Max = 50, Step = .5, Value = 25, ViewportSize = 1,
            ForegroundColor = Color.Rgb(0xe0, 0xaf, 0x68), Layout = new() { Height = 1, FlexShrink = 0 }
        };
        SliderRenderable h2 = new(context, id: "horizontal-2")
        {
            Max = 200, Step = 5, Value = 100, ViewportSize = 50,
            ForegroundColor = Color.Rgb(0xbb, 0x9a, 0xf7), Layout = new() { Height = 3, FlexShrink = 0 }
        };
        session.Screen.Add(new TextRenderable(context)
        {
            Content = "1: H1 (0..50, step 0.5) | 2: H2 (0..200, step 5)", Layout = new() { FlexShrink = 0 }
        });
        session.Screen.Add(h1);
        session.Screen.Add(h2);
        Renderable verticals = new(context)
        {
            Layout = new() { FlexDirection = FlexDirection.Row, Height = 10, MinHeight = 1, FlexShrink = 1, Gap = 3, Overflow = Overflow.Hidden }
        };
        SliderRenderable v1 = new(context, SliderOrientation.Vertical, "vertical-1")
        {
            Min = -10, Max = 10, Value = 0, ViewportSize = 1, ForegroundColor = Color.Rgb(0xf7, 0x76, 0x8e)
        };
        SliderRenderable v2 = new(context, SliderOrientation.Vertical, "vertical-2")
        {
            Min = -50, Max = 50, Step = 2, Value = 0, ViewportSize = 5,
            ForegroundColor = Color.Rgb(0xff, 0x9e, 0x64), Layout = new() { Width = 3, FlexShrink = 0 }
        };
        verticals.Add(v1);
        verticals.Add(v2);
        verticals.Add(new TextRenderable(context)
        {
            Content = "3: V1 (-10..10, step 1)\n4: V2 (-50..50, step 2)\n\nValues increase downwards.\nThumbs preserve the grab offset.\nDrag outside the track to reach an edge.",
            Layout = new() { FlexGrow = 1 }
        });
        session.Screen.Add(verticals);
        ScrollBarRenderable scrollbar = new(context, ScrollOrientation.Horizontal, "scrollbar")
        {
            ScrollSize = 100, ViewportSize = 20, ScrollPosition = 25, ScrollStep = 4, ShowArrows = true,
            TrackColor = Color.Rgb(0x41, 0x48, 0x68), ThumbColor = Color.Rgb(0x7a, 0xa2, 0xf7)
        };
        session.Screen.Add(scrollbar);
        TextRenderable status = new(context) { Layout = new() { FlexShrink = 0 } };
        session.Screen.Add(status);
        session.Screen.Add(new TextRenderable(context)
        {
            Content = "Mouse: click/drag or hold ◀/▶ | 1-4: focus | arrows: step | Shift+arrows/Page: 10 steps | Home/End | R: reset | Esc/Q: back",
            Foreground = Color.Rgb(0xaa, 0xaa, 0xaa), Layout = new() { FlexShrink = 0 }
        });
        SliderRenderable[] sliders = [h1, h2, v1, v2];
        string lastAction = "Click or use the keyboard";
        void Update() => status.Content = $"H1: {h1.Value:0.##} | H2: {h2.Value:0.##} | V1: {v1.Value:0.##} | V2: {v2.Value:0.##} | Scroll: {scrollbar.ScrollPosition}\n{lastAction}";
        scrollbar.PositionChanged += (_, change) => { lastAction = $"Scrollbar: {change.Reason} -> {change.Position}"; Update(); };
        foreach (SliderRenderable slider in sliders)
        {
            slider.BackgroundColor = Color.Rgb(0x41, 0x48, 0x68);
            slider.FocusedBackgroundColor = slider.BackgroundColor;
            slider.ValueChanged += (_, change) => { lastAction = $"{slider.Id}: {change.Reason} -> {change.Value:0.##}"; Update(); };
            slider.DragCompleted += (_, change) => { lastAction = $"{slider.Id}: completed {change.InitialValue:0.##} -> {change.Value:0.##}"; Update(); };
            slider.GotFocus += (_, _) => { lastAction = $"Focused: {slider.Id}"; Update(); };
        }
        session.KeyDown += (_, key) =>
        {
            if (key.Modifiers != KeyModifiers.None) return;
            if (key.Key is "1" or "2" or "3" or "4") sliders[key.Key[0] - '1'].Focus();
            else if (key.Key == "r")
            {
                h1.Value = 25;
                h2.Value = 100;
                v1.Value = v2.Value = 0;
                lastAction = "All sliders reset (programmatic ValueChanged, no drag completion)";
                Update();
            }
            else if (key.Key is "q" or "escape") session.Exit();
        };
        h1.Focus();
        Update();
        if (!session.IsInteractive)
        {
            h1.Increase();
            h2.Decrease(largeStep: true);
            v1.Increase();
            v2.Decrease();
        }
    }
}
