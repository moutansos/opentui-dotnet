using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class GlyphWidthDemo : IDemo
{
    public string Title => "Glyph width probe";
    public string Description => "Asks the native buffer how many cells common UI glyphs occupy, so chrome can avoid ambiguous-width surprises.";

    private static readonly (string Glyph, string Name)[] Candidates =
    [
        ("-", "hyphen"),
        ("─", "box horizontal"),
        ("│", "box vertical"),
        ("┌", "box corner"),
        ("▌", "half block"),
        ("▒", "shade"),
        ("▚", "quadrant"),
        ("·", "middle dot"),
        ("↑", "arrow up"),
        ("↓", "arrow down"),
        ("▸", "triangle"),
        ("…", "ellipsis"),
        ("✓", "check"),
        ("→", "arrow right"),
        ("界", "CJK"),
        ("👩‍💻", "ZWJ emoji"),
    ];

    public void Run(DemoHost host)
    {
        if (!host.RequireSize(46, 14))
        {
            Ui.WaitForExit(host);
            return;
        }

        // Measure in a private buffer: a trailing marker reveals where the glyph ended.
        int[] widths = new int[Candidates.Length];
        using (OptimizedBuffer probe = new(host.TextResourceOwner, 8, 1))
        {
            for (int i = 0; i < Candidates.Length; i++)
            {
                probe.Clear(Color.Black);
                probe.DrawText(Candidates[i].Glyph, 0, 0, Color.White);
                CellFrame measured = probe.Capture();
                widths[i] = measured[1, 0].IsContinuation ? 2 : 1;
            }
        }

        host.Render(buffer =>
        {
            Ui.Chrome(buffer, host, Title, "any key returns to the menu");
            int columns = host.Width >= 64 ? 2 : 1;
            int rows = (Candidates.Length + columns - 1) / columns;
            int panelHeight = Math.Min(rows + 2, host.Height - 5);
            buffer.DrawBox(1, 2, Math.Min(host.Width - 2, columns * 30 + 4), panelHeight, Palette.Border, Palette.Panel, title: " cells per glyph ");
            for (int i = 0; i < Candidates.Length; i++)
            {
                int row = i % rows, column = i / rows;
                int y = 3 + row;
                if (column >= columns || y >= 2 + panelHeight) continue;
                int x = 3 + column * 30;
                buffer.DrawText(Candidates[i].Glyph, x, y, Palette.Accent, Palette.Panel);
                buffer.DrawText(Ui.Fit(Candidates[i].Name, 18), x + 3, y, Palette.Muted, Palette.Panel);
                buffer.DrawText($"{widths[i]} cell{(widths[i] == 1 ? "" : "s")}", x + 22, y,
                    widths[i] == 1 ? Palette.Success : Palette.Warning, Palette.Panel);
            }
            if (host.Height > panelHeight + 4)
                buffer.DrawText(Ui.Fit("Two-cell glyphs shift everything after them; keep chrome on one-cell glyphs.", host.Width - 2),
                    1, panelHeight + 3, Palette.Muted);
        });
        Ui.WaitForExit(host);
    }
}
