using Bbt.OpenTui.Input;
using Bbt.OpenTui.Keymap;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class KeymapCoreDemo : IDemo
{
    public string Title => "Keymap core";
    public string Description => "Application shortcuts alongside a widget's own input, with g / gg timed disambiguation.";

    public void Run(DemoHost host) => host.RunTree(screen =>
    {
        screen.Screen.Layout = screen.Screen.Layout with { FlexDirection = FlexDirection.Column };
        TextRenderable instructions = new(screen.Context)
        {
            Content = "g: single after 400 ms | gg: double | Ctrl+U: clear input | Escape: leave",
        };
        TextRenderable status = new(screen.Context) { Content = "Ready" };
        InputRenderable input = new(screen.Context, new InputRenderable.InputOptions { Placeholder = "Other keys edit this input" });
        screen.Screen.Add(instructions);
        screen.Screen.Add(status);
        screen.Screen.Add(input);
        input.Focus();

        if (host.Runtime is not { } renderer)
        {
            status.Content = "Demo commands are active in the interactive screen.";
            return;
        }

        Keymap<Renderable, ScreenKey> keymap = new(new ScreenHost(screen, renderer), new() { AmbiguityTimeout = TimeSpan.FromMilliseconds(400) });
        screen.Screen.AttachmentChanged += (_, change) =>
        {
            if (change.Reason == AttachmentReason.Disposed) keymap.Dispose();
        };
        keymap.RegisterLayer(new()
        {
            Commands =
            [
                new("demo.single", _ => Show("Single: g")),
                new("demo.double", _ => Show("Double: gg")),
                new("demo.leave", _ => { keymap.Dispose(); screen.Exit(); return CommandStatus.Handled; }),
            ],
            Bindings =
            [
                new(KeySequence.Literal("g"), "demo.single"),
                new(KeySequence.Literal("gg"), "demo.double"),
                new(new(new KeyStroke("escape")), "demo.leave"),
            ],
        });
        keymap.RegisterLayer(new()
        {
            Target = input,
            TargetMode = KeymapTargetMode.Focus,
            Bindings = [new(new(new KeyStroke("u", KeymapModifiers.Control)), _ =>
            {
                input.Value = "";
                return Show("Input cleared by Ctrl+U");
            })],
        });

        CommandStatus Show(string value)
        {
            status.Content = value;
            return CommandStatus.Handled;
        }
    });

    // This demo uses one screen's input and lifetime; it isn't an adapter for a whole CliRenderer.
    private sealed class ScreenHost(TreeSession screen, CliRenderer renderer) : IKeymapHost<Renderable, ScreenKey>
    {
        public Renderable Root => screen.Screen;
        public Renderable? Focused => screen.Context.Focused;
        public Renderable? GetParent(Renderable target) => ReferenceEquals(target, Root) ? null : target.Parent;
        public bool IsTargetDestroyed(Renderable target) => target.IsDisposed;
        public bool CheckAccess() => renderer.CheckAccess();

        public bool TryPost(Action action)
        {
            try { renderer.Post(action); return true; }
            catch (InvalidOperationException) { return false; }
        }

        public IDisposable SubscribeInput(Action<ScreenKey> listener)
        {
            void Handler(object? sender, KeyEventArgs key) => listener(new(key));
            screen.KeyDown += Handler;
            return new Cleanup(() => screen.KeyDown -= Handler);
        }

        public IDisposable SubscribeFocusChanged(Action listener)
        {
            void Handler(object? sender, FocusChangedEventArgs change) => listener();
            renderer.FocusChanged += Handler;
            return new Cleanup(() => renderer.FocusChanged -= Handler);
        }

        public ScreenKey CreateCommandEvent() => new(new("command"));
        private sealed class Cleanup(Action action) : IDisposable { public void Dispose() => action(); }
    }

    private sealed class ScreenKey(KeyEventArgs key) : IKeymapEvent
    {
        public KeyStroke Stroke => new(key.Key, (KeymapModifiers)key.Modifiers);
        public KeymapEventKind Kind => KeymapEventKind.Press;
        public bool PropagationStopped => key.PropagationStopped;
        public void PreventDefault() => key.PreventDefault();
        public void StopPropagation() => key.StopPropagation();
    }
}
