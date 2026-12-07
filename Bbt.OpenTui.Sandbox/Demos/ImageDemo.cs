using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class ImageDemo : IDemo
{
    public string Id => "image";
    public string Title => "Native images";
    public string Description => "Display one native image using Kitty, Sixel, or Unicode blocks.";

    public void Run(DemoHost host)
    {
        if (!host.RequireSize(34, 12)) { Ui.WaitForExit(host); return; }
        host.RunTree(session =>
        {
            var title = new TextRenderable(session.Context) { Content = "Native images", Layout = new() { Height = 1 } };
            var view = new ImageRenderable(session.Context)
            {
                Fit = ImageFit.Fit,
                Layout = new() { Width = 30, Height = 8, FlexShrink = 0 },
            };
            var hint = new TextRenderable(session.Context) { Content = "a: auto · k: Kitty · s: Sixel · b: blocks · c: crop" };
            using (NativeImage source = NativeImage.FromPixels(session.Context.ResourceContext, Picture(), 48, 32))
                view.SetSource(source);
            session.Screen.Add(title);
            session.Screen.Add(view);
            session.Screen.Add(hint);
            session.KeyDown += (_, key) =>
            {
                switch (key.Key)
                {
                    case "a": view.Protocol = ImageProtocol.Auto; break;
                    case "k": view.Protocol = ImageProtocol.Kitty; break;
                    case "s": view.Protocol = ImageProtocol.Sixel; break;
                    case "b": view.Protocol = ImageProtocol.Blocks; break;
                    case "c": view.Crop = view.Crop is null ? new(12, 8, 24, 16) : null; break;
                    case "q" or "escape": session.Exit(); break;
                }
            };
        });
    }

    private static byte[] Picture()
    {
        byte[] pixels = new byte[48 * 32 * 4];
        for (int y = 0; y < 32; y++)
            for (int x = 0; x < 48; x++)
            {
                int offset = (y * 48 + x) * 4;
                pixels[offset] = (byte)(x * 5);
                pixels[offset + 1] = (byte)(y * 8);
                pixels[offset + 2] = (byte)(((x / 8 + y / 8) % 2 == 0) ? 220 : 100);
                pixels[offset + 3] = 255;
            }
        return pixels;
    }
}
