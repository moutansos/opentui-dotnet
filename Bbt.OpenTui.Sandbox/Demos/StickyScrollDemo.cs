using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Sandbox.Demos;

/// <summary>A streaming-log example. The widget, not the application, decides whether appended content follows.</summary>
public sealed class StickyScrollDemo : IDemo
{
    public string Title => "Sticky streaming log";
    public string Description => "New lines follow the bottom only while pinned. Scroll away to pause follow; End resumes. Space pauses streaming; A appends; C clears.";

    public void Run(DemoHost host) => host.RunTree(session =>
    {
        session.Screen.Layout = session.Screen.Layout with { Padding = new(1), Gap = 1 };
        session.Screen.Add(new TextRenderable(session.Context)
        {
            Content = "Scroll away: stop following · End: resume follow · Space: pause stream · A: append · C: clear · Esc: menu",
            Foreground = Palette.Muted
        });
        TextRenderable status = new(session.Context) { Content = "Following the bottom", Layout = new() { Height = 1 } };
        session.Screen.Add(status);
        ScrollBoxRenderable box = new(session.Context, "streaming-log")
        {
            BorderStyle = BorderStyle.Rounded, Title = " Streaming log ",
            StickyScroll = true, StickyStart = StickyEdge.Bottom,
            Layout = new() { FlexGrow = 1, MinHeight = 0, Width = LayoutValue.Percent(100) }
        };
        TextRenderable log = new(session.Context) { Layout = new() { FlexShrink = 0 } };
        box.Add(log);
        session.Screen.Add(box);
        int count = 0;
        bool paused = false;
        List<string> lines = [];
        void Append()
        {
            lines.Add($"{++count:0000}  streamed event · native wrapping and Yoga layout · 界 👩‍💻");
            log.Content = string.Join('\n', lines);
        }
        for (int i = 0; i < 40; i++) Append();
        box.ScrollChanged += (_, change) => status.Content = $"{(box.IsFollowing ? "Following" : "Manual scroll — End resumes")} · top {change.Position.Y} · {change.Reason}";
        session.KeyDown += (_, key) =>
        {
            if (key.Key == "escape") session.Exit();
            else if (key.Key == "space") paused = !paused;
            else if (key.Key == "a") Append();
            else if (key.Key == "c") { lines.Clear(); log.Content = ""; }
        };
        box.Focus();
        if (session.IsInteractive)
        {
            TimeSpan pending = TimeSpan.Zero;
            box.AddFrameCallback(elapsed =>
            {
                pending += elapsed;
                if (pending < TimeSpan.FromMilliseconds(500)) return;
                pending = TimeSpan.Zero;
                if (!paused) Append();
            });
        }
        else Append();
    });
}
