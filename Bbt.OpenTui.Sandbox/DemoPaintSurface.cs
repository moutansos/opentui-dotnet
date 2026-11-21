using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Sandbox;

// The immediate-mode demos can read their own cells. Native composes this one child's
// surface in the scene; it is never a borrowed renderer buffer or a root paint hook.
internal sealed class DemoPaintSurface : BufferedRenderable
{
    private readonly Color background;
    private Action<OptimizedBuffer>? draw;

    internal DemoPaintSurface(RenderContext context, Color background) : base(context, respectAlpha: false)
    {
        this.background = background;
        Layout = new()
        {
            Position = PositionType.Absolute, Width = LayoutValue.Percent(100), Height = LayoutValue.Percent(100),
            Overflow = Overflow.Hidden
        };
        ZIndex = int.MinValue;
        Visible = false;
    }

    internal void SetDrawing(Action<OptimizedBuffer>? callback) => Mutate(() =>
    {
        draw = callback;
        Visible = callback is not null;
        RequestRender();
    });

    protected override void DrawSurface(OptimizedBuffer buffer)
    {
        buffer.Clear(background);
        draw?.Invoke(buffer);
    }

    protected override void DisposeResources() => draw = null;
}
