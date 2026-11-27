using Bbt.OpenTui.Input;
using Bbt.OpenTui.Interop;
using static Bbt.OpenTui.Interop.NativeConstants;
using KeyAction = Bbt.OpenTui.Renderables.ScrollBarRenderable.KeyAction;

namespace Bbt.OpenTui.Renderables;

public partial class ScrollBoxRenderable
{
    private static readonly KeyBindingMap<KeyAction> VerticalKeys = ScrollBarRenderable.CreateKeyMap(vertical: true);
    private static readonly KeyBindingMap<KeyAction> HorizontalKeys = ScrollBarRenderable.CreateKeyMap(vertical: false);
    private static readonly TimeSpan InitialRepeatDelay = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan RepeatInterval = TimeSpan.FromMilliseconds(200);

    private IScrollAcceleration acceleration = new LinearScrollAcceleration();
    private double wheelRemainder;
    private ScrollDirection wheelDirection;
    private long wheelRevision, partsRevision;
    private object? wheelInputEpoch;
    private BarPress? barPress;

    private sealed class BarPress(int axis, int arrow, double grabOffset)
    {
        internal int Axis { get; } = axis;
        internal int Arrow { get; } = arrow;
        internal double GrabOffset { get; } = grabOffset;
        internal Func<bool> PlacementIsCurrent { get; set; } = null!;
        internal bool Repeat { get; set; }
        internal ITimer? Timer { get; set; }
    }

    internal T ReadBarPolicy<T>(Func<T> read) => Read(read);
    internal void MutateBarPolicy(Action change) => Mutate(change);

    internal void UploadArrow(int axis, uint end, ScrollBarArrowOptions options)
    {
        Context.Session.SceneProperties.Flush();
        ScrollBarRenderable.SetNativeArrow(Context, NodeHandle(Owner), 0, options, (uint)axis, end);
    }

    public IScrollAcceleration ScrollAcceleration
    {
        get => Read(() => acceleration);
        set => Mutate(() =>
        {
            ArgumentNullException.ThrowIfNull(value);
            ResetWheel();
            if (CanNotify) acceleration = value;
        });
    }

    private void ResetWheel()
    {
        wheelRevision++;
        wheelRemainder = 0;
        wheelDirection = ScrollDirection.None;
        wheelInputEpoch = null;
        acceleration.Reset();
    }

    protected override void OnKeyDown(KeyEventArgs key)
    {
        foreach (Renderable node in AncestorChain())
            if (node.TryScrollKey(key)) return;
    }

    internal override bool TryScrollKey(KeyEventArgs key)
    {
        return TryAxis(1, VerticalKeys) || TryAxis(0, HorizontalKeys);

        bool TryAxis(int axis, KeyBindingMap<KeyAction> keys)
        {
            if (!AxisEnabled(axis) || !keys.TryGetAction(key, out var action)) return false;
            var state = ReadState();
            int position = AxisPosition(state, axis), viewport = ViewportSize(state, axis), max = Maximum(state, axis);
            int step = Math.Max(1, viewport / 5), page = Math.Max(1, viewport / 2);
            long target = action switch
            {
                KeyAction.Back => (long)position - step, KeyAction.Forward => (long)position + step,
                KeyAction.PageBack => (long)position - page, KeyAction.PageForward => (long)position + page,
                KeyAction.Start => 0, _ => max
            };
            if (Math.Clamp(target, 0, max) == position) return false;
            MoveFromInput(axis, target, ScrollChangeReason.Keyboard, relative: false);
            return true;
        }
    }

    internal override bool CaptureRequiresFocusable => true;
    internal override long PointerPartsRevision => partsRevision;

    protected override void OnPointer(PointerEventArgs pointer)
    {
        switch (pointer.Kind)
        {
            case PointerEventKind.Scroll:
                if (!pointer.ScrollConsumed && pointer.ScrollDelta > 0) Wheel(pointer);
                break;
            case PointerEventKind.Down:
                if (pointer.Button == MouseButton.Left && ReferenceEquals(pointer.Target, this) && TryPressBar(pointer)) return;
                if (!HasFocusedDescendant) Focus();
                break;
            case PointerEventKind.Drag when pointer.Button == MouseButton.Left && ReferenceEquals(Context.CapturedCore, this) && barPress is { } press:
                pointer.StopPropagation();
                if (press.Arrow == 0) DragThumb(pointer.Position, press);
                break;
            case PointerEventKind.Up or PointerEventKind.DragEnd when pointer.Button is MouseButton.Left or MouseButton.None && barPress is not null:
                pointer.StopPropagation();
                ClearBarPress();
                break;
        }
    }

