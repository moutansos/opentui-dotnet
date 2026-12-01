using Bbt.OpenTui.Animation;
using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class TimelineDemo : IDemo
{
    public string Title => "Timeline";
    public string Description => "An eased, alternating marker with a sequenced caption. Space pauses; R restarts.";

    public void Run(DemoHost host)
    {
        Timeline? timeline = null;
        try
        {
            host.RunTree(session =>
            {
                session.Screen.Layout = session.Screen.Layout with { Padding = new(1), Gap = 1 };
                session.Screen.Add(new TextRenderable(session.Context) { Content = "Timeline: Space pause/resume · R restart · Q back" });
                TextRenderable marker = new(session.Context) { Content = "◆", Foreground = Palette.Accent };
                TextRenderable status = new(session.Context) { Content = "Outbound", Foreground = Palette.Accent };
                session.Screen.Add(marker);
                session.Screen.Add(status);
                if (host.Runtime is not { } runtime) return;

                var leg = TimeSpan.FromMilliseconds(900);
                timeline = new Timeline(runtime, new() { Duration = 2 * leg, FrameRate = 20, Loop = true })
                    .Add(() => marker.TranslateX, value => marker.TranslateX = value, Math.Clamp(host.Width - 4, 0, 30),
                        new() { Duration = leg, Easing = Easing.InOutSine, Iterations = 2, Alternate = true })
                    .Call(() => { status.Content = "Outbound"; status.Foreground = Palette.Accent; })
                    .Call(() => { status.Content = "Returning"; status.Foreground = Palette.Success; }, leg)
                    .Play();
                session.KeyDown += (_, key) =>
                {
                    if (key.Key is "q" or "escape") session.Exit();
                    else if (key.Key == "r") timeline.Restart();
                    else if (key.Key == "space")
                    {
                        if (timeline.IsPlaying) timeline.Pause();
                        else timeline.Play();
                    }
                };
            });
        }
        finally { timeline?.Dispose(); }
    }
}
