using Bbt.OpenTui.Input;
using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Runtime;

/// <summary>Routes one host's mouse reports through the hit grid committed with the last frame.
/// Hover, capture and the last pointer live here; the renderable tree stays the only scene.</summary>
internal sealed class PointerRouter(RenderContext context, Func<bool> interrupted)
{
    private Renderable? hovered;
    private bool hasPointer;
    private CellPoint pointer;
    private KeyModifiers modifiers;

    internal Renderable? Captured => context.CapturedCore;

    internal void Dispatch(object publisher, MouseEventArgs mouse, EventHandler<MouseEventArgs>? hostHandlers)
    {
        CellPoint position = new(mouse.X, mouse.Y);
        pointer = position;
        hasPointer = true;
        modifiers = mouse.Modifiers;
        Renderable? hit = Hit(position);

        if (mouse.Kind == MouseEventKind.Scroll)
        {
            // The root covers the frame, so a wheel on it is a miss and goes to the focused node.
            // A wheel on any other region hits that region, focused or not.
            Renderable? target = hit is null || ReferenceEquals(hit, context.Root) ? Focused() ?? hit : hit;
            if (target is not null) Bubble(Pointer(PointerEventKind.Scroll, position, mouse, target));
            NotifyHost(publisher, hostHandlers, mouse);
            return;
        }

        bool moved = mouse.Kind is MouseEventKind.Move or MouseEventKind.Drag;
        // Source is the drag owner when the crossing happens during a drag, and null for a plain move.
        // The first drag both crosses and captures, so the owner is the node it lands on.
        Renderable? crossing = Captured is { IsDisposed: false } held ? held
            : mouse.Kind == MouseEventKind.Drag && mouse.Button == MouseButton.Left ? hit : null;
        if (moved && !ReferenceEquals(hovered, hit)) Transition(hovered, hit, position, mouse, crossing);

        if (Captured is { } owner && !owner.IsDisposed)
        {
            // Chorded buttons still get their ordinary Up, but only the initiating button ends capture.
            // X10 cannot identify the released button, so its None release ends the current gesture.
            if (mouse.Kind == MouseEventKind.Up && (mouse.Button == context.CapturedButton || mouse.Button == MouseButton.None))
                Release(owner, hit, position, mouse);
            else Bubble(Pointer(Kind(mouse), position, mouse, owner));
            NotifyHost(publisher, hostHandlers, mouse);
            return;
        }

        if (hit is null)
        {
            hovered = null;
            NotifyHost(publisher, hostHandlers, mouse);
            return;
        }

        PointerEventArgs delivered = Pointer(Kind(mouse), position, mouse, hit);
        Bubble(delivered);
        // Capture starts on the first left drag, not the press: a click that never moves
        // must not omit the node from the next hit grid. Later motion stays on the owner,
        // including outside its bounds, until the button comes up or the node leaves the tree.
        if (mouse.Kind == MouseEventKind.Drag && mouse.Button == MouseButton.Left && !hit.IsDisposed
            && !delivered.DefaultPrevented)
            context.SetCaptured(hit);
        else if (mouse.Kind == MouseEventKind.Up) context.SetCaptured(null);
        NotifyHost(publisher, hostHandlers, mouse);
    }

    /// <summary>Drops hover when the node under the pointer stops being effectively visible.
    /// The next presented frame rechecks, so a reveal enters again instead of the stale node.
    /// Releasing capture does not come through here: the release leaves hover on the owner so the
    /// frame that publishes its hit region can leave or re-enter from there.</summary>
    internal void HoverEnded(Renderable node)
    {
        if (ReferenceEquals(hovered, node)) hovered = null;
    }

    /// <summary>Re-reads the committed hit grid after a frame that changed it, so a mutation under a still
    /// pointer produces the same enter/leave a move would. Capture suppresses this; the drag owns the pointer.</summary>
    internal void Recheck()
    {
        if (!hasPointer || context.CapturedCore is not null) return;
        Renderable? hit = Hit(pointer);
        if (ReferenceEquals(hovered, hit)) return;
        MouseEventArgs synthetic = new(MouseEventKind.Move, pointer.X, pointer.Y, modifiers: modifiers);
        Transition(hovered, hit, pointer, synthetic, null);
    }

