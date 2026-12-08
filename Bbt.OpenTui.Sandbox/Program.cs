using Bbt.OpenTui;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Sandbox;

if (args.Contains("--host-check")) return await HostedTreeCheck.RunAsync(args.Contains("--interactive"), args.Contains("--fail-handler"));
if (args.Contains("--input-check")) return await KeyboardScreenCheck.RunAsync();
if (args.Contains("--protocol-check")) return await ProtocolScreenCheck.RunAsync(args.Contains("--verify"));
if (args.Contains("--palette-check")) return await TerminalPaletteCheck.RunAsync(args);
if (args is ["--memory-terminal-controls-check"]) { await UninitializedTerminalControlsCheck.RunMemoryAsync(); return 0; }
if (args is ["--stdout-terminal-controls-check", "baseline" or "controls"])
{ await UninitializedTerminalControlsCheck.RunStdoutAsync(args[1] == "controls"); return 0; }
if (args is ["--split-mode"]) return await SplitFooterExample.RunAsync(streaming: false);
if (args is ["--streaming-footer"]) return await SplitFooterExample.RunAsync(streaming: true);
if (args is ["--console-overlay"] or ["--console-overlay", "--verify"]) return await ConsoleOverlayExample.RunAsync(args.Length == 2);
if (args is ["--audio-playback", ..] or ["--audio-stream", ..]) return await AudioExamples.RunAsync(args);
if (args is ["--ssh", string hostKey, string authorizedKeys]) return await SshExample.RunAsync(hostKey, authorizedKeys);

IReadOnlyList<IDemo> demos = DemoCatalog.Discover();

string? demoId = null;
bool interactiveDemo = false;
bool list = false;
bool check = false;
int frames = 1;
int width = 80;
int height = 24;

for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--help" or "-h":
            Help();
            return 0;
        case "--list":
            list = true;
            break;
        case "--check":
            check = true;
            break;
        case "--interactive":
            interactiveDemo = true;
            break;
        case "--demo":
            demoId = Next();
            break;
        case "--frames":
            frames = Number(Next());
            break;
        case "--width":
            width = Number(Next());
            break;
        case "--height":
            height = Number(Next());
            break;
        default:
            Console.Error.WriteLine($"Unknown argument: {args[i]}");
            Help();
            return 2;
    }

    string Next() =>
        ++i < args.Length ? args[i] : throw new ArgumentException($"{args[i - 1]} needs a value");
}

if (list)
{
    foreach (IDemo demo in demos)
        Console.WriteLine($"{demo.Id,-24} {demo.Title}");

    return 0;
}

if (check)
{
    // Runs every demo headlessly so a broken demo fails the build instead of the terminal.
    foreach (IDemo demo in demos)
    {
        using DemoHost headless = DemoHost.CreateHeadless(width, height, Math.Max(frames, 3));
        demo.Run(headless);
        CellFrame frame = headless.Capture();
        if (frame.ToPlainText(trimTrailingSpaces: true).Trim().Length == 0)
            throw new InvalidOperationException($"Demo '{demo.Id}' produced an empty frame.");
        Console.WriteLine($"ok {demo.Id}");
    }

    Console.WriteLine($"{demos.Count} demos rendered against native {NativeDiagnostics.Version}");

    return 0;
}

if (interactiveDemo && demoId is null)
{
    Console.Error.WriteLine("--interactive needs --demo <id>; the menu is already interactive.");
    return 2;
}

if (demoId is not null)
{
    IDemo? demo = DemoCatalog.Find(demos, demoId);
    if (demo is null)
    {
        Console.Error.WriteLine($"No demo '{demoId}'. Use --list.");
        return 2;
    }

    if (!interactiveDemo)
    {
        using DemoHost? headless = DemoHost.CreateHeadless(width, height, frames);
        demo.Run(headless);
        Console.WriteLine(headless.Capture().ToPlainText(trimTrailingSpaces: true));

        return 0;
    }

    using DemoHost single = Terminal();
    try { if (!single.SessionEnded) demo.Run(single); }
    catch (DemoSessionEndedException) { /* Normal EOF/Ctrl+C while a demo queries the host. */ }

    return 0;
}

using DemoHost host = Terminal();
new Menu(demos).Run(host);

return 0;

DemoHost Terminal()
{
    return DemoHost.CreateTerminal();
}

static int Number(string value) =>
    int.TryParse(value, out int parsed) && parsed > 0 ? parsed :
        throw new ArgumentException($"Expected a positive number, got '{value}'");

static void Help() => Console.WriteLine("""
    Bbt.OpenTui sandbox

      (no arguments)              interactive menu in the terminal
      --list                      list demo ids
      --demo <id>                 render a demo headlessly and print the frame
      --demo <id> --interactive   run one demo in the terminal
      --check                     render every demo headlessly (CI smoke test)
      --protocol-check            live terminal protocol diagnostic: capabilities, kitty keyboard, focus, mouse
      --palette-check             live palette, theme, pixel resolution and OSC diagnostic
      --split-mode                styled scrollback and a main-screen footer (Space adds a line)
      --streaming-footer          stream stdout above an animated footer
      --console-overlay           capture Console.Out, Console.Error and ILogger in a terminal overlay
      --audio-playback [--no-device]  play a native tone or mix it without hardware
      --audio-stream <URL>         demux an HTTP/ICY stream to redirected stdout, showing metadata on stderr
      --frames <n>                headless frames to run (default 1)
      --width <n> --height <n>    headless frame size (default 80x24)

    Add a demo: create Demos/MyDemo.cs with a public class deriving from Demo.
    """);
