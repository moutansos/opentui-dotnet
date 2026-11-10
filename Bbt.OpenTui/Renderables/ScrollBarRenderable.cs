using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Renderables;

public enum ScrollOrientation { Vertical, Horizontal }
public enum ScrollBarVisibility { Auto, Always, Hidden }
public enum ScrollUnit { Absolute, Viewport, Content, Step }
public enum ScrollChangeReason { Programmatic, Wheel, Keyboard, Thumb, Track, Layout, Sticky }

/// <summary>An effective scroll-position change. No-op assignments and blocked interaction do not notify.</summary>
public sealed class ScrollPositionChangedEventArgs : EventArgs
{
    internal ScrollPositionChangedEventArgs(int previousPosition, int position, ScrollChangeReason reason)
        => (PreviousPosition, Position, Reason) = (previousPosition, position, reason);

    public int PreviousPosition { get; }
    public int Position { get; }
    public ScrollChangeReason Reason { get; }
}

/// <summary>A focusable one-cell scrollbar with a proportional thumb. Position and extents are the authoritative
/// state used by ScrollBoxRenderable, not a second copy of the container's offsets. Pointer dragging uses the host's capture.</summary>
public class ScrollBarRenderable : Renderable
{
    private enum Action { Back, Forward, PageBack, PageForward, Start, End }
    private readonly KeyBindingMap<Action> keyMap;
    private int scrollSize, viewportSize, position;
    private int scrollStep = 1;
    private bool hasMetrics, axisEnabled = true, dragging;
    private int dragOffset;
    private ScrollBarVisibility visibility;
    private Color trackColor = Color.Rgb(40, 40, 40), thumbColor = Color.Rgb(130, 130, 130);
    private EventHandler<ScrollPositionChangedEventArgs>? positionChanged;

    public ScrollBarRenderable(RenderContext context, ScrollOrientation orientation = ScrollOrientation.Vertical, string? id = null)
        : base(context, id)
    {
        if (!Enum.IsDefined(orientation)) throw new ArgumentOutOfRangeException(nameof(orientation));
        Orientation = orientation;
        Focusable = true;
        Layout = orientation == ScrollOrientation.Vertical
            ? new() { Width = 1, FlexShrink = 0, AlignSelf = Align.Stretch, Overflow = Overflow.Hidden }
            : new() { Height = 1, FlexShrink = 0, AlignSelf = Align.Stretch, Overflow = Overflow.Hidden };
        string back = orientation == ScrollOrientation.Vertical ? "up" : "left";
        string forward = orientation == ScrollOrientation.Vertical ? "down" : "right";
        keyMap = new([
            new(back, Action.Back), new(forward, Action.Forward),
            new(orientation == ScrollOrientation.Vertical ? "k" : "h", Action.Back),
            new(orientation == ScrollOrientation.Vertical ? "j" : "l", Action.Forward),
            new("pageup", Action.PageBack), new("pagedown", Action.PageForward),
            new("home", Action.Start), new("end", Action.End)
        ]);
        RegisterCleanup(() => dragging = false);
        ApplyVisibility();
    }

    protected override bool CanHaveChildren => false;
    public ScrollOrientation Orientation { get; }

    public int ScrollSize
    {
        get { Check(); return scrollSize; }
        set { CheckMutable(); ArgumentOutOfRangeException.ThrowIfNegative(value); UpdateMetrics(value, viewportSize); }
    }

    public int ViewportSize
    {
        get { Check(); return viewportSize; }
        set { CheckMutable(); ArgumentOutOfRangeException.ThrowIfNegative(value); UpdateMetrics(scrollSize, value); }
    }

    public int Maximum { get { Check(); return Math.Max(0, scrollSize - viewportSize); } }
    internal bool HasMetrics => hasMetrics;
    public int ScrollPosition
    {
        get { Check(); return position; }
        set { CheckMutable(); ChangePosition(value, ScrollChangeReason.Programmatic); }
    }

