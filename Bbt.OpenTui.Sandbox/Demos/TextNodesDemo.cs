using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Sandbox.Demos;

/// <summary>Representative text-node-demo composition, inherited styles and dynamic node mutation.</summary>
public sealed class TextNodesDemo : IDemo
{
    public string Title => "Text nodes";
    public string Description => "Nested inline composition and inherited styles. Space mutates a node; C changes its ancestor; W toggles wrapping.";
    public void Run(DemoHost host) => host.RunTree(Build);

    internal void Build(TreeSession session)
    {
        session.Screen.Layout = session.Screen.Layout with { Padding = new(1), Gap = 1 };
        session.Screen.Add(new TextRenderable(session.Context)
        {
            Content = "Nested composition: one Yoga leaf, one native text flow",
            Attributes = TextAttributes.Bold
        });
        TextRenderable flow = new(session.Context) { Layout = new() { FlexShrink = 0 } };
        TextNode sentence = flow.Add("This demonstrates ", new(Color.Rgb(100, 180, 255)));
        TextNode bold = sentence.Add("nested ", new(Attributes: TextAttributes.Bold));
        bold.Add("highlighting", new(Color.Rgb(255, 120, 100), Attributes: TextAttributes.Underline));
        sentence.Add(" within the same text flow, not adjacent layout boxes. Unicode boundaries: 界 e\u0301 👩‍💻. ");
        TextNode counter = sentence.Add("Counter: 0", new(Attributes: TextAttributes.Italic));
        flow.Add("\n\nfunction calculateTotal(items) {\n\treturn items.Sum(item => item.Price);\n}",
            new(Color.Rgb(170, 220, 170), Color.Rgb(20, 30, 40)));
        flow.TabIndicator = new('→');
        flow.TabIndicatorColor = Color.Rgb(255, 220, 80);
        session.Screen.Add(flow);
        TextRenderable status = new(session.Context) { Content = "Space: update | C: ancestor color | W: wrap | Esc/Q: back" };
        session.Screen.Add(status);
        int count = 0;
        void Update() { counter.Text = $"Counter: {++count} — changed without rebuilding the inline tree"; }
        session.KeyDown += (_, key) =>
        {
            switch (key.Key)
            {
                case "space": Update(); break;
                case "c": sentence.Style = sentence.Style with { Foreground = count++ % 2 == 0 ? Color.Rgb(100, 220, 150) : Color.Rgb(100, 180, 255) }; break;
                case "w": flow.WrapMode = flow.WrapMode == WrapMode.Word ? WrapMode.Character : WrapMode.Word; break;
                case "escape" or "q": session.Exit(); break;
            }
        };
        if (!session.IsInteractive) Update();
    }
}
