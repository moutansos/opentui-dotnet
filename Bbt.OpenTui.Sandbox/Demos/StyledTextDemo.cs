using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Sandbox.Demos;

/// <summary>Representative styled-text-demo lyrics, status, dynamic values and hyperlink.</summary>
public sealed class StyledTextDemo : IDemo
{
    public string Title => "Styled text";
    public string Description => "Typed styled chunks wrap together. Space updates the dashboard; T toggles native truncation.";
    public void Run(DemoHost host) => host.RunTree(Build);

    internal void Build(TreeSession session)
    {
        session.Screen.Layout = session.Screen.Layout with { Padding = new(1), Gap = 1 };
        TextStyle blue = new(Color.Rgb(80, 150, 255));
        TextStyle green = new(Color.Rgb(80, 220, 120), Attributes: TextAttributes.Bold);
        TextRenderable lyrics = new(session.Context)
        {
            StyledContent = new(new StyledChunk("There's a "), new StyledChunk("house", blue with { Attributes = TextAttributes.Underline }),
                new StyledChunk(", with a "), new StyledChunk("window", blue with { Attributes = TextAttributes.Bold }),
                new StyledChunk(", and a "), new StyledChunk("corvette", blue), new StyledChunk(" and everything is blue. 界 e\u0301 👩‍💻")),
            Layout = new() { FlexShrink = 0 }
        };
        TextRenderable status = new(session.Context)
        {
            StyledContent = new(new StyledChunk("ERROR: ", new(Color.Rgb(255, 100, 100), Attributes: TextAttributes.Bold)),
                new StyledChunk("Connection failed\n"), new StyledChunk("SUCCESS: ", green), new StyledChunk("Data loaded\n"),
                new StyledChunk(" NOTICE ", new(Color.Black, Color.Rgb(255, 220, 60))), new StyledChunk(" System update available")),
            Layout = new() { FlexShrink = 0 }
        };
        TextRenderable dashboard = new(session.Context) { Layout = new() { FlexShrink = 0 } };
        int counter = 0;
        void Update() => dashboard.StyledContent = new(new StyledChunk("System Stats: ", new(Attributes: TextAttributes.Bold)),
            new StyledChunk($"Update {counter}\nCPU Load: "), new StyledChunk($"{(counter * 13) % 100}%", green),
            new StyledChunk(" | Connection: "), new StyledChunk(counter % 2 == 0 ? "ONLINE" : "RECONNECTING", blue),
            new StyledChunk("\nProgress: "), new StyledChunk(new string('█', counter % 12) + new string('░', 12 - counter % 12), green));
        session.Screen.Add(lyrics);
        session.Screen.Add(status);
        session.Screen.Add(dashboard);
        using SyntaxStyle links = SyntaxStyle.FromTheme([
            new(["markup.link.label"], new(blue.Foreground, Attributes: TextAttributes.Underline)),
        ], session.Context.ResourceContext);
        session.Screen.Add(new TextRenderable(session.Context)
        {
            StyledContent = new StyledText(new StyledChunk("OpenTUI", blue with { Link = "https://opentui.com", Attributes = TextAttributes.Underline }),
                new StyledChunk(" | Space: update | T: truncate lyrics | Esc/Q: back\nDocs: https://opentui.com/docs.")).DetectLinks(links)
        });
        session.KeyDown += (_, key) =>
        {
            switch (key.Key)
            {
                case "space": counter++; Update(); break;
                case "t": lyrics.Truncate = !lyrics.Truncate; lyrics.WrapMode = lyrics.Truncate ? WrapMode.None : WrapMode.Word; break;
                case "escape" or "q": session.Exit(); break;
            }
        };
        if (!session.IsInteractive) counter = 7;
        Update();
    }
}
