namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class TextStylesDemo : IDemo
{
    public string Title => "Text, colors and attributes";
    public string Description => "Draws styled text runs and a true-color gradient with native cell drawing operations.";

    private static readonly (string Label, TextAttributes Attributes)[] Styles =
    [
        ("normal", TextAttributes.None),
        ("bold", TextAttributes.Bold),
        ("dim", TextAttributes.Dim),
        ("italic", TextAttributes.Italic),
        ("underline", TextAttributes.Underline),
        ("inverse", TextAttributes.Inverse),
        ("strikethrough", TextAttributes.Strikethrough),
        ("bold + underline", TextAttributes.Bold | TextAttributes.Underline),
    ];

    public void Run(DemoHost host)
    {
        if (!host.RequireSize(44, 16))
        {
            Ui.WaitForExit(host);
            return;
        }

        host.Render(buffer =>
        {
            Ui.Chrome(buffer, host, Title, "any key returns to the menu");
            buffer.DrawBox(1, 2, Math.Min(40, host.Width - 2), Styles.Length + 2, Palette.Border, Palette.Panel, title: " attributes ");
            for (int i = 0; i < Styles.Length; i++)
                buffer.DrawText($"{Styles[i].Label}", 3, 3 + i, Palette.Text, Palette.Panel, Styles[i].Attributes);

            int gradientTop = Styles.Length + 5;
            buffer.DrawText("24-bit foreground and background", 1, gradientTop - 1, Palette.Muted);
            for (int x = 0; x < host.Width - 2; x++)
            {
                double position = (double)x / Math.Max(1, host.Width - 3);
                Color background = Color.Rgb((byte)(40 + position * 200), (byte)(90 + position * 60), (byte)(220 - position * 160));
                Color foreground = Color.Rgb((byte)(255 - position * 180), 250, (byte)(120 + position * 100));
                buffer.FillRect(1 + x, gradientTop, 1, 2, background);
                buffer.DrawText("▚", 1 + x, gradientTop, foreground, background);
            }

            if (host.Height > gradientTop + 4)
                buffer.DrawText("Colors keep every native channel, including palette intent metadata.", 1, gradientTop + 3, Palette.Muted);
        });
        Ui.WaitForExit(host);
    }
}
