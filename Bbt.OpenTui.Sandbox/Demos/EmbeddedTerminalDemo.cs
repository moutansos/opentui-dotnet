using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class EmbeddedTerminalDemo : IDemo
{
    public string Id => "embedded-terminal";
    public string Title => "Embedded terminal";
    public string Description => "Compose a scripted VT screen, inspect encoded input, and resize the emulator.";

    public void Run(DemoHost host)
    {
        host.RunTree(session =>
        {
            var title = new TextRenderable(session.Context) { Content = "Embedded terminal · scripted VT output" };
            var terminal = new EmbeddedTerminalRenderable(session.Context, new() { Columns = 36, Rows = 6 });
            var status = new TextRenderable(session.Context);
            var hint = new TextRenderable(session.Context) { Content = "Type, paste, or click · F2: resize · Esc: exit" };
            session.Screen.Add(title);
            session.Screen.Add(terminal);
            session.Screen.Add(status);
            session.Screen.Add(hint);

            terminal.Data += (_, data) =>
            {
                var preview = data.Bytes.Span[..Math.Min(data.Bytes.Length, 12)];
                status.Content = $"{data.Source}: {Convert.ToHexString(preview)} ({data.Bytes.Length} bytes)";
            };
            terminal.TerminalResized += (_, size) => status.Content = $"Grid: {size.Columns} × {size.Rows}";
            terminal.Write("\x1b[?1000;1006;2004h\x1b[1;32m$ embedded-terminal\x1b[0m\r\n" +
                "Wide cells: 界 and 🙂\r\nThis wrapped line reflows when the grid gets narrower.\x1b[5n");
            terminal.Focus();

            session.KeyDown += (_, key) =>
            {
                switch (key.Key)
                {
                    case "f2":
                        terminal.Layout = terminal.Layout with { Width = terminal.Columns == 36 ? 24 : 36 };
                        break;
                    case "escape":
                        session.Exit();
                        break;
                    default:
                        return;
                }
                key.PreventDefault();
                key.StopPropagation();
            };
        });
    }
}
