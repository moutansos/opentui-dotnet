using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Sandbox.Demos;

/// <summary>A selection scene spanning wrapped read-only flows, scrolling and an exclusive editor.</summary>
public sealed class TextSelectionDemo : IDemo
{
    public string Title => "Text selection";
    public string Description => "Drag across wrapped text; drag outside the viewport to scroll. Click the editor to edit; Esc returns.";

    public void Run(DemoHost host) => host.RunTree(session =>
    {
        session.Screen.Layout = session.Screen.Layout with { Padding = new(1), Gap = 1 };
        session.Screen.Add(new TextRenderable(session.Context)
        {
            Content = "Drag to select · edges: autoscroll · editor: Shift+arrows · Esc: menu",
            Selectable = false, Foreground = Palette.Muted
        });
        TextRenderable opening = new(session.Context)
        {
            Content = "Selection follows native wrapped lines, not C# string indices: 界 e\u0301 👩‍💻. Drag from this paragraph into the viewport below.",
            Layout = new() { FlexShrink = 0 }
        };
        session.Screen.Add(opening);
        ScrollBoxRenderable scroll = new(session.Context)
        {
            Title = " Select across rows; hold beyond an edge ", BorderStyle = BorderStyle.Single,
            Layout = new() { FlexGrow = 1, MinHeight = 3 }
        };
        session.Screen.Add(scroll);
        for (int i = 0; i < 40; i++)
            scroll.Add(new TextRenderable(session.Context)
            {
                Content = $"Row {i:00} — wrapped text with wide 界, combining e\u0301 and ZWJ 👩‍💻 clusters. Soft wrapping adds no copied newline.",
                Foreground = i % 2 == 0 ? Palette.Text : Palette.Muted,
                Layout = new() { FlexShrink = 0 }
            });
        TextareaRenderable editor = new(session.Context)
        {
            Text = "Editor-local selection uses the same coordinator.\nClick here, then drag or use Shift+arrows.",
            Background = Palette.Panel, Layout = new() { Height = 3, FlexShrink = 0 }
        };
        session.Screen.Add(editor);
        TextRenderable status = new(session.Context)
        {
            Content = "Selected text appears here (no clipboard service required).", Selectable = false,
            Foreground = Palette.Muted, Layout = new() { Height = 2, FlexShrink = 0 }
        };
        session.Screen.Add(status);
        EventHandler<SelectionChangedEventArgs> changed = (_, _) =>
            status.Content = "Selected: " + session.Context.Selection.GetSelectedText().Replace("\n", " ↵ ");
        session.Context.Selection.Changed += changed;
        session.Screen.AttachmentChanged += (_, change) =>
        {
            if (!change.IsEffectivelyVisible) session.Context.Selection.Changed -= changed;
        };
        session.KeyDown += (_, key) => { if (key.Key == "escape") session.Exit(); };
        if (!session.IsInteractive) session.Context.Selection.Set(new(opening, 0), new(opening, 55));
    });
}
