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

        host.RunTree(session =>
        {
            Panel panel = new(session.Context)
            {
                Layout = new()
                {
                    Position = PositionType.Absolute,
                    Inset = new() { Left = 4, Top = 3 },
                    Width = 16,
                    Height = 5
                },
                Border = BorderSides.All,
                BorderColor = Palette.Accent,
                BackgroundColor = Palette.Panel,
                BorderStyle = BorderStyle.Rounded,
                Title = " drag "
            };
            session.Screen.Add(panel);
            session.KeyDown += (_, key) =>
            {
                if (key.Key is "escape" or "q") session.Exit();
            };
        });
    }

    private sealed class Panel : BoxRenderable
    {
        private CellPoint origin;
        private bool dragging;

        public Panel(RenderContext context) : base(context)
        {
            PointerDrag += (_, pointer) =>
            {
                if (!dragging)
                {
                    dragging = true;
                    origin = pointer.LocalPosition;
                }
                Layout = Layout with
                {
                    Inset = new() { Left = pointer.Position.X - origin.X, Top = pointer.Position.Y - origin.Y }
                };
            };
            PointerUp += (_, _) => dragging = false;
        }

        protected override void OnPointerCaptureLost() => dragging = false;
    }
}
