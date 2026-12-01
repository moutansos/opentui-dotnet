using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class TerminalControlsDemo : IDemo
{
    public string Id => "terminal-controls";
    public string Title => "Terminal controls";
    public string Description => "Change the cursor, pointer and terminal title; try desktop notifications and program status.";

    public void Run(DemoHost host) => host.RunTree(screen =>
    {
        screen.Screen.Add(new TextRenderable(screen.Context) { Content = Title, Foreground = Palette.Accent });
        screen.Screen.Add(new TextRenderable(screen.Context)
        {
            Content = "1/2 block · 3/4 line · 5/6 underline (even keys blink) · 0 default\n" +
                      "v show/hide cursor · c cursor color · m mouse pointer · t title\n" +
                      "b reset background · n notify · p report status · x clear report · q exit",
            Foreground = Palette.Text,
        });
        TextRenderable notification = new(screen.Context) { Foreground = Palette.Text };
        TextRenderable program = new(screen.Context) { Foreground = Palette.Text };
        screen.Screen.Add(notification);
        screen.Screen.Add(program);

        if (host.Runtime is not { } terminal) return;
        const string reportId = "opentui-demo";
        bool visible = false;
        void PlaceCursor() => terminal.SetCursorPosition(Math.Min(3, terminal.Width), Math.Min(6, terminal.Height), visible);

        screen.KeyDown += (_, key) =>
        {
            switch (key.Key)
            {
                case "escape" or "q":
                    terminal.SetTerminalTitle("");
                    terminal.SetMousePointer(MousePointerShape.Default);
                    terminal.SetCursorStyle(CursorShape.Default);
                    terminal.SetCursorColor(Color.White);
                    visible = false;
                    PlaceCursor();
                    screen.Exit();
                    break;
                case "0" or "1" or "2" or "3" or "4" or "5" or "6":
                    int selection = key.Key[0] - '0';
                    CursorShape shape = selection == 0 ? CursorShape.Default : (CursorShape)((selection - 1) / 2);
                    terminal.SetCursorStyle(shape, blinking: selection != 0 && selection % 2 == 0);
                    visible = true;
                    PlaceCursor();
                    break;
                case "v": visible = !visible; PlaceCursor(); break;
                case "c": terminal.SetCursorColor(Color.Rgb(0x12, 0xab, 0x34)); break;
                case "m": terminal.SetMousePointer(MousePointerShape.Crosshair); break;
                case "t": terminal.SetTerminalTitle("OpenTUI terminal controls"); break;
                case "b": terminal.ResetTerminalBackground(); break;
                case "n":
                    notification.Content = terminal.TriggerNotification("Hello from OpenTUI", "Terminal controls")
                        ? "Notification queued" : "Notification unavailable";
                    break;
                case "p":
                    program.Content = terminal.SetProgramStatus(new(ProgramState.Working)
                    { Id = reportId, App = "opentui", Title = "Sandbox", Message = "Trying terminal controls", Progress = 50 })
                        ? "Program status queued" : "Program status unavailable";
                    break;
                case "x":
                    program.Content = terminal.SetProgramStatus(new(ProgramState.Clear) { Id = reportId })
                        ? "Program status cleared" : "Program status unavailable";
                    break;
            }
        };
    });
}
