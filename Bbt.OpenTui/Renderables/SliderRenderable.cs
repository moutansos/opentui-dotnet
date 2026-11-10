using System.Collections.ObjectModel;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;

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
/// Cancellation by hiding, detaching or disposal does not complete a gesture.</summary>
public sealed class SliderDragCompletedEventArgs : EventArgs
{
    internal SliderDragCompletedEventArgs(double initialValue, double value) => (InitialValue, Value) = (initialValue, value);
    public double InitialValue { get; }
    public double Value { get; }
}

/// <summary>A focusable stepped range control. Values increase left-to-right or top-to-bottom.
/// Uses the authoritative Yoga bounds, shared key map and host pointer capture; owns no child tree or frame loop.</summary>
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
    private Color backgroundColor = Color.Rgb(0x25, 0x25, 0x27), foregroundColor = Color.Rgb(0x9a, 0x9e, 0xa3);
    private Color focusedBackgroundColor = Color.Rgb(0x25, 0x25, 0x27), focusedForegroundColor = Color.White;
    private ReadOnlyCollection<KeyBinding<SliderAction>> keyBindings = ReadOnlyCollection<KeyBinding<SliderAction>>.Empty;
    private IReadOnlyDictionary<string, string> keyAliasMap = ReadOnlyDictionary<string, string>.Empty;
    private KeyBindingMap<SliderAction> keyMap = DefaultKeyMap;
    private EventHandler<SliderValueChangedEventArgs>? valueChanged;
    private EventHandler<SliderDragCompletedEventArgs>? dragCompleted;
    private bool dragging;
    private double dragInitialValue;
    private int dragOffset, lastDragCoordinate;

    public SliderRenderable(RenderContext context, SliderOrientation orientation = SliderOrientation.Horizontal, string? id = null)
        : base(context, id)
    {
        if (!Enum.IsDefined(orientation)) throw new ArgumentOutOfRangeException(nameof(orientation));
        Orientation = orientation;
        Focusable = true;
        Layout = orientation == SliderOrientation.Horizontal
            ? new() { Height = 1, FlexShrink = 0 }
            : new() { Width = 1, FlexShrink = 0 };
        RegisterCleanup(() => dragging = false);
    }

    protected override bool CanHaveChildren => false;
    public SliderOrientation Orientation { get; }

    /// <summary>Finite bounds with Min &lt;= Max and a finite span. Use SetRange to replace both atomically.</summary>
    public double Min { get { Check(); return minimum; } set => SetRange(value, maximum); }
    public double Max { get { Check(); return maximum; } set => SetRange(minimum, value); }

    /// <summary>Clamps to the bounds and rounds to the nearest Min-relative step (ties towards Max).
    /// Both endpoints remain assignable even when Max is not on the step grid. No-ops do not notify.</summary>
    public double Value
    {
        get { Check(); return currentValue; }
        set { CheckMutable(); RequireFinite(value, nameof(value)); ChangeValue(value, SliderChangeReason.Programmatic); }
    }

    /// <summary>Positive finite step; defaults to 1. Changing it re-snaps the value and may notify.</summary>
    public double Step
    {
        get { Check(); return step; }
        set
        {
            CheckMutable();
            RequireFinite(value, nameof(value));
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            if (step == value) return;
            step = value;
            RequestRender();
            ChangeValue(currentValue, SliderChangeReason.Step);
        }
    }

    /// <summary>Positive finite virtual viewport controlling proportional thumb size, not the value step.
    /// Defaults to 10. As upstream, rendering uses at least 1 range unit.</summary>
    public double ViewportSize
    {
        get { Check(); return viewportSize; }
        set
        {
            CheckMutable();
            RequireFinite(value, nameof(value));
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            Set(ref viewportSize, value);
        }
    }

    public Color BackgroundColor { get { Check(); return backgroundColor; } set => Set(ref backgroundColor, value); }
    public Color ForegroundColor { get { Check(); return foregroundColor; } set => Set(ref foregroundColor, value); }
    public Color FocusedBackgroundColor { get { Check(); return focusedBackgroundColor; } set => Set(ref focusedBackgroundColor, value); }
    public Color FocusedForegroundColor { get { Check(); return focusedForegroundColor; } set => Set(ref focusedForegroundColor, value); }

    public event EventHandler<SliderValueChangedEventArgs> ValueChanged
    {
        add { Check(); valueChanged += value; }
        remove { Check(); valueChanged -= value; }
    }

    /// <summary>Once after the final pointer value change, never for keyboard/programmatic changes or cancellation.</summary>
    public event EventHandler<SliderDragCompletedEventArgs> DragCompleted
    {
        add { Check(); dragCompleted += value; }
        remove { Check(); dragCompleted -= value; }
    }

    public IReadOnlyList<KeyBinding<SliderAction>> KeyBindings
    {
        get { Check(); return keyBindings; }
        set
        {
            CheckMutable();
            ArgumentNullException.ThrowIfNull(value);
            KeyBinding<SliderAction>[] copy = [.. value];
            keyMap = new(DefaultKeyBindings, copy, keyAliasMap);
            keyBindings = Array.AsReadOnly(copy);
        }
    }

    public IReadOnlyDictionary<string, string> KeyAliasMap
    {
        get { Check(); return keyAliasMap; }
        set
        {
            CheckMutable();
            ArgumentNullException.ThrowIfNull(value);
            Dictionary<string, string> copy = new(value, StringComparer.Ordinal);
            keyMap = new(DefaultKeyBindings, keyBindings, copy);
            keyAliasMap = copy.AsReadOnly();
        }
    }

    public KeyBindingMap<SliderAction> KeyMap { get { Check(); return keyMap; } }

    public void SetRange(double min, double max)
    {
        CheckMutable();
        RequireFinite(min, nameof(min));
        RequireFinite(max, nameof(max));
        if (max < min || !double.IsFinite(max - min)) throw new ArgumentOutOfRangeException(nameof(max));
        if (minimum == min && maximum == max) return;
        minimum = min;
        maximum = max;
        RequestRender();
        ChangeValue(currentValue, SliderChangeReason.Range);
    }

    public void Increase(bool largeStep = false) { CheckMutable(); Move(largeStep ? 10 : 1, SliderChangeReason.Programmatic); }
    public void Decrease(bool largeStep = false) { CheckMutable(); Move(largeStep ? -10 : -1, SliderChangeReason.Programmatic); }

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

    private double Normalize(double value)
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
        double next = Normalize(value);
        if (next == currentValue) return;
        double previous = currentValue;
        currentValue = next;
        RequestRender();
        Raise(valueChanged, new SliderValueChangedEventArgs(previous, next, reason));
    }

    private void Raise<T>(EventHandler<T>? handlers, T args) where T : EventArgs
    {
        if (handlers is null) return;
        foreach (EventHandler<T> handler in handlers.GetInvocationList())
        {
            if (IsDisposed) return;
            handler(this, args);
        }
    }

    private static void RequireFinite(double value, string name)
    {
        if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(name);
    }

    /// <summary>The padded content box in absolute terminal cells.</summary>
    public CellRect TrackBounds
    {
        get
        {
            Check();
            CellRect bounds = Bounds;
            int left = (int)MathF.Round(LayoutNode.GetComputedPadding(LayoutEdge.Left));
            int top = (int)MathF.Round(LayoutNode.GetComputedPadding(LayoutEdge.Top));
            return new(bounds.X + left, bounds.Y + top,
                Math.Max(0, bounds.Width - left - (int)MathF.Round(LayoutNode.GetComputedPadding(LayoutEdge.Right))),
                Math.Max(0, bounds.Height - top - (int)MathF.Round(LayoutNode.GetComputedPadding(LayoutEdge.Bottom))));
        }
    }

    /// <summary>Cell bounds enclosing the half-cell thumb; empty for a zero-sized track.</summary>
    public CellRect ThumbBounds
    {
        get
        {
            CellRect track = TrackBounds;
            (int start, int size) = VirtualThumb(track);
            int offset = start / 2, length = (start + size + 1) / 2 - offset;
            return Orientation == SliderOrientation.Horizontal
                ? new(track.X + offset, track.Y, length, track.Height)
                : new(track.X, track.Y + offset, track.Width, length);
        }
    }

    private int Length(CellRect rect) => Orientation == SliderOrientation.Horizontal ? rect.Width : rect.Height;
    private int Start(CellRect rect) => Orientation == SliderOrientation.Horizontal ? rect.X : rect.Y;
    private int Coordinate(CellPoint point) => Orientation == SliderOrientation.Horizontal ? point.X : point.Y;
    private bool OwnsDrag => dragging && ReferenceEquals(Context.CapturedCore, this) && IsEffectivelyVisible;

    private (int Start, int Size) VirtualThumb(CellRect track)
    {
        int length = Length(track) * 2;
        double range = maximum - minimum;
        if (length == 0 || range == 0) return (0, length);
        double viewport = Math.Max(1, viewportSize);
        int size = Math.Clamp((int)Math.Floor(length / (1 + range / viewport)), 1, length);
        return ((int)Math.Round((currentValue - minimum) / range * (length - size), MidpointRounding.AwayFromZero), size);
    }

    protected override void OnPointer(PointerEventArgs pointer)
    {
        if (pointer.Kind == PointerEventKind.Down && pointer.Button == MouseButton.Left)
        {
            CellRect track = TrackBounds;
            if (!track.Contains(pointer.Position)) return;
            pointer.StopPropagation();
            Focus();
            // User focus handlers can hide, remove, dispose or redirect focus. Never resurrect capture.
            if (IsDisposed || !IsFocusEligible || !Focused) return;
            dragging = true;
            dragInitialValue = currentValue;
            lastDragCoordinate = Coordinate(pointer.Position);
            Context.SetCaptured(this); // Capture on press, including the first motion outside the track.
            RequestRender();
            if (!ThumbBounds.Contains(pointer.Position))
            {
                double ratio = Length(track) <= 1 ? 0 : Math.Clamp((double)(lastDragCoordinate - Start(track)) / (Length(track) - 1), 0, 1);
                ChangeValue(minimum + ratio * (maximum - minimum), SliderChangeReason.Pointer);
            }
            if (IsDisposed || !OwnsDrag) return;
            track = TrackBounds;
            (int start, int size) = VirtualThumb(track);
            dragOffset = Math.Clamp((lastDragCoordinate - Start(track)) * 2 - start, 0, size);
        }
        else if (pointer.Kind == PointerEventKind.Drag && pointer.Button == MouseButton.Left && OwnsDrag)
        {
            pointer.StopPropagation();
            UpdateDrag(pointer.Position);
        }
        else if (pointer.Kind is PointerEventKind.DragEnd or PointerEventKind.Up
            && pointer.Button is MouseButton.Left or MouseButton.None && OwnsDrag)
        {
            pointer.StopPropagation();
            UpdateDrag(pointer.Position);
            if (IsDisposed || !OwnsDrag) return;
            dragging = false; // DragEnd precedes Up; only the first phase completes the gesture.
            Raise(dragCompleted, new SliderDragCompletedEventArgs(dragInitialValue, currentValue));
        }
    }

    protected override void OnPointerCaptureLost() => dragging = false;

    private void UpdateDrag(CellPoint point)
    {
        int coordinate = Coordinate(point);
        if (coordinate == lastDragCoordinate) return; // A click/release must not quantize the value to a cell.
        lastDragCoordinate = coordinate;
        CellRect track = TrackBounds;
        (_, int size) = VirtualThumb(track);
        int travel = Length(track) * 2 - size;
        if (travel <= 0) return;
        double offset = ((double)coordinate - Start(track)) * 2 - Math.Min(dragOffset, size);
        ChangeValue(minimum + Math.Clamp(offset / travel, 0, 1) * (maximum - minimum), SliderChangeReason.Pointer);
    }

    protected override void RenderSelf(OptimizedBuffer buffer)
    {
        CellRect bounds = Bounds, track = TrackBounds;
        WidgetFrame frame = new(buffer, buffer.Width, buffer.Height);
        Color background = Focused ? focusedBackgroundColor : backgroundColor;
        Color foreground = Focused ? focusedForegroundColor : foregroundColor;
        frame.Fill(bounds.X, bounds.Y, bounds.Width, bounds.Height, background);
        if (track.Width == 0 || track.Height == 0) return;
        (int start, int size) = VirtualThumb(track);
        // Clip loops to the native frame as well as inheriting ancestor clip/opacity.
        // An explicit transparent glyph background preserves the painted track and selects the pin's
        // alpha-aware text path; an opaque background bypasses inherited opacity in native DrawText.
        int first = Math.Max(start / 2, Math.Max(0, -Start(track)));
        int end = Math.Min((start + size + 1) / 2, (Orientation == SliderOrientation.Horizontal ? buffer.Width : buffer.Height) - Start(track));
        for (int cell = first; cell < end; cell++)
        {
            int from = Math.Max(start, cell * 2), to = Math.Min(start + size, cell * 2 + 2);
            string glyph = to - from == 2 ? "█" : Orientation == SliderOrientation.Horizontal
                ? from == cell * 2 ? "▌" : "▐"
                : from == cell * 2 ? "▀" : "▄";
            if (Orientation == SliderOrientation.Horizontal)
                for (int y = Math.Max(0, track.Y); y < Math.Min(buffer.Height, (long)track.Y + track.Height); y++)
                    frame.Text(glyph, track.X + cell, y, foreground, Color.Transparent);
            else
                for (int x = Math.Max(0, track.X); x < Math.Min(buffer.Width, (long)track.X + track.Width); x++)
                    frame.Text(glyph, x, track.Y + cell, foreground, Color.Transparent);
        }
    }

    protected override void DisposeResources() => (valueChanged, dragCompleted) = (null, null);
}
