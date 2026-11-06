using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Renderables;

/// <summary>A layout-correct scroll container: a root box containing a wrapper, a clipping viewport
/// and a translated content box. Public child operations are routed to <see cref="Content"/>, while
/// the managed Yoga layout of that content stays unchanged and only its computed geometry is offset.</summary>
public class ScrollBoxRenderable : BoxRenderable
{
    private sealed class ContentRenderable : BoxRenderable
    {
        private readonly ScrollBoxRenderable owner;

        internal ContentRenderable(ScrollBoxRenderable owner, RenderContext context, string? id)
            : base(context, id) => this.owner = owner;

        internal override void SynchronizeBounds(int x, int y)
        {
            if (!Visible)
            {
                base.SynchronizeBounds(x, y);
                return;
            }

            LayoutRect rect = LayoutNode.Layout;
            CellRect next = new(
                checked(x + (int)MathF.Round(rect.Left) - owner.ScrollLeft),
                checked(y + (int)MathF.Round(rect.Top) - owner.ScrollTop),
                Math.Max(0, (int)MathF.Round(rect.Width)),
                Math.Max(0, (int)MathF.Round(rect.Height)));
            if (next != Bounds) PublishGeometry(next);

            foreach (Renderable child in Children.ToArray())
                if (!child.IsDisposed) child.SynchronizeBounds(Bounds.X, Bounds.Y);
        }
    }

    private int scrollTop;
    private int scrollLeft;
    private bool scrollX;
    private bool scrollY = true;

    public BoxRenderable Wrapper { get; }
    public BoxRenderable Viewport { get; }
    public BoxRenderable Content { get; }

    public ScrollBoxRenderable(RenderContext context, string? id = null) : base(context, id)
    {
        Wrapper = new BoxRenderable(context, $"{Id}-wrapper")
        {
            Layout = new() { FlexDirection = FlexDirection.Column, FlexGrow = 1 }
        };
        Viewport = new BoxRenderable(context, $"{Id}-viewport")
        {
            Layout = new() { FlexDirection = FlexDirection.Column, FlexGrow = 1, Overflow = Overflow.Hidden }
        };
        Content = new ContentRenderable(this, context, $"{Id}-content")
        {
            Layout = new()
            {
                AlignSelf = Align.FlexStart,
                FlexShrink = 0
            }
        };
        ApplyAxisConstraints();

        base.Add(Wrapper);
        Wrapper.Add(Viewport);
        Viewport.Add(Content);

        GeometryChanged += (_, _) => ClampFields();
        Viewport.GeometryChanged += (_, _) => ClampFields();
        Content.GeometryChanged += (_, _) => ClampFields();
    }

    public int ScrollTop
    {
        get
        {
            Check();
            (int viewport, int content) = ExtentsVertical();
            if (viewport == 0 && content == 0) return scrollTop;
            return Math.Clamp(scrollTop, 0, Math.Max(0, content - viewport));
        }
        set
        {
            CheckMutable();
            scrollTop = ClampVertical(value);
            RequestRender();
        }
    }

    public int ScrollLeft
    {
        get
        {
            Check();
            (int viewport, int content) = ExtentsHorizontal();
            if (viewport == 0 && content == 0) return scrollLeft;
            return Math.Clamp(scrollLeft, 0, Math.Max(0, content - viewport));
        }
        set
        {
            CheckMutable();
            scrollLeft = ClampHorizontal(value);
            RequestRender();
        }
    }

    public int ScrollWidth
    {
        get
        {
            Check();
            int extent = ExtentsHorizontal().content;
            return Math.Max(0, extent);
        }
    }

    public int ScrollHeight
    {
        get
        {
            Check();
            int extent = ExtentsVertical().content;
            return Math.Max(0, extent);
        }
    }

    public void ScrollTo(int position) => ScrollTop = position;

    public void ScrollTo(int left, int top)
    {
        ScrollLeft = left;
        ScrollTop = top;
    }

    public void ScrollTo((int X, int Y) position) => ScrollTo(position.X, position.Y);

    public void ScrollBy(int delta) => ScrollTop += delta;

