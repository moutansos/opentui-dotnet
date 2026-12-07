using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class VideoDemo : IDemo
{
    public string Id => "video";
    public string Title => "Native video";
    public string Description => "Play, pause and seek a generated H.264/AAC test clip.";

    public void Run(DemoHost host)
    {
        if (!host.RequireSize(60, 12)) { Ui.WaitForExit(host); return; }
        host.RunTree(session =>
        {
            var title = new TextRenderable(session.Context) { Content = "Native video (no audio device by default)" };
            var video = new VideoRenderable(session.Context)
            {
                AudioEnabled = false,
                Autoplay = host.IsInteractive,
                Loop = true,
                Layout = new() { Width = 36, Height = 9, FlexShrink = 0 },
            };
            var status = new TextRenderable(session.Context) { Content = "Paused at 0.00 s" };
            var hint = new TextRenderable(session.Context) { Content = "Space: play/pause · ←/→: seek · A: audio · Q: quit" };
            session.Screen.Add(title);
            session.Screen.Add(video);
            session.Screen.Add(status);
            session.Screen.Add(hint);

            void ShowTime(TimeSpan time) => status.Content = $"{(video.IsPlaying ? "Playing" : "Paused")} at {time.TotalSeconds:F1} s";
            video.Played += (_, _) => ShowTime(video.CurrentTime);
            video.Paused += (_, _) => ShowTime(video.CurrentTime);
            video.TimeUpdated += (_, time) => ShowTime(time);
            video.Error += (_, error) => status.Content = error.Detail;
            string clip = Path.Combine(AppContext.BaseDirectory, "Fixtures", "testsrc-160x90-24fps-2s.mp4");
            if (!video.Open(clip) && !host.IsInteractive) throw new InvalidOperationException(video.LastError);

            session.KeyDown += (_, key) =>
            {
                switch (key.Key)
                {
                    case "space":
                        if (video.IsPlaying) video.Pause();
                        else video.Play();
                        break;
                    case "left": video.Seek(video.CurrentTime - TimeSpan.FromSeconds(0.25)); break;
                    case "right": video.Seek(video.CurrentTime + TimeSpan.FromSeconds(0.25)); break;
                    case "a":
                        video.AudioEnabled = !video.AudioEnabled;
                        title.Content = video.AudioEnabled ? "Native video (audio enabled)" : "Native video (audio disabled)";
                        break;
                    case "q" or "escape": session.Exit(); break;
                }
            };
        });
    }
}
