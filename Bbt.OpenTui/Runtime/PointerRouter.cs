using Bbt.OpenTui.Input;
using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Runtime;

/// <summary>Routes one host's mouse reports against presented native hits. This is input policy,
/// not a hit list or a second scene.</summary>
internal sealed class PointerRouter(RenderContext context, Func<bool> interrupted,
    Func<TimeSpan, Action, ITimer> scheduleHold, TerminalConsole? console)
{
    private Renderable? hovered;
    private bool hasPointer;
    private CellPoint pointer;
    private uint viewportOffset;
    private KeyModifiers modifiers;
    private object inputEpoch = new();
    private Dictionary<MouseButton, (Renderable Target, Func<bool> IsCurrent)>? forwardedPresses;

    internal Renderable? Captured => context.CapturedCore;
    internal long MouseEpoch { get; private set; }

    private bool Interrupted(long epoch) => epoch != MouseEpoch || interrupted() ||
        !context.Session.AcceptsSceneOperations || context.Session.OutputFailure is not null;

    internal void Dispatch(object publisher, MouseEventArgs mouse, EventHandler<MouseEventArgs>? hostHandlers, long epoch,
        uint offset = 0, TerminalSize? footer = null)
    {
        if (Interrupted(epoch)) return;
        pointer = new(mouse.X, mouse.Y);
        viewportOffset = offset;
        CellPoint position = ViewportPosition;
        bool outsideFooter = footer is { } size && ((uint)position.X >= (uint)size.Width || (uint)position.Y >= (uint)size.Height);
        hasPointer = true;
        modifiers = mouse.Modifiers;
        if (forwardedPresses is { Count: > 0 } presses)
        {
            MouseButton button = mouse.Button;
            if (mouse.Kind == MouseEventKind.Up && button == MouseButton.None)
                button = context.CapturedButton != MouseButton.None ? context.CapturedButton :
                    presses.Count == 1 ? presses.Keys.Single() : MouseButton.None;

            if (mouse.Kind == MouseEventKind.Down) presses.Remove(button);
            if (mouse.Kind is MouseEventKind.Drag or MouseEventKind.Up && presses.TryGetValue(button, out var press))
            {
                bool current = press.IsCurrent();
                if (mouse.Kind == MouseEventKind.Up || !current) presses.Remove(button);
                if (current && !ReferenceEquals(Captured, press.Target))
                {
                    if (mouse.Kind == MouseEventKind.Drag && Captured is null) context.SetCaptured(press.Target, button);
                    else
                    {
                        // Keep any other button's capture. A press without a drag is owed
                        // its Up, without manufacturing a DragEnd or Drop.
                        var routed = new PointerEventArgs(Kind(mouse), position, button, mouse.Modifiers,
                            ScrollDirection.None, null, mouse) { Target = press.Target };
                        Bubble(routed, epoch);
                        NotifyHost(publisher, hostHandlers, mouse, epoch);
                        return;
                    }
                    if (Interrupted(epoch)) return;
                }
            }
        }
        // A scene gesture keeps its existing capture. Otherwise the post-process overlay
        // can consume the report above the native hit list for the delivered frame.
        if (footer is not { Height: 0 } && Captured is null && console?.HandleMouse(mouse, position) == true)
        {
            if (hovered is { } previous) Transition(previous, null, position, mouse, null, epoch);
            mouse.PreventDefault();
            NotifyHost(publisher, hostHandlers, mouse, epoch);
            return;
        }
        if (Interrupted(epoch)) return;
        var (hit, part) = outsideFooter ? (null, null) : context.GetPointerHit(position);

        if (mouse.Kind == MouseEventKind.Scroll)
        {
            // A miss (including the managed root if reported) falls back to eligible focus.
            Renderable? target = hit;
            if (!outsideFooter && (hit is null || ReferenceEquals(hit, context.Root))) target = Focused() ?? hit;
            if (target is not null) Bubble(Pointer(PointerEventKind.Scroll, position, mouse, target), epoch);
            NotifyHost(publisher, hostHandlers, mouse, epoch);
            return;
        }

        bool moved = mouse.Kind is MouseEventKind.Move or MouseEventKind.Drag;
        // Source is the drag owner when the crossing happens during a drag, and null for a plain move.
        // The first drag both crosses and captures, so the owner is the node it lands on.
        Renderable? crossing = Captured is { CanCapturePointer: true } held ? held
            : mouse.Kind == MouseEventKind.Drag && mouse.Button == MouseButton.Left && hit is { CanCapturePointer: true } ? hit : null;
        if (moved && !ReferenceEquals(hovered, hit)) Transition(hovered, hit, position, mouse, crossing, epoch);
        if (Interrupted(epoch)) return;

        if (Captured is { IsPointerEligible: true } owner)
        {
            // Chorded buttons still get their ordinary Up, but only the initiating button ends capture.
            // X10 cannot identify the released button, so its None release ends the current gesture.
            if (mouse.Kind == MouseEventKind.Up && (mouse.Button == context.CapturedButton || mouse.Button == MouseButton.None))
                // The ABI can exclude only one native node number. Private parts of the
                // capture owner may still be returned; they cannot be a drop onto another widget.
                Release(owner, ReferenceEquals(hit, owner) && !ReferenceEquals(part, owner) ? null : hit, position, mouse, epoch);
            else
            {
                var capturedEvent = Pointer(Kind(mouse), position, mouse, owner);
                Bubble(capturedEvent, epoch);
                RememberForwardedPress(capturedEvent, owner, epoch);
                if (mouse.Kind == MouseEventKind.Drag && mouse.Button == MouseButton.Left &&
                    !capturedEvent.DefaultPrevented && !Interrupted(epoch) && context.Selection.OwnsPointer(owner))
                    context.Selection.Drag(position);
            }
            NotifyHost(publisher, hostHandlers, mouse, epoch);
            return;
        }

        if (hit is not { IsPointerEligible: true })
        {
            hovered = null;
            if (!outsideFooter && mouse.Kind == MouseEventKind.Down && mouse.Button == MouseButton.Left && !mouse.DefaultPrevented)
                context.Selection.Press(null, position, () => Interrupted(epoch));
            NotifyHost(publisher, hostHandlers, mouse, epoch);
            return;
        }

        PointerEventArgs delivered = Pointer(Kind(mouse), position, mouse, hit, part: part);
        Bubble(delivered, epoch);
        if (mouse.Kind == MouseEventKind.Down && mouse.Button == MouseButton.Left && !delivered.DefaultPrevented && !Interrupted(epoch))
            context.Selection.Press(hit, position, () => Interrupted(epoch));
        RememberForwardedPress(delivered, hit, epoch);
        if (mouse.Kind == MouseEventKind.Drag && mouse.Button == MouseButton.Left
            && !delivered.DefaultPrevented && !Interrupted(epoch))
            context.SetCaptured(hit);
        else if (mouse.Kind == MouseEventKind.Up && epoch == MouseEpoch) context.SetCaptured(null);
        NotifyHost(publisher, hostHandlers, mouse, epoch);
    }

    private void RememberForwardedPress(PointerEventArgs pointer, Renderable target, long epoch)
    {
        // A terminal can forward several buttons while one shared selection or drag
        // owns capture. Only a press actually sent to the child starts a route.
        if (pointer.ForwardedPressIsCurrent is { } current && current() && !Interrupted(epoch))
            (forwardedPresses ??= [])[pointer.Button] = (target, current);
    }

    /// <summary>Drops hover when the node under the pointer stops being effectively visible.
    /// The next presented frame rechecks, so a reveal enters again instead of the stale node.
    /// Releasing capture does not come through here: the release leaves hover on the owner so the
    /// frame that publishes its hit region can leave or re-enter from there.</summary>
    internal void HoverEnded(Renderable node)
    {
        if (ReferenceEquals(hovered, node)) hovered = null;
        if (forwardedPresses is { Count: > 0 } presses)
            foreach (var (button, press) in presses)
                if (ReferenceEquals(press.Target, node)) presses.Remove(button);
    }

    internal void ForgetForwardedPresses()
    {
        if (forwardedPresses is not { Count: > 0 } presses) return;
        bool release = Captured is { } owner && !context.Selection.OwnsPointer(owner) &&
            presses.TryGetValue(context.CapturedButton, out var press) && ReferenceEquals(press.Target, owner);
        presses.Clear();
        if (release) context.SetCaptured(null);
    }

    internal long ResetMouse()
    {
        long epoch = ++MouseEpoch;
        inputEpoch = new();
        hovered = null;
        forwardedPresses?.Clear();
        hasPointer = false;
        context.SetCaptured(null);
        return epoch;
    }

    internal void Suspend()
    {
        Renderable? previous = hovered, held = Captured;
        MouseButton button = context.CapturedButton;
        CellPoint position = ViewportPosition;
        KeyModifiers previousModifiers = modifiers;
        long epoch = ResetMouse();
        // Interruption is not a successful release/drop. Clear state before notifying so
        // callbacks cannot observe a live drag or get a duplicate end on another transition.
        if (held is not null)
            Bubble(new PointerEventArgs(PointerEventKind.DragEnd, position, button, previousModifiers, ScrollDirection.None, null, null) { Target = held }, epoch);
        if (previous is not null)
            Bubble(new PointerEventArgs(PointerEventKind.Out, position, MouseButton.None, previousModifiers, ScrollDirection.None, held, null) { Target = previous }, epoch);
    }

    /// <summary>Re-reads the native hit list after a presentation, so a mutation under a still
    /// pointer produces the same enter/leave a move would. Capture suppresses this; the drag owns the pointer.</summary>
    private CellPoint ViewportPosition => new(pointer.X, pointer.Y - (int)viewportOffset);

    internal void Recheck(uint offset = 0)
    {
        long epoch = MouseEpoch;
        viewportOffset = offset;
        if (Interrupted(epoch) || !hasPointer || context.CapturedCore is not null) return;
        CellPoint position = ViewportPosition;
        Renderable? hit = console?.Covers(position) == true ? null : Hit(position);
        if (ReferenceEquals(hovered, hit)) return;
        MouseEventArgs synthetic = new(MouseEventKind.Move, pointer.X, pointer.Y, modifiers: modifiers);
        Transition(hovered, hit, position, synthetic, null, epoch);
    }

    private void Release(Renderable owner, Renderable? hit, CellPoint position, MouseEventArgs mouse, long epoch)
    {
        // Each phase is its own event. A stop during drag-end must not swallow the release or the drop,
        // and the release bubbles from the owner the way the drag did.
        Bubble(Event(PointerEventKind.DragEnd, position, mouse, owner), epoch);
        if (ReferenceEquals(context.CapturedCore, owner) && owner.IsPointerEligible)
        {
            var release = Event(PointerEventKind.Up, position, mouse, owner);
            Bubble(release, epoch);
            if (!Interrupted(epoch) && context.Selection.OwnsPointer(owner))
                context.Selection.Release(position, !release.DefaultPrevented);
        }
        if (hit is not null && ReferenceEquals(context.CapturedCore, owner))
            Bubble(Event(PointerEventKind.Drop, position, mouse, hit, owner), epoch);
        // Upstream leaves hover on the owner that was released, then asks for another frame so the
        // omitted hit region is published again. The next committed frame rechecks the real hit.
        if (epoch == MouseEpoch && ReferenceEquals(context.CapturedCore, owner))
        {
            hovered = !Interrupted(epoch) && owner.IsPointerEligible ? owner : null;
            context.SetCaptured(null); // Also invalidates the excluded hit list.
        }
    }

    private void Transition(Renderable? previous, Renderable? next, CellPoint position, MouseEventArgs mouse, Renderable? source, long epoch)
    {
        if (previous is { IsPointerEligible: true } && !ReferenceEquals(previous, context.CapturedCore))
            Bubble(Pointer(PointerEventKind.Out, position, mouse, previous, source), epoch);
        // Out handlers can hide/detach/retire the previously resolved candidate. Do not
        // substitute another hit within this report or resurrect an obsolete hover.
        if (epoch != MouseEpoch) return;
        hovered = !Interrupted(epoch) && next is { IsPointerEligible: true } ? next : null;
        if (hovered is not null) Bubble(Pointer(PointerEventKind.Over, position, mouse, hovered, source), epoch);
        if (epoch == MouseEpoch && Interrupted(epoch)) hovered = null;
    }

    private void Bubble(PointerEventArgs pointer, long epoch)
    {
        if (Interrupted(epoch) || pointer.Target is not { IsPointerEligible: true } target) return;
        Func<bool> stopDelivery = () => Interrupted(epoch);
        pointer.Interrupted = stopDelivery;
        pointer.ScheduleHold = scheduleHold;
        pointer.MouseEpoch = inputEpoch;
        // The chain is snapshotted. A handler that removes a later ancestor drops that ancestor;
        // a node inserted during delivery does not join this event.
        try
        {
            foreach (Renderable node in target.AncestorChain().ToArray())
            {
                if (pointer.PropagationStopped || stopDelivery() || !target.IsPointerEligible || !node.IsPointerEligible) return;
                if (!target.AncestorChain().Contains(node)) return;
                Delegate[]? handlers = node.CaptureInputHandlers(pointer);
                pointer.CurrentTarget = node;
                node.DeliverInput(pointer, handlers, stopDelivery);
            }
        }
        finally
        {
            pointer.CurrentTarget = null;
            pointer.Interrupted = null;
            pointer.ScheduleHold = null;
            pointer.MouseEpoch = null;
        }
    }

    private Renderable? Hit(CellPoint position) => context.HitTest(position);

    private Renderable? Focused()
    {
        Renderable? focused = context.Focused;
        return focused is { IsDisposed: false, IsFocusEligible: true } ? focused : null;
    }

    private void NotifyHost(object publisher, EventHandler<MouseEventArgs>? handlers, MouseEventArgs mouse, long epoch)
    {
        if (handlers is null) return;
        foreach (EventHandler<MouseEventArgs> handler in handlers.GetInvocationList())
        {
            if (mouse.PropagationStopped || Interrupted(epoch)) return;
            handler(publisher, mouse);
        }
    }

    private static PointerEventArgs Pointer(PointerEventKind kind, CellPoint position, MouseEventArgs mouse,
        Renderable target, Renderable? source = null, Renderable? part = null) =>
        new(kind, position, mouse.Button, mouse.Modifiers, mouse.Scroll, source, mouse) { Target = target, HitPart = part };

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
