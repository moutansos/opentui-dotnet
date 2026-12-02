using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;
using Bbt.OpenTui.TreeSitter;

namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class CodeDemo : IDemo
{
    public string Title => "Syntax-highlighted code";
    public string Description => "Select TypeScript highlighted by packaged Tree-sitter. Space appends another line; Esc returns.";

    private const string Source = """
        const names: string[] = ["TUI", "世界"];

        for (const name of names) {
          // This text is selectable.
          console.log(`Hello, ${name}!`);
        }
        """;

    public void Run(DemoHost host)
    {
        if (!host.RequireSize(42, 10))
        {
            Ui.WaitForExit(host);
            return;
        }

        using RenderContext? memory = host.IsInteractive ? null : new(host.Width, host.Height);
        RenderContext context = memory ?? host.Runtime!.Context;
        using SyntaxStyle theme = SyntaxStyle.FromTheme([
            new(["default"], new(Palette.Text)),
            new(["keyword"], new(Palette.Accent, Attributes: TextAttributes.Bold)),
            new(["string"], new(Palette.Success)),
            new(["comment"], new(Palette.Muted, Attributes: TextAttributes.Italic)),
        ], context.ResourceContext);
        var client = new TreeSitterClient(context.ResourceContext);
        try
        {
            if (memory is not null)
            {
                var code = AddCode(memory.Root);
                code.Content += "\nconsole.log(names.length);";
                code.HighlightingDone.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
                host.Render(memory);
                var frame = host.Capture();
                if (frame.GetText(1, 2, 5) != "const" || frame[1, 2].Foreground != Palette.Accent ||
                    !frame.ToPlainText().Contains("console.log(names.length);", StringComparison.Ordinal))
                    throw new InvalidOperationException("The code demo did not present the packaged TypeScript highlight and append.");
                return;
            }

            host.RunTree(session =>
            {
                var code = AddCode(session.Screen);
                session.KeyDown += (_, key) =>
                {
                    if (key.Key == "escape") session.Exit();
                    if (key.Key == "space") code.Content += "\nconsole.log(names.length);";
                };
            });
        }
        finally { client.DisposeAsync().AsTask().GetAwaiter().GetResult(); }

        CodeRenderable AddCode(Renderable parent)
        {
            var panel = new BoxRenderable(context)
            {
                Title = " TypeScript · Space appends · Esc exits ", Border = BorderSides.All,
                BorderColor = Palette.Border, BackgroundColor = Palette.Panel,
                Layout = new() { Width = LayoutValue.Percent(100), Height = LayoutValue.Percent(100), Padding = new() { Top = 1 } },
            };
            parent.Add(panel);
            var code = new CodeRenderable(context)
            {
                Content = Source, Filetype = "typescript", SyntaxStyle = theme,
                Streaming = true, DrawUnstyledText = false, Highlighter = client,
            };
            panel.Add(code);
            return code;
        }
    }
}
