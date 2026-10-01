using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Sandbox;

/// <summary>Interactive demo picker, drawn with the same native buffers the demos use.</summary>
public sealed class Menu(IReadOnlyList<IDemo> demos)
{
    private int selected;
    private int scroll;

    public void Run(DemoHost host)
    {
        while (!host.SessionEnded)
        {
            Draw(host);
            Input.KeyEventArgs? key = host.WaitForKey();
            if (key is null) return;
            switch (key.Key)
            {
                case "escape" or "q":
                    return;
                case "up" or "k":
                    Move(-1);
                    break;
                case "down" or "j":
                    Move(1);
                    break;
                case "home":
                    selected = 0;
                    break;
                case "end":
                    selected = demos.Count - 1;
                    break;
                case "enter" or "space":
                    Launch(host, demos[selected]);
                    break;
                default:
                    if (key.Key is [>= '1' and <= '9'] && key.Key[0] - '1' < demos.Count)
                    {
                        selected = key.Key[0] - '1';
                        Launch(host, demos[selected]);
                    }
                    break;
            }
        }
    }

    private void Move(int delta) => selected = demos.Count == 0 ? 0 : (selected + delta + demos.Count) % demos.Count;

    private static void Launch(DemoHost host, IDemo demo)
    {
        try
        {
            demo.Run(host);
        }
        catch (DemoSessionEndedException) { /* Normal EOF/Ctrl+C while a demo queries the host. */ }
        catch (Exception exception)
        {
            if (host.SessionEnded) return; // Shutdown is session-wide, not a demo error screen.
            // A broken demo must not end the session or leave the terminal in an odd state.
            host.Render(buffer =>
            {
                buffer.DrawBox(0, 0, host.Width, host.Height, Palette.Danger, Palette.Panel, title: $" {demo.Title} failed ");
                string[] lines = $"{exception.GetType().Name}: {exception.Message}".Split('\n');
                for (int line = 0; line < lines.Length && line < host.Height - 3; line++)
                    buffer.DrawText(Fit(lines[line], host.Width - 4), 2, 2 + line, Palette.Text);
                buffer.DrawText("press any key", 2, host.Height - 2, Palette.Muted);
            });
            host.WaitForKey();
        }
    }

    private void Draw(DemoHost host)
    {
        int width = host.Width, height = host.Height;
        bool showDetail = height >= 14 && width >= 40;
        int listTop = 2;
        int listHeight = Math.Max(1, (showDetail ? height - 8 : height - 3) - listTop + 1);
        if (selected < scroll) scroll = selected;
        if (selected >= scroll + listHeight) scroll = selected - listHeight + 1;

        host.Render(buffer =>
        {
            buffer.FillRect(0, 0, width, 1, Palette.Selection);
            buffer.DrawText(Fit(" Bbt.OpenTui Sandbox", width), 0, 0, Palette.Accent, Palette.Selection, TextAttributes.Bold);
            string size = $"{width}x{height} ";
            if (width > 30) buffer.DrawText(size, width - size.Length, 0, Palette.Muted, Palette.Selection);

            for (int row = 0; row < listHeight && scroll + row < demos.Count; row++)
            {
                int index = scroll + row;
                bool active = index == selected;
                int y = listTop + row;
                if (active) buffer.FillRect(0, y, width, 1, Palette.Selection);
                string number = index < 9 ? $"{index + 1}" : " ";
                buffer.DrawText(active ? "▸" : " ", 1, y, Palette.Accent, active ? Palette.Selection : Palette.Background);
                buffer.DrawText(Fit($"{number} {demos[index].Title}", width - 3), 3, y,
                    active ? Palette.Text : Palette.Muted,
                    active ? Palette.Selection : Palette.Background,
                    active ? TextAttributes.Bold : TextAttributes.None);
            }

            if (demos.Count > listHeight)
                buffer.DrawText($"{selected + 1}/{demos.Count}", Math.Max(0, width - 8), listTop + listHeight - 1, Palette.Muted);

            if (showDetail && demos.Count > 0)
            {
                buffer.DrawBox(0, height - 6, width, 5, Palette.Border, Palette.Panel, title: " about ");
                foreach ((string line, int offset) in Wrap(demos[selected].Description, width - 4).Select((line, offset) => (line, offset)).Take(2))
                    buffer.DrawText(line, 2, height - 5 + offset, Palette.Text, Palette.Panel);
                buffer.DrawText(Fit($"id: {demos[selected].Id}", width - 4), 2, height - 3, Palette.Muted, Palette.Panel);
            }

            string footer = $" ↑↓ move · enter run · 1-9 jump · q quit · native {NativeDiagnostics.Version} ";
            buffer.FillRect(0, height - 1, width, 1, Palette.Panel);
            buffer.DrawText(Fit(footer, width), 0, height - 1, Palette.Muted, Palette.Panel);
        });
    }

    private static string Fit(string text, int width) => Ui.Fit(text, width);

    private static IEnumerable<string> Wrap(string text, int width)
    {
        string line = "";
        foreach (string word in text.Split(' '))
        {
            if (line.Length == 0) line = word;
            else if (line.Length + 1 + word.Length <= width) line += " " + word;
            else
            {
                yield return line;
                line = word;
            }
        }

        if (line.Length > 0) yield return Fit(line, width);
    }
}
