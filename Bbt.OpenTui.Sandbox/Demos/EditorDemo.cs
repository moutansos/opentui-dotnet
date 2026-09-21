using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class EditorDemo : IDemo
{
    public string Title => "Editable wrapped text";
    public string Description => "Type into a native edit buffer: word wrap, grapheme-aware cursor movement, undo and redo.";

    public void Run(DemoHost host)
    {
        if (!host.RequireSize(52, 18))
        {
            Ui.WaitForExit(host);
            return;
        }

        using NativeEventSink events = new();
        using EditBuffer editor = new(events);
        editor.Text = "Type here. Wide text such as 界面 and 👩‍💻 stays intact because the native editor works in graphemes.";
        editor.SetStyle(Palette.Text, Palette.Panel);

        int viewWidth = Math.Min(host.Width - 4, 46), viewHeight = Math.Min(host.Height - 8, 8);
        using EditorView view = editor.CreateView(viewWidth, viewHeight);
        view.SetWrapMode(WrapMode.Word);
        WrapMode wrap = WrapMode.Word;
        string status = "ready";

        void Draw() => host.Render(buffer =>
        {
            Ui.Chrome(buffer, host, Title, "esc menu · ctrl+z undo · ctrl+y redo · ctrl+w wrap");
            buffer.DrawBox(1, 2, viewWidth + 2, viewHeight + 2, Palette.Border, Palette.Panel, title: " edit buffer ");
            view.Draw(buffer, 2, 3);
            (uint row, uint column) = editor.Cursor;
            buffer.DrawText(Ui.Fit($"cursor {row}:{column} · wrap {wrap} · undo {(editor.CanUndo ? "yes" : "no")} · redo {(editor.CanRedo ? "yes" : "no")}", host.Width - 2),
                1, viewHeight + 5, Palette.Muted);
            buffer.DrawText(Ui.Fit($"events {events.Drain().Count} · {status}", host.Width - 2), 1, viewHeight + 6, Palette.Muted);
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
            ConsoleKeyInfo? key = host.WaitForKey();
            if (key is null || key.Value.Key == ConsoleKey.Escape) return;

            ConsoleKeyInfo info = key.Value;
            bool control = info.Modifiers.HasFlag(ConsoleModifiers.Control);
            status = info.Key.ToString();

            switch (info.Key)
            {
                case ConsoleKey.Z when control:
                    editor.Undo();
                    break;
                case ConsoleKey.Y when control:
                    editor.Redo();
                    break;
                case ConsoleKey.W when control:
                    wrap = wrap == WrapMode.Word ? WrapMode.Character : WrapMode.Word;
                    view.SetWrapMode(wrap);
                    break;
                case ConsoleKey.LeftArrow:
                    editor.MoveLeft();
                    break;
                case ConsoleKey.RightArrow:
                    editor.MoveRight();
                    break;
                case ConsoleKey.UpArrow:
                    editor.MoveUp();
                    break;
                case ConsoleKey.DownArrow:
                    editor.MoveDown();
                    break;
                case ConsoleKey.Backspace:
                    editor.Backspace();
                    break;
                case ConsoleKey.Delete:
                    editor.Delete();
                    break;
                case ConsoleKey.Enter:
                    editor.NewLine();
                    break;
                default:
                    if (!control && !char.IsControl(info.KeyChar))
                        editor.Insert(info.KeyChar.ToString());
                    break;
            }
        }
    }
}
