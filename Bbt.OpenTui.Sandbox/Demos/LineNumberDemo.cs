using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class LineNumberDemo : IDemo
{
    public string Title => "Line numbers";
    public string Description => "Line numbers for wrapped code and an editable textarea. F2 toggles the gutters; PgUp/PgDn scroll the code.";

    public void Run(DemoHost host)
    {
        if (!host.RequireSize(36, 12)) { Ui.WaitForExit(host); return; }

        host.RunTree(session =>
        {
            session.Screen.Layout = session.Screen.Layout with { Padding = new(1) };
            var viewport = new LayoutOptions { Height = 4, FlexGrow = 1, FlexShrink = 1 };
            var code = new CodeRenderable(session.Context)
            {
                Content = "// A long comment wraps across rows but gets one logical number.\nconst port = 3000;\nlisten(port);\n// End of sample",
                WrapMode = WrapMode.Word, Layout = viewport,
            };
            var codeLines = new LineNumberRenderable(session.Context, code)
            {
                Layout = new() { Width = 34 }, LineNumberOffset = 19, Background = Palette.Panel,
            };
            codeLines.SetLineSign(1, new("▶", Palette.Accent));
            codeLines.SetLineColor(1, Palette.Border);

            var editor = new TextareaRenderable(session.Context)
            {
                Text = "Edit these lines. Longer lines wrap, and the gutter follows the caret.\nAdd a line below.",
                WrapMode = WrapMode.Word, Layout = viewport,
            };
            var editorLines = new LineNumberRenderable(session.Context, editor) { Layout = new() { Width = 34 }, Background = Palette.Panel };
            editorLines.SetLineColor(0, new(Content: Palette.Panel));

            session.Screen.Add(new TextRenderable(session.Context) { Content = "Code · PgUp/PgDn · F2 toggles · Esc" });
            session.Screen.Add(codeLines);
            session.Screen.Add(new TextRenderable(session.Context) { Content = "Textarea · Type or scroll to edit" });
            session.Screen.Add(editorLines);
            editor.Focus();
            session.KeyDown += (_, key) =>
            {
                if (key.Key == "escape") session.Exit();
                if (key.Key == "f2") editorLines.ShowLineNumbers = codeLines.ShowLineNumbers = !codeLines.ShowLineNumbers;
                if (key.Key is "pageup" or "pagedown")
                {
                    code.ScrollY += key.Key == "pageup" ? -2 : 2;
                    key.PreventDefault();
                }
            };
        });

        if (!host.IsInteractive)
        {
            string frame = host.Capture().ToPlainText();
            if (!frame.Contains("20 // A long comment", StringComparison.Ordinal) ||
                !frame.Contains("1 Edit these lines.", StringComparison.Ordinal))
                throw new InvalidOperationException("The line-number demo did not present both document gutters.");
        }
    }
}
