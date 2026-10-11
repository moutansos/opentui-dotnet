using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Sandbox.Demos;

/// <summary>Drags a panel with the pointer. Headless runs place it and commit one frame.</summary>
public sealed class DragDemo : IDemo
{
    public string Title => "Pointer drag";
    public string Description => "Hit testing routes the pointer to the topmost panel; a drag follows it outside its original bounds.";

    public void Run(DemoHost host)
    {
        if (!host.IsInteractive)
        {
            host.Render(buffer =>
            {
                Ui.Chrome(buffer, host, Title, "drag the panel");
                buffer.DrawBox(4, 3, 16, 5, Palette.Accent, Palette.Panel, title: " drag ");
            });
            return;
        }

        CliRenderer runtime = host.Runtime ?? throw new InvalidOperationException("Pointer routing needs the interactive host.");
        Panel panel = new(runtime.Context)
        {
            Layout = new()
            {
                Position = PositionType.Absolute,
                Inset = new() { Left = 4, Top = 3 },
                Width = 16,
                Height = 5
            },
            BorderStyle = BorderStyle.Rounded,
            Title = " drag "
        };
        runtime.Root.BeforeRender += (_, buffer) => buffer.Clear(Palette.Background);
        runtime.Root.Add(panel);
        panel.PointerDrag += (_, _) => runtime.RequestRender();
        runtime.RequestRender();
        runtime.KeyDown += (_, key) =>
        {
            if (key.Key is "escape" or "q") runtime.Stop();
        };
        host.WaitForKey();
    }

    private sealed class Panel : BoxRenderable
    {
        private CellPoint origin;
        private bool dragging;

        public Panel(RenderContext context) : base(context)
        {
            PointerDown += (_, pointer) =>
            {
                dragging = true;
                origin = pointer.LocalPosition;
            };
            PointerDrag += (_, pointer) =>
            {
                if (!dragging) return;
                Layout = Layout with
                {
                    Inset = new() { Left = pointer.Position.X - origin.X, Top = pointer.Position.Y - origin.Y }
                };
            };
            PointerUp += (_, _) => dragging = false;
        }
    }
}
