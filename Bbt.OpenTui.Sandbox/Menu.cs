using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Sandbox;

/// <summary>Interactive demo picker. The list is a <see cref="SelectRenderable{TValue}"/> on the host's persistent tree:
/// the widget owns rows, scrolling and navigation keys; the menu only reacts to its typed events.</summary>
public sealed class Menu(IReadOnlyList<IDemo> demos)
{
    private int selected;

    public void Run(DemoHost host)
    {
        while (!host.SessionEnded)
        {
            IDemo? chosen = null;
            host.RunTree(session => Build(session, demo => chosen = demo));
            if (chosen is null) return; // q, Escape, Ctrl+C or end of input.
            Launch(host, chosen);
        }
    }

    private void Build(TreeSession session, Action<IDemo> choose)
    {
        RenderContext context = session.Context;
        BoxRenderable screen = session.Screen;

        BoxRenderable titleBar = new(context)
        {
            BackgroundColor = Palette.Selection,
            Layout = new() { FlexDirection = FlexDirection.Row, Height = 1 }
        };
        TextRenderable title = new(context)
        {
            Content = " Bbt.OpenTui Sandbox",
            Foreground = Palette.Accent,
            Attributes = TextAttributes.Bold,
            WrapMode = WrapMode.None,
            Layout = new() { FlexGrow = 1 }
        };
        TextRenderable size = new(context) { Foreground = Palette.Muted, WrapMode = WrapMode.None };
        titleBar.Add(title);
        titleBar.Add(size);

        SelectRenderable<IDemo> list = new(context, "demos")
        {
            // Options before SelectedIndex: assignment clamps to the options present.
            Options = demos.Select((demo, index) =>
                new SelectOption<IDemo>($"{(index < 9 ? $"{index + 1}" : " ")} {demo.Title}", demo.Description, demo)).ToArray(),
            SelectedIndex = selected,
            ShowDescription = false,
            ShowScrollIndicator = true,
            WrapSelection = true,
            BackgroundColor = Palette.Background,
            FocusedBackgroundColor = Palette.Background,
            TextColor = Palette.Muted,
            FocusedTextColor = Palette.Muted,
            SelectedBackgroundColor = Palette.Selection,
            SelectedTextColor = Palette.Text,
            KeyBindings = [new("space", SelectAction.SelectCurrent)],
            Layout = new() { FlexGrow = 1, Margin = new() { Top = 1, Bottom = 1 } }
        };

        BoxRenderable about = new(context)
        {
            Title = " about ",
            BorderColor = Palette.Border,
            BackgroundColor = Palette.Panel,
            Layout = new() { Height = 5, Padding = new() { Left = 1, Right = 1 } }
        };
        TextRenderable description = new(context) { Foreground = Palette.Text, Layout = new() { Height = 2 } };
        TextRenderable id = new(context) { Foreground = Palette.Muted, WrapMode = WrapMode.None };
        about.Add(description);
        about.Add(id);

        BoxRenderable footer = new(context) { BackgroundColor = Palette.Panel, Layout = new() { Height = 1 } };
        footer.Add(new TextRenderable(context)
        {
            Content = $" ↑↓ move · enter run · 1-9 jump · q quit · native {NativeDiagnostics.Version} ",
            Foreground = Palette.Muted,
            WrapMode = WrapMode.None
        });

        screen.Add(titleBar);
        screen.Add(list);
        screen.Add(about);
        screen.Add(footer);

        void Describe(IDemo? demo)
        {
            description.Content = demo?.Description ?? "";
            id.Content = demo is null ? "" : $"id: {demo.Id}";
        }

        Describe(list.SelectedOption?.Value);
        list.SelectionChanged += (_, change) =>
        {
            selected = change.Index;
            Describe(change.Option?.Value);
        };
        list.ItemSelected += (_, item) =>
        {
            selected = item.Index;
            choose(item.Option.Value);
            session.Exit();
        };
        // Geometry runs before paint, so the size label and the optional detail panel follow resizes in the same frame.
        screen.GeometryChanged += (_, change) =>
        {
            size.Content = $"{change.Bounds.Width}x{change.Bounds.Height} ";
            size.Visible = change.Bounds.Width > 30;
            about.Visible = change.Bounds.Height >= 14 && change.Bounds.Width >= 40;
        };
        session.KeyDown += (_, key) =>
        {
            if ((key.Modifiers & ~KeyModifiers.Shift) != 0) return;
            switch (key.Key)
            {
                case "escape" or "q":
                    session.Exit();
                    break;
                case "home":
                    list.SelectedIndex = 0;
                    break;
                case "end":
                    list.SelectedIndex = list.Options.Count - 1;
                    break;
                default:
                    if (key.Key is [>= '1' and <= '9'] && key.Key[0] - '1' < list.Options.Count)
                    {
                        list.SelectedIndex = key.Key[0] - '1';
                        list.SelectCurrent();
                    }
                    break;
            }
        };
        list.Focus();
    }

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
                    buffer.DrawText(Ui.Fit(lines[line], host.Width - 4), 2, 2 + line, Palette.Text);
                buffer.DrawText("press any key", 2, host.Height - 2, Palette.Muted);
            });
            host.WaitForKey();
        }
    }
}
