using Bbt.OpenTui.Keymap;
using Bbt.OpenTui.Keymap.Hosting;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Binding = Bbt.OpenTui.Keymap.KeymapBinding<Bbt.OpenTui.Renderables.Renderable, Bbt.OpenTui.Keymap.Hosting.OpenTuiKeymapEvent>;

namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class KeymapCoreDemo : IDemo
{
    public string Id => "keymap-core";
    public string Title => "Keymap and textarea";
    public string Description => "Editor commands, a timed leader, and visible pending sequences through the renderer host.";

    public void Run(DemoHost host) => host.RunTree(screen =>
    {
        screen.Screen.Layout = screen.Screen.Layout with { FlexDirection = FlexDirection.Column };
        TextRenderable instructions = new(screen.Context)
        {
            Content = "F2: single after 400 ms | F2 F2: double | F3 then S: select all | Escape: cancel/leave",
        };
        TextRenderable pending = new(screen.Context) { Content = "Pending: none", Foreground = Palette.Accent };
        TextRenderable status = new(screen.Context) { Content = "Type, paste, or edit in the textarea below." };
        TextareaRenderable editor = new(screen.Context, new TextareaRenderable.TextareaOptions
        {
            InitialValue = "These shortcuts use the keymap's editing commands.\nText insertion and paste use the native editor.",
        }) { Layout = new() { Width = LayoutValue.Percent(100), Height = 6 } };
        screen.Screen.Add(instructions);
        screen.Screen.Add(pending);
        screen.Screen.Add(status);
        screen.Screen.Add(editor);
        editor.Focus();

        if (host.Runtime is not { } renderer) return;

        OpenTuiKeymap integration = new(renderer, baseLayoutFallback: true);
        var keymap = integration.Keymap;
        screen.Screen.AttachmentChanged += (_, change) =>
        {
            if (change.Reason == AttachmentReason.Disposed) integration.Dispose();
        };
        keymap.RegisterNeovimDisambiguation(TimeSpan.FromMilliseconds(400));
        keymap.RegisterTimedLeader(new("f3"));
        keymap.PendingSequenceChanged += sequence =>
        {
            if (!pending.IsDisposed) pending.Content = $"Pending: {sequence?.ToString() ?? "none"}";
        };
        keymap.InterceptBefore(input =>
        {
            if (input.Event.Stroke != new KeyStroke("escape") || keymap.PendingSequence is null) return;
            keymap.ClearPendingSequence();
            input.Consume();
        });
        integration.RegisterTextarea(editor, [Binding.FromText("<leader>s", "input.select.all")]);
        keymap.RegisterLayer(new()
        {
            Target = screen.Screen,
            Bindings =
            [
                Binding.FromText("f2", _ => Show("Single: F2")),
                Binding.FromText("f2f2", _ => Show("Double: F2 F2")),
                Binding.FromText("escape", _ => { integration.Dispose(); screen.Exit(); return CommandStatus.Handled; }),
            ],
        });

        CommandStatus Show(string value)
        {
            status.Content = value;
            return CommandStatus.Handled;
        }
    });
}
