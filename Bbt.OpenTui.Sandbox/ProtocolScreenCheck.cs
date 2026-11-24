using Bbt.OpenTui.Input;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Sandbox;

/// <summary>Terminal protocol diagnostic: negotiated capabilities, kitty keyboard state, terminal focus and the
/// latest key/mouse events, using only the public host API. Escape or Ctrl+C exits.
/// With verify, Enter checks a scripted session (driven by native/verify-host.py) and exits.</summary>
internal static class ProtocolScreenCheck
{
    internal static readonly string[] ExpectedScript =
    [
        "press control+a KittyKeyboard", "release control+a KittyKeyboard", "mouse down left 2,1", "mouse up left 2,1",
        "mouse scroll down 0,0", "focus out", "focus in",
    ];

    internal static async Task<int> RunAsync(bool verify)
    {
        CliRendererOptions options = new()
        {
            Input = new()
            {
                KittyKeyboard = KittyKeyboardFlags.Disambiguate | KittyKeyboardFlags.EventTypes | KittyKeyboardFlags.AlternateKeys,
                // The PTY verifier intentionally fragments bytes with sleeps. Keep scheduler jitter
                // from turning a fragment into the diagnostic's Escape-to-exit shortcut.
                EscapeTimeout = verify ? TimeSpan.FromMilliseconds(150) : new TerminalInputOptions().EscapeTimeout,
            },
        };
        await using CliRenderer host = CliRenderer.CreateTerminal(options: options);
        TextRenderable text = new(host.Context) { Content = "Protocol check" };
        host.Root.Add(text);
        List<string> log = [];
        bool submitted = false, verified = false;
        string? failure = null;

        void Show()
        {
            TerminalCapabilities capabilities = host.Capabilities;
            string terminal = string.IsNullOrEmpty(capabilities.Name) ? "(not detected)" : $"{capabilities.Name} {capabilities.Version}".Trim();
            text.Content = string.Join('\n', new[]
            {
                "Protocol check — Escape or Ctrl+C exits",
                $"terminal: {terminal}{(capabilities.FromXtVersion ? " (xtversion)" : "")}",
                $"kitty keyboard: {(capabilities.KittyKeyboard ? "supported" : "not reported")}; negotiated {host.NegotiatedKittyKeyboard}",
                $"focus tracking: {Flag(capabilities.FocusTracking)}  bracketed paste: {Flag(capabilities.BracketedPaste)}  sync: {Flag(capabilities.SynchronizedOutput)}",
                $"mouse: {(host.UseMouse ? "on" : "off")}  terminal focus: {host.TerminalFocused?.ToString() ?? "unknown"}",
                "events:",
            }.Concat(log.TakeLast(8)));
        }

        void Add(string entry)
        {
            log.Add(entry);
            Show();
        }

        host.Resized += (_, _) => Show();
        host.CapabilitiesChanged += (_, _) => Show();
        host.TerminalFocusChanged += (_, focus) => Add(focus.IsFocused ? "focus in" : "focus out");
        host.Mouse += (_, mouse) => Add(mouse.Kind == MouseEventKind.Scroll
            ? $"mouse scroll {mouse.Scroll.ToString().ToLowerInvariant()} {mouse.X},{mouse.Y}"
            : $"mouse {mouse.Kind.ToString().ToLowerInvariant()} {mouse.Button.ToString().ToLowerInvariant()} {mouse.X},{mouse.Y}");
        host.KeyUp += (_, key) => Add($"release {Combo(key)} {key.Protocol}");
        host.KeyDown += (_, key) =>
        {
            if (key.Key == "escape" || (key.Key == "c" && key.Modifiers.HasFlag(KeyModifiers.Control))) { host.Stop(); return; }
            if (verify && key.Key == "enter" && key.Kind == KeyEventKind.Press)
            {
                submitted = true;
                if (!log.SequenceEqual(ExpectedScript)) failure = "Unexpected events: " + string.Join(" | ", log);
                else if (host.NegotiatedKittyKeyboard != options.Input.KittyKeyboard) failure = $"Kitty keyboard not negotiated: {host.NegotiatedKittyKeyboard}";
                else if (!host.Capabilities.FocusTracking) failure = "Focus tracking not detected.";
                if (failure is not null) host.Stop();
                else host.RequestRender();
                return;
            }
            Add($"{key.Kind.ToString().ToLowerInvariant()} {Combo(key)} {key.Protocol}");
        };
        host.FrameRendered += (_, frame) =>
        {
            if (!submitted || failure is not null || frame.Status != FrameStatus.Rendered) return;
            if (!host.CaptureFrame().ToPlainText().Contains("negotiated Disambiguate")) failure = "Negotiated state did not paint.";
            verified = failure is null;
            host.Stop();
        };

        using CancellationTokenSource cancellation = verify ? new(TimeSpan.FromSeconds(10)) : new();
        await host.RunAsync(cancellation.Token);
        if (!verify) return 0;
        if (failure is not null) { Console.Error.WriteLine(failure); return 1; }
        if (!verified) { Console.Error.WriteLine("Protocol check did not verify a submitted frame."); return 1; }
        return 0;
    }

    private static string Flag(bool value) => value ? "yes" : "no";

    private static string Combo(KeyEventArgs key)
    {
        string modifiers = key.Modifiers == KeyModifiers.None ? "" : key.Modifiers.ToString().ToLowerInvariant().Replace(", ", "+") + "+";
        return modifiers + key.Key;
    }
}
