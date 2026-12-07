using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Input;

/// <summary>A pointer event delivered to one renderable. <see cref="Position"/> is an absolute frame cell;
/// <see cref="LocalPosition"/> is relative to the current recipient's border-box origin. Terminal reports are
/// translated to zero-based cells once, at input ingress, before this event exists.</summary>
public sealed class PointerEventArgs : InputEventArgs
{
    internal PointerEventArgs(PointerEventKind kind, CellPoint position, MouseButton button, KeyModifiers modifiers,
        ScrollDirection scroll, Renderable? source, MouseEventArgs? terminal)
    {
        Kind = kind;
        Position = position;
        Button = button;
        Modifiers = modifiers;
        Scroll = scroll;
        Source = source;
        Terminal = terminal;
    }

    public PointerEventKind Kind { get; }
    /// <summary>Absolute frame cell. Not a parent-local or content-scroll coordinate.</summary>
    public CellPoint Position { get; }
    /// <summary>Assigned while a recipient's handlers run: the position relative to that recipient's border box.</summary>
    public CellPoint LocalPosition { get; internal set; }
    public MouseButton Button { get; }
    public KeyModifiers Modifiers { get; }
    public ScrollDirection Scroll { get; }
    /// <summary>The wheel magnitude, including fractional normalized input, or zero for other phases.</summary>
    public double ScrollDelta => Kind == PointerEventKind.Scroll ? Terminal?.ScrollDelta ?? 0 : 0;
    /// <summary>The node that started a drag, when a hover or drop is caused by that drag. Null otherwise.</summary>
    public Renderable? Source { get; }
    /// <summary>The terminal report this pointer event was derived from, when one exists. Null for hover transitions.</summary>
    public MouseEventArgs? Terminal { get; }

    // Only the production router supplies hit parts and the host's input/timer lifetime.
    internal Renderable? HitPart { get; init; }
    internal Func<bool>? Interrupted { get; set; }
    internal Func<bool>? ForwardedPressIsCurrent { get; set; }
    internal Func<TimeSpan, Action, ITimer>? ScheduleHold { get; set; }
    internal bool ScrollConsumed { get; set; }
    internal object? MouseEpoch { get; set; }

    internal override InputEventArgs Copy() =>
        new PointerEventArgs(Kind, Position, Button, Modifiers, Scroll, Source, (MouseEventArgs?)Terminal?.Copy());
}

/// <summary>Pointer phases. Hover enter/leave are separate from movement; a release under capture
/// is a drag end on the capture owner and, when something is under the pointer, a drop on that node.</summary>
public enum PointerEventKind
{
    Down,
    Up,
    Move,
    Drag,
    DragEnd,
    Drop,
    Over,
    Out,
    Scroll
}