    private void Release(Renderable owner, Renderable? hit, CellPoint position, MouseEventArgs mouse)
    {
        // Each phase is its own event. A stop during drag-end must not swallow the release or the drop,
        // and the release bubbles from the owner the way the drag did.
        Bubble(Event(PointerEventKind.DragEnd, position, mouse, owner));
        if (ReferenceEquals(context.CapturedCore, owner) && !owner.IsDisposed)
            Bubble(Event(PointerEventKind.Up, position, mouse, owner));
        if (hit is not null && ReferenceEquals(context.CapturedCore, owner))
            Bubble(Event(PointerEventKind.Drop, position, mouse, hit, owner));
        // Upstream leaves hover on the owner that was released, then asks for another frame so the
        // omitted hit region is published again. The next committed frame rechecks the real hit.
        hovered = owner.IsDisposed ? null : owner;
        context.SetCaptured(null);
        context.RequestRender();
    }

    private void Transition(Renderable? previous, Renderable? next, CellPoint position, MouseEventArgs mouse, Renderable? source)
    {
        if (previous is not null && !previous.IsDisposed && !ReferenceEquals(previous, context.CapturedCore))
            Bubble(Pointer(PointerEventKind.Out, position, mouse, previous, source));
        hovered = next;
        if (next is not null) Bubble(Pointer(PointerEventKind.Over, position, mouse, next, source));
    }

    private void Bubble(PointerEventArgs pointer)
    {
        if (pointer.Target is not { } target || target.IsDisposed) return;
        // The chain is snapshotted. A handler that removes a later ancestor drops that ancestor;
        // a node inserted during delivery does not join this event.
        foreach (Renderable node in target.AncestorChain().ToArray())
        {
            if (pointer.PropagationStopped || interrupted() || node.IsDisposed) return;
            if (!target.AncestorChain().Contains(node)) return;
            Delegate[]? handlers = node.CaptureInputHandlers(pointer);
            pointer.CurrentTarget = node;
            node.DeliverInput(pointer, handlers, interrupted);
        }
        pointer.CurrentTarget = null;
    }

    private Renderable? Hit(CellPoint position) =>
        position.X < 0 || position.Y < 0 ? null : context.Hits.Hit(position);

    private Renderable? Focused()
    {
        Renderable? focused = context.Focused;
        return focused is not null && !focused.IsDisposed ? focused : null;
    }

    private static void NotifyHost(object publisher, EventHandler<MouseEventArgs>? handlers, MouseEventArgs mouse)
    {
        if (handlers is null || mouse.PropagationStopped) return;
        foreach (EventHandler<MouseEventArgs> handler in handlers.GetInvocationList())
        {
            handler(publisher, mouse);
            if (mouse.PropagationStopped) return;
        }
    }

    private static PointerEventArgs Pointer(PointerEventKind kind, CellPoint position, MouseEventArgs mouse,
        Renderable target, Renderable? source = null) =>
        new(kind, position, mouse.Button, mouse.Modifiers, mouse.Scroll, source, mouse) { Target = target };

    /// <summary>A derived phase (drag-end, release, drop) with its own cancellation flags.
    /// Sharing the terminal report would let one phase's stop suppress the next.</summary>
    private static PointerEventArgs Event(PointerEventKind kind, CellPoint position, MouseEventArgs mouse,
        Renderable target, Renderable? source = null) =>
        new(kind, position, mouse.Button, mouse.Modifiers, mouse.Scroll, source, null) { Target = target };

    private static PointerEventKind Kind(MouseEventArgs mouse) => mouse.Kind switch
    {
        MouseEventKind.Down => PointerEventKind.Down,
        MouseEventKind.Up => PointerEventKind.Up,
        MouseEventKind.Drag => PointerEventKind.Drag,
        MouseEventKind.Scroll => PointerEventKind.Scroll,
        _ => PointerEventKind.Move
    };
}
