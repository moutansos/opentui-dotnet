using Bbt.OpenTui.PostProcessing;
using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class PostProcessingDemo : IDemo
{
    public string Title => "Post Processing";
    public string Description => "Transform the finished native frame. Space changes the effect; Q goes back.";

    public void Run(DemoHost host)
    {
        int mode = 0;
        string[] modes = ["Rainbow + scanlines", "Cloud shadows", "Sepia", "Native colors"];
        RainbowTextEffect rainbow = new(speed: .002, repeats: 1.5);
        CloudsEffect clouds = new(scale: .18, speed: .003, density: .9, darkness: .9, seed: 42);
        IDisposable? live = null;
        try
        {
            host.RunTree(session =>
            {
                session.Screen.Layout = session.Screen.Layout with { Padding = new(1), Gap = 1 };
                session.Screen.Add(new TextRenderable(session.Context)
                {
                    Content = "Post Processing · Space changes the effect · Q back",
                    Foreground = Color.White
                });
                TextRenderable label = new(session.Context) { Content = modes[mode], Foreground = Color.White };
                session.Screen.Add(label);
                session.Screen.Add(new BoxRenderable(session.Context)
                {
                    Layout = new() { Height = 5 }, BackgroundColor = Color.Rgb(66, 111, 168), ShouldFill = true
                });
                session.Screen.Add(new TextRenderable(session.Context)
                {
                    Content = "The same scene, painted once.  界  e\u0301  👩‍💻", Foreground = Color.White
                });
                if (host.Runtime is not { } runtime) return;
                live = runtime.RequestLive();
                session.KeyDown += (_, key) =>
                {
                    if (key.Key is "q" or "escape") session.Exit();
                    else if (key.Key == "space")
                    {
                        mode = (mode + 1) % modes.Length;
                        label.Content = modes[mode];
                    }
                };
            }, (surface, elapsed) =>
            {
                switch (mode)
                {
                    case 0:
                        rainbow.Apply(surface, elapsed);
                        PostProcessFilters.ApplyScanlines(surface, .65f);
                        break;
                    case 1: clouds.Apply(surface, elapsed); break;
                    case 2: surface.ApplyColorMatrix(ColorMatrices.Sepia); break;
                }
            });
        }
        finally { live?.Dispose(); }
    }
}
