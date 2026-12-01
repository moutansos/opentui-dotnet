using Bbt.OpenTui.Input;
using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Sandbox;

internal static class TerminalPaletteCheck
{
    internal static async Task<int> RunAsync(string[] args)
    {
        bool verify = args.Contains("--verify");
        TerminalInputParserMode parser = args.Contains("--native-input") ? TerminalInputParserMode.Native :
            args.Contains("--shadow-input") ? TerminalInputParserMode.Shadow : TerminalInputParserMode.Managed;
        TerminalInputOptions input = new() { ParserMode = parser };
        await using CliRenderer host = CliRenderer.CreateTerminal(options: new()
        {
            ExitOnCtrlC = true,
            Input = verify ? input with { CapabilityTimeout = TimeSpan.Zero } : input,
        });
        using TextRenderable label = new(host.Context) { Content = "Terminal palette — Escape or Ctrl+C exits" };
        host.Root.Add(label);
        TerminalPalette? palette = null;
        bool verified = false, leaked = false, observedOsc = false, observedNumeric = false, observedLookalike = false;
        List<ThemeMode> themes = [];
        using IDisposable osc = host.SubscribeOsc(bytes =>
        {
            if (bytes.Span.SequenceEqual("\x1b]777;opentui-fixture\x1b\\"u8)) observedOsc = true;
            if (bytes.Span.SequenceEqual("\x1b]104\x1b\\"u8)) observedNumeric = true;
            if (bytes.Span.SequenceEqual("\x1b]99;i=app:p=title;2031;2$y\a"u8)) observedLookalike = !host.Capabilities.ColorSchemeUpdates;
            Show();
        });
        using IDisposable raw = host.PrependInputHandler(bytes =>
        {
            if (verify && !bytes.Span.SequenceEqual("\x1b]777;opentui-fixture\x1b\\"u8) &&
                !bytes.Span.SequenceEqual("\x1b]104\x1b\\"u8) && !bytes.Span.SequenceEqual("\x1b]99;i=app:p=title;2031;2$y\a"u8)) leaked = true;
            return false;
        });
        host.KeyDown += (_, key) => { if (key.Key is "escape" or "q") host.Stop(); };
        host.ThemeModeChanged += (_, mode) => { if (verify) themes.Add(mode); Show(); };
        host.FrameRendered += (_, _) =>
        {
            if (verify && !leaked && observedOsc && observedNumeric && observedLookalike && host.Capabilities.ColorSchemeUpdates &&
                themes.SequenceEqual(new[] { ThemeMode.Dark, ThemeMode.Light }) &&
                host.Resolution == new PixelResolution(800, 480) && palette?.Palette[0] == Color.Rgb(18, 52, 86) &&
                palette.DefaultForeground == Color.Rgb(221, 221, 221) && palette.CursorColor == Color.Rgb(17, 34, 51))
            {
                string frame = host.CaptureFrame().ToPlainText();
                if (frame.Contains("Theme: Light") && frame.Contains("Pixels: 800x480") && frame.Contains("#123456") && frame.Contains("Custom OSC: received"))
                {
                    verified = true;
                    host.Stop();
                    return;
                }
            }
            Show();
        };

        using CancellationTokenSource lifetime = verify ? new(TimeSpan.FromSeconds(10)) : new();
        Task<ThemeMode?> theme = host.WaitForThemeModeAsync(cancellationToken: lifetime.Token);
        Task run = host.RunAsync(lifetime.Token);
        try
        {
            TerminalPalette result = await host.GetPaletteAsync(4, lifetime.Token);
            await theme;
            await host.InvokeAsync(() => { palette = result; Show(); });
        }
        catch (OperationCanceledException) { /* The terminal run can stop before a reply. */ }
        catch { host.Stop(); throw; }
        finally { await run; }
        if (!verify || verified) return 0;
        Console.Error.WriteLine(leaked ? "A consumed terminal reply reached the raw handler." : "The expected palette, theme, pixel and OSC observations were not presented.");
        return 1;

        void Show()
        {
            string pixels = host.Resolution is { } size ? $"{size.Width}x{size.Height}" : "unknown";
            string colors = palette is null ? "detecting…" : string.Join("  ", palette.Palette.Select(color => color?.ToHex() ?? "unreported"));
            label.Content = $"Terminal palette — Escape or Ctrl+C exits\nTheme: {host.ThemeMode?.ToString() ?? "unknown"}\nPixels: {pixels}\nColors: {colors}\nCustom OSC: {(observedOsc ? "received" : "waiting")}";
        }
    }
}
