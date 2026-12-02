using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Microsoft.Extensions.Logging;

namespace Bbt.OpenTui.Sandbox;

internal static class ConsoleOverlayExample
{
    internal static async Task<int> RunAsync(bool verify = false)
    {
        await using CliRenderer host = CliRenderer.CreateTerminal(options: new()
        {
            ConsoleMode = ConsoleMode.Overlay,
            ConsoleOverlay = new() { StartVisible = true, SizePercent = 40,
                ErrorDisplayDuration = verify ? TimeSpan.Zero : TimeSpan.FromSeconds(2) },
            ExitOnCtrlC = true,
            ExitOnSignals = true,
        });
        TerminalConsole console = host.ConsoleOverlay!;
        using ILoggerProvider provider = console.CreateLoggerProvider();
        ILogger logger = provider.CreateLogger("Sandbox");
        TextRenderable instructions = new(host.Context)
        {
            Content = "Console overlay | ` toggle | l log | f fail | q quit\n" +
                "Escape blurs. Scroll with arrows or mouse; drag to select. Ctrl+Shift+C previews the selection.",
        };
        TextRenderable preview = new(host.Context);
        host.Root.Layout = host.Root.Layout with { FlexDirection = FlexDirection.Column };
        host.Root.Add(instructions);
        host.Root.Add(preview);
        console.CopyRequested += (_, selection) => preview.Content = $"Selected: {selection}";
        if (verify)
        {
            bool announcedInputReady = false;
            host.FrameRendered += (_, _) =>
            {
                if (announcedInputReady) return;
                announcedInputReady = true;
                // A PTY can see the first frame before its output ticket is acknowledged on the owner.
                // FrameRendered follows publication of the already-visible overlay's hit area.
                instructions.Content += "\nCONSOLE-INPUT-READY";
            };
        }

        bool wroteInitialLog = false;
        host.Resized += (_, _) =>
        {
            if (wroteInitialLog) return;
            wroteInitialLog = true;
            Console.WriteLine(verify ? "CONSOLE-STDOUT \x1b]777;capture-only\a" : "Console.Out: captured while the terminal is active.");
            Console.Error.WriteLine(verify ? "CONSOLE-STDERR" : "Console.Error: captured without writing to the terminal.");
            logger.LogWarning(verify ? "CONSOLE-LOGGER" : "ILogger: only this provider's logs go to the overlay.");
        };
        InvalidOperationException failure = new("Console example failure");
        int logCount = 0;
        host.KeyDown += (_, key) =>
        {
            if (key.Modifiers != KeyModifiers.None || key.Kind != KeyEventKind.Press) return;
            switch (key.Key)
            {
                case "`": key.PreventDefault(); console.Toggle(); break;
                case "l": logger.LogInformation("Sample entry {Number}", ++logCount); break;
                case "f": throw failure;
                case "q": host.Stop(); break;
            }
        };

        int result = 0;
        try { await host.RunAsync().ConfigureAwait(false); }
        catch (InvalidOperationException error) when (ReferenceEquals(error, failure)) { result = verify ? 0 : 1; }
        if (verify)
        {
            Console.WriteLine("CONSOLE-RESTORED-OUT");
            Console.Error.WriteLine("CONSOLE-RESTORED-ERROR");
        }
        return result;
    }
}
