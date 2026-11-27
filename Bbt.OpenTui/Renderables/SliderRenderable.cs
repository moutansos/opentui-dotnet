using System.Collections.ObjectModel;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Layout;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Renderables;

public enum SliderOrientation { Horizontal, Vertical }
public enum SliderAction { Decrease, Increase, PageDecrease, PageIncrease, Minimum, Maximum }
public enum SliderChangeReason { Programmatic, Keyboard, Pointer, Range, Step }

/// <summary>An effective value change, after storing the clamped, stepped value and invalidating rendering.</summary>
public sealed class SliderValueChangedEventArgs : EventArgs
{
    internal SliderValueChangedEventArgs(double previousValue, double value, SliderChangeReason reason)
        => (PreviousValue, Value, Reason) = (previousValue, value, reason);

    public double PreviousValue { get; }
    public double Value { get; }
    public SliderChangeReason Reason { get; }
}

/// <summary>One normally released left-pointer gesture, including a click with no effective change.
/// Losing capture does not complete a gesture.</summary>
public sealed class SliderDragCompletedEventArgs : EventArgs
{
    internal SliderDragCompletedEventArgs(double initialValue, double value) => (InitialValue, Value) = (initialValue, value);
    public double InitialValue { get; }
    public double Value { get; }
}

/// <summary>A focusable stepped range control. Values increase left-to-right or top-to-bottom.
/// Uses the native slider body, shared key map and host pointer capture.</summary>
public class SliderRenderable : Renderable
{
    public static IReadOnlyList<KeyBinding<SliderAction>> DefaultKeyBindings { get; } = Array.AsReadOnly<KeyBinding<SliderAction>>(
    [
        new("left", SliderAction.Decrease), new("up", SliderAction.Decrease),
        new("right", SliderAction.Increase), new("down", SliderAction.Increase),
        new("left", KeyModifiers.Shift, SliderAction.PageDecrease), new("up", KeyModifiers.Shift, SliderAction.PageDecrease),
        new("right", KeyModifiers.Shift, SliderAction.PageIncrease), new("down", KeyModifiers.Shift, SliderAction.PageIncrease),
        new("pageup", SliderAction.PageDecrease), new("pagedown", SliderAction.PageIncrease),
        new("home", SliderAction.Minimum), new("end", SliderAction.Maximum)
    ]);

    private static readonly KeyBindingMap<SliderAction> DefaultKeyMap = new(DefaultKeyBindings);
    private double minimum, maximum = 100, currentValue, step = 1, viewportSize = 10;
    private static readonly Color DefaultBackground = Color.Rgb(0x25, 0x25, 0x27), DefaultForeground = Color.Rgb(0x9a, 0x9e, 0xa3);
    private Color backgroundColor = DefaultBackground, foregroundColor = DefaultForeground;
    private Color focusedBackgroundColor = DefaultBackground, focusedForegroundColor = Color.White;
    private bool colorsFocused;
    private ReadOnlyCollection<KeyBinding<SliderAction>> keyBindings = ReadOnlyCollection<KeyBinding<SliderAction>>.Empty;
    private IReadOnlyDictionary<string, string> keyAliasMap = ReadOnlyDictionary<string, string>.Empty;
    private KeyBindingMap<SliderAction> keyMap = DefaultKeyMap;
    private EventHandler<SliderValueChangedEventArgs>? valueChanged;
    private EventHandler<SliderDragCompletedEventArgs>? dragCompleted;
    private bool dragging;
    private double dragInitialValue;
    private double dragOffset;
    private int lastDragCoordinate;

    public SliderRenderable(RenderContext context, SliderOrientation orientation = SliderOrientation.Horizontal, string? id = null)
        : base(context, id, OT_SCENE_SLIDER, initialize: (node, native) =>
            SceneSlider.Set(node.Context, native.GetHandle(node.Context.ResourceContext.Native.State), orientation,
                0, 100, 0, 10, DefaultForeground, DefaultBackground),
            initialLayout: InitialLayout(orientation), initiallyFocusable: true)
    {
        Orientation = orientation;
    }

    private static LayoutOptions InitialLayout(SliderOrientation orientation)
    {
        if (!Enum.IsDefined(orientation)) throw new ArgumentOutOfRangeException(nameof(orientation));
        return orientation == SliderOrientation.Horizontal
            ? new() { Height = 1, FlexShrink = 0 }
            : new() { Width = 1, FlexShrink = 0 };
    }

    protected override bool CanHaveChildren => false;
    internal override bool CaptureRequiresFocusable => true;
    public SliderOrientation Orientation { get; }