    private void Wheel(PointerEventArgs pointer)
    {
        ScrollDirection direction = pointer.Scroll;
        if ((pointer.Modifiers & KeyModifiers.Shift) != 0)
            direction = direction switch
            {
                ScrollDirection.Up => ScrollDirection.Left, ScrollDirection.Down => ScrollDirection.Right,
                ScrollDirection.Left => ScrollDirection.Up, ScrollDirection.Right => ScrollDirection.Down, _ => direction
            };
        if (direction == ScrollDirection.None) return;
        int axis = direction is ScrollDirection.Up or ScrollDirection.Down ? 1 : 0;
        int sign = direction is ScrollDirection.Up or ScrollDirection.Left ? -1 : 1;
        var state = ReadState();
        int position = AxisPosition(state, axis), max = Maximum(state, axis);
        if (!AxisEnabled(axis) || (sign < 0 ? position <= 0 : position >= max))
        {
            ResetWheel();
            return;
        }

        pointer.ScrollConsumed = true; // Fractional movement belongs to this box too; listeners still bubble.
        var pressCurrent = CapturePointerVisibility();
        var interrupted = pointer.Interrupted;
        if (direction != wheelDirection || !ReferenceEquals(wheelInputEpoch, pointer.MouseEpoch)) ResetWheel();
        if (!CanNotify || !pressCurrent() || interrupted?.Invoke() == true) return;
        wheelDirection = direction;
        wheelInputEpoch = pointer.MouseEpoch;
        long revision = wheelRevision;
        double multiplier = acceleration.Tick();
        if (!double.IsFinite(multiplier) || multiplier < 0)
            throw new InvalidOperationException("Scroll acceleration must return a finite nonnegative multiplier.");
        if (!CanNotify || revision != wheelRevision || !pressCurrent() || interrupted?.Invoke() == true) return;
        double accumulated = Math.Clamp(wheelRemainder + sign * pointer.ScrollDelta * multiplier, -int.MaxValue, int.MaxValue);
        int cells = (int)Math.Truncate(accumulated);
        long target = (long)position + cells;
        wheelRemainder = (sign < 0 ? target <= 0 : target >= max) ? 0 : accumulated - cells;
        if (cells != 0) Move(state, axis == 0 ? cells : 0, axis == 1 ? cells : 0, BothRelative, ScrollChangeReason.Wheel);
    }

    private bool TryPressBar(PointerEventArgs pointer)
    {
        var state = ReadState();
        for (int axis = 1; axis >= 0; axis--)
        {
            var native = state.bars[axis];
            if (!BarCanMove(state, axis)) continue;
            int arrow = ScrollBoxBar.Arrow(native, 0).Contains(pointer.Position) ? -1 :
                ScrollBoxBar.Arrow(native, 1).Contains(pointer.Position) ? 1 : 0;
            var thumb = ScrollBoxBar.Thumb(native, axis);
            if (arrow == 0 && !thumb.Track.Cells.Contains(pointer.Position)) continue;

            pointer.StopPropagation();
            var current = CapturePressEligibility();
            CancelBarCapture();
            Focus();
            if (pointer.Interrupted?.Invoke() == true || !current() || !Focused) return true;
            // Focus callbacks can change the offset; use the resulting native thumb, with the same press target.
            state = ReadState();
            if (!BarCanMove(state, axis)) return true;
            thumb = ScrollBoxBar.Thumb(state.bars[axis], axis);
            if (arrow != 0) PressArrow(pointer, axis, arrow, current);
            else if (thumb.Bounds.Contains(pointer.Position))
                BeginBarPress(pointer, new(axis, 0, thumb.GrabOffset(Coordinate(pointer.Position, axis))), current);
            else if (thumb.Track.Cells.Contains(pointer.Position))
            {
                int sign = Coordinate(pointer.Position, axis) < (axis == 1 ? thumb.Bounds.Y : thumb.Bounds.X) ? -1 : 1;
                MoveFromInput(axis, sign * Math.Max(1, ViewportSize(ReadState(), axis) / 2), ScrollChangeReason.Track);
            }
            return true;
        }
        return false;
    }

