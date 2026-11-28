using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Renderables;

public enum ScrollOrientation { Vertical, Horizontal }
public enum ScrollBarVisibility { Auto, Always, Hidden }
public enum ScrollUnit { Absolute, Viewport, Content, Step }
public enum ScrollChangeReason { Programmatic, Wheel, Keyboard, Thumb, Track, Layout, Sticky, Arrow }

/// <summary>Appearance of one end arrow. A null glyph selects the native direction glyph.</summary>
public sealed record ScrollBarArrowOptions
{
    public Color ForegroundColor { get; init; } = Color.White;
    public Color BackgroundColor { get; init; } = Color.Transparent;
    public TextAttributes Attributes { get; init; }
    /// <summary>A one-cell scalar in the Session's width method. Controls and line/paragraph separators are rejected.</summary>
    public Rune? Glyph { get; init; }
}

/// <summary>Appearance of the native slider track, independent of scroll metrics.</summary>
public sealed record ScrollBarTrackOptions
{
    public Color BackgroundColor { get; init; } = Color.Rgb(40, 40, 40);
    public Color ForegroundColor { get; init; } = Color.Rgb(130, 130, 130);
    /// <summary>Optional positive finite virtual thumb viewport. Null follows the bar's viewport size.</summary>
    public double? ViewportSize { get; init; }
}

/// <summary>An effective scroll-position change. No-op assignments and blocked interaction do not notify.</summary>
public sealed class ScrollPositionChangedEventArgs : EventArgs
{
    internal ScrollPositionChangedEventArgs(int previousPosition, int position, ScrollChangeReason reason)
        => (PreviousPosition, Position, Reason) = (previousPosition, position, reason);

    public int PreviousPosition { get; }
    public int Position { get; }
    public ScrollChangeReason Reason { get; }
}

/// <summary>A focusable scrollbar with a native slider track and optional native end arrows.</summary>
public class ScrollBarRenderable : Renderable
{
    private static readonly TimeSpan InitialRepeatDelay = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan RepeatInterval = TimeSpan.FromMilliseconds(200);
    private static readonly ScrollBarTrackOptions DefaultTrack = new();
    private static readonly ScrollBarArrowOptions DefaultArrow = new();

    internal enum KeyAction { Back, Forward, PageBack, PageForward, Start, End }
    internal static KeyBindingMap<KeyAction> CreateKeyMap(bool vertical) => new([
        new(vertical ? "up" : "left", KeyAction.Back), new(vertical ? "down" : "right", KeyAction.Forward),
        new(vertical ? "k" : "h", KeyAction.Back), new(vertical ? "j" : "l", KeyAction.Forward),
        new("pageup", KeyAction.PageBack), new("pagedown", KeyAction.PageForward),
        new("home", KeyAction.Start), new("end", KeyAction.End)
    ]);
    private KeyBindingMap<KeyAction> keyMap = null!;
    private ScrollOrientation orientation;
    private Part track = null!, startArrow = null!, endArrow = null!;
    private int scrollSize, viewportSize, position, scrollStep = 1;
    private bool hasMetrics, axisEnabled = true, dragging, arrowPressed, showArrows, arrowRepeatEnabled = true;
    private double dragOffset;
    private long arrowsRevision, positionRevision;
    private ScrollBarVisibility visibility;
    private ScrollBarTrackOptions trackOptions = DefaultTrack;
    private ScrollBarArrowOptions startArrowOptions = DefaultArrow, endArrowOptions = DefaultArrow;
    private EventHandler<ScrollPositionChangedEventArgs>? positionChanged;
    private ArrowHold? hold;

    private sealed class ArrowHold(int direction, Func<TimeSpan, Action, ITimer> schedule, Func<bool>? interrupted)
    {
        internal int Direction { get; } = direction;
        internal Func<TimeSpan, Action, ITimer> Schedule { get; } = schedule;
        internal Func<bool>? Interrupted { get; } = interrupted;
        internal ITimer? Timer { get; set; }
    }

    private sealed class Part : Renderable
    {
        private readonly ScrollBarRenderable bar;
        private readonly bool isArrow;

        internal Part(ScrollBarRenderable bar, uint kind, LayoutOptions layout, Action<Renderable, NativeRegistration> initialize)
            : base(bar.Context, null, kind, initialize: initialize, initialLayout: layout)
        {
            this.bar = bar;
            isArrow = kind == OT_SCENE_ARROW;
        }