    public int ScrollStep
    {
        get { Check(); return scrollStep; }
        set { CheckMutable(); ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value); scrollStep = value; }
    }

    /// <summary>Auto hides when content fits. Always reserves a gutter even when content fits; Hidden reserves none.</summary>
    public ScrollBarVisibility Visibility
    {
        get { Check(); return visibility; }
        set
        {
            CheckMutable();
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            visibility = value;
            ApplyVisibility();
        }
    }

    /// <summary>Explicit assignment overrides automatic visibility. ResetVisibilityControl restores it.</summary>
    public override bool Visible
    {
        get => base.Visible;
        set => Visibility = value ? ScrollBarVisibility.Always : ScrollBarVisibility.Hidden;
    }

    public void ResetVisibilityControl() => Visibility = ScrollBarVisibility.Auto;
    public Color TrackColor { get { Check(); return trackColor; } set => Set(ref trackColor, value); }
    public Color ThumbColor { get { Check(); return thumbColor; } set => Set(ref thumbColor, value); }
    public CellRect TrackBounds { get { Check(); return Bounds; } }

    public CellRect ThumbBounds
    {
        get
        {
            Check();
            CellRect track = TrackBounds;
            int length = Orientation == ScrollOrientation.Vertical ? track.Height : track.Width;
            int thumb = scrollSize <= viewportSize ? length : Math.Clamp((int)Math.Round(length * (double)viewportSize / scrollSize), Math.Min(1, length), length);
            int offset = Maximum == 0 ? 0 : (int)Math.Round((length - thumb) * (double)position / Maximum);
            return Orientation == ScrollOrientation.Vertical
                ? new(track.X, track.Y + offset, track.Width, thumb)
                : new(track.X + offset, track.Y, thumb, track.Height);
        }
    }

    public event EventHandler<ScrollPositionChangedEventArgs> PositionChanged
    {
        add { Check(); positionChanged += value; }
        remove { Check(); positionChanged -= value; }
    }

    public void ScrollBy(double delta, ScrollUnit unit = ScrollUnit.Absolute)
    {
        CheckMutable();
        if (!double.IsFinite(delta)) throw new ArgumentOutOfRangeException(nameof(delta));
        double multiplier = unit switch
        {
            ScrollUnit.Absolute => 1, ScrollUnit.Viewport => viewportSize,
            ScrollUnit.Content => scrollSize, ScrollUnit.Step => scrollStep,
            _ => throw new ArgumentOutOfRangeException(nameof(unit))
        };
        ChangePosition((int)Math.Clamp(Math.Round(position + delta * multiplier, MidpointRounding.AwayFromZero), 0, int.MaxValue), ScrollChangeReason.Programmatic);
    }

    internal void SetAxisEnabled(bool value)
    {
        axisEnabled = value;
        ApplyVisibility();
    }

    private void ApplyVisibility() => base.Visible = axisEnabled && visibility switch
    {
        ScrollBarVisibility.Always => true,
        ScrollBarVisibility.Hidden => false,
        _ => scrollSize > viewportSize
    };

    // Layout-only probes never change managed visibility/focus/capture. The context resolves all
    // automatic gutters together using the same Yoga tree, then publishes only the final visibility.
    internal void SetLayoutVisibility(bool value) => LayoutNode.SetVisible(value);

    internal void ResolveAutoVisibility(bool value)
    {
        if (visibility == ScrollBarVisibility.Auto && axisEnabled) base.Visible = value;
        else ApplyVisibility();
    }

    internal void UpdateMetrics(int size, int viewport, int? desired = null, ScrollChangeReason reason = ScrollChangeReason.Layout,
        bool updateVisibility = true)
    {
        bool changed = scrollSize != size || viewportSize != viewport;
        scrollSize = size;
        viewportSize = viewport;
        hasMetrics = true;
        if (updateVisibility) ApplyVisibility();
        if (IsDisposed) return; // Automatic hiding can blur this bar and dispose its owning subtree.
        ChangePosition(desired ?? position, reason);
        if (changed && !IsDisposed) RequestRender();
    }

    internal bool ChangePosition(int value, ScrollChangeReason reason)
    {
        CheckMutable();
        int next = Math.Clamp(value, 0, hasMetrics ? Maximum : int.MaxValue);
        if (next == position) return false;
        int previous = position;
        position = next;
        RequestRender();
        if (positionChanged is not null)
            foreach (EventHandler<ScrollPositionChangedEventArgs> handler in positionChanged.GetInvocationList())
            {
                if (IsDisposed) break;
                handler(this, new(previous, next, reason));
            }
        return true;
    }

    internal bool TryScrollKey(KeyEventArgs key)
    {
        if (!axisEnabled || !keyMap.TryGetAction(key, out Action action)) return false;
        int step = Math.Max(1, viewportSize / 5), page = Math.Max(1, viewportSize / 2);
        long target = action switch
        {
            Action.Back => (long)position - step, Action.Forward => (long)position + step,
            Action.PageBack => (long)position - page, Action.PageForward => (long)position + page,
            Action.Start => 0, _ => Maximum
        };
        return ChangePosition((int)Math.Clamp(target, 0, int.MaxValue), ScrollChangeReason.Keyboard);
    }

    protected override void OnKeyDown(KeyEventArgs key)
    {
        if (TryScrollKey(key)) return;
        foreach (ScrollBoxRenderable box in AncestorChain().OfType<ScrollBoxRenderable>())
            if (box.TryScrollKey(key)) return;
    }

    protected override void OnPointer(PointerEventArgs pointer)
    {
        if (pointer.Kind == PointerEventKind.Down && pointer.Button == MouseButton.Left)
        {
            pointer.StopPropagation();
            Focus();
            // Focus handlers may hide, detach, dispose or move focus away from this bar.
            // Never restore capture after the shared eligibility cleanup released it.
            if (IsDisposed || !IsFocusEligible || !Focused) return;
            CellRect thumb = ThumbBounds;
            dragging = thumb.Contains(pointer.Position);
            dragOffset = Coordinate(pointer.Position) - Start(thumb);
            if (dragging)
            {
                // Capture on the thumb press: even the very first motion may be outside this one-cell bar.
                // The shared router owns release, hover and eligibility cleanup as for any other capture.
                Context.SetCaptured(this);
                RequestRender();
            }
            if (!dragging)
            {
                int direction = Coordinate(pointer.Position) < Start(thumb) ? -1 : 1;
                ChangePosition((int)Math.Clamp((long)position + direction * (long)Math.Max(1, viewportSize / 2), 0, int.MaxValue), ScrollChangeReason.Track);
            }
            pointer.StopPropagation();
        }
        else if (pointer.Kind == PointerEventKind.Drag && pointer.Button == MouseButton.Left && dragging)
        {
            CellRect track = TrackBounds, thumb = ThumbBounds;
            int travel = Length(track) - Length(thumb);
            int offset = Math.Clamp(Coordinate(pointer.Position) - Start(track) - dragOffset, 0, Math.Max(0, travel));
            if (travel > 0) ChangePosition((int)Math.Round(offset * (double)Maximum / travel), ScrollChangeReason.Thumb);
            // Stop propagation, not default: the shared pointer router must still establish capture.
            pointer.StopPropagation();
        }
        else if (pointer.Kind is PointerEventKind.Up or PointerEventKind.DragEnd
            && pointer.Button is MouseButton.Left or MouseButton.None) dragging = false;
    }

    protected override void OnPointerCaptureLost() => dragging = false;

    private int Coordinate(CellPoint point) => Orientation == ScrollOrientation.Vertical ? point.Y : point.X;
    private int Start(CellRect rect) => Orientation == ScrollOrientation.Vertical ? rect.Y : rect.X;
    private int Length(CellRect rect) => Orientation == ScrollOrientation.Vertical ? rect.Height : rect.Width;

    protected override void RenderSelf(OptimizedBuffer buffer)
    {
        Fill(buffer, TrackBounds, trackColor);
        Fill(buffer, ThumbBounds, thumbColor);
    }

    private static void Fill(OptimizedBuffer buffer, CellRect rect, Color color)
    {
        int left = Math.Max(0, rect.X), top = Math.Max(0, rect.Y);
        int right = (int)Math.Min((long)rect.X + rect.Width, buffer.Width);
        int bottom = (int)Math.Min((long)rect.Y + rect.Height, buffer.Height);
        if (right > left && bottom > top) buffer.FillRect(left, top, right - left, bottom - top, color);
    }

    protected override void DisposeResources() => positionChanged = null;
}
