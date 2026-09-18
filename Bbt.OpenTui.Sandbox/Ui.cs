using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Sandbox;

/// <summary>Small drawing helpers shared by the menu and the demos.</summary>
public static class Ui
{
    /// <summary>Truncates by UTF-16 length; wide glyphs still clip natively at the buffer edge.</summary>
    public static string Fit(string text, int width) => 
        width <= 0 ? "" : text.Length <= width ? text : text[..width];

    /// <summary>Title bar plus a hint line at the bottom, leaving rows 2..Height-3 for content.</summary>
    public static void Chrome(OptimizedBuffer buffer, DemoHost host, string title, string hint)
    {
        buffer.FillRect(0, 0, host.Width, 1, Palette.Selection);
        buffer.DrawText(Fit(" " + title, host.Width), 0, 0, Palette.Accent, Palette.Selection, TextAttributes.Bold);
        buffer.FillRect(0, host.Height - 1, host.Width, 1, Palette.Panel);
        buffer.DrawText(Fit(" " + hint, host.Width), 0, host.Height - 1, Palette.Muted, Palette.Panel);
    }

    /// <summary>Standard "back to the menu" hint; headless runs never wait.</summary>
    public static void WaitForExit(DemoHost host) => host.WaitForKey();
}
