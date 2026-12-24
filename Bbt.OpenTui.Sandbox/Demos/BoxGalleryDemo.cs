using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Sandbox.Demos;

/// <summary>
/// The ten cases of upstream's React box example, arranged as a flex grid:
/// https://github.com/sst/opentui/blob/4954312d749f71e80664aa8b0e8a75384186eb99/packages/react/examples/box.tsx
/// </summary>
public sealed class BoxGalleryDemo : IDemo
{
    private const int Columns = 3;
    private static readonly Color Red = Color.Rgb(255, 0, 0);
    private static readonly Color Blue = Color.Rgb(0, 0, 255);

    public string Title => "Box gallery";
    public string Description => "Borders, titles, fill, padding, margin, alignment and nesting in one persistent layout tree.";

    public void Run(DemoHost host)
    {
        if (!host.RequireSize(74, 22)) { Ui.WaitForExit(host); return; }

        host.RunTree(Build);
    }

    private static void Build(TreeSession session)
    {
        RenderContext context = session.Context;
        session.Screen.Add(new TextRenderable(context)
        {
            Content = "Box gallery · Esc/Q: back",
            Foreground = Palette.Accent,
            Attributes = TextAttributes.Bold,
            Layout = new() { FlexShrink = 0 }
        });

        // Equal shares of the free space replace coordinates: rows split the height, cells split each row.
        LayoutOptions share = new() { FlexGrow = 1, FlexBasis = 0 };
        Renderable grid = new(context) { Layout = share with { Overflow = Overflow.Hidden } };
        session.Screen.Add(grid);

        foreach (BoxRenderable[] boxes in Cases(context).Chunk(Columns))
        {
            Renderable row = new(context) { Layout = share with { FlexDirection = FlexDirection.Row, ColumnGap = 1 } };
            grid.Add(row);
            foreach (BoxRenderable box in boxes)
            {
                // The panel behind each box makes its margin and unfilled interior visible.
                BoxRenderable cell = new(context) { BackgroundColor = Palette.Panel, Layout = share };
                box.Layout = box.Layout with { FlexGrow = 1 };
                cell.Add(box);
                row.Add(cell);
            }
        }

        session.KeyDown += (_, key) => { if (key.Key is "escape" or "q") session.Exit(); };
    }

    private static IEnumerable<BoxRenderable> Cases(RenderContext context)
    {
        yield return Labeled(new(context) { Border = BorderSides.All }, "1. Standard box");
        yield return Labeled(new(context) { Border = BorderSides.All, Title = "Title" }, "2. Title");
        yield return Labeled(new(context) { Border = BorderSides.All, Title = "Colorful title", TitleColor = Red }, "3. Colored title");
        yield return Labeled(new(context) { Border = BorderSides.All, BorderColor = Color.Transparent, Title = "Colorful title", TitleColor = Red }, "4. Transparent border");
        yield return Labeled(new(context) { Border = BorderSides.All, BackgroundColor = Blue }, "5. Background fill");
        yield return Labeled(new(context) { Border = BorderSides.All, Layout = new() { Padding = new(1) } }, "6. Padding");
        yield return Labeled(new(context) { Border = BorderSides.All, Layout = new() { Margin = new(1) } }, "7. Margin");
        // In a column, AlignItems works horizontally and JustifyContent vertically.
        yield return Labeled(new(context) { Border = BorderSides.All, Layout = new() { AlignItems = Align.Center } }, "8. Horizontal center");
        yield return Labeled(new(context) { Border = BorderSides.All, Layout = new() { JustifyContent = JustifyContent.Center } }, "9. Vertical center");

        BoxRenderable outer = new(context) { Border = BorderSides.All, Title = "Nested boxes", BackgroundColor = Red };
        outer.Add(Labeled(new(context) { Border = BorderSides.All, BackgroundColor = Blue }, "10. Nested box"));
        yield return outer;

        BoxRenderable Labeled(BoxRenderable box, string label)
        {
            box.Add(new TextRenderable(context) { Content = label, Foreground = Color.White });
            return box;
        }
    }
}
