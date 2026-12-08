using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.QrCode;
using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Sandbox.Demos;

/// <summary>Live input and representative controls from the upstream QR code demo.</summary>
public sealed class QrCodeDemo : IDemo
{
    public string Title => "QR code";
    public string Description => "Type or paste text to encode. F2: correction level, F3: scale, F4: quiet zone, Esc: back.";

    public void Run(DemoHost host) => host.RunTree(Build);

    private static void Build(TreeSession session)
    {
        RenderContext context = session.Context;
        session.Screen.Layout = session.Screen.Layout with { Padding = new(1) };
        TextRenderable legend = new(context)
        {
            Content = "Edit text | F2: correction | F3: scale | F4: quiet zone | Esc: back",
            Foreground = Palette.Muted, Layout = new() { FlexShrink = 0 },
        };
        InputRenderable input = new(context, new InputRenderable.InputOptions
        {
            Value = "https://opentui.com/docs", MaxLength = 128,
            BackgroundColor = Palette.Panel, FocusedBackgroundColor = Palette.Panel,
        });
        TextRenderable status = new(context) { Layout = new() { FlexShrink = 0 } };
        QRCodeRenderable qr = new(context, input.Value, id: "preview")
        {
            FallbackContent = "Resize terminal for QR", Scale = 2,
            EncodeOptions = new() { Kanji = true, BoostErrorCorrection = false },
            ForegroundColor = Color.FromHex("#172554"), BackgroundColor = Color.FromHex("#eff6ff"),
        };
        session.Screen.Add(legend);
        session.Screen.Add(input);
        session.Screen.Add(status);
        session.Screen.Add(qr);

        void UpdateStatus() => status.Content = $"Version {qr.Version}  |  ECC {qr.Symbol.ErrorCorrectionLevel}  |  Scale cap {qr.Scale}  |  Quiet zone {qr.QuietZone}";
        input.InputChanged += (_, change) => { qr.Content = change.Value; UpdateStatus(); };
        session.KeyDown += (_, key) =>
        {
            if (key.Modifiers != KeyModifiers.None) return;
            switch (key.Key)
            {
                case "f2": qr.ErrorCorrectionLevel = (ErrorCorrectionLevel)(((int)qr.ErrorCorrectionLevel + 1) % 4); break;
                case "f3": qr.Scale = qr.Scale % 3 + 1; break;
                case "f4": qr.QuietZone = qr.QuietZone == 4 ? 6 : 4; break;
                case "escape": session.Exit(); return;
                default: return;
            }
            key.PreventDefault();
            UpdateStatus();
        };
        input.Focus();
        if (!session.IsInteractive) input.Value = "OpenTUI 日本語";
        UpdateStatus();
    }
}