    /// <summary>Finite bounds with Min &lt;= Max and a finite span. Use SetRange to replace both atomically.</summary>
    public double Min { get => Read(() => minimum); set => Mutate(() => ChangeRange(value, maximum)); }
    public double Max { get => Read(() => maximum); set => Mutate(() => ChangeRange(minimum, value)); }

    /// <summary>Clamps to the bounds and rounds to the nearest Min-relative step (ties towards Max).
    /// Both endpoints remain assignable even when Max is not on the step grid. No-ops do not notify.</summary>
    public double Value
    {
        get => Read(() => currentValue);
        set => Mutate(() => { RequireFinite(value, nameof(value)); ChangeValue(value, SliderChangeReason.Programmatic); });
    }

    /// <summary>Positive finite step; defaults to 1. Changing it re-snaps the value and may notify.</summary>
    public double Step
    {
        get => Read(() => step);
        set => Mutate(() =>
        {
            RequireFinite(value, nameof(value));
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            if (step == value) return;
            double next = Normalize(currentValue, minimum, maximum, value);
            if (next != currentValue) Upload(minimum, maximum, next, viewportSize, ActiveForeground, ActiveBackground);
            step = value;
            PublishValue(next, SliderChangeReason.Step);
        });
    }

    /// <summary>Positive finite virtual viewport controlling proportional thumb size, not the value step.
    /// Defaults to 10. As upstream, rendering uses at least 1 range unit.</summary>
    public double ViewportSize
    {
        get => Read(() => viewportSize);
        set => Mutate(() =>
        {
            RequireFinite(value, nameof(value));
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            if (viewportSize == value) return;
            Upload(minimum, maximum, currentValue, value, ActiveForeground, ActiveBackground);
            viewportSize = value;
            Context.Invalidate();
        });
    }

    public Color BackgroundColor { get => Read(() => backgroundColor); set => Mutate(() => SetColor(ref backgroundColor, value, false, false)); }
    public Color ForegroundColor { get => Read(() => foregroundColor); set => Mutate(() => SetColor(ref foregroundColor, value, false, true)); }
    public Color FocusedBackgroundColor { get => Read(() => focusedBackgroundColor); set => Mutate(() => SetColor(ref focusedBackgroundColor, value, true, false)); }
    public Color FocusedForegroundColor { get => Read(() => focusedForegroundColor); set => Mutate(() => SetColor(ref focusedForegroundColor, value, true, true)); }

    private Color ActiveForeground => colorsFocused ? focusedForegroundColor : foregroundColor;
    private Color ActiveBackground => colorsFocused ? focusedBackgroundColor : backgroundColor;

    private void SetColor(ref Color field, Color value, bool focused, bool foreground)
    {
        if (field == value) return;
        value.ValidatePacked(nameof(value));
        if (colorsFocused == focused)
            Upload(minimum, maximum, currentValue, viewportSize, foreground ? value : ActiveForeground, foreground ? ActiveBackground : value);
        field = value;
        Context.Invalidate();
    }

    internal override void ApplyAcceptedFocus(bool value)
    {
        if (colorsFocused == value || !HasNativeNode || !Context.Session.AcceptsSceneOperations || Context.Session.OutputFailure is not null) return;
        // Focus is independent of the staged property stream, including a latched structural
        // loss. Both palettes and all slider options have already been validated on this owner.
        Color foreground = value ? focusedForegroundColor : foregroundColor;
        Color background = value ? focusedBackgroundColor : backgroundColor;
        if ((foreground, background) != (ActiveForeground, ActiveBackground))
            SceneSlider.Set(Context, NodeHandle(Context.ResourceContext.Native.State), Orientation,
                minimum, maximum, currentValue, viewportSize, foreground, background);
        colorsFocused = value;
    }

    public event EventHandler<SliderValueChangedEventArgs> ValueChanged
    {
        add => Mutate(() => valueChanged += value);
        remove => Mutate(() => valueChanged -= value);
    }

    /// <summary>Once after the final pointer value change, never for keyboard/programmatic changes or cancellation.</summary>
    public event EventHandler<SliderDragCompletedEventArgs> DragCompleted
    {
        add => Mutate(() => dragCompleted += value);
        remove => Mutate(() => dragCompleted -= value);
    }

    public IReadOnlyList<KeyBinding<SliderAction>> KeyBindings
    {
        get => Read(() => keyBindings);
        set => Mutate(() =>
        {
            ArgumentNullException.ThrowIfNull(value);
            KeyBinding<SliderAction>[] copy = [.. value];
            keyMap = new(DefaultKeyBindings, copy, keyAliasMap);
            keyBindings = Array.AsReadOnly(copy);
        });
    }

