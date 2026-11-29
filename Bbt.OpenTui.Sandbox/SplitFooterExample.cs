using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Sandbox;

internal static class SplitFooterExample
{
    internal static async Task<int> RunAsync(bool streaming)
    {
        await using CliRenderer host = CliRenderer.CreateTerminal(options: new()
        {
            ScreenMode = ScreenMode.SplitFooter, FooterHeight = 3, ExitOnCtrlC = true, ExitOnSignals = true,
        });
        BoxRenderable footer = new(host.Context)
        {
            Layout = new() { Width = LayoutValue.Percent(100), Height = LayoutValue.Percent(100) },
            BackgroundColor = Color.FromHex("#16304b"),
        };
        TextRenderable status = new(host.Context) { Content = "Split footer (q to quit)" };
        footer.Add(status);
        host.Root.Add(footer);

        host.KeyDown += (_, key) =>
        {
            if (key.Key is "q" or "escape") host.Stop();
            if (!streaming && key.Key == "space") host.ExternalOutputWriter.WriteLine("A captured stdout line");
        };
        if (!streaming)
        {
            bool initialized = false;
            host.Resized += (_, _) =>
            {
                if (initialized) return;
                initialized = true;
                host.WriteToScrollback(1, scene => scene.Root.Add(new TextRenderable(scene)
                {
                    Content = "Styled scrollback (Space adds a line)", Foreground = Color.FromHex("#3ddc97"),
                }));
            };
            await host.RunAsync();
            return 0;
        }

        int tick = 0;
        using IDisposable animation = host.AddFrameCallback(_ =>
        {
            tick++;
            status.Foreground = tick % 2 == 0 ? Color.White : Color.FromHex("#ffcf56");
            status.Content = tick % 2 == 0 ? "FOOTER-BRAVO (q to quit)" : "FOOTER-ALPHA (q to quit)";
            if (tick <= 16) host.ExternalOutputWriter.WriteLine($"scrollback-line-{tick:D2}");
        });
        await host.RunAsync();
        return 0;
    }
}
