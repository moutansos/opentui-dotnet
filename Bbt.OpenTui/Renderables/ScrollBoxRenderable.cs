using Bbt.OpenTui.Input;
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

    private bool scrollX;
    private bool scrollY = true;
    private bool stickyScroll, stickyPending, updatingMetrics;
    private StickyEdge? stickyStart;
    private bool pinnedTop = true, pinnedBottom, pinnedLeft = true, pinnedRight;
    private double wheelX, wheelY;
    private ScrollDirection wheelDirection;
    private IScrollAcceleration acceleration = new LinearScrollAcceleration();
    private EventHandler<ScrollChangedEventArgs>? scrollChanged;

    public BoxRenderable Wrapper { get; }
    public BoxRenderable Viewport { get; }
    public BoxRenderable Content { get; }
    public ScrollBarRenderable VerticalScrollBar { get; }
    public ScrollBarRenderable HorizontalScrollBar { get; }

    /// <summary>The structural root is a row (wrapper plus vertical gutter); put application flow on Content.Layout.</summary>
    public override LayoutOptions Layout
    {
        get => base.Layout;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            base.Layout = value with { FlexDirection = FlexDirection.Row };
        }
    }

    public ScrollBoxRenderable(RenderContext context, string? id = null) : base(context, id)
    {
        Focusable = true;
        Layout = Layout with { FlexDirection = FlexDirection.Row };
        Wrapper = new BoxRenderable(context, $"{Id}-wrapper")
        {
            Layout = new() { FlexDirection = FlexDirection.Column, FlexGrow = 1, FlexBasis = 0, MinWidth = 0, MinHeight = 0 }
        };
        Viewport = new BoxRenderable(context, $"{Id}-viewport")
        {
            Layout = new() { FlexDirection = FlexDirection.Column, FlexGrow = 1, FlexBasis = 0, MinWidth = 0, MinHeight = 0, Overflow = Overflow.Scroll }
        };
        Content = new ContentRenderable(this, context, $"{Id}-content")
        {
            Layout = new()
            {
                AlignSelf = Align.FlexStart,
                FlexShrink = 0
            }
        };
        VerticalScrollBar = new(context, ScrollOrientation.Vertical, $"{Id}-vertical-scrollbar");
        HorizontalScrollBar = new(context, ScrollOrientation.Horizontal, $"{Id}-horizontal-scrollbar");
        HorizontalScrollBar.SetAxisEnabled(false);
        ApplyAxisConstraints();

        base.Add(Wrapper);
        Wrapper.Add(Viewport);
        Viewport.Add(Content);
        base.Add(VerticalScrollBar);
        Wrapper.Add(HorizontalScrollBar);
        VerticalScrollBar.PositionChanged += (_, change) => PositionChanged(change, vertical: true);
        HorizontalScrollBar.PositionChanged += (_, change) => PositionChanged(change, vertical: false);
        RegisterCleanup(ResetWheel);
    }

    public int ScrollTop
    {
        get { Check(); return VerticalScrollBar.ScrollPosition; }
        set
        {
            CheckMutable();
            ResetWheel();
            stickyPending = false;
            VerticalScrollBar.ScrollPosition = value;
            if (!IsDisposed) UpdatePinned();
        }
    }

    public int ScrollLeft
    {
        get { Check(); return HorizontalScrollBar.ScrollPosition; }
        set
        {
            CheckMutable();
            ResetWheel();
            stickyPending = false;
            HorizontalScrollBar.ScrollPosition = value;
            if (!IsDisposed) UpdatePinned();
        }
    }

    public int ScrollWidth
    {
        get
        {
            Check();
            return HorizontalScrollBar.ScrollSize;
        }
    }

    public int ScrollHeight
    {
        get
        {
            Check();
            return VerticalScrollBar.ScrollSize;
        }
    }

    public void ScrollTo(int position) => ScrollTop = position;

    public void ScrollTo(int left, int top)
    {
        ScrollLeft = left;
        if (!IsDisposed) ScrollTop = top;
    }

    public void ScrollTo((int X, int Y) position) => ScrollTo(position.X, position.Y);

    public void ScrollBy(int delta) => ScrollTop = AddClamped(ScrollTop, delta);

    public void ScrollBy(int x, int y)
    {
        ScrollLeft = AddClamped(ScrollLeft, x);
        if (!IsDisposed) ScrollTop = AddClamped(ScrollTop, y);
    }

    public void ScrollBy((int X, int Y) delta) => ScrollBy(delta.X, delta.Y);

    private static int AddClamped(int position, int delta) => (int)Math.Clamp((long)position + delta, 0, int.MaxValue);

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
            HorizontalScrollBar.SetAxisEnabled(value);
            if (IsDisposed) return;
            ResetWheel();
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
            VerticalScrollBar.SetAxisEnabled(value);
            if (IsDisposed) return;
            ResetWheel();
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

    /// <summary>Follows a pinned edge across content and viewport changes. Scrolling away cancels following;
    /// returning to that edge re-engages it. Without StickyStart, each axis follows whichever edge was pinned.</summary>
    public bool StickyScroll
    {
        get { Check(); return stickyScroll; }
        set
        {
            CheckMutable();
            if (stickyScroll == value) return;
            stickyScroll = value;
            stickyPending = value && stickyStart is not null;
            UpdatePinned();
            RequestRender();
        }
    }

    /// <summary>An optional initial/relevant edge. Applied on enabling sticky scrolling or changing this property.</summary>
    public StickyEdge? StickyStart
    {
        get { Check(); return stickyStart; }
        set
        {
            CheckMutable();
            if (value is { } edge && !Enum.IsDefined(edge)) throw new ArgumentOutOfRangeException(nameof(value));
            if (stickyStart == value) return;
            stickyStart = value;
            stickyPending = stickyScroll && value is not null;
            RequestRender();
        }
    }

    public bool IsFollowing
    {
        get
        {
            Check();
            return stickyScroll && (stickyPending || stickyStart switch
            {
                StickyEdge.Top => scrollY && pinnedTop, StickyEdge.Bottom => scrollY && pinnedBottom,
                StickyEdge.Left => scrollX && pinnedLeft, StickyEdge.Right => scrollX && pinnedRight,
                _ => (scrollY && (pinnedTop || pinnedBottom)) || (scrollX && (pinnedLeft || pinnedRight))
            });
        }
    }

    public bool HasManualScroll { get { Check(); return stickyScroll && !IsFollowing; } }

    public IScrollAcceleration ScrollAcceleration
    {
        get { Check(); return acceleration; }
        set { CheckMutable(); ArgumentNullException.ThrowIfNull(value); ResetWheel(); acceleration = value; }
    }

    public event EventHandler<ScrollChangedEventArgs> ScrollChanged
    {
        add { Check(); scrollChanged += value; }
        remove { Check(); scrollChanged -= value; }
    }

    internal IEnumerable<ScrollBarRenderable> AutomaticScrollBars
    {
        get
        {
            if (Viewport.IsDisposed || !Viewport.IsEffectivelyVisible) yield break;
            if (scrollY && !VerticalScrollBar.IsDisposed && ReferenceEquals(VerticalScrollBar.Parent, this)
                && VerticalScrollBar.Visibility == ScrollBarVisibility.Auto) yield return VerticalScrollBar;
            if (scrollX && !HorizontalScrollBar.IsDisposed && ReferenceEquals(HorizontalScrollBar.Parent, Wrapper)
                && HorizontalScrollBar.Parent.IsEffectivelyVisible
                && HorizontalScrollBar.Visibility == ScrollBarVisibility.Auto) yield return HorizontalScrollBar;
        }
    }

    internal bool NeedsScrollBar(ScrollBarRenderable bar)
    {
        LayoutRect viewport = Viewport.ComputedLayout, content = Content.ComputedLayout;
        return bar.Orientation == ScrollOrientation.Vertical
            ? MathF.Round(content.Height) > MathF.Round(viewport.Height)
            : MathF.Round(content.Width) > MathF.Round(viewport.Width);
    }

    internal override void SynchronizeBounds(int x, int y)
    {
        // Read the complete Yoga result, not partially synchronized Bounds. Resolve scroll before walking
        // content so drawing, hits, child geometry and editor cursors all see the same transform this frame.
        if (Visible)
        {
            LayoutRect viewport = Viewport.ComputedLayout, content = Content.ComputedLayout;
            int width = Math.Max(0, (int)MathF.Round(viewport.Width));
            int height = Math.Max(0, (int)MathF.Round(viewport.Height));
            int sizeX = Math.Max(0, (int)MathF.Round(content.Width));
            int sizeY = Math.Max(0, (int)MathF.Round(content.Height));
            int maxX = scrollX ? Math.Max(0, sizeX - width) : 0;
            int maxY = scrollY ? Math.Max(0, sizeY - height) : 0;
            int left = scrollX ? ScrollLeft : 0, top = scrollY ? ScrollTop : 0;
            if (stickyScroll)
            {
                bool topEdge = stickyStart == StickyEdge.Top || (stickyStart is null && pinnedTop);
                bool bottomEdge = stickyStart == StickyEdge.Bottom || (stickyStart is null && pinnedBottom);
                bool leftEdge = stickyStart == StickyEdge.Left || (stickyStart is null && pinnedLeft);
                bool rightEdge = stickyStart == StickyEdge.Right || (stickyStart is null && pinnedRight);
                if (topEdge && (stickyPending || pinnedTop)) top = 0;
                else if (bottomEdge && (stickyPending || pinnedBottom)) top = maxY;
                if (leftEdge && (stickyPending || pinnedLeft)) left = 0;
                else if (rightEdge && (stickyPending || pinnedRight)) left = maxX;
            }
            updatingMetrics = true;
            try
            {
                ScrollChangeReason reason = stickyScroll && IsFollowing ? ScrollChangeReason.Sticky : ScrollChangeReason.Layout;
                VerticalScrollBar.UpdateMetrics(sizeY, height, top, reason, updateVisibility: false);
                if (IsDisposed) return;
                HorizontalScrollBar.UpdateMetrics(sizeX, width, left, reason, updateVisibility: false);
                if (IsDisposed) return;
            }
            finally { updatingMetrics = false; }
            if (width > 0 && height > 0) stickyPending = false;
            UpdatePinned(preserveEmpty: true);
        }
        base.SynchronizeBounds(x, y);
    }

    private void UpdatePinned(bool preserveEmpty = false)
    {
        if (!preserveEmpty || VerticalScrollBar.Maximum > 0)
        {
            pinnedTop = ScrollTop == 0;
            pinnedBottom = VerticalScrollBar.HasMetrics && ScrollTop == VerticalScrollBar.Maximum;
        }
        if (!preserveEmpty || HorizontalScrollBar.Maximum > 0)
        {
            pinnedLeft = ScrollLeft == 0;
            pinnedRight = HorizontalScrollBar.HasMetrics && ScrollLeft == HorizontalScrollBar.Maximum;
        }
        // When content fits, the configured edge is still pinned and must follow later growth.
        if (stickyScroll && VerticalScrollBar.HasMetrics && VerticalScrollBar.Maximum == 0 && stickyStart is StickyEdge.Top or StickyEdge.Bottom)
            (pinnedTop, pinnedBottom) = (stickyStart == StickyEdge.Top, stickyStart == StickyEdge.Bottom);
        if (stickyScroll && HorizontalScrollBar.HasMetrics && HorizontalScrollBar.Maximum == 0 && stickyStart is StickyEdge.Left or StickyEdge.Right)
            (pinnedLeft, pinnedRight) = (stickyStart == StickyEdge.Left, stickyStart == StickyEdge.Right);
    }

    private void PositionChanged(ScrollPositionChangedEventArgs change, bool vertical)
    {
        if (!updatingMetrics)
        {
            stickyPending = false;
            if (change.Reason != ScrollChangeReason.Wheel) ResetWheel();
        }
        UpdatePinned(preserveEmpty: updatingMetrics);
        if (scrollChanged is null) return;
        CellPoint current = new(ScrollLeft, ScrollTop);
        CellPoint previous = vertical ? current with { Y = change.PreviousPosition } : current with { X = change.PreviousPosition };
        foreach (EventHandler<ScrollChangedEventArgs> handler in scrollChanged.GetInvocationList())
        {
            if (IsDisposed) break;
            handler(this, new(previous, current, change.Reason));
        }
    }

    protected override void OnKeyDown(KeyEventArgs key)
    {
        if (TryScrollKey(key)) return;
        foreach (ScrollBoxRenderable ancestor in AncestorChain().Skip(1).OfType<ScrollBoxRenderable>())
            if (ancestor.TryScrollKey(key)) return;
    }

    internal override bool TryScrollKey(KeyEventArgs key)
    {
        bool changed = (scrollY && VerticalScrollBar.TryScrollKey(key)) || (scrollX && HorizontalScrollBar.TryScrollKey(key));
        if (changed && !IsDisposed) ResetWheel();
        return changed;
    }

    protected override void OnPointer(PointerEventArgs pointer)
    {
        if (pointer.Kind == PointerEventKind.Down && !HasFocusedDescendant) Focus();
        if (pointer.Kind != PointerEventKind.Scroll || pointer.ScrollDelta == 0) return;
        ScrollDirection direction = pointer.Scroll;
        if (pointer.Modifiers.HasFlag(KeyModifiers.Shift))
            direction = direction switch
            {
                ScrollDirection.Up => ScrollDirection.Left, ScrollDirection.Down => ScrollDirection.Right,
                ScrollDirection.Left => ScrollDirection.Up, _ => ScrollDirection.Down
            };
        bool horizontal = direction is ScrollDirection.Left or ScrollDirection.Right;
        ScrollBarRenderable bar = horizontal ? HorizontalScrollBar : VerticalScrollBar;
        int sign = direction is ScrollDirection.Up or ScrollDirection.Left ? -1 : 1;
        if (!(horizontal ? scrollX : scrollY) || (sign < 0 ? bar.ScrollPosition == 0 : bar.ScrollPosition >= bar.Maximum))
        {
            ResetWheel();
            return; // At a boundary, the unchanged report bubbles to the enclosing scrollbox.
        }
        if (direction != wheelDirection) ResetWheel();
        wheelDirection = direction;
        double multiplier = acceleration.Tick();
        if (!double.IsFinite(multiplier) || multiplier < 0) throw new InvalidOperationException("Scroll acceleration must return a finite nonnegative multiplier.");
        ref double accumulator = ref (horizontal ? ref wheelX : ref wheelY);
        accumulator = Math.Clamp(accumulator + sign * Math.Min(int.MaxValue, pointer.ScrollDelta * multiplier), -int.MaxValue, int.MaxValue);
        int cells = (int)Math.Truncate(accumulator);
        accumulator -= cells;
        if (cells != 0) bar.ChangePosition(AddClamped(bar.ScrollPosition, cells), ScrollChangeReason.Wheel);
        // A fractional report belongs to this container too: never also scroll its parent.
        pointer.StopPropagation();
    }

    private void ResetWheel()
    {
        wheelX = wheelY = 0;
        wheelDirection = ScrollDirection.None;
        acceleration.Reset();
    }

    /// <summary>Scrolls by the smallest amount that reveals a descendant; does not change focus.</summary>
    public void ScrollChildIntoView(string childId)
    {
        CheckMutable();
        ArgumentNullException.ThrowIfNull(childId);
        if (Content.FindDescendantById(childId) is not { } child) return;
        CellRect childBounds = child.Bounds, viewport = Viewport.Bounds;
        static int Delta(int start, int size, int viewStart, int viewSize)
        {
            if (start < viewStart && start + size > viewStart + viewSize) return 0;
            if (start < viewStart) return start - viewStart;
            return start + size > viewStart + viewSize ? start + size - viewStart - viewSize : 0;
        }
        ScrollBy(scrollX ? Delta(childBounds.X, childBounds.Width, viewport.X, viewport.Width) : 0,
            scrollY ? Delta(childBounds.Y, childBounds.Height, viewport.Y, viewport.Height) : 0);
    }

    public override int Add(Renderable child, int? index = null) => Content.Add(child, index);

    public override int InsertBefore(Renderable child, Renderable? anchor = null) => Content.InsertBefore(child, anchor);

    public override bool Remove(Renderable child)
    {
        CheckMutable();
        ArgumentNullException.ThrowIfNull(child);
        if (ReferenceEquals(child.Parent, this)) return base.Remove(child);
        if (ReferenceEquals(child.Parent, Wrapper)) return Wrapper.Remove(child);
        if (ReferenceEquals(child.Parent, Viewport)) return Viewport.Remove(child);
        return Content.Remove(child);
    }

    public override Renderable? GetRenderable(string id) => Content.GetRenderable(id);

    public override Renderable? FindDescendantById(string id)
    {
        Renderable? found = Content.FindDescendantById(id);
        return found ?? base.FindDescendantById(id);
    }

    public override IReadOnlyList<Renderable> Children => Content.Children;

    protected override void DisposeResources() => scrollChanged = null;
}

public enum StickyEdge { Top, Bottom, Left, Right }

public sealed class ScrollChangedEventArgs : EventArgs
{
    internal ScrollChangedEventArgs(CellPoint previousPosition, CellPoint position, ScrollChangeReason reason)
        => (PreviousPosition, Position, Reason) = (previousPosition, position, reason);

    public CellPoint PreviousPosition { get; }
    public CellPoint Position { get; }
    public ScrollChangeReason Reason { get; }
}