    public IReadOnlyDictionary<string, string> KeyAliasMap
    {
        get => Read(() => keyAliasMap);
        set => Mutate(() =>
        {
            ArgumentNullException.ThrowIfNull(value);
            Dictionary<string, string> copy = new(value, StringComparer.Ordinal);
            keyMap = new(DefaultKeyBindings, keyBindings, copy);
            keyAliasMap = copy.AsReadOnly();
        });
    }

    public KeyBindingMap<SliderAction> KeyMap => Read(() => keyMap);

    public void SetRange(double min, double max) => Mutate(() => ChangeRange(min, max));

    private void ChangeRange(double min, double max)
    {
        RequireFinite(min, nameof(min));
        RequireFinite(max, nameof(max));
        if (max < min || !double.IsFinite(max - min)) throw new ArgumentOutOfRangeException(nameof(max));
        if (minimum == min && maximum == max) return;
        double next = Normalize(currentValue, min, max, step);
        Upload(min, max, next, viewportSize, ActiveForeground, ActiveBackground);
        minimum = min;
        maximum = max;
        PublishValue(next, SliderChangeReason.Range);
    }

    public void Increase(bool largeStep = false) => Mutate(() => Move(largeStep ? 10 : 1, SliderChangeReason.Programmatic));
    public void Decrease(bool largeStep = false) => Mutate(() => Move(largeStep ? -10 : -1, SliderChangeReason.Programmatic));

    protected override void OnKeyDown(KeyEventArgs key)
    {
        if (!keyMap.TryGetAction(key, out SliderAction action)) return;
        switch (action)
        {
            case SliderAction.Decrease: Move(-1, SliderChangeReason.Keyboard); break;
            case SliderAction.Increase: Move(1, SliderChangeReason.Keyboard); break;
            case SliderAction.PageDecrease: Move(-10, SliderChangeReason.Keyboard); break;
            case SliderAction.PageIncrease: Move(10, SliderChangeReason.Keyboard); break;
            case SliderAction.Minimum: ChangeValue(minimum, SliderChangeReason.Keyboard); break;
            case SliderAction.Maximum: ChangeValue(maximum, SliderChangeReason.Keyboard); break;
        }
    }

    private void Move(int steps, SliderChangeReason reason)
    {
        // Max may be off-grid: the first decrement visits the preceding grid point, not a skipped step.
        double index = (currentValue - minimum) / step;
        double nearest = Math.Round(index);
        if (minimum + nearest * step == maximum) index = nearest;
        double target = steps < 0 && currentValue == maximum && double.IsFinite(index)
            ? minimum + (Math.Ceiling(index) + steps) * step : currentValue + steps * step;
        if (double.IsNaN(target)) target = currentValue; // Step finer than representable precision.
        ChangeValue(target, reason);
    }

    private static double Normalize(double value, double minimum, double maximum, double step)
    {
        if (value <= minimum) return minimum;
        if (value >= maximum) return maximum;
        double index = (value - minimum) / step;
        // An infinite quotient means the step is far below the value's representable precision.
        if (!double.IsFinite(index)) return value;
        // Decimal steps such as .1 can put an exact intended tie (.15) one ULP below 1.5.
        // Correct only that half-step boundary; do not nudge already integral large indices.
        double floor = Math.Floor(index), midpoint = floor + .5;
        if (index > floor && index < midpoint && double.BitIncrement(index) == midpoint) index = midpoint;
        return Math.Clamp(minimum + Math.Round(index, MidpointRounding.AwayFromZero) * step, minimum, maximum);
    }

    private void ChangeValue(double value, SliderChangeReason reason)
    {
        double next = Normalize(value, minimum, maximum, step);
        if (next == currentValue) return;
        Upload(minimum, maximum, next, viewportSize, ActiveForeground, ActiveBackground);
        PublishValue(next, reason);
    }

    private void Upload(double min, double max, double value, double viewport, Color foreground, Color background)
    {
        Context.Session.SceneProperties.Flush();
        SceneSlider.Set(Context, NodeHandle(Context.ResourceContext.Native.State), Orientation, min, max, value, viewport, foreground, background);
    }

    private void PublishValue(double next, SliderChangeReason reason)
    {
        double previous = currentValue;
        currentValue = next;
        Context.Invalidate();
        if (previous != next) Raise(valueChanged, new SliderValueChangedEventArgs(previous, next, reason));
    }

