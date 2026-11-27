using System.Globalization;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Sandbox.Demos;

/// <summary>A port of upstream's input-demo: a multi-field form, explicit focus switching and application validation.
/// A password field is deliberately omitted: this widget does not implement secret/masked input.</summary>
public sealed class InputDemo : IDemo
{
    public string Title => "Input form";
    public string Description => "Single-line textarea fields: Tab/Shift+Tab focus, Enter validates, Ctrl+R resets, Esc returns.";

    public void Run(DemoHost host) => host.RunTree(Build);

    private static void Build(TreeSession session)
    {
        session.Screen.Layout = session.Screen.Layout with { Padding = new(1), Gap = 1 };
        TextRenderable legend = new(session.Context)
        {
            Content = "Tab/Shift+Tab: switch field · Enter: validate · Ctrl+R: reset · Esc: menu",
            Foreground = Palette.Muted,
        };
        session.Screen.Add(legend);

        string[] names = ["Name", "Email", "Comment"];
        int[] limits = [50, 100, 200];
        InputRenderable[] fields = new InputRenderable[names.Length];
        for (int i = 0; i < fields.Length; i++)
        {
            session.Screen.Add(new TextRenderable(session.Context) { Content = names[i], Foreground = Palette.Text });
            fields[i] = new(session.Context, $"input-{names[i].ToLowerInvariant()}", new()
            {
                Placeholder = $"Enter {names[i].ToLowerInvariant()}...",
                MaxLength = limits[i],
                BackgroundColor = Palette.Panel,
                FocusedBackgroundColor = Color.Rgb(35, 55, 75),
                TextColor = Palette.Text,
                PlaceholderColor = Palette.Muted,
            }) { Layout = new() { Width = LayoutValue.Percent(100) } };
            session.Screen.Add(fields[i]);
        }

        TextRenderable status = new(session.Context) { Foreground = Palette.Text };
        session.Screen.Add(status);
        int active = 0;
        string last = "Ready. Validation is application policy, not an editor engine.";

        bool Valid(int index, string value) => index switch
        {
            0 => StringInfo.ParseCombiningCharacters(value.Trim()).Length >= 2,
            1 => value.Contains('@') && value.LastIndexOf('.') > value.IndexOf('@') + 1 && !value.Any(char.IsWhiteSpace),
            _ => true,
        };

        void Update() => status.Content = string.Join('\n', fields.Select((field, index) =>
            $"{names[index]}: {(field.Focused ? "FOCUSED" : "blurred")} · {(Valid(index, field.Value) ? "valid" : "invalid")}")) + "\n" + last;

        void Navigate(int direction)
        {
            active = (active + direction + fields.Length) % fields.Length;
            fields[active].Focus(); // Context commits the previous field before LostFocus.
            Update();
        }

        for (int i = 0; i < fields.Length; i++)
        {
            int index = i;
            fields[i].InputChanged += (_, value) => { last = $"{names[index]} input: {value.Value}"; Update(); };
            fields[i].ValueCommitted += (_, value) => { last = $"{names[index]} committed: {value.Value}"; Update(); };
            fields[i].EnterPressed += (_, value) =>
            {
                last = $"{names[index]} submitted: {(Valid(index, value.Value) ? "valid" : "invalid (application validation)")}";
                Update();
            };
            fields[i].GotFocus += (_, _) => Update();
            fields[i].LostFocus += (_, change) => { if (change.Reason != FocusChangeReason.Disposed) Update(); };
        }

        session.KeyDown += (_, key) =>
        {
            if (key.Key == "escape") session.Exit();
            else if (key.Key == "tab" && (key.Modifiers & ~KeyModifiers.Shift) == 0)
            {
                key.PreventDefault();
                Navigate(key.Modifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
            }
            else if (key.Key == "r" && key.Modifiers == KeyModifiers.Control)
            {
                key.PreventDefault();
                foreach (InputRenderable field in fields) field.Value = "";
                last = "Reset all values (programmatic input changes, not commits).";
                Update();
            }
        };
        fields[0].Focus();
        Update();

        if (!session.IsInteractive)
        {
            fields[0].InsertText("Ada 界");
            fields[0].Submit();
            Navigate(1);
            fields[1].Value = "invalid";
            fields[1].Submit();
            fields[1].Value = "ada@example.net";
            Navigate(1);
            fields[2].InsertText("A multiline\r\npaste 👩‍💻 becomes one line.");
            fields[2].Submit();
            if (!Valid(0, fields[0].Value) || !Valid(1, fields[1].Value) || fields[2].Value.Contains('\n'))
                throw new InvalidOperationException("Input form headless verification failed.");
        }
    }
}
