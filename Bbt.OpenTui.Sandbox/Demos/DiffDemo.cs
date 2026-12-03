using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class DiffDemo : IDemo
{
    public string Title => "Unified and split diff";
    public string Description => "View a renamed file with word wrapping and linked scroll. F2 switches views; PgUp/PgDn scroll.";

    private const string Sample = """
        diff --git a/welcome.ts b/greeting.ts
        similarity index 63%
        rename from welcome.ts
        rename to greeting.ts
        --- a/welcome.ts
        +++ b/greeting.ts
        @@ -8,3 +8,4 @@
         export function greet() {
        -  console.log("Welcome to the workspace!");
        +  console.log("Hello, 世界!");
        +  console.log("Make yourself at home.");
         }
        @@ -31,2 +32,2 @@
         // Our default language
        -const language = "en";
        +const language = "ja";
        """;

    public void Run(DemoHost host)
    {
        if (!host.RequireSize(44, 9)) { Ui.WaitForExit(host); return; }

        host.RunTree(session =>
        {
            var diff = new DiffRenderable(session.Context)
            {
                Patch = Sample, View = DiffView.Split, WrapMode = WrapMode.Word, SyncScroll = true,
                Layout = new LayoutOptions { Height = 6 },
                Colors = new() { GutterBackground = Palette.Panel },
            };
            session.Screen.Add(new TextRenderable(session.Context)
            {
                Content = $"{diff.OldPath} → {diff.NewPath} · F2 · PgUp/PgDn · Esc",
                WrapMode = WrapMode.None,
            });
            session.Screen.Add(diff);
            session.KeyDown += (_, key) =>
            {
                if (key.Key == "escape") session.Exit();
                if (key.Key == "f2") diff.View = diff.View == DiffView.Split ? DiffView.Unified : DiffView.Split;
                if (key.Key is "pageup" or "pagedown")
                {
                    var (x, y) = diff.GetScrollOffset();
                    diff.ScrollTo(x, y + (key.Key == "pageup" ? -3 : 3));
                    key.PreventDefault();
                }
            };
        });

        if (!host.IsInteractive)
        {
            string frame = host.Capture().ToPlainText();
            if (!frame.Contains("welcome.ts → greeting.ts", StringComparison.Ordinal) ||
                !frame.Contains("9 -", StringComparison.Ordinal) || !frame.Contains("9 +", StringComparison.Ordinal))
                throw new InvalidOperationException("The diff demo did not present the rename and both changed rows.");
        }
    }
}
