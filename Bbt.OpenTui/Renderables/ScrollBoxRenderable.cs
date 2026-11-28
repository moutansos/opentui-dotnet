using Bbt.OpenTui.Input;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Renderables;

/// <summary>A native scroll box. Application children belong directly to this renderable;
/// its parts are views over native state and have no independent scene identity.</summary>
public partial class ScrollBoxRenderable : BoxRenderable
{
    private const uint BothRelative = OT_SCENE_SCROLL_RELATIVE_X | OT_SCENE_SCROLL_RELATIVE_Y;
    private static readonly LayoutOptions RootLayout = new() { FlexDirection = FlexDirection.Row, Overflow = Overflow.Hidden };
    private static readonly LayoutValue Full = LayoutValue.Percent(100);
    private sealed record Configuration
    {
        internal uint Axes { get; init; } = OT_SCENE_SCROLL_Y;
        internal bool Sticky { get; init; }
        internal StickyEdge? Edge { get; init; }
        internal bool Culling { get; init; } = true;
        internal Color? WrapperBackground { get; init; }
        internal Color? ContentBackground { get; init; }
        internal ScrollBoxViewportOptions Viewport { get; init; } = new();
        internal ScrollBoxBarOptions Horizontal { get; init; } = new();
        internal ScrollBoxBarOptions Vertical { get; init; } = new();
    }

    private Configuration configuration = new();
    private LayoutOptions contentLayout = new();
    private IDisposable? cleanup;
    private EventHandler<ScrollChangedEventArgs>? scrollChanged;
    private readonly Queue<(long Attempt, Action Callback)> layoutCallbacks = new();
    private sealed record RevealIntent(Renderable Target, ScrollAlignment Align, int Inset, long Attempt);
    private RevealIntent? pendingReveal;
    private bool layoutTicketArmed;
    private CellPoint reportedPosition;
    private long positionRevision, horizontalRevision, verticalRevision;
    private readonly record struct PendingScroll(double? X, double? Y, uint ExplicitStarts);
    private PendingScroll pendingScroll;
    private ulong pendingScrollAfterFrame;
    private WeakReference<Renderable>? anchor;

    public ScrollBoxWrapper Wrapper { get; }
    public ScrollBoxViewport Viewport { get; }
    public ScrollBoxContent Content { get; }
    public ScrollBoxBar VerticalScrollBar { get; }
    public ScrollBoxBar HorizontalScrollBar { get; }

    public ScrollBoxRenderable(RenderContext context, string? id = null)
        : base(context, id, RootLayout,
            static (node, native) => ((ScrollBoxRenderable)node).Initialize(native),
            static node => ((ScrollBoxRenderable)node).cleanup?.Dispose())
    {
        Wrapper = new(this);
        Viewport = new(this);
        Content = new(this);
        VerticalScrollBar = new(this, ScrollOrientation.Vertical);
        HorizontalScrollBar = new(this, ScrollOrientation.Horizontal);
    }

    private void Initialize(NativeRegistration native)
    {
        UploadConfiguration(native.GetHandle(Owner), configuration);
        cleanup = RegisterCleanup(ResetWheel);
    }