    public void ScrollBy(int x, int y)
    {
        ScrollLeft += x;
        ScrollTop += y;
    }

    public void ScrollBy((int X, int Y) delta) => ScrollBy(delta.X, delta.Y);

    private (int viewport, int content) ExtentsVertical()
    {
        int viewport = Viewport.Bounds.Height;
        if (viewport == 0) viewport = Math.Max(0, (int)MathF.Round(Viewport.ComputedLayout.Height));
        int content = Content.Bounds.Height;
        if (content == 0) content = Math.Max(0, (int)MathF.Round(Content.ComputedLayout.Height));
        return (viewport, content);
    }

    private (int viewport, int content) ExtentsHorizontal()
    {
        int viewport = Viewport.Bounds.Width;
        if (viewport == 0) viewport = Math.Max(0, (int)MathF.Round(Viewport.ComputedLayout.Width));
        int content = Content.Bounds.Width;
        if (content == 0) content = Math.Max(0, (int)MathF.Round(Content.ComputedLayout.Width));
        return (viewport, content);
    }

    /// <summary>Whether horizontal scrolling is enabled. When false (default), content width is fixed to the viewport
    /// so wrapped text reflows; when true, content can grow beyond the viewport.</summary>
    public bool ScrollX
    {
        get { Check(); return scrollX; }
        set
        {
            CheckMutable();
            if (scrollX == value) return;
            scrollX = value;
            ApplyAxisConstraints();
            RequestRender();
        }
    }

    /// <summary>Whether vertical scrolling is enabled. When false, content height is fixed to the viewport;
    /// when true (default), content can grow beyond the viewport.</summary>
    public bool ScrollY
    {
        get { Check(); return scrollY; }
        set
        {
            CheckMutable();
            if (scrollY == value) return;
            scrollY = value;
            ApplyAxisConstraints();
            RequestRender();
        }
    }

    private void ApplyAxisConstraints()
    {
        LayoutOptions layout = Content.Layout;
        if (scrollX)
        {
            layout = layout with { MinWidth = LayoutValue.Percent(100), MaxWidth = LayoutValue.Undefined };
        }
        else
        {
            layout = layout with { MinWidth = LayoutValue.Percent(100), MaxWidth = LayoutValue.Percent(100) };
        }

        if (scrollY)
        {
            layout = layout with { MinHeight = LayoutValue.Percent(100), MaxHeight = LayoutValue.Undefined };
        }
        else
        {
            layout = layout with { MinHeight = LayoutValue.Percent(100), MaxHeight = LayoutValue.Percent(100) };
        }
        Content.Layout = layout;
    }

    private int ClampVertical(int value)
    {
        (int viewport, int content) = ExtentsVertical();
        if (viewport == 0 && content == 0) return value;
        return Math.Clamp(value, 0, Math.Max(0, content - viewport));
    }

    private int ClampHorizontal(int value)
    {
        (int viewport, int content) = ExtentsHorizontal();
        if (viewport == 0 && content == 0) return value;
        return Math.Clamp(value, 0, Math.Max(0, content - viewport));
    }

    private void ClampFields()
    {
        Check();
        var (vpV, ctV) = ExtentsVertical();
        var (vpH, ctH) = ExtentsHorizontal();
        int newTop = Math.Clamp(scrollTop, 0, Math.Max(0, ctV - vpV));
        int newLeft = Math.Clamp(scrollLeft, 0, Math.Max(0, ctH - vpH));
        if (newTop != scrollTop || newLeft != scrollLeft)
        {
            scrollTop = newTop;
            scrollLeft = newLeft;
            RequestRender();
        }
    }

    public override int Add(Renderable child, int? index = null) => Content.Add(child, index);

    public override int InsertBefore(Renderable child, Renderable? anchor = null) => Content.InsertBefore(child, anchor);

    public override bool Remove(Renderable child) => Content.Remove(child);

    public override Renderable? GetRenderable(string id) => Content.GetRenderable(id);

    public override Renderable? FindDescendantById(string id)
    {
        Renderable? found = Content.FindDescendantById(id);
        return found ?? base.FindDescendantById(id);
    }

    public override IReadOnlyList<Renderable> Children => Content.Children;
}