    private void Raise<T>(EventHandler<T>? handlers, T args) where T : EventArgs
    {
        if (handlers is null) return;
        foreach (EventHandler<T> handler in handlers.GetInvocationList())
        {
            if (IsDisposed || !Context.Session.AcceptsSceneOperations) return;
            handler(this, args);
        }
    }

    private static void RequireFinite(double value, string name)
    {
        if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(name);
    }

    /// <summary>The completed native paint box in absolute terminal cells. Inset it using parent padding.</summary>
    public CellRect TrackBounds => Read(() => PaintBoxCore.Cells);

    /// <summary>Cell bounds enclosing the half-cell thumb; empty for a zero-sized track.</summary>
    public CellRect ThumbBounds => Read(() => SceneSlider.GetThumb(this, Orientation).Bounds);

    private int Coordinate(CellPoint point) => Orientation == SliderOrientation.Horizontal ? point.X : point.Y;
    private bool OwnsDrag(PointerEventArgs pointer) => dragging && ReferenceEquals(Context.CapturedCore, this) &&
        IsFocusEligible && pointer.Interrupted?.Invoke() != true;

    protected override void OnPointer(PointerEventArgs pointer)
    {
        if (pointer.Kind == PointerEventKind.Down && pointer.Button == MouseButton.Left)
        {
            pointer.StopPropagation();
            if (OwnsDrag(pointer)) return;
            var pressCurrent = CapturePressEligibility();
            Focus();
            // User focus handlers can hide, remove, dispose or redirect focus. Never resurrect capture.
            if (pointer.Interrupted?.Invoke() == true || !pressCurrent() || !Focused) return;
            var thumb = SceneSlider.GetThumb(this, Orientation);
            if (thumb.TrackLength == 0) return;
            dragInitialValue = currentValue;
            lastDragCoordinate = Coordinate(pointer.Position);
            Context.SetCaptured(this); // Capture on press, including the first motion outside the track.
            if (pointer.Interrupted?.Invoke() == true) return;
            dragging = ReferenceEquals(Context.CapturedCore, this);
            if (!OwnsDrag(pointer)) return;
            if (!thumb.Bounds.Contains(pointer.Position))
            {
                ChangeValue(ValueAt(thumb.TrackFractionAt(lastDragCoordinate)), SliderChangeReason.Pointer);
                if (!OwnsDrag(pointer)) return;
                thumb = SceneSlider.GetThumb(this, Orientation);
            }
            dragOffset = thumb.GrabOffset(lastDragCoordinate);
        }
        else if (pointer.Kind == PointerEventKind.Drag && pointer.Button == MouseButton.Left && OwnsDrag(pointer))
        {
            pointer.StopPropagation();
            UpdateDrag(pointer.Position);
        }
        else if (pointer.Kind is PointerEventKind.DragEnd or PointerEventKind.Up
            && pointer.Button is MouseButton.Left or MouseButton.None && OwnsDrag(pointer))
        {
            pointer.StopPropagation();
            UpdateDrag(pointer.Position);
            if (!OwnsDrag(pointer)) return;
            dragging = false; // DragEnd precedes Up; only the first phase completes the gesture.
            Raise(dragCompleted, new SliderDragCompletedEventArgs(dragInitialValue, currentValue));
        }
    }

    protected override void OnPointerCaptureLost() => dragging = false;

    private double ValueAt(double ratio) => ratio == 1 ? maximum : minimum + ratio * (maximum - minimum);

    private void UpdateDrag(CellPoint point)
    {
        int coordinate = Coordinate(point);
        if (coordinate == lastDragCoordinate) return; // A click/release must not quantize the value to a cell.
        lastDragCoordinate = coordinate;
        var thumb = SceneSlider.GetThumb(this, Orientation);
        if (thumb.Travel > 0) ChangeValue(ValueAt(thumb.FractionAt(coordinate, dragOffset)), SliderChangeReason.Pointer);
    }

    protected override void DisposeResources() => (valueChanged, dragCompleted, dragging) = (null, null, false);
}

internal static class SceneSlider
{
    internal static unsafe void Set(RenderContext context, ot_handle node, SliderOrientation orientation,
        double min, double max, double value, double viewport, Color foreground, Color background)
    {
        var owner = context.ResourceContext.Native.State;
        var options = ot_scene_slider_options.Init();
        options.orientation = (uint)orientation;
        options.min = min;
        options.max = max;
        options.value = value;
        options.viewport_size = viewport;
        Rendering.OptimizedBuffer.Pack(options.foreground, foreground);
        Rendering.OptimizedBuffer.Pack(options.background, background);
        owner.Check(Native.ot_scene_set_slider(owner.Pointer, &node, &options), "ot_scene_set_slider", node);
    }

