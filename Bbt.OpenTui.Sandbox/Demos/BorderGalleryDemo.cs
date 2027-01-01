using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Sandbox.Demos;

/// <summary>
/// Upstream's React border example, extended with border sides and titles:
/// https://github.com/sst/opentui/blob/4954312d749f71e80664aa8b0e8a75384186eb99/packages/react/examples/borders.tsx
/// </summary>
public sealed class BorderGalleryDemo : IDemo
{
    public string Title => "Border gallery";
    public string Description => "Border styles, selected sides, and aligned or colored titles. The filled areas show the space left for content.";

    public void Run(DemoHost host)
    {
        if (!host.RequireSize(74, 22)) { Ui.WaitForExit(host); return; }

        host.RunTree(Build);
    }

    private static void Build(TreeSession session)
    {
        RenderContext context = session.Context;
        LayoutOptions share = new() { FlexGrow = 1, FlexBasis = 0 };
        session.Screen.Layout = session.Screen.Layout with { Overflow = Overflow.Hidden };
        session.Screen.Add(Heading("Border gallery · Esc/Q: back", Palette.Accent));

        AddRow("Styles",
            Case(new(context) { BorderStyle = BorderStyle.Single }, "Single"),
            Case(new(context) { BorderStyle = BorderStyle.Double }, "Double"),
            Case(new(context) { BorderStyle = BorderStyle.Rounded }, "Rounded"),
            Case(new(context) { BorderStyle = BorderStyle.Heavy }, "Heavy"));

        AddRow("Sides · each enabled side takes one cell from the content",
            Case(new(context) { Border = BorderSides.None }, "None\ncontent at 0,0"),
            Case(new(context) { Border = BorderSides.Left }, "Left\ncontent at 1,0"),
            Case(new(context) { Border = BorderSides.Top | BorderSides.Bottom }, "Top, bottom\ncontent at 0,1"),
            Case(new(context) { Border = BorderSides.Top | BorderSides.Left }, "Top, left\ncontent at 1,1"));

        AddRow("Titles · drawn on the border, so they take no extra space",
            Case(new(context)
            {
                Border = BorderSides.All, Title = "Top left", BottomTitle = "Bottom right", BottomTitleAlignment = TitleAlignment.Right
            }, "Left, right"),
            Case(new(context)
            {
                Border = BorderSides.All, Title = "Top center", TitleAlignment = TitleAlignment.Center,
                BottomTitle = "Bottom center", BottomTitleAlignment = TitleAlignment.Center
            }, "Centered"),
            Case(new(context)
            {
                Border = BorderSides.All, Title = "Top right", TitleAlignment = TitleAlignment.Right, BottomTitle = "Bottom left"
            }, "Right, left"),
            Case(new(context)
            {
                Border = BorderSides.All, Title = "Title color", TitleColor = Palette.Warning, BottomTitle = "Both titles"
            }, "Colored"));

        session.KeyDown += (_, key) => { if (key.Key is "escape" or "q") session.Exit(); };

        void AddRow(string heading, params BoxRenderable[] boxes)
        {
            session.Screen.Add(Heading(heading, Palette.Muted));
            Renderable row = new(context) { Layout = share with { FlexDirection = FlexDirection.Row, ColumnGap = 1 } };
            session.Screen.Add(row);
            foreach (BoxRenderable box in boxes)
            {
                // Borders count toward a flex item's size. Borderless cells keep the columns equal.
                Renderable cell = new(context) { Layout = share };
                cell.Add(box);
                row.Add(cell);
            }
        }

        BoxRenderable Case(BoxRenderable box, string label)
        {
            box.Layout = share;
            BoxRenderable content = new(context) { BackgroundColor = Palette.Selection, Layout = share };
            content.Add(new TextRenderable(context) { Content = label, Foreground = Palette.Text });
            box.Add(content);
            return box;
        }

        TextRenderable Heading(string content, Color foreground) => new(context)
        {
            Content = content, Foreground = foreground, Attributes = TextAttributes.Bold, Layout = new() { FlexShrink = 0 }
        };
    }
}
