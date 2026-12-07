using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Plugins;
using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class PluginSlotsDemo : IDemo
{
    private sealed record App(string Name);
    private static readonly SlotKey<int> Status = new("status");

    public string Title => "Plugin slots";
    public string Description => "Compose status widgets: M changes mode, S toggles Sync, E toggles a broken plugin, + updates slot data.";

    public void Run(DemoHost host) => host.RunTree(Build);

    private static void Build(TreeSession session)
    {
        RenderContext scene = session.Context;
        var registry = SlotRegistry<App>.Create(scene, $"plugin-slots-demo:{session.Screen.Num}", new("Host"));
        session.Screen.AttachmentChanged += (_, change) =>
        {
            if (change.Reason == AttachmentReason.Disposed) registry.Dispose();
        };
        session.Screen.Layout = session.Screen.Layout with { Padding = new(1), Gap = 1 };
        TextRenderable caption = new(scene) { Foreground = Palette.Accent };
        session.Screen.Add(caption);

        TextRenderable Label(string value) => new(scene) { Content = value, Layout = new() { FlexShrink = 0 } };
        var slot = new SlotRenderable<App, int>(scene, registry, Status, 1,
            fallback: () => [Label($"{registry.Context.Name} ready")],
            failurePlaceholder: (failure, _) => [Label($"[{failure.PluginId} unavailable]")],
            layout: new() { FlexDirection = FlexDirection.Row, Gap = 2, Overflow = Overflow.Hidden, Height = 1 });
        session.Screen.Add(slot);
        session.Screen.Add(Label("M mode · S sync · E error · + data · Q back"));

        registry.Register(new SlotPlugin<App>("counter").Add(Status, (_, value) => Label($"Count {value}")));
        IDisposable? sync = null, broken = null;
        void ToggleSync()
        {
            if (sync is null)
                sync = registry.Register(new SlotPlugin<App>("sync") { Order = -10 }.Add(Status, (_, _) => Label("Sync on")));
            else { sync.Dispose(); sync = null; }
        }
        void ToggleBroken()
        {
            if (broken is null)
                broken = registry.Register(new SlotPlugin<App>("alerts") { Order = 10 }
                    .Add(Status, (_, _) => throw new InvalidOperationException("Alerts are offline.")));
            else { broken.Dispose(); broken = null; }
        }

        ToggleSync();
        if (!session.IsInteractive) ToggleBroken();
        void Describe() => caption.Content = $"Plugin slots · {slot.Mode}";
        Describe();
        session.KeyDown += (_, key) =>
        {
            if (key.Modifiers is not (KeyModifiers.None or KeyModifiers.Shift)) return;
            switch (key.Key)
            {
                case "m":
                    slot.Mode = slot.Mode switch { SlotMode.Append => SlotMode.Replace, SlotMode.Replace => SlotMode.SingleWinner, _ => SlotMode.Append };
                    Describe();
                    break;
                case "s": ToggleSync(); break;
                case "e": ToggleBroken(); break;
                case "+": slot.Data++; break;
                case "q" or "escape": session.Exit(); break;
            }
        };
    }
}