    internal static unsafe Thumb GetThumb(Renderable slider, SliderOrientation orientation)
    {
        var owner = slider.Context.ResourceContext.Native.State;
        owner.VerifyOperation(NativeOperation.Read); // The pin does not admit this query during native measurement.
        ScenePaintBox track = slider.PaintBoxCore;
        // Native thumb reports wrapper dimensions (at least 1 after preparation), whereas
        // native painting and hits skip a zero-size box. Do not expose an imaginary cell.
        if (!slider.IsEffectivelyVisibleCore || track.Width < 1 || track.Height < 1) return default;
        var observed = slider.ReadNativeLayout(LayoutObservation.Public, flush: false);
        bool horizontal = orientation == SliderOrientation.Horizontal;
        // A measure-only solve may advance PAINT fallback geometry without updating this
        // pin's observed wrapper size. Don't combine half cells with a different track.
        if (horizontal ? observed.width != track.Width : observed.height != track.Height) return default;
        var node = slider.NodeHandle(owner);
        var thumb = ot_scene_slider_thumb.Init();
        owner.Check(Native.ot_scene_get_slider_thumb(owner.Pointer, &node, &thumb), "ot_scene_get_slider_thumb", node);
        return new(track, horizontal, thumb.start, thumb.size);
    }

    // Project the native half-cell observation into the public cell envelope; pointer math
    // converts a desired native thumb offset to a managed value, never sizes the thumb.
    internal readonly record struct Thumb(ScenePaintBox Track, bool Horizontal, double Start, double Size)
    {
        private double Origin => Horizontal ? Track.X : Track.Y;
        private double TrackSize => Horizontal ? Track.Width : Track.Height;
        internal int TrackLength => (int)TrackSize;
        internal double Travel => TrackSize * 2 - Size;
        private int FirstCell => (int)Math.Clamp(Math.Floor(Start / 2), 0, TrackLength);
        private int LastCell => (int)Math.Min(Math.Ceiling((Start + Size) / 2), TrackLength) - 1;

        internal double TrackFractionAt(int coordinate) => TrackLength <= 1 || AtTrackStart(coordinate) ? 0 :
            Math.Clamp(LocalCell(coordinate) / (TrackLength - 1), 0, 1);

        internal double GrabOffset(int coordinate)
        {
            double local = LocalCell(coordinate);
            // Two local cells can project to zero. Use the later painted thumb cell,
            // or the earlier one when the later cell is past the end of the thumb.
            if (coordinate == 0 && local > LastCell && Math.Truncate(Origin + LastCell) == 0) local = LastCell;
            return Math.Clamp(local * 2 - Start, 0, Size);
        }

        internal double FractionAt(int coordinate, double grabOffset) => AtTrackStart(coordinate) ? 0 :
            Math.Clamp((LocalCell(coordinate) * 2 - Math.Min(grabOffset, Size)) / Travel, 0, 1);

        // If the track's first cell and its neighbor both project to zero, reaching the
        // visible start still reaches the minimum; a thumb grab identifies the painted cell.
        private bool AtTrackStart(int coordinate) => coordinate <= Math.Truncate(Origin);

        private double LocalCell(int coordinate)
        {
            // Invert native trunc(origin + local), including its asymmetric interval around
            // zero. Check the result in paint order of arithmetic: subtraction can round
            // to the other side of an integer boundary even when native addition does not.
            double delta = coordinate - Origin;
            double local = coordinate < 0 ? Math.Floor(delta) : Math.Ceiling(delta);
            double projected = Math.Truncate(Origin + local);
            return projected < coordinate ? local + 1 : projected > coordinate ? local - 1 : local;
        }

        internal CellRect Bounds
        {
            get
            {
                if (TrackLength == 0 || LastCell < FirstCell) return default;
                var along = ProjectCells(Origin, FirstCell, LastCell);
                var across = Horizontal ? ProjectCells(Track.Y, 0, Math.Ceiling(Track.Height) - 1)
                    : ProjectCells(Track.X, 0, Math.Ceiling(Track.Width) - 1);
                return Horizontal ? new(along.Start, across.Start, along.Count, across.Count)
                    : new(across.Start, along.Start, across.Count, along.Count);
            }
        }

        private static (int Start, int Count) ProjectCells(double origin, double first, double last)
        {
            int start = checked((int)(origin + first));
            int end = checked((int)(origin + last));
            return (start, checked(end - start + 1));
        }
    }
}
