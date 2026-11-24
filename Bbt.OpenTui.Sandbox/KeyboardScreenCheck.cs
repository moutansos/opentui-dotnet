using Bbt.OpenTui.Input;
using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Sandbox;

/// <summary>A keyboard/paste-driven persistent screen using only the public host API.</summary>
internal static class KeyboardScreenCheck
{
    internal static async Task<int> RunAsync()
    {
        // This diagnostic intentionally receives fragments with sleeps in the PTY gate.
        await using CliRenderer host = CliRenderer.CreateTerminal(options: new() { Input = new() { EscapeTimeout = TimeSpan.FromMilliseconds(150) } });
        TextRenderable text = new(host.Context) { Content = "Input ready: " };
        host.Root.Add(text);
        bool submitted = false;
        bool verified = false;
        host.KeyDown += (_, key) =>
        {
            if (key.Key == "enter") { submitted = true; host.RequestRender(); }
            else if (key.Key == "escape" || (key.Key == "c" && key.Modifiers.HasFlag(KeyModifiers.Control))) host.Stop();
            else if (key.Text is not null) text.Content += key.Text;
            else if (key.Key == "down") text.Content += "↓";
        };
        host.Paste += (_, paste) => text.Content += paste.Text;
        host.FrameRendered += (_, frame) =>
        {
            if (!submitted || frame.Status != Rendering.FrameStatus.Rendered) return;
            if (text.Content != "Input ready: A界↓paste😀") throw new InvalidOperationException($"Unexpected input: {text.Content}");
            if (!host.CaptureFrame().ToPlainText().Contains(text.Content)) throw new InvalidOperationException("Input did not paint.");
            verified = true;
            host.Stop();
        };
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(10));
        try { await host.RunAsync(cancellation.Token); }
        catch (InvalidOperationException error) { Console.Error.WriteLine(error.Message); return 1; }
        if (!verified) { Console.Error.WriteLine("Input check did not verify a submitted frame."); return 1; }
        return 0;
    }
}