    /// <summary>Layout of the outer box. Application flow is set on <see cref="ScrollBoxContent.Layout"/>;
    /// outer padding is forwarded to it. Use <see cref="ScrollBoxViewport.Options"/> for viewport padding.</summary>
    public override LayoutOptions Layout
    {
        get => base.Layout;
        set => Mutate(() =>
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            ReplaceLayout(value with { FlexDirection = FlexDirection.Row, Overflow = Overflow.Hidden }, EncodeContent(contentLayout, value));
        });
    }

    internal LayoutOptions ContentLayout
    {
        get => Read(() => contentLayout);
        set => Mutate(() =>
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            Context.Session.SceneProperties.AddRange(EncodeContent(value, Layout));
            contentLayout = value;
            Context.Invalidate();
        });
    }

    private ScenePropertyStream.Record[] EncodeContent(LayoutOptions content, LayoutOptions outer) =>
        SceneStyle.Encode(NodeHandle(Owner), NativeNumber, content with
        {
            AlignSelf = content.AlignSelf == Align.Auto ? Align.FlexStart : content.AlignSelf,
            FlexShrink = content.FlexShrink ?? 0,
            MinWidth = Fallback(content.MinWidth, Full), MinHeight = Fallback(content.MinHeight, Full),
            MaxWidth = AxisEnabled(0) ? content.MaxWidth : Full, MaxHeight = AxisEnabled(1) ? content.MaxHeight : Full,
            PaddingHorizontal = Fallback(content.PaddingHorizontal, outer.PaddingHorizontal),
            PaddingVertical = Fallback(content.PaddingVertical, outer.PaddingVertical),
            Padding = new()
            {
                Left = Fallback(content.Padding.Left, outer.Padding.Left), Top = Fallback(content.Padding.Top, outer.Padding.Top),
                Right = Fallback(content.Padding.Right, outer.Padding.Right), Bottom = Fallback(content.Padding.Bottom, outer.Padding.Bottom)
            }
        }, OT_STYLE_CONTENT);

    private static LayoutValue Fallback(LayoutValue local, LayoutValue fallback) => local.Unit == LayoutUnit.Undefined ? fallback : local;

    public bool ScrollX { get => Read(() => AxisEnabled(0)); set => Mutate(() => SetAxis(0, value)); }
    public bool ScrollY { get => Read(() => AxisEnabled(1)); set => Mutate(() => SetAxis(1, value)); }
    public bool StickyScroll { get => Read(() => configuration.Sticky); set => Mutate(() => Apply(configuration with { Sticky = value })); }
    public StickyEdge? StickyStart
    {
        get => Read(() => configuration.Edge);
        set => Mutate(() =>
        {
            if (value is { } edge && !Enum.IsDefined(edge)) throw new ArgumentOutOfRangeException(nameof(value));
            Apply(configuration with { Edge = value });
        });
    }

    /// <summary>Whether native is following the one configured edge. A null edge disables following.</summary>
    public bool IsFollowing => Read(() => Follow(configuration) != OT_SCENE_SCROLL_FOLLOW_NONE && ReadState().stuck != 0);
    public bool HasManualScroll => Read(() => Follow(configuration) != OT_SCENE_SCROLL_FOLLOW_NONE && ReadState().stuck == 0);
    public bool ViewportCulling { get => Read(() => configuration.Culling); set => Mutate(() => Apply(configuration with { Culling = value })); }

    private bool AxisEnabled(int axis) => (configuration.Axes & (1u << axis)) != 0;

    private void SetAxis(int axis, bool enabled)
    {
        if (AxisEnabled(axis) == enabled) return;
        uint bit = 1u << axis;
        Apply(configuration with { Axes = enabled ? configuration.Axes | bit : configuration.Axes & ~bit }, restoreContentSize: enabled);
        if (CanNotify) ResetWheel();
    }

    private static uint Follow(Configuration options) => (options.Sticky, options.Edge) switch
    {
        (true, StickyEdge.Top) when (options.Axes & OT_SCENE_SCROLL_Y) != 0 => OT_SCENE_SCROLL_FOLLOW_TOP,
        (true, StickyEdge.Bottom) when (options.Axes & OT_SCENE_SCROLL_Y) != 0 => OT_SCENE_SCROLL_FOLLOW_BOTTOM,
        (true, StickyEdge.Left) when (options.Axes & OT_SCENE_SCROLL_X) != 0 => OT_SCENE_SCROLL_FOLLOW_LEFT,
        (true, StickyEdge.Right) when (options.Axes & OT_SCENE_SCROLL_X) != 0 => OT_SCENE_SCROLL_FOLLOW_RIGHT,
        _ => OT_SCENE_SCROLL_FOLLOW_NONE
    };

    internal Color? WrapperBackground { get => Read(() => configuration.WrapperBackground); set => Mutate(() => Apply(configuration with { WrapperBackground = value })); }
    internal Color? ContentBackground { get => Read(() => configuration.ContentBackground); set => Mutate(() => Apply(configuration with { ContentBackground = value })); }
    internal ScrollBoxViewportOptions ViewportConfiguration
    {
        get => Read(() => configuration.Viewport);
        set => Mutate(() => { ArgumentNullException.ThrowIfNull(value); Apply(configuration with { Viewport = value }); });
    }

    internal ScrollBoxBarOptions GetBarOptions(int axis) => Read(() => BarOptions(axis));
    private ScrollBoxBarOptions BarOptions(int axis) => axis == 1 ? configuration.Vertical : configuration.Horizontal;
    internal void UpdateBarOptions(int axis, Func<ScrollBoxBarOptions, ScrollBoxBarOptions> update) => Mutate(() =>
    {
        var options = update(BarOptions(axis));
        ArgumentNullException.ThrowIfNull(options);
        Apply(axis == 1 ? configuration with { Vertical = options } : configuration with { Horizontal = options });
    });

    private NativeOwnerState Owner => Context.ResourceContext.Native.State;
    private bool CanNotify => !IsDisposed && Context.Session.AcceptsSceneOperations;

    private void Apply(Configuration next, bool restoreContentSize = false)
    {
        if (configuration == next) return;
        var previous = configuration;
        UploadConfiguration(NodeHandle(Owner), next);
        configuration = next;
        // set_scroll resets max constraints when the axes change. Re-stage any requested content overrides.
        if (restoreContentSize && (contentLayout.MaxWidth.Unit != LayoutUnit.Undefined || contentLayout.MaxHeight.Unit != LayoutUnit.Undefined))
            Context.Session.SceneProperties.AddRange(EncodeContent(contentLayout, Layout));
        bool geometryChanged = previous.Axes != next.Axes || Padding(previous.Viewport) != Padding(next.Viewport) ||
            Geometry(previous.Horizontal) != Geometry(next.Horizontal) ||
            Geometry(previous.Vertical) != Geometry(next.Vertical);
        if (geometryChanged) partsRevision++;
        List<Exception> failures = [];
        if (geometryChanged) RenderContext.TryCleanup(CancelBarCapture, failures);
        RenderContext.TryCleanup(Context.Invalidate, failures);
        RenderContext.ThrowCleanup(failures);

        static (ScrollBarVisibility, bool, int, int, bool) Geometry(ScrollBoxBarOptions options) =>
            (options.Visibility, options.Overlay, options.Thickness, options.Gap, options.ShowArrows);
        static (int, int, int, int) Padding(ScrollBoxViewportOptions options) =>
            (options.PaddingLeft, options.PaddingTop, options.PaddingRight, options.PaddingBottom);
    }

    private unsafe void UploadConfiguration(ot_handle node, Configuration next)
    {
        var options = ot_scene_scroll_options.Init();
        options.axes = next.Axes;
        options.culling = next.Culling ? 1u : 0u;
        options.follow = Follow(next);
        options.padding[0] = Padding(next.Viewport.PaddingLeft);
        options.padding[1] = Padding(next.Viewport.PaddingTop);
        options.padding[2] = Padding(next.Viewport.PaddingRight);
        options.padding[3] = Padding(next.Viewport.PaddingBottom);
        if (next.WrapperBackground is { } wrapper)
        {
            options.fills |= OT_SCENE_SCROLL_FILL_WRAPPER;
            OptimizedBuffer.Pack(options.wrapper_background, wrapper);
        }
        if (next.Viewport.BackgroundColor is { } viewport)
        {
            options.fills |= OT_SCENE_SCROLL_FILL_VIEWPORT;
            OptimizedBuffer.Pack(options.viewport_background, viewport);
        }
        if (next.ContentBackground is { } content)
        {
            options.fills |= OT_SCENE_SCROLL_FILL_CONTENT;
            OptimizedBuffer.Pack(options.content_background, content);
        }
        options.bars[0] = EncodeBar(next.Horizontal, next.Axes, OT_SCENE_SCROLL_X);
        options.bars[1] = EncodeBar(next.Vertical, next.Axes, OT_SCENE_SCROLL_Y);
        Context.Session.SceneProperties.Flush();
        Owner.Check(Native.ot_scene_set_scroll(Owner.Pointer, &node, &options), "ot_scene_set_scroll", node);

        static float Padding(int cells) => cells is >= 0 and <= ushort.MaxValue ? cells :
            throw new ArgumentOutOfRangeException(nameof(next), "Viewport padding must be between 0 and 65,535 cells.");
    }

    private static unsafe ot_scene_scroll_bar_options EncodeBar(ScrollBoxBarOptions options, uint axes, uint axis)
    {
        if (options.Thickness is < 1 or > 255 || options.Gap is < 0 or > 255 || !Enum.IsDefined(options.Visibility))
            throw new ArgumentOutOfRangeException(nameof(options));
        ot_scene_scroll_bar_options result = new()
        {
            policy = (axes & axis) == 0 ? OT_SCENE_SCROLL_BAR_NEVER : (uint)options.Visibility,
            placement = options.Overlay ? OT_SCENE_SCROLL_BAR_OVERLAY : OT_SCENE_SCROLL_BAR_INSET,
            thickness = (uint)options.Thickness, gap = (uint)options.Gap, arrows = options.ShowArrows ? 1u : 0u
        };
        OptimizedBuffer.Pack(result.track_foreground, options.ThumbColor);
        OptimizedBuffer.Pack(result.track_background, options.TrackColor);
        return result;
    }

    internal T Observe<T>(Func<ot_scene_scroll_state, T> read) => Read(() => read(ReadState()));

    internal override SelectionScroller? GetSelectionScroller() => Observe<SelectionScroller?>(state =>
    {
        CellPoint position = Position(state);
        return new(ViewportBounds(state), position.X > 0, position.X < Maximum(state, 0),
            position.Y > 0, position.Y < Maximum(state, 1), (x, y) => ScrollBy(x, y));
    });

    private unsafe ot_scene_scroll_state ReadState(bool flush = true)
    {
        if (flush && !Owner.InMeasurementCallback && !Owner.InRecording) Context.Session.SceneProperties.Flush();
        ot_handle node = NodeHandle(Owner);
        var result = ot_scene_scroll_state.Init();
        Owner.Check(Native.ot_scene_get_scroll(Owner.Pointer, &node, &result), "ot_scene_get_scroll", node);
        return result;
    }

    internal static unsafe CellPoint Position(ot_scene_scroll_state state) => new((int)state.offset[0], (int)state.offset[1]);
    internal static unsafe int Extent(ot_scene_scroll_state state, int axis) => checked((int)state.content[axis + 2]);
    internal static unsafe int Maximum(ot_scene_scroll_state state, int axis) => checked((int)state.max[axis]);
    internal static unsafe CellRect ViewportBounds(ot_scene_scroll_state state) => Box(state.viewport).Cells;
    internal static unsafe ScenePaintBox Box(double* rect) => new(rect[0], rect[1], (float)rect[2], (float)rect[3]);
    internal int ViewportSize(ot_scene_scroll_state state, int axis)
    {
        var bounds = ViewportBounds(state);
        var p = configuration.Viewport;
        return Math.Max(0, axis == 1 ? bounds.Height - p.PaddingTop - p.PaddingBottom : bounds.Width - p.PaddingLeft - p.PaddingRight);
    }

    internal unsafe CellRect GetContentBounds() => Observe(state =>
    {
        var outer = ReadNativeLayout(LayoutObservation.Paint, flush: false);
        return new ScenePaintBox(outer.screen_x + state.content[0] - state.offset[0], outer.screen_y + state.content[1] - state.offset[1],
            (float)state.content[2], (float)state.content[3]).Cells;
    });

    internal CellRect GetWrapperBounds() => Observe<CellRect>(state =>
    {
        var horizontal = ScrollBoxBar.Envelope(state.bars[0], 0);
        var vertical = ScrollBoxBar.Envelope(state.bars[1], 1);
        return new(horizontal.X, vertical.Y, horizontal.Width, vertical.Height);
    });

    public int ScrollTop { get => Observe(state => Position(state).Y); set => ScrollAxis(1, value, false); }
    public int ScrollLeft { get => Observe(state => Position(state).X); set => ScrollAxis(0, value, false); }
    public int ScrollWidth => Observe(state => Extent(state, 0));
    public int ScrollHeight => Observe(state => Extent(state, 1));

    public void ScrollTo(int position) => ScrollTop = position;
    public void ScrollTo(int left, int top) => Programmatic(left, top, 0);
    public void ScrollTo((int X, int Y) position) => ScrollTo(position.X, position.Y);
    public void ScrollBy(int delta) => ScrollAxis(1, delta, true);
    public void ScrollBy(int x, int y) => Programmatic(x, y, BothRelative);
    public void ScrollBy((int X, int Y) delta) => ScrollBy(delta.X, delta.Y);

    internal void ScrollAxis(int axis, double value, bool relative) => Programmatic(axis == 0 ? value : 0, axis == 1 ? value : 0,
        relative ? BothRelative : axis == 1 ? OT_SCENE_SCROLL_RELATIVE_X : OT_SCENE_SCROLL_RELATIVE_Y);

    private void Programmatic(double x, double y, uint flags) => Mutate(() =>
    {
        ResetWheel();
        if (!CanNotify) return;
        // The pin drops a reapply target that equals the current stuck offset. Negative infinity
        // explicitly means the start, even before a far-following view has any laid-out range.
        var state = ReadState();
        uint follow = Follow(configuration);
        uint starts = CurrentPendingScroll.ExplicitStarts;
        x = Target(x, OT_SCENE_SCROLL_RELATIVE_X, follow == OT_SCENE_SCROLL_FOLLOW_RIGHT && Position(state).X == 0);
        y = Target(y, OT_SCENE_SCROLL_RELATIVE_Y, follow == OT_SCENE_SCROLL_FOLLOW_BOTTOM && Position(state).Y == 0);
        Move(state, x, y, flags | OT_SCENE_SCROLL_REAPPLY, ScrollChangeReason.Programmatic, starts);

        double Target(double value, uint bit, bool farEdgeAtZero)
        {
            if ((flags & bit) != 0)
            {
                // For relative requests, the sentinel represents numeric zero, not a true infinity.
                if (value == 0 || (starts & bit) == 0) return value;
                flags &= ~bit;
                starts &= ~bit;
                return value;
            }

            starts &= ~bit;
            if (value == int.MaxValue) return double.PositiveInfinity;
            if (value != 0 || !farEdgeAtZero) return value;
            starts |= bit;
            return double.NegativeInfinity;
        }
    });

    private unsafe void Move(ot_scene_scroll_state before, double x, double y, uint flags, ScrollChangeReason reason, uint starts = 0)
    {
        ot_handle node = NodeHandle(Owner);
        var after = ot_scene_scroll_state.Init();
        Owner.Check(Native.ot_scene_scroll_to(Owner.Pointer, &node, x, y, flags, &after), "ot_scene_scroll_to", node);
        bool reapply = (flags & OT_SCENE_SCROLL_REAPPLY) != 0;
        if (reapply) AcceptReapply(before, after, x, y, flags, starts);
        else pendingScroll = default;
        // The pinned move cancels its reveal. Retire our matching retry only after acceptance.
        bool cancelledReveal = pendingReveal is not null;
        pendingReveal = null;
        var previous = Position(before);
        var current = Position(after);
        List<Exception> failures = [];
        if (previous != current || reapply) RenderContext.TryCleanup(Context.Invalidate, failures);
        if (cancelledReveal) RenderContext.TryCleanup(RefreshLayoutTracking, failures);
        RenderContext.TryCleanup(() => NotifyPosition(previous, current, reason), failures);
        RenderContext.ThrowCleanup(failures);
    }

    private PendingScroll CurrentPendingScroll => pendingScrollAfterFrame == Context.Session.LastSceneDoneFrame ? pendingScroll : default;

    private unsafe void AcceptReapply(ot_scene_scroll_state before, ot_scene_scroll_state after, double x, double y, uint flags, uint starts)
    {
        // ABI 2 reports offsets/ranges, not pending command targets or anchor activity.
        // Track only accepted REAPPLY arguments, in the pin's scrollTo then aim order:
        // first check both targets (including untouched ends), then drop a satisfied sticky target.
        var previous = CurrentPendingScroll;
        var (targetX, atX) = AcceptAxis(before, 0, x, previous.X, (flags & OT_SCENE_SCROLL_RELATIVE_X) != 0);
        var (targetY, atY) = AcceptAxis(before, 1, y, previous.Y, (flags & OT_SCENE_SCROLL_RELATIVE_Y) != 0);
        if (targetX == double.PositiveInfinity || targetY == double.PositiveInfinity) anchor = null;

        if (after.stuck != 0)
        {
            switch (Follow(configuration))
            {
                case OT_SCENE_SCROLL_FOLLOW_LEFT or OT_SCENE_SCROLL_FOLLOW_RIGHT when Round(atX) == after.offset[0]:
                    targetX = null;
                    break;
                case OT_SCENE_SCROLL_FOLLOW_TOP or OT_SCENE_SCROLL_FOLLOW_BOTTOM when Round(atY) == after.offset[1]:
                    targetY = null;
                    break;
            }
        }
        pendingScroll = new(targetX, targetY, starts);
        pendingScrollAfterFrame = Context.Session.LastSceneDoneFrame;

        static (double? Target, double Position) AcceptAxis(ot_scene_scroll_state before, int axis, double value, double? pending, bool relative)
        {
            double baseOffset = pending == double.PositiveInfinity ? before.max[axis] : pending ?? before.offset[axis];
            double position = relative ? baseOffset + value : value;
            if (relative && value == 0) return (pending, position);
            bool end = position > 0 && position >= before.max[axis] && before.content[axis + 2] > 0;
            return (end ? double.PositiveInfinity : Round(position), position);
        }

        static double Round(double value) => Math.Floor(value + 0.5);
    }

    public event EventHandler<ScrollChangedEventArgs> ScrollChanged
    {
        add => Mutate(() => ChangeScrollListeners(scrollChanged + value));
        remove => Mutate(() => ChangeScrollListeners(scrollChanged - value));
    }

    private void ChangeScrollListeners(EventHandler<ScrollChangedEventArgs>? handlers)
    {
        SetScrollHook(handlers is not null || HasPartListeners || HasPendingScrollWork);
        scrollChanged = handlers;
    }

    internal void ChangeBarListeners(int axis, bool listening) =>
        SetScrollHook(listening || Bar(1 - axis).HasListeners || scrollChanged is not null || HasPendingScrollWork);

    private bool HasPartListeners => HorizontalScrollBar.HasListeners || VerticalScrollBar.HasListeners;
    private bool HasPendingScrollWork => barPress is not null || layoutCallbacks.Count > 0 || pendingReveal is not null || layoutTicketArmed;
    private void RefreshScrollHook() => SetScrollHook(scrollChanged is not null || HasPartListeners || HasPendingScrollWork);

    private void RefreshLayoutTracking()
    {
        Context.TrackScrollLayout(this, HasPendingScrollWork);
        RefreshScrollHook();
    }

    private void SetScrollHook(bool enabled)
    {
        if (((HookFlags & OT_SCENE_HOOK_SCROLL) != 0) == enabled || !HasNativeNode || !CanNotify) return;
        var previous = enabled ? Position(ReadState()) : default;
        SetHook(OT_SCENE_HOOK_SCROLL, enabled);
        if (enabled) reportedPosition = previous;
    }

    private void NotifyPosition(CellPoint previous, CellPoint current, ScrollChangeReason reason, Func<bool>? interrupted = null)
        => NotifyPosition(previous, current, reason, reason, interrupted);

    private void NotifyPosition(CellPoint previous, CellPoint current, ScrollChangeReason xReason, ScrollChangeReason yReason,
        Func<bool>? interrupted)
    {
        reportedPosition = current;
        if (previous == current) return;
        Context.MarkSelectionGeometryChanged();
        bool xMoved = previous.X != current.X, yMoved = previous.Y != current.Y;
        long x = xMoved ? ++horizontalRevision : horizontalRevision;
        long y = yMoved ? ++verticalRevision : verticalRevision;
        long revision = ++positionRevision;
        bool Active() => CanNotify && interrupted?.Invoke() != true;
        bool CurrentX() => Active() && horizontalRevision == x;
        bool CurrentY() => Active() && verticalRevision == y;
        List<Exception> failures = [];
        RenderContext.TryCleanup(NotifyBox, failures);
        if (yMoved && CurrentY()) RenderContext.TryCleanup(() => VerticalScrollBar.Notify(previous.Y, current.Y, yReason, CurrentY), failures);
        if (xMoved && CurrentX()) RenderContext.TryCleanup(() => HorizontalScrollBar.Notify(previous.X, current.X, xReason, CurrentX), failures);
        RenderContext.ThrowCleanup(failures);

        void NotifyBox()
        {
            if (scrollChanged is not { } handlers) return;
            ScrollChangedEventArgs change = new(previous, current, xMoved ? xReason : null, yMoved ? yReason : null);
            foreach (EventHandler<ScrollChangedEventArgs> handler in handlers.GetInvocationList())
            {
                if (!Active() || positionRevision != revision) return;
                handler(this, change);
            }
        }
    }

    /// <summary>Keep a descendant at its viewport position across layout. The returned action releases
    /// this anchor if it is still current. The anchor ends if the descendant leaves or a programmatic
    /// scroll requests and reaches the end.</summary>
    public Action Anchor(Renderable node) => Mutate<Action>(() =>
    {
        ValidateDescendant(node);
        var token = new WeakReference<Renderable>(node);
        Request(OT_SCENE_SCROLL_REQUEST_ANCHOR, node);
        anchor = token;
        Context.Invalidate();
        return () =>
        {
            if (IsDisposed) return;
            Mutate(() =>
            {
                if (!ReferenceEquals(anchor, token)) return;
                ReleaseAnchor();
                Context.Invalidate();
            });
        };
    });

    internal override void ReconcileNativeScrollAnchor()
    {
        if (anchor?.TryGetTarget(out var target) == true && !IsDescendant(target)) ReleaseAnchor();
    }

    private void ReleaseAnchor()
    {
        // The scroll report doesn't expose anchor activity. Clear it explicitly for a release
        // action or an accepted departure, then retire our matching token.
        // Releasing has no geometry dependency, so it need not flush queued styles.
        Request(OT_SCENE_SCROLL_REQUEST_ANCHOR, flush: false);
        anchor = null;
    }

    /// <summary>Runs once on the owner after a later visible frame's native layout and before paint.
    /// Work scheduled from preparation waits for another attempt; disposing the box drops pending callbacks.</summary>
    public void AfterLayout(Action callback) => Mutate(() =>
    {
        ArgumentNullException.ThrowIfNull(callback);
        layoutCallbacks.EnsureCapacity(layoutCallbacks.Count + 1);
        SetScrollHook(true);
        layoutCallbacks.Enqueue((Context.FrameAttempt, callback));
        Context.TrackScrollLayout(this, true);
        Context.RequestRender();
    });

    internal override void RearmNativeScrollLayout()
    {
        Request(OT_SCENE_SCROLL_REQUEST_LAYOUT);
        layoutTicketArmed = true;
    }

    internal override void NotifyNativeScroll(Func<bool> interrupted)
    {
        var state = ReadState(flush: false);
        bool layout = (state.changes & OT_SCENE_SCROLL_CHANGED_LAYOUT) != 0;
        if (layout) layoutTicketArmed = false;
        List<Exception> failures = [];
        try
        {
            if (barPress is { } press && (!press.PlacementIsCurrent() || !BarCanMove(state, press.Axis))) Context.SetCaptured(null);
            uint follow = state.stuck != 0 ? Follow(configuration) : OT_SCENE_SCROLL_FOLLOW_NONE;
            ScrollChangeReason xReason = follow is OT_SCENE_SCROLL_FOLLOW_LEFT or OT_SCENE_SCROLL_FOLLOW_RIGHT
                ? ScrollChangeReason.Sticky : ScrollChangeReason.Layout;
            ScrollChangeReason yReason = follow is OT_SCENE_SCROLL_FOLLOW_TOP or OT_SCENE_SCROLL_FOLLOW_BOTTOM
                ? ScrollChangeReason.Sticky : ScrollChangeReason.Layout;
            NotifyPosition(reportedPosition, Position(state), xReason, yReason, interrupted);
            if (layout && Ready()) ReplayReveal(interrupted);
            while (layout && Ready() && layoutCallbacks.TryPeek(out var next) && next.Attempt < Context.FrameAttempt)
            {
                layoutCallbacks.Dequeue();
                RenderContext.TryCleanup(next.Callback, failures);
            }
        }
        catch (Exception failure) { failures.Add(failure); }
        if (layout && CanNotify) RenderContext.TryCleanup(RefreshLayoutTracking, failures);
        RenderContext.ThrowCleanup(failures);

        bool Ready() => CanNotify && !interrupted() && IsEffectivelyVisibleCore;
    }

    private void ReplayReveal(Func<bool> interrupted)
    {
        if (pendingReveal is not { } intent || intent.Attempt >= Context.FrameAttempt) return;
        if (!IsDescendant(intent.Target) || anchor?.TryGetTarget(out var anchored) == true && IsDescendant(anchored))
        {
            // A held anchor wins over a reveal during layout, just as in the native solve.
            pendingReveal = null;
            return;
        }
        if (!intent.Target.IsEffectivelyVisibleCore) return;
        var previous = Position(ReadState());
        var state = Request(OT_SCENE_SCROLL_REQUEST_INTO_VIEW, intent.Target, (uint)intent.Align, (uint)intent.Inset);
        pendingScroll = default;
        pendingReveal = null; // Publish before callbacks can replace the intent or dispose the box.
        NotifyPosition(previous, Position(state), ScrollChangeReason.Layout, interrupted);
    }

    public void ScrollChildIntoView(string childId, ScrollAlignment align = ScrollAlignment.Nearest, int inset = 0) => Mutate(() =>
    {
        ArgumentNullException.ThrowIfNull(childId);
        ValidateAlignment(align, inset);
        if (FindDescendantById(childId) is { } child) Reveal(child, align, inset);
    });

    /// <summary>Reveal a descendant using native layout, without changing focus.</summary>
    public void ScrollChildIntoView(Renderable child, ScrollAlignment align = ScrollAlignment.Nearest, int inset = 0) => Mutate(() =>
    {
        ValidateDescendant(child);
        ValidateAlignment(align, inset);
        Reveal(child, align, inset);
    });

    private void Reveal(Renderable child, ScrollAlignment align, int inset)
    {
        ResetWheel();
        if (!CanNotify) return;
        ValidateDescendant(child);
        var previous = Position(ReadState());
        var intent = new RevealIntent(child, align, inset, Context.FrameAttempt);
        SetScrollHook(true);
        ot_scene_scroll_state state;
        try { state = Request(OT_SCENE_SCROLL_REQUEST_INTO_VIEW, child, (uint)align, (uint)inset); }
        catch (Exception primary)
        {
            try { RefreshScrollHook(); }
            catch (Exception cleanupError) { throw new AggregateException(primary, cleanupError); }
            throw;
        }
        pendingScroll = default;
        pendingReveal = intent;
        Context.TrackScrollLayout(this, true);
        Context.RequestRender();
        NotifyPosition(previous, Position(state), ScrollChangeReason.Programmatic);
    }

    private static void ValidateAlignment(ScrollAlignment align, int inset)
    {
        if (!Enum.IsDefined(align)) throw new ArgumentOutOfRangeException(nameof(align));
        ArgumentOutOfRangeException.ThrowIfNegative(inset);
    }

    private void ValidateDescendant(Renderable child)
    {
        ArgumentNullException.ThrowIfNull(child);
        if (!IsDescendant(child))
            throw new ArgumentException("Expected a live descendant of this scroll box.", nameof(child));
    }

    private bool IsDescendant(Renderable child) => !child.IsDisposed && ReferenceEquals(child.Context, Context) &&
        child.AncestorChain().Skip(1).Contains(this);

    private unsafe ot_scene_scroll_state Request(uint kind, Renderable? target = null, uint align = 0, uint inset = 0, bool flush = true)
    {
        ot_handle node = NodeHandle(Owner), child = target?.NodeHandle(Owner) ?? default;
        var result = ot_scene_scroll_state.Init();
        if (flush) Context.Session.SceneProperties.Flush();
        Owner.Check(Native.ot_scene_scroll_request(Owner.Pointer, &node, kind, target is null ? null : &child, align, inset, &result),
            "ot_scene_scroll_request", node);
        return result;
    }

    protected override void DisposeResources()
    {
        layoutCallbacks.Clear();
        pendingReveal = null;
        layoutTicketArmed = false;
        scrollChanged = null;
        VerticalScrollBar.ClearHandlers();
        HorizontalScrollBar.ClearHandlers();
        anchor = null;
        ClearBarPress();
        base.DisposeResources();
    }
}

public enum StickyEdge { Top, Bottom, Left, Right }
public enum ScrollAlignment { Nearest, Start, End }

public sealed class ScrollChangedEventArgs : EventArgs
{
    internal ScrollChangedEventArgs(CellPoint previousPosition, CellPoint position, ScrollChangeReason? horizontalReason,
        ScrollChangeReason? verticalReason)
        => (PreviousPosition, Position, HorizontalReason, VerticalReason) = (previousPosition, position, horizontalReason, verticalReason);

    public CellPoint PreviousPosition { get; }
    public CellPoint Position { get; }
    /// <summary>The common reason, or Layout if the two axes changed for different reasons.</summary>
    public ScrollChangeReason Reason => (HorizontalReason, VerticalReason) switch
    {
        ({ } x, { } y) when x != y => ScrollChangeReason.Layout,
        _ => HorizontalReason ?? VerticalReason ?? ScrollChangeReason.Layout
    };
    public ScrollChangeReason? HorizontalReason { get; }
    public ScrollChangeReason? VerticalReason { get; }
}
