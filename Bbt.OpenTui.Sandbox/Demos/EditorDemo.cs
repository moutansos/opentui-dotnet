using Bbt.OpenTui.Text;
using Bbt.OpenTui.Input;

namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class EditorDemo : IDemo
{
    public string Title => "Editable wrapped text";
    public string Description => "Native word wrap and undo/redo. Arrow keys skip the highlighted tag; Backspace can delete it as a unit.";

    public void Run(DemoHost host)
    {
        if (!host.RequireSize(52, 18))
        {
            Ui.WaitForExit(host);
            return;
        }

        using EditBuffer editor = new(host.TextResourceOwner);
        int eventCount = 0;
        editor.Changed += (_, _) => Interlocked.Increment(ref eventCount);
        editor.Text = "Type here. [sample] Wide text such as 界面 and 👩‍💻 stays intact because the native editor works in graphemes.";
        editor.SetStyle(Palette.Text, Palette.Panel);
        using SyntaxStyle theme = SyntaxStyle.FromTheme([new(["tag"], new(Palette.Accent, Attributes: TextAttributes.Bold))], host.TextResourceOwner);
        editor.SetSyntaxStyle(theme);

        int viewWidth = Math.Min(host.Width - 4, 46), viewHeight = Math.Min(host.Height - 8, 8);
        using EditorView view = editor.CreateView(viewWidth, viewHeight);
        uint tagType = view.Extmarks.RegisterType("tag");
        uint start = editor.MeasureText("Type here. ");
        view.Extmarks.Create(new(start, start + editor.MeasureText("[sample]"), Virtual: true, Style: theme.Resolve("tag.sample"), TypeId: tagType));
        view.SetWrapMode(WrapMode.Word);
        WrapMode wrap = WrapMode.Word;
        string status = "arrows skip [sample]";

        void Draw() => host.Render(buffer =>
        {
            Ui.Chrome(buffer, host, Title, "esc menu · ctrl+z undo · ctrl+y redo · ctrl+w wrap");
            buffer.DrawBox(1, 2, viewWidth + 2, viewHeight + 2, Palette.Border, Palette.Panel, title: " edit buffer ");
            view.Draw(buffer, 2, 3);
            (uint row, uint column) = editor.Cursor;
            buffer.DrawText(Ui.Fit($"cursor {row}:{column} · wrap {wrap} · undo {(editor.CanUndo ? "yes" : "no")} · redo {(editor.CanRedo ? "yes" : "no")}", host.Width - 2),
                1, viewHeight + 5, Palette.Muted);
            buffer.DrawText(Ui.Fit($"events {Interlocked.Exchange(ref eventCount, 0)} · {status}", host.Width - 2), 1, viewHeight + 6, Palette.Muted);
        });

        if (!host.IsInteractive)
        {
            // Headless runs script the same production calls the keyboard would make.
            editor.Cursor = (0, 0);
            editor.Insert("scripted edit. ");
            editor.MoveRight();
            editor.Undo();
            editor.Redo();
            status = "scripted";
            Draw();
            return;
        }

        while (true)
        {
            Draw();
            InputEventArgs? input = host.WaitForInput();
            if (input is null || input is KeyEventArgs { Key: "escape" }) return;
            if (input is PasteEventArgs paste) { editor.Insert(paste.Text); status = "paste"; continue; }

            KeyEventArgs info = (KeyEventArgs)input;
            bool control = info.Modifiers.HasFlag(KeyModifiers.Control);
            status = info.Key;

            switch (info.Key)
            {
                case "z" when control:
                    editor.Undo();
                    break;
                case "y" when control:
                    editor.Redo();
                    break;
                case "w" when control:
                    wrap = wrap == WrapMode.Word ? WrapMode.Character : WrapMode.Word;
                    view.SetWrapMode(wrap);
                    break;
                case "left":
                    editor.MoveLeft();
                    break;
                case "right":
                    editor.MoveRight();
                    break;
                case "up":
                    editor.MoveUp();
                    break;
                case "down":
                    editor.MoveDown();
                    break;
                case "backspace":
                    editor.Backspace();
                    break;
                case "delete":
                    editor.Delete();
                    break;
                case "enter":
                    editor.NewLine();
                    break;
                default:
                    if (!control && info.Text is not null) editor.Insert(info.Text);
                    break;
            }
        }
    }
}
