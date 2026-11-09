using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Sandbox.Demos;

/// <summary>A widget-API port of the upstream scrollbox example: nested scrolling, two axes and clickable children.</summary>
public sealed class ScrollBoxDemo : IDemo
{
    public string Title => "Scrollbox";
    public string Description => "Wheel, Shift+wheel, arrows/hjkl, PageUp/Down, Home/End and thumb dragging. Tab switches focus; Esc returns.";

    public void Run(DemoHost host) => host.RunTree(session =>
    {
        session.Screen.Layout = session.Screen.Layout with { Padding = new(1), Gap = 1 };
        session.Screen.Add(new TextRenderable(session.Context)
        {
            Content = "Wheel / Shift+wheel · arrows/hjkl · PageUp/Down · Home/End · drag thumb · Tab: focus · Esc: menu",
            Foreground = Palette.Muted
        });
        TextRenderable status = new(session.Context) { Content = "Click a row. Inner scrolling passes outward at a boundary." };
        session.Screen.Add(status);
        ScrollBoxRenderable outer = new(session.Context, "outer-scrollbox")
        {
            BorderStyle = BorderStyle.Rounded, Title = " Outer scrollbox ",
            BackgroundColor = Palette.Panel,
            Layout = new() { FlexGrow = 1, MinHeight = 0, Width = LayoutValue.Percent(100) }
        };
        session.Screen.Add(outer);
        ScrollBoxRenderable inner = new(session.Context, "inner-scrollbox")
        {
            BorderStyle = BorderStyle.Single, Title = " Nested, both axes ", ScrollX = true,
            Layout = new() { Height = 7, Margin = new() { Bottom = 1 } }
        };
        outer.Add(inner);
        for (int i = 0; i < 30; i++)
            inner.Add(new TextRenderable(session.Context)
            {
                Content = $"Nested row {i:00}: a deliberately wide row for horizontal wheel scrolling →",
                Layout = new() { Width = 100, Height = 1 }
            });
        for (int i = 0; i < 60; i++)
        {
            int index = i;
            TextRenderable row = new(session.Context, $"clickable-{i}")
            {
                Content = $"Clickable row {i:00} · 界 👩‍💻",
                Foreground = i % 2 == 0 ? Palette.Text : Palette.Muted,
                Layout = new() { Height = 1 }
            };
            row.PointerDown += (_, pointer) => status.Content = $"Clicked row {index:00} at local {pointer.LocalPosition.X},{pointer.LocalPosition.Y}";
            outer.Add(row);
        }
        session.KeyDown += (_, key) =>
        {
            if (key.Key == "escape") session.Exit();
            else if (key.Key == "tab")
            {
                key.PreventDefault();
                if (inner.Focused || inner.HasFocusedDescendant) outer.Focus();
                else inner.Focus();
            }
        };
        outer.Focus();
        if (!session.IsInteractive) { inner.ScrollTo(15, 8); outer.ScrollTo(12); }
    });
}