    private void DragThumb(CellPoint point, BarPress press)
    {
        var state = ReadState();
        var thumb = ScrollBoxBar.Thumb(state.bars[press.Axis], press.Axis);
        if (thumb.Travel <= 0) return;
        MoveFromInput(press.Axis, thumb.FractionAt(Coordinate(point, press.Axis), press.GrabOffset) * Maximum(state, press.Axis),
            ScrollChangeReason.Thumb, relative: false);
    }

    private static int Coordinate(CellPoint point, int axis) => axis == 1 ? point.Y : point.X;
    private static int AxisPosition(ot_scene_scroll_state state, int axis) => Coordinate(Position(state), axis);
    private bool BarCanMove(ot_scene_scroll_state state, int axis) =>
        AxisEnabled(axis) && state.bars[axis].visible != 0 && Maximum(state, axis) > 0;

    private void MoveFromInput(int axis, double target, ScrollChangeReason reason, bool relative = true)
    {
        long revision = wheelRevision;
        ResetWheel();
        if (!CanNotify || revision + 1 != wheelRevision || !IsPointerEligible) return;
        uint flags = relative ? BothRelative : axis == 1 ? OT_SCENE_SCROLL_RELATIVE_X : OT_SCENE_SCROLL_RELATIVE_Y;
        Move(ReadState(), axis == 0 ? target : 0, axis == 1 ? target : 0, flags, reason);
    }

    private bool BeginBarPress(PointerEventArgs pointer, BarPress press, Func<bool> current)
    {
        Context.SetCaptured(this);
        if (!ReferenceEquals(Context.CapturedCore, this)) return false;
        if (pointer.Interrupted?.Invoke() == true || !current())
        {
            Context.SetCaptured(null);
            return false;
        }
        try { SetScrollHook(true); }
        catch (Exception primary)
        {
            try { Context.SetCaptured(null); }
            catch (Exception cleanupError) { throw new AggregateException(primary, cleanupError); }
            throw;
        }
        press.PlacementIsCurrent = current;
        barPress = press;
        Context.TrackScrollLayout(this, true); // Visibility and max can change without a SCROLL change bit.
        return true;
    }

    private ScrollBoxBar Bar(int axis) => axis == 1 ? VerticalScrollBar : HorizontalScrollBar;

    private void PressArrow(PointerEventArgs pointer, int axis, int arrow, Func<bool> current)
    {
        var press = new BarPress(axis, arrow, 0);
        if (!BeginBarPress(pointer, press, current)) return;
        var bar = Bar(axis);
        var schedule = pointer.ScheduleHold;
        var interrupted = pointer.Interrupted;
        press.Repeat = bar.ArrowRepeatEnabled;
        Step();
        if (schedule is not null && CanRepeat()) Arm(schedule, InitialRepeatDelay);

        bool CanRepeat() => ReferenceEquals(barPress, press) && press.Repeat && current() &&
            ReferenceEquals(Context.CapturedCore, this) && interrupted?.Invoke() != true;
        void Step() => MoveFromInput(axis, arrow * (double)bar.ScrollStep, ScrollChangeReason.Arrow);
        void Arm(Func<TimeSpan, Action, ITimer> scheduler, TimeSpan delay)
        {
            ITimer timer = scheduler(delay, () =>
            {
                var elapsed = press.Timer;
                press.Timer = null;
                elapsed?.Dispose();
                if (!CanRepeat()) return;
                Step();
                if (CanRepeat()) Arm(scheduler, RepeatInterval);
            });
            if (CanRepeat()) press.Timer = timer;
            else timer.Dispose();
        }
    }

    internal void CancelRepeat(int axis)
    {
        if (barPress is not { } press || press.Axis != axis) return;
        press.Repeat = false;
        ITimer? timer = press.Timer;
        press.Timer = null;
        timer?.Dispose();
    }

    private void ClearBarPress()
    {
        var press = barPress;
        barPress = null;
        if (press is null) return;
        List<Exception> failures = [];
        if (press.Timer is { } timer) RenderContext.TryCleanup(timer.Dispose, failures);
        RenderContext.TryCleanup(RefreshLayoutTracking, failures);
        RenderContext.ThrowCleanup(failures);
    }

    private void CancelBarCapture()
    {
        if (barPress is not null && ReferenceEquals(Context.CapturedCore, this)) Context.SetCaptured(null);
    }

    protected override void OnPointerCaptureLost() => ClearBarPress();
}
