using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class UnicodeDemo : IDemo
{
    public string Title => "Unicode cells and inspection";
    public string Description => "Draws wide, combining and ZWJ clusters, then reads the frame back to show how each cell is stored.";

    private static readonly (string Text, string Note)[] Samples =
    [
        ("ascii", "one cell per character"),
        ("e\u0301cole", "combining acute stays in one cell"),
        ("界面", "wide glyphs occupy two cells"),
        ("👩‍💻 dev", "ZWJ sequence is a single cluster"),
        ("🇯🇵 flag", "regional indicator pair"),
    ];

    public void Run(DemoHost host)
    {
        if (!host.RequireSize(52, 18))
        {
            Ui.WaitForExit(host);
            return;
        }

        int column = 2, top = 3;

        host.Render(buffer =>
        {
            Ui.Chrome(buffer, host, Title, "any key returns to the menu");
            buffer.DrawText("sample", column, top - 1, Palette.Accent, attributes: TextAttributes.Underline);
            buffer.DrawText("cells", column + 18, top - 1, Palette.Accent, attributes: TextAttributes.Underline);
            for (int i = 0; i < Samples.Length; i++)
                buffer.DrawText(Samples[i].Text, column, top + i * 2, Palette.Text);
        });

        // Read the committed frame back: continuation cells and clusters come from the native buffer.
        CellFrame frame = host.Capture();
        host.Render(buffer =>
        {
            Ui.Chrome(buffer, host, Title, "any key returns to the menu");
            buffer.DrawText("sample", column, top - 1, Palette.Accent, attributes: TextAttributes.Underline);
            buffer.DrawText("cells", column + 18, top - 1, Palette.Accent, attributes: TextAttributes.Underline);
            for (int i = 0; i < Samples.Length; i++)
            {
                int y = top + i * 2;
                buffer.DrawText(Samples[i].Text, column, y, Palette.Text);
                string cells = "";
                for (int x = column; x < Math.Min(frame.Width, column + 14); x++)
                {
                    Cell cell = frame[x, y];
                    cells += cell.IsContinuation ? "·" : cell.Text == " " ? "_" : "▌";
                }
                buffer.DrawText(cells, column + 18, y, Palette.Warning);
                if (y + 1 < host.Height - 1)
                    buffer.DrawText(Ui.Fit(Samples[i].Note, host.Width - column - 18), column + 18, y + 1, Palette.Muted);
            }
            if (host.Height > top + Samples.Length * 2 + 1)
                buffer.DrawText("▌ cluster start   · continuation   _ blank", column, top + Samples.Length * 2, Palette.Muted);
        });
        Ui.WaitForExit(host);
    }
}
