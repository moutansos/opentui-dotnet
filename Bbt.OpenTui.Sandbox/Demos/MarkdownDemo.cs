using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class MarkdownDemo : IDemo
{
    public string Id => "markdown";
    public string Title => "Streaming Markdown";
    public string Description => "Read a styled document. F2 appends a chunk; F3 toggles Markdown markers.";

    public void Run(DemoHost host)
    {
        if (!host.RequireSize(34, 12)) { Ui.WaitForExit(host); return; }
        host.RunTree(session =>
        {
            var theme = SyntaxStyle.FromTheme([
                new(["markup.heading"], new(Color.FromHex("#58a6ff"), Attributes: TextAttributes.Bold)),
                new(["markup.list", "markup.link.label"], new(Color.FromHex("#7ee787"))),
                new(["markup.raw"], new(Color.FromHex("#ffa657"))),
                new(["conceal"], new(Palette.Muted)),
            ], session.Context.ResourceContext);
            var document = new MarkdownRenderable(session.Context, "markdown-document")
            {
                Options = new()
                {
                    SyntaxStyle = theme,
                    Streaming = true,
                    TableOptions = new() { WidthMode = TextTableColumnWidthMode.Content, BorderStyle = BorderStyle.Rounded, CellPaddingX = 1 },
                },
                Content = """
                    # Build report

                    **Ready** to render `Markdown` in the terminal.

                    - Native text and selectable tables
                    - [OpenTUI documentation](https://opentui.com)

                    > Parts before the tail keep their identity as the document grows.

                    | Service | Status |
                    | --- | --- |
                    | api | **ready** |

                    ```csharp
                    Console.WriteLine("Hello, 世界!");
                    ```

                    ## Log

                    Waiting for updates…
                    """,
            };
            document.AttachmentChanged += (_, change) =>
            {
                if (change.Reason == AttachmentReason.Disposed) theme.Dispose();
            };
            var scroll = new ScrollBoxRenderable(session.Context) { Layout = new() { FlexGrow = 1, MinHeight = 3 } };
            var status = new TextRenderable(session.Context) { Content = "F2: append · F3: markers · Esc: menu", Foreground = Palette.Muted };
            session.Screen.Add(status);
            session.Screen.Add(scroll);
            scroll.Add(document);

            int count = 0;
            session.KeyDown += (_, key) =>
            {
                switch (key.Key)
                {
                    case "escape": session.Exit(); break;
                    case "f2" when count < 3:
                        document.Content += $"\n\n- Chunk {++count} received.";
                        if (count == 3) document.Streaming = false;
                        scroll.ScrollTop = int.MaxValue;
                        break;
                    case "f3": document.Options = document.Options with { Conceal = !document.Options.Conceal }; break;
                }
            };
        });
    }
}
