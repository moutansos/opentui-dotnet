using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class DiagnosticsDemo : IDemo
{
    public string Title => "Native diagnostics";
    public string Description => "Shows the pinned native version, verified asset and the capabilities the renderer reports.";

    public void Run(DemoHost host)
    {
        if (!host.RequireSize(44, 16))
        {
            Ui.WaitForExit(host);
            return;
        }

        TerminalCapabilities capabilities = host.Capabilities;
        (string Label, string Value)[] rows =
        [
            ("native version", NativeDiagnostics.Version),
            ("sha-256", NativeDiagnostics.Sha256[..16] + "…"),
            ("asset", NativeDiagnostics.AssetPath),
            ("rid", System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier),
            ("mode", host.IsInteractive ? "terminal output" : "memory output"),
            ("terminal", string.IsNullOrEmpty(capabilities.Name) ? "(not detected)" : $"{capabilities.Name} {capabilities.Version}"),
            ("truecolor", capabilities.Rgb ? "yes" : "no"),
            ("ansi256", capabilities.Ansi256 ? "yes" : "no"),
            ("hyperlinks", capabilities.Hyperlinks ? "yes" : "no"),
            ("width method", capabilities.UnicodeWidthMethod == 0 ? "wcwidth" : "unicode"),
            ("kitty keyboard", capabilities.KittyKeyboard ? "yes" : "no"),
            ("focus / paste", $"{(capabilities.FocusTracking ? "yes" : "no")} / {(capabilities.BracketedPaste ? "yes" : "no")}"),
        ];

        host.Render(buffer =>
        {
            Ui.Chrome(buffer, host, Title, "any key returns to the menu");
            const int valueColumn = 19;
            int width = Math.Min(host.Width - 2, 72);
            buffer.DrawBox(1, 2, width, Math.Min(rows.Length + 2, host.Height - 4), Palette.Border, Palette.Panel, title: " pin ");
            for (int i = 0; i < rows.Length && 3 + i < host.Height - 2; i++)
            {
                buffer.DrawText(Ui.Fit(rows[i].Label, valueColumn - 4), 3, 3 + i, Palette.Muted, Palette.Panel);
                buffer.DrawText(Ui.Fit(rows[i].Value, width - valueColumn), valueColumn, 3 + i, Palette.Text, Palette.Panel);
            }
            if (host.Height > rows.Length + 5)
                buffer.DrawText(Ui.Fit("Snapshot when opened; replies keep arriving. Run --protocol-check for live negotiation.", host.Width - 2),
                    1, rows.Length + 5, Palette.Muted);
        });
        Ui.WaitForExit(host);
    }
}