        internal override Renderable? PointerIdentity => !isArrow || bar.showArrows ? bar : null;
    }

    public ScrollBarRenderable(RenderContext context, ScrollOrientation orientation = ScrollOrientation.Vertical, string? id = null)
        : base(context, id, OT_SCENE_BOX, initialize: (node, _) => ((ScrollBarRenderable)node).InitializeParts(orientation),
            abortInitialization: static node => ((ScrollBarRenderable)node).ReleaseUnpublishedParts(),
            initialLayout: InitialLayout(orientation), initiallyFocusable: true, initiallyVisible: false)
    {
    }

    private static LayoutOptions InitialLayout(ScrollOrientation orientation)
    {
        if (!Enum.IsDefined(orientation)) throw new ArgumentOutOfRangeException(nameof(orientation));
        return orientation == ScrollOrientation.Vertical
            ? new() { Width = 1, FlexShrink = 0, AlignSelf = Align.Stretch, Overflow = Overflow.Hidden }
            : new() { Height = 1, FlexShrink = 0, AlignSelf = Align.Stretch, Overflow = Overflow.Hidden, FlexDirection = FlexDirection.Row };
    }

    private void InitializeParts(ScrollOrientation axis)
    {
        orientation = axis;
        bool vertical = axis == ScrollOrientation.Vertical;
        keyMap = CreateKeyMap(vertical);
        LayoutOptions arrowLayout = vertical
            ? new() { Height = 1, FlexShrink = 1, AlignSelf = Align.Stretch }
            : new() { Width = 1, FlexShrink = 1, AlignSelf = Align.Stretch };
        uint first = FirstArrowDirection;
        startArrow = new(this, OT_SCENE_ARROW, arrowLayout, (_, node) => SetArrow(node.GetHandle(Owner), first, DefaultArrow));
        track = new(this, OT_SCENE_SLIDER, new() { FlexGrow = 1, FlexShrink = 1, FlexBasis = 0, AlignSelf = Align.Stretch },
            (_, node) => SceneSlider.Set(Context, node.GetHandle(Owner), SliderAxis, 0, 0, 0, 1,
                DefaultTrack.ForegroundColor, DefaultTrack.BackgroundColor));
        endArrow = new(this, OT_SCENE_ARROW, arrowLayout, (_, node) => SetArrow(node.GetHandle(Owner), first + 1, DefaultArrow));
        AddStructuralChild(startArrow);
        AddStructuralChild(track);
        AddStructuralChild(endArrow);
        StageArrows(false);
    }

    private void ReleaseUnpublishedParts()
    {
        // Destruction of the unpublished parent detaches native children; the managed
        // facade still owns each accepted part and releases them on this same owner turn.
        List<Exception> failures = [];
        if (endArrow is not null) RenderContext.TryCleanup(endArrow.DisposeFromContext, failures);
        if (track is not null) RenderContext.TryCleanup(track.DisposeFromContext, failures);
        if (startArrow is not null) RenderContext.TryCleanup(startArrow.DisposeFromContext, failures);
        RenderContext.ThrowCleanup(failures);
    }

    private NativeOwnerState Owner => Context.ResourceContext.Native.State;
    private SliderOrientation SliderAxis => Orientation == ScrollOrientation.Vertical ? SliderOrientation.Vertical : SliderOrientation.Horizontal;
    private uint FirstArrowDirection => Orientation == ScrollOrientation.Vertical ? 0u : 2u;

    protected override bool CanHaveChildren => false;
    internal override bool CaptureRequiresFocusable => true;
    internal override long PointerPartsRevision => arrowsRevision;
    public override IReadOnlyList<Renderable> Children => [];
    public override Renderable? GetRenderable(string id) => Read<Renderable?>(() => { ArgumentNullException.ThrowIfNull(id); return null; });
    public ScrollOrientation Orientation => orientation;

