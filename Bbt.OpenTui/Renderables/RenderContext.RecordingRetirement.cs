using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Renderables;

public sealed partial class RenderContext
{
    // Private frame journal. During user recording, populate intent only. Apply runs
    // after the final preflush and invokes no user code. Settle runs only after
    // commit/cancellation, including when playback failed.
    internal sealed class RecordingRetirement(RenderContext context)
    {
        private HashSet<Renderable>? pendingNodes;
        private List<Renderable>? postorder;
        private HashSet<OptimizedBuffer>? pendingSources;
        private HashSet<OptimizedBuffer>? pendingNodeSurfaces;
        private List<OptimizedBuffer>? sources;
        private List<Action>? notifications;
        private bool changed, resetRootHook;
        internal bool HasAccepted => changed;
        internal bool HasPendingNodes => pendingNodes is not null;

        internal bool Contains(Renderable node) => pendingNodes?.Contains(node) == true;
        internal bool Contains(OptimizedBuffer source) => pendingSources?.Contains(source) == true || pendingNodeSurfaces?.Contains(source) == true;

        internal void Request(Renderable node, NativeOwnerState owner)
        {
            ArgumentNullException.ThrowIfNull(node);
            if (!ReferenceEquals(node.Context, context) || ReferenceEquals(node, context.Root))
                throw new InvalidOperationException("Recording retirement requires a non-root node in the current Session.");
            node.CheckRecordingRetirement(owner);
            node.CheckOwnedPartMutation(placement: true);
            context.CheckReservedCompositeParts(node);
            if (Contains(node)) return;
            // Iterative child-first traversal of managed ownership only, not paint order.
            // Validate the whole subtree before adding it to the journal.
            List<Renderable> additions = [];
            Stack<(Renderable Node, bool Finish)> work = new();
            work.Push((node, false));
            while (work.TryPop(out var item))
            {
                if (item.Finish) { additions.Add(item.Node); continue; }
                if (Contains(item.Node)) continue;
                if (!item.Node.CanRetireFromRecording)
                    throw new InvalidOperationException("Retire a subtree containing a plugin slot outside paint recording.");
                work.Push((item.Node, true));
                var children = item.Node.RecordingOwnedChildren;
                for (int i = children.Count - 1; i >= 0; i--) work.Push((children[i], false));
            }
            pendingNodes ??= new(ReferenceEqualityComparer.Instance);
            postorder ??= [];
            foreach (Renderable addition in additions)
            {
                pendingNodes.Add(addition);
                postorder.Add(addition);
                if (addition is BufferedRenderable { RetiringSurface: { } surface })
                    (pendingNodeSurfaces ??= new(ReferenceEqualityComparer.Instance)).Add(surface);
            }
        }

        internal void Request(OptimizedBuffer source, NativeOwnerState owner)
        {
            ArgumentNullException.ThrowIfNull(source);
            _ = source.BorrowHandle(owner); // Checks the exact live registration and owner.
            if (source.IsNodeSurface) throw new InvalidOperationException("A node-owned surface cannot be retired independently.");
            if ((pendingSources ??= new(ReferenceEqualityComparer.Instance)).Add(source)) (sources ??= []).Add(source);
        }

        internal void Apply()
        {
            if (postorder is not null)
            {
                notifications = [];
                foreach (Renderable node in postorder)
                {
                    // Prepare notifications before the checked destroy. They are run only if accepted.
                    var (accept, notify) = context.SnapshotRecordedRetirement(node);
                    notifications.EnsureCapacity(notifications.Count + 1);
                    ot_handle handle = node.RetireNativeFromRecording();
                    changed = true;
                    notifications.Add(notify);
                    accept();
                    context.AcceptRecordedRetirement(node, ref resetRootHook);
                    context.Session.SceneProperties.Discard(handle);
                    // Native already released the binding; this separately retires the buffer's
                    // public handle so existing compositions from another slot also skip it.
                    if (node is BufferedRenderable buffered) buffered.RetireSurfaceFromRecording();
                }
            }
            if (sources is null) return;
            foreach (OptimizedBuffer source in sources)
            {
                source.RetireFromRecording();
                changed = true;
            }
        }