    public override LayoutOptions Layout
    {
        get => base.Layout;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            base.Layout = value with { FlexDirection = Orientation == ScrollOrientation.Vertical ? FlexDirection.Column : FlexDirection.Row };
        }
    }

    public int ScrollSize
    {
        get => Read(() => scrollSize);
        set => Mutate(() => { ArgumentOutOfRangeException.ThrowIfNegative(value); UpdateMetrics(value, viewportSize); });
    }

    public int ViewportSize
    {
        get => Read(() => viewportSize);
        set => Mutate(() => { ArgumentOutOfRangeException.ThrowIfNegative(value); UpdateMetrics(scrollSize, value); });
    }

    public int Maximum => Read(() => Math.Max(0, scrollSize - viewportSize));
    internal bool HasMetrics => hasMetrics;

    public int ScrollPosition
    {
        get => Read(() => position);
        set => Mutate(() => ChangePosition(value, ScrollChangeReason.Programmatic));
    }

    public int ScrollStep
    {
        get => Read(() => scrollStep);
        set => Mutate(() => { ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value); scrollStep = value; });
    }

    /// <summary>Auto hides when content fits. Always reserves a gutter; Hidden reserves none.</summary>
    public ScrollBarVisibility Visibility
    {
        get => Read(() => visibility);
        set => Mutate(() =>
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            visibility = value;
            ApplyVisibility();
        });
    }

    /// <summary>Explicit assignment overrides automatic visibility. ResetVisibilityControl restores it.</summary>
    public override bool Visible
    {
        get => base.Visible;
        set => Visibility = value ? ScrollBarVisibility.Always : ScrollBarVisibility.Hidden;
    }

    public void ResetVisibilityControl() => Visibility = ScrollBarVisibility.Auto;

    /// <summary>Whether the native start and end arrow slots participate in layout, paint and input.</summary>
    public bool ShowArrows
    {
        get => Read(() => showArrows);
        set => Mutate(() =>
        {
            if (showArrows == value) return;
            StageArrows(value);
            showArrows = value;
            arrowsRevision++;
            if (!value && arrowPressed && ReferenceEquals(Context.CapturedCore, this)) Context.SetCaptured(null);
            Context.Invalidate();
        });
    }

    private void StageArrows(bool visible) => Context.Session.SceneProperties.AddRange([
        startArrow.DisplayRecord(startArrow.NodeHandle(Owner), visible), endArrow.DisplayRecord(endArrow.NodeHandle(Owner), visible)
    ]);

    /// <summary>When true, a held arrow repeats after 500 ms and every 200 ms thereafter.</summary>
    public bool ArrowRepeatEnabled
    {
        get => Read(() => arrowRepeatEnabled);
        set => Mutate(() =>
        {
            arrowRepeatEnabled = value;
            if (!value) StopRepeating();
        });
    }

    /// <summary>Options for the up or left arrow. Assign null to restore defaults.</summary>
    [AllowNull]
    public ScrollBarArrowOptions StartArrowOptions
    {
        get => Read(() => startArrowOptions);
        set => Mutate(() => ChangeArrow(startArrow, FirstArrowDirection, ref startArrowOptions, value ?? DefaultArrow));
    }

    /// <summary>Options for the down or right arrow. Assign null to restore defaults.</summary>
    [AllowNull]
    public ScrollBarArrowOptions EndArrowOptions
    {
        get => Read(() => endArrowOptions);
        set => Mutate(() => ChangeArrow(endArrow, FirstArrowDirection + 1, ref endArrowOptions, value ?? DefaultArrow));
    }

    /// <summary>Track appearance. Assign null to restore default colors and proportional thumb sizing.</summary>
    [AllowNull]
    public ScrollBarTrackOptions TrackOptions
    {
        get => Read(() => trackOptions);
        set => Mutate(() => SetTrackOptions(value ?? DefaultTrack));
    }

    public Color TrackColor
    {
        get => Read(() => trackOptions.BackgroundColor);
        set => Mutate(() => SetTrackOptions(trackOptions with { BackgroundColor = value }));
    }

    public Color ThumbColor
    {
        get => Read(() => trackOptions.ForegroundColor);
        set => Mutate(() => SetTrackOptions(trackOptions with { ForegroundColor = value }));
    }

    private void SetTrackOptions(ScrollBarTrackOptions options)
    {
        if (trackOptions == options) return;
        if (options.ViewportSize is { } viewport && (!double.IsFinite(viewport) || viewport <= 0))
            throw new ArgumentOutOfRangeException(nameof(options), "The thumb viewport must be positive and finite.");
        UploadTrack(scrollSize, viewportSize, position, options);
        trackOptions = options;
        Context.Invalidate();
    }

    private void ChangeArrow(Part part, uint direction, ref ScrollBarArrowOptions field, ScrollBarArrowOptions options)
    {
        if (field == options) return;
        Context.Session.SceneProperties.Flush();
        SetArrow(part.NodeHandle(Owner), direction, options);
        field = options;
        Context.Invalidate();
    }

    private void SetArrow(ot_handle node, uint direction, ScrollBarArrowOptions options) => SetNativeArrow(Context, node, direction, options);

    internal static unsafe void SetNativeArrow(RenderContext context, ot_handle node, uint direction, ScrollBarArrowOptions options,
        uint? scrollAxis = null, uint end = 0)
    {
        var owner = context.ResourceContext.Native.State;
        var native = ot_scene_arrow_options.Init();
        native.direction = direction;
        native.attributes = (uint)options.Attributes;
        OptimizedBuffer.Pack(native.foreground, options.ForegroundColor);
        OptimizedBuffer.Pack(native.background, options.BackgroundColor);
        Span<byte> utf8 = stackalloc byte[4];
        if (options.Glyph is { } glyph)
        {
            if (Rune.IsControl(glyph) || Rune.GetUnicodeCategory(glyph) is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                throw new ArgumentException("Use a printable one-cell arrow glyph.", nameof(options));
            utf8 = utf8[..glyph.EncodeToUtf8(utf8)];
            fixed (byte* text = utf8) ValidateGlyphWidth(context, text, (uint)utf8.Length);
        }
        else utf8 = [];
        fixed (byte* text = utf8)
        {
            if (scrollAxis is { } axis)
                owner.Check(Native.ot_scene_set_scroll_arrow(owner.Pointer, &node, axis, end, &native, text, (uint)utf8.Length),
                    "ot_scene_set_scroll_arrow", node);
            else owner.Check(Native.ot_scene_set_arrow(owner.Pointer, &node, &native, text, (uint)utf8.Length), "ot_scene_set_arrow", node);
        }
    }

    private static unsafe void ValidateGlyphWidth(RenderContext context, byte* text, uint length)
    {
        var owner = context.ResourceContext.Native.State;
        // The arrow kind has no intrinsic measurement. Query the same checked Unicode width
        // API used by Core to validate this glyph against the fixed-size Yoga slot.
        ot_handle unicode = default;
        owner.Check(Native.ot_unicode_create(owner.Pointer, text, length, (uint)context.Session.WidthMethod, &unicode), "ot_unicode_create");
        try
        {
            ot_unicode_char cell = default;
            uint count = 0;
            owner.Check(Native.ot_unicode_get(owner.Pointer, &unicode, &cell, 1, &count), "ot_unicode_get", unicode);
            if (count != 1 || cell.width != 1) throw new ArgumentException("Use a printable one-cell arrow glyph.", "options");
        }
        finally { owner.Check(Native.ot_unicode_destroy(owner.Pointer, &unicode), "ot_unicode_destroy", unicode); }
    }

    public CellRect TrackBounds => Read(() => track.PaintBoxCore.Cells);
    public CellRect ThumbBounds => Read(() => SceneSlider.GetThumb(track, SliderAxis).Bounds);

    public event EventHandler<ScrollPositionChangedEventArgs> PositionChanged
    {
        add => Mutate(() => positionChanged += value);
        remove => Mutate(() => positionChanged -= value);
    }

    public void ScrollBy(double delta, ScrollUnit unit = ScrollUnit.Absolute) => Mutate(() =>
    {
        if (!double.IsFinite(delta)) throw new ArgumentOutOfRangeException(nameof(delta));
        double multiplier = unit switch
        {
            ScrollUnit.Absolute => 1, ScrollUnit.Viewport => viewportSize,
            ScrollUnit.Content => scrollSize, ScrollUnit.Step => scrollStep,
            _ => throw new ArgumentOutOfRangeException(nameof(unit))
        };
        ChangePosition((int)Math.Clamp(Math.Round(position + delta * multiplier, MidpointRounding.AwayFromZero), 0, int.MaxValue), ScrollChangeReason.Programmatic);
    });

    internal void SetAxisEnabled(bool value) => Mutate(() => { axisEnabled = value; ApplyVisibility(); });

    private void ApplyVisibility() => base.Visible = axisEnabled && visibility switch
    {
        ScrollBarVisibility.Always => true,
        ScrollBarVisibility.Hidden => false,
        _ => scrollSize > viewportSize
    };

    internal void UpdateMetrics(int size, int viewport, int? desired = null, ScrollChangeReason reason = ScrollChangeReason.Layout,
        bool updateVisibility = true)
    {
        CheckMutable();
        int next = Math.Clamp(desired ?? position, 0, Math.Max(0, size - viewport));
        int previous = position;
        bool changed = (scrollSize, viewportSize, position) != (size, viewport, next);
        if (changed) UploadTrack(size, viewport, next, trackOptions);
        (scrollSize, viewportSize, position, hasMetrics) = (size, viewport, next, true);
        if (previous != next) positionRevision++;
        long publication = positionRevision;

        // A visibility/focus callback can change the position again or dispose the bar.
        // It sees the accepted metrics and never gets an obsolete clamp after its own edit.
        List<Exception> failures = [];
        if (updateVisibility) RenderContext.TryCleanup(ApplyVisibility, failures);
        if (changed && !IsDisposed) RenderContext.TryCleanup(Context.Invalidate, failures);
        if (publication == positionRevision && previous != next && !IsDisposed)
            RenderContext.TryCleanup(() => NotifyPosition(previous, next, reason), failures);
        RenderContext.ThrowCleanup(failures);
    }

    internal bool ChangePosition(int value, ScrollChangeReason reason)
    {
        CheckMutable();
        int next = Math.Clamp(value, 0, hasMetrics ? Math.Max(0, scrollSize - viewportSize) : int.MaxValue);
        if (next == position) return false;
        if (hasMetrics) UploadTrack(scrollSize, viewportSize, next, trackOptions);
        int previous = position;
        position = next;
        positionRevision++;
        Context.Invalidate();
        NotifyPosition(previous, next, reason);
        return true;
    }

    private void UploadTrack(int size, int viewport, int desired, ScrollBarTrackOptions options)
    {
        int maximum = Math.Max(0, size - viewport);
        Context.Session.SceneProperties.Flush();
        SceneSlider.Set(Context, track.NodeHandle(Owner), SliderAxis, 0, maximum, Math.Clamp(desired, 0, maximum),
            options.ViewportSize ?? Math.Max(1, viewport), options.ForegroundColor, options.BackgroundColor);
    }

    private void NotifyPosition(int previous, int next, ScrollChangeReason reason)
    {
        if (positionChanged is not { } handlers) return;
        ScrollPositionChangedEventArgs change = new(previous, next, reason);
        foreach (EventHandler<ScrollPositionChangedEventArgs> handler in handlers.GetInvocationList())
        {
            if (IsDisposed || !Context.Session.AcceptsSceneOperations) break;
            handler(this, change);
        }
    }

    internal override bool TryScrollKey(KeyEventArgs key)
    {
        if (!axisEnabled || !keyMap.TryGetAction(key, out KeyAction action)) return false;
        int step = Math.Max(1, viewportSize / 5), page = Math.Max(1, viewportSize / 2);
        long target = action switch
        {
            KeyAction.Back => (long)position - step, KeyAction.Forward => (long)position + step,
            KeyAction.PageBack => (long)position - page, KeyAction.PageForward => (long)position + page,
            KeyAction.Start => 0, _ => Math.Max(0, scrollSize - viewportSize)
        };
        return ChangePosition((int)Math.Clamp(target, 0, int.MaxValue), ScrollChangeReason.Keyboard);
    }

    protected override void OnKeyDown(KeyEventArgs key)
    {
        foreach (Renderable node in AncestorChain())
            if (node.TryScrollKey(key)) return;
    }

    protected override void OnPointer(PointerEventArgs pointer)
    {
        if (pointer.Kind == PointerEventKind.Down && pointer.Button == MouseButton.Left)
        {
            int direction = ReferenceEquals(pointer.HitPart, startArrow) ? -1 : ReferenceEquals(pointer.HitPart, endArrow) ? 1 : 0;
            if (direction == 0 && !ReferenceEquals(pointer.HitPart, track)) return;
            pointer.StopPropagation();
            var pressCurrent = CapturePressEligibility();
            Focus();
            if (pointer.Interrupted?.Invoke() == true || !pressCurrent() || !Focused || !axisEnabled) return;
            if (direction != 0)
            {
                if (showArrows) PressArrow(pointer, direction);
                return;
            }

            var thumb = SceneSlider.GetThumb(track, SliderAxis);
            if (thumb.TrackLength == 0) return;
            int coordinate = Coordinate(pointer.Position);
            if (thumb.Bounds.Contains(pointer.Position))
            {
                Context.SetCaptured(this);
                if (pointer.Interrupted?.Invoke() == true) return;
                dragging = ReferenceEquals(Context.CapturedCore, this);
                dragOffset = thumb.GrabOffset(coordinate);
            }
            else Move(coordinate < (Orientation == ScrollOrientation.Vertical ? thumb.Bounds.Y : thumb.Bounds.X) ? -1 : 1,
                Math.Max(1, viewportSize / 2), ScrollChangeReason.Track);
        }
        else if (pointer.Kind == PointerEventKind.Drag && pointer.Button == MouseButton.Left && ReferenceEquals(Context.CapturedCore, this))
        {
            if (!dragging && !arrowPressed) return;
            pointer.StopPropagation();
            if (!dragging) return;
            var thumb = SceneSlider.GetThumb(track, SliderAxis);
            if (thumb.Travel > 0)
                ChangePosition((int)Math.Round(thumb.FractionAt(Coordinate(pointer.Position), dragOffset) * Math.Max(0, scrollSize - viewportSize)),
                    ScrollChangeReason.Thumb);
        }
        else if (pointer.Kind is PointerEventKind.Up or PointerEventKind.DragEnd && pointer.Button is MouseButton.Left or MouseButton.None)
        {
            if (arrowPressed) pointer.StopPropagation();
            dragging = false;
            StopRepeating();
        }
    }

    private int Coordinate(CellPoint point) => Orientation == ScrollOrientation.Vertical ? point.Y : point.X;

    private void Move(int direction, int amount, ScrollChangeReason reason) =>
        ChangePosition((int)Math.Clamp((long)position + direction * (long)amount, 0, int.MaxValue), reason);

    private void PressArrow(PointerEventArgs pointer, int direction)
    {
        Context.SetCaptured(this);
        if (pointer.Interrupted?.Invoke() == true || !ReferenceEquals(Context.CapturedCore, this)) return;
        arrowPressed = true;
        ArrowHold? repeat = arrowRepeatEnabled && pointer.ScheduleHold is { } schedule ? new(direction, schedule, pointer.Interrupted) : null;
        hold = repeat;
        Move(direction, scrollStep, ScrollChangeReason.Arrow);
        if (repeat is not null && CanRepeat(repeat))
            Arm(repeat, InitialRepeatDelay);
    }

    private void Arm(ArrowHold repeat, TimeSpan delay)
    {
        ITimer timer = repeat.Schedule(delay, () =>
        {
            ITimer? elapsed = repeat.Timer;
            repeat.Timer = null;
            elapsed?.Dispose();
            if (!CanRepeat(repeat)) return;
            Move(repeat.Direction, scrollStep, ScrollChangeReason.Arrow);
            if (CanRepeat(repeat)) Arm(repeat, RepeatInterval);
        });
        if (CanRepeat(repeat)) repeat.Timer = timer;
        else timer.Dispose(); // A caller-supplied clock can revoke the hold during timer creation.
    }

    private bool CanRepeat(ArrowHold repeat) => ReferenceEquals(hold, repeat) && IsPointerEligible && IsFocusEligible && showArrows &&
        ReferenceEquals(Context.CapturedCore, this) && repeat.Interrupted?.Invoke() != true;

    private void StopRepeating()
    {
        ArrowHold? previous = hold;
        hold = null; // A queued timer or reentrant listener cannot restart the old press.
        if (previous is null) return;
        ITimer? timer = previous.Timer;
        previous.Timer = null;
        timer?.Dispose();
    }

    protected override void OnPointerCaptureLost()
    {
        (dragging, arrowPressed) = (false, false);
        StopRepeating();
    }

    protected override void DisposeResources()
    {
        StopRepeating();
        positionChanged = null;
    }
}