        internal void Settle()
        {
            if (!changed) return;
            // Even if this frame presents, the prepared survivor geometry can predate a
            // retirement. A later attempt must resolve Yoga and any notification mutations.
            context.requestedRevision++;
            List<Exception> failures = [];
            // The actual focus was cleared on native acceptance. Keep refocus requests
            // FIFO and prevent any gain from overtaking a captured focus loss.
            context.focusDepth++;
            try
            {
                if (resetRootHook && context.geometrySubscribers.Count == 0)
                    TryCleanup(() => context.Root.SetHook(OT_SCENE_HOOK_LAYOUT_CHANGED, false), failures);
                TryCleanup(context.Selection.Reconcile, failures);
                if (notifications is not null)
                    foreach (Action notify in notifications) TryCleanup(notify, failures);
                TryCleanup(context.Invalidate, failures);
            }
            finally { context.focusDepth--; }
            if (context.focusDepth == 0) context.DrainFocus(failures);
            ThrowCleanup(failures);
        }
    }

    private (Action Accept, Action Notify) SnapshotRecordedRetirement(Renderable node)
    {
        bool hadCapture = ReferenceEquals(captured, node), hadFocus = ReferenceEquals(focused, node);
        var pendingLoss = hadFocus ? FindFocusLoss(node) : null;
        var pendingNotice = pendingLoss is not null ? SnapshotRetiredFocusLoss(pendingLoss.Value) : null;
        // A loss already owed by the active focus/eligibility turn keeps its position,
        // listeners and first reason. Only a fresh loss uses the Disposed notice here.
        bool newFocusLoss = hadFocus && pendingLoss is null;
        Action detach = node.SnapshotRetirementNotice(hadCapture, newFocusLoss);
        bool wasEligible = node.RecordingEligibilityArmed;
        var cleanup = registrations.Where(item => ReferenceEquals(item.Owner, node)).ToArray();
        var ownedLive = live.Where(item => ReferenceEquals(item.Lifetime, node)).ToArray();
        Action?[] releases = new Action?[cleanup.Length];
        var hostFocus = newFocusLoss ? WidgetFocusChanged : null;
        Action notify = () =>
        {
            List<Exception> failures = [];
            foreach (Action? release in releases) if (release is not null) TryCleanup(release, failures);
            if (wasEligible) TryCleanup(() => ReleaseHover(node), failures);
            TryCleanup(detach, failures);
            if (hostFocus is not null)
            {
                FocusChangedEventArgs change = new(node, null, FocusChangeReason.Disposed);
                foreach (EventHandler<FocusChangedEventArgs> handler in hostFocus.GetInvocationList())
                    TryCleanup(() => handler(this, change), failures);
            }
            TryCleanup(node.FinishRecordedRetirement, failures);
            ThrowCleanup(failures);
        };
        return (() =>
        {
            if (pendingLoss is not null) pendingLoss.Value = pendingLoss.Value with { RetiredNotice = pendingNotice };
            for (int i = 0; i < cleanup.Length; i++) releases[i] = cleanup[i].RetireDeferred();
            foreach (LiveRegistration entry in ownedLive) entry.Retire(notify: false);
        }, notify);
    }

    private void AcceptRecordedRetirement(Renderable node, ref bool resetRootHook)
    {
        if (ReferenceEquals(captured, node)) { captured = null; CapturedButton = Input.MouseButton.None; }
        if (ReferenceEquals(focused, node)) { focused = null; node.SetFocused(false); }
        node.UnlinkRecordedRetirement();
        ReconcileFocusedAncestors();
        resetRootHook |= UnregisterIdentity(node);
    }
}
