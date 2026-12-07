using Bbt.OpenTui.Input;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Renderables;

/// <summary>Owns one native Session scene and the identities of all of its nodes, including detached nodes.</summary>
public sealed partial class RenderContext : IDisposable
{
    private readonly Dictionary<uint, Renderable> nodes = [];
    private readonly HashSet<Renderable> lifecycle = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Renderable> geometrySubscribers = new(ReferenceEqualityComparer.Instance);
    private readonly LinkedList<Renderable> eagerBounds = new();
    private readonly LinkedList<Renderable> scrollLayout = new();
    private int paintHookNodes, scrollHookNodes, updateHookNodes, bufferedNodes;
    internal bool HasCompletedGeometry { get; private set; }
    internal int LastFrameBoundsReads { get; private set; }
    internal int LastFrameBoundsVisits { get; private set; }
    internal long FrameAttempt { get; private set; }
    private readonly List<Registration> registrations = [];
    private volatile bool disposed;
    private bool disposing;
    private bool tearingDown;
    private long revision = 1;
    private long paintedRevision;
    private long requestedRevision, paintedRequest;
    private long placementRevision;
    private (Task<CellFrame?> Endpoint, long Attempt, long Revision, long Request, long SelectionGeometry,
        (ulong LayoutEpoch, uint StorageEpoch) GeometryStamp)? pendingPaint;
    private long selectionGeometry, presentedSelectionGeometry = -1;
    private long presentedFrameAttempt;
    private (ulong LayoutEpoch, uint StorageEpoch) presentedGeometryStamp;
    private readonly List<LiveRegistration> live = [];
    private readonly LinkedList<FocusRequest> focusQueue = [];
    private readonly HashSet<Renderable> focusAncestors = new(ReferenceEqualityComparer.Instance);
    private Renderable? focused;
    private Renderable? captured;
    private int focusDepth;
    internal CancellationToken HostStopping { get; set; }

    internal event Action? Invalidated;
    internal event EventHandler<FocusChangedEventArgs>? WidgetFocusChanged;
    internal bool HasLiveUpdatesFor(object host) => live.Any(registration => registration.IsActiveFor(host));

    /// <summary>Registers demand for continuous hosted frames. The hook-free one-frame API does not drive pacing.</summary>
    public IDisposable RequestLive() => Mutate(() => RegisterLive(null, null));

    internal IDisposable RegisterLive(Renderable? owner, Action<TimeSpan>? callback, object? lifetime = null, object? host = null)
    {
        CheckMutable();
        LiveRegistration registration = new(this, owner, callback, lifetime ?? host ?? owner, host);
        live.Add(registration);
        Invalidated?.Invoke();
        return registration;
    }

    internal void InvokeFrameCallbacks(object host, TimeSpan elapsed, Func<bool> interrupted, Action beforeCallbacks)
    {
        LiveRegistration[] callbacks = live.ToArray();
        beforeCallbacks();
        foreach (LiveRegistration registration in callbacks)
        {
            if (interrupted()) break;
            if (registration.IsActiveFor(host)) registration.Callback?.Invoke(elapsed);
        }
    }

    internal void ReleaseLive(object lifetime)
    {
        // Host teardown can run on the control lane after ordinary Session admission ends.
        // Live leases own managed state only and must not require a checked Session operation.
        ResourceContext.Native.State.VerifyOperation(NativeOperation.Release);
        foreach (LiveRegistration item in live.Where(item => ReferenceEquals(item.Lifetime, lifetime)).ToArray())
            item.Retire();
    }

    private static void ReleaseLive(LiveRegistration[] registrations)
    {
        List<Exception> failures = [];
        foreach (LiveRegistration registration in registrations) TryCleanup(registration.Dispose, failures);
        ThrowCleanup(failures);
    }

    private sealed class Registration(RenderContext context, Renderable owner, Action release) : IDisposable
    {
        private volatile bool released;
        private bool suspended;
        internal Renderable Owner { get; } = owner;

        /// <summary>Runs the cleanup once. A permanent release also drops the registration;
        /// a suspension can run it again only after <see cref="Restore"/>.</summary>
        internal void Release(bool permanent)
        {
            if (released) return;
            bool alreadySuspended = suspended;
            if (permanent)
            {
                released = true;
                context.registrations.Remove(this);
            }
            else if (alreadySuspended) return;
            else suspended = true;
            if (!alreadySuspended) release();
        }

        internal Action? RetireDeferred()
        {
            if (released) return null;
            released = true;
            context.registrations.Remove(this);
            return suspended ? null : release;
        }

        internal void Restore() => suspended = false;

        public void Dispose()
        {
            if (released || (context.IsDisposed && !context.IsOwnerTeardown)) return;
            context.MutateCleanup(() => Release(permanent: true));
        }
    }

    private sealed class LiveRegistration(RenderContext context, Renderable? owner, Action<TimeSpan>? callback,
        object? lifetime, object? host) : IDisposable
    {
        private volatile bool released;
        internal Action<TimeSpan>? Callback { get; } = callback;
        internal Renderable? Owner { get; } = owner;
        internal object? Lifetime { get; } = lifetime;
        internal bool IsActiveFor(object activeHost) => !released && (host is null || ReferenceEquals(host, activeHost)) &&
            (Owner is null || Owner.IsLiveEligible);

        public void Dispose()
        {
            if (released || (context.IsDisposed && !context.IsOwnerTeardown)) return;
            context.MutateCleanup(Retire);
        }

        internal void Retire() => Retire(notify: true);

        internal void Retire(bool notify)
        {
            if (released) return;
            released = true;
            context.live.Remove(this);
            if (notify) context.Invalidated?.Invoke();
        }
    }

    /// <summary>The native transport and frame facade. Dispose the render context too to release
    /// managed node resources. Managed cleanup runs on the Context owner, which must still be alive.</summary>
    public NativeSession Session { get; }
    public ResourceContext ResourceContext => Session.ResourceContext;
    public Renderable Root { get; }
    public SelectionCoordinator Selection { get; }
    /// <summary>The single focused renderable, or null. The hosting <c>CliRenderer</c> exposes the same reference.</summary>
    public Renderable? Focused => Read(() => focused);
    /// <summary>The node that owns the current drag, or null. Motion stays addressed to it until release,
    /// and ordinary capture omits its hit region so the pointer can identify what is underneath.
    /// A text selection keeps its owner in the hit grid.</summary>
    public Renderable? Captured => Read(() => captured);
    internal Renderable? CapturedCore => captured;
    internal MouseButton CapturedButton { get; private set; } = MouseButton.None;
    internal bool SelectionGeometryPresented
    {
        get { SettlePaint(); return presentedSelectionGeometry == selectionGeometry && pendingPaint is null && !Session.PreparingScene; }
    }
    internal long SelectionGeometryRevision => selectionGeometry;

    // A native node surface can be composed before user callbacks and before DONE. Only
    // the attempt that presented that compose authorizes selection of its live source.
    internal bool IsPresentedAttempt(long attempt)
    {
        SettlePaint();
        return attempt != 0 && attempt == presentedFrameAttempt && presentedGeometryStamp.StorageEpoch == Session.StorageEpoch;
    }

    public bool IsDirty => Read(() =>
    {
        var owner = ResourceContext.Native.State;
        if (!owner.InMeasurementCallback && !owner.InRecording) SettlePaint();
        return pendingPaint is not null || revision != paintedRevision || requestedRevision != paintedRequest;
    });
    internal (long Revision, long Request) PaintDemandVersion => (revision, requestedRevision);
    internal bool IsDisposed => disposed || Session.IsDestroyed;
    internal bool IsOwnerTeardown => ResourceContext.CheckAccess() && tearingDown;

    internal void VerifyAccess()
    {
        ResourceContext.Native.State.VerifyOwner();
    }

    public RenderContext() : this(1, 1) { }
    public RenderContext(int width, int height) : this(new NativeSession(width, height)) { }
    /// <summary>Own a separate Session, sharing the specified Context and its owner thread.</summary>
    public RenderContext(ResourceContext owner, int width, int height) : this(new NativeSession(owner, width, height)) { }
    internal RenderContext(NativeSession session) : this(session, closeOnFailure: true) { }

    internal static RenderContext ForSession(NativeSession session) => session.WithScene((_, _, _) =>
        (RenderContext?)session.ManagedScene ?? new RenderContext(session, closeOnFailure: false));

    private RenderContext(NativeSession session, bool closeOnFailure)
    {
        Session = session;
        Selection = new(this);
        try
        {
            Root = session.RegisterManagedScene(this, () => new Renderable(this, "root", OT_SCENE_ROOT), ObserveCompletedLayout,
                RetireFromSession, DiscardAfterOwnerExit);
        }
        catch (Exception primary) when (closeOnFailure)
        {
            try { session.Dispose(); }
            catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
    }

    internal T Read<T>(Func<T> action) => Session.WithScene((_, _, _) =>
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return action();
    }, NativeOperation.MeasurementRead);

    internal T Mutate<T>(Func<T> action) => Session.WithScene((_, _, _) => { CheckMutable(); return action(); });
    internal void Mutate(Action action) => Mutate(() => { action(); return 0; });

    // Used only for releasing managed registrations. This is not scene mutation admission;
    // application tree/style/frame calls keep using WithScene, including inside disposal callbacks.
    internal void MutateCleanup(Action action)
    {
        if (!IsOwnerTeardown) { Mutate(action); return; }
        ResourceContext.Native.State.VerifyOperation(NativeOperation.Release);
        action();
    }

    internal void CheckMutable()
    {
        ResourceContext.Native.State.VerifyOperation(NativeOperation.Mutation);
        ObjectDisposedException.ThrowIf(IsDisposed, this);
    }

    internal void RegisterLifecycle(Renderable renderable)
    {
        CheckMutable();
        if (lifecycle.Contains(renderable)) return;
        renderable.SetHook(OT_SCENE_HOOK_UPDATE, true);
        lifecycle.Add(renderable);
        // A registration made from a request may be too late for native to visit this attempt.
        RequestRender();
    }

    internal void UnregisterLifecycle(Renderable renderable)
    {
        if (!lifecycle.Contains(renderable)) return;
        if (!tearingDown && renderable is not BufferedRenderable && renderable.AnimationFpsCore is null)
            renderable.SetHook(OT_SCENE_HOOK_UPDATE, false);
        lifecycle.Remove(renderable);
    }

    internal void SetAnimationHook(Renderable node, bool enabled) =>
        node.SetHook(OT_SCENE_HOOK_UPDATE, enabled || node is BufferedRenderable || lifecycle.Contains(node));

    internal void SetGeometrySubscription(Renderable renderable, bool enabled)
    {
        bool changeRoot = geometrySubscribers.Count == (enabled ? 0 : 1);
        if (changeRoot) Root.SetHook(OT_SCENE_HOOK_LAYOUT_CHANGED, enabled);
        try { renderable.SetHook(OT_SCENE_HOOK_RESIZE, enabled || renderable is BufferedRenderable); }
        catch (Exception primary)
        {
            try { if (changeRoot) Root.SetHook(OT_SCENE_HOOK_LAYOUT_CHANGED, !enabled); }
            catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
        if (enabled) { geometrySubscribers.Add(renderable); RequestRender(); }
        else geometrySubscribers.Remove(renderable);
    }

    /// <summary>Records one cleanup owned by a renderable. Focus, capture and live-update managers share this path:
    /// hiding, detaching and disposal each run it once, and the registration removes itself.</summary>
    internal IDisposable RegisterCleanup(Renderable owner, Action release)
    {
        CheckMutable();
        ArgumentNullException.ThrowIfNull(release);
        Registration registration = new(this, owner, release);
        registrations.Add(registration);
        return registration;
    }

    internal void ReleaseRegistrations(Renderable owner, bool permanent, Func<bool>? stillCurrent = null)
    {
        // Snapshot membership, not indexes: a cleanup may dispose a later registration.
        Registration[] owned = registrations.Where(registration => ReferenceEquals(registration.Owner, owner)).ToArray();
        List<Exception> failures = [];
        foreach (Registration registration in owned)
        {
            if (stillCurrent?.Invoke() == false) break;
            if (registrations.Contains(registration)) TryCleanup(() => registration.Release(permanent), failures);
        }
        ThrowCleanup(failures);
    }

    internal void RestoreRegistrations(Renderable owner)
    {
        foreach (Registration registration in registrations)
            if (ReferenceEquals(registration.Owner, owner)) registration.Restore();
    }

    private void ObserveCompletedLayout()
    {
        // Cache a native observation only, not a second geometry engine. Publish together only after
        // all reads succeed; an ordinary query can see accepted transforms without changing Bounds.
        var completed = eagerBounds.Select(node => (Node: node, Box: node.ObservePaintBox())).ToArray();
        foreach (var entry in completed) entry.Node.AcceptPaintBox(entry.Box);
        HasCompletedGeometry = true;
        MarkSelectionGeometryChanged();
    }

    internal void RequestFocus(Renderable target)
    {
        CheckMutable();
        if (focusDepth > 0) focusQueue.AddLast(FocusRequest.Gain(target));
        else RunTransition(FocusRequest.Gain(target));
    }

    internal void ReleaseFocus(Renderable target, FocusChangeReason reason)
    {
        VerifyAccess();
        if (!ReferenceEquals(focused, target)) return;
        if (focusDepth > 0)
        {
            // The tree can notice the same loss twice (dispose, then the transition's own revalidation).
            // Preserve the first reason. Ancestor flags follow current accepted topology even
            // when the queued loss is delivered after another remove/reparent.
            var loss = FindFocusLoss(target) ?? focusQueue.AddLast(FocusRequest.Loss(target, reason));
            // Only the notification is deferred for accepted ineligibility. A callback
            // may reattach/reveal and render before the queue drains. Do not paint the
            // old native focus in that interval. A queued explicit blur remains FIFO.
            if (reason != FocusChangeReason.Explicit)
            {
                loss.Value = loss.Value with { AcceptedLoss = true };
                ClearNativeFocus(target);
            }
        }
        else RunTransition(FocusRequest.Loss(target, reason));
    }

    internal void ReconcileIneligibleFocus(Renderable subtree, Action<Action<Renderable>?> cleanup)
    {
        if (focused is not { } target || target.IsFocusEligible || !target.AncestorChain().Contains(subtree))
        {
            cleanup(null);
            return;
        }

        // Eligibility was lost at the accepted tree/visibility mutation, not at the
        // end of the cleanup walk. Move that loss ahead of speculative refocus requests
        // while preserving the first reason and the order of all other requests.
        if (FindFocusLoss(target) is { } loss)
        {
            loss.Value = loss.Value with { AcceptedLoss = true };
            focusQueue.Remove(loss);
            focusQueue.AddFirst(loss);
        }
        else focusQueue.AddFirst(FocusRequest.Loss(target, target.DetachReason()) with { AcceptedLoss = true });

        // No notification before registration/capture/hover cleanup at the target.
        // If reentry makes the walk skip that target, still deliver the accepted loss.
        List<Exception> failures = [];
        bool waiting = true;
        focusDepth++;
        TryCleanup(() => ClearNativeFocus(target), failures);
        TryCleanup(() => cleanup(node => { if (ReferenceEquals(node, target)) Finish(); }), failures);
        Finish();
        ThrowCleanup(failures);

        void Finish()
        {
            if (!waiting) return;
            waiting = false;
            if (--focusDepth == 0) DrainFocus(failures);
        }
    }

    private LinkedListNode<FocusRequest>? FindFocusLoss(Renderable target)
    {
        for (var entry = focusQueue.First; entry is not null; entry = entry.Next)
            if (entry.Value.Blur && ReferenceEquals(entry.Value.Target, target)) return entry;
        return null;
    }

    internal void PreserveFocusLossOnDisposal(Renderable node)
    {
        if (!ReferenceEquals(focused, node) || FindFocusLoss(node) is not { } loss) return;
        // Native destruction was accepted. Clear the retired target now, but keep the
        // existing queue position and first reason even after the node drops its handlers.
        loss.Value = loss.Value with { RetiredNotice = SnapshotRetiredFocusLoss(loss.Value) };
        focused = null;
        node.SetFocused(false);
        ReconcileFocusedAncestors();
    }

    private Action<List<Exception>> SnapshotRetiredFocusLoss(FocusRequest loss)
    {
        var nodeHandlers = loss.Target.SnapshotLostFocus();
        var sceneHandlers = WidgetFocusChanged;
        FocusChangedEventArgs change = new(loss.Target, null, loss.Reason);
        return failures =>
        {
            Deliver(nodeHandlers, loss.Target);
            Deliver(sceneHandlers, this);

            void Deliver(EventHandler<FocusChangedEventArgs>? handlers, object sender)
            {
                if (handlers is null) return;
                foreach (EventHandler<FocusChangedEventArgs> handler in handlers.GetInvocationList())
                    TryCleanup(() => handler(sender, change), failures);
            }
        };
    }

    private void RunTransition(FocusRequest request, bool drain = true)
    {
        List<Exception> failures = [];
        focusDepth++;
        try
        {
            if (request.RetiredNotice is { } notify) notify(failures);
            else if (request.Blur) Blur(request.Target, request.Reason);
            else Focus(request.Target, request.Reason, request.PreparedGain);
        }
        catch (Exception error) { failures.Add(error); }
        finally { focusDepth--; }
        if (drain && focusDepth == 0) DrainFocus(failures);
        ThrowCleanup(failures);
    }

    private void Blur(Renderable target, FocusChangeReason reason)
    {
        if (!ReferenceEquals(focused, target)) return;
        List<Exception> failures = [];
        TryCleanup(() => ClearNativeFocus(target), failures);
        focused = null;
        target.SetFocused(false);
        ReconcileFocusedAncestors();
        TryCleanup(() =>
        {
            Invalidate(); // Focus-dependent styling repaints even when no ancestor flag changed.
            if (CommitsValue(reason)) target.CommitFocusValue(reason);
            FocusChangedEventArgs change = new(target, null, reason);
            target.NotifyFocus(change, gained: false);
            NotifyFocusSubscribers(this, WidgetFocusChanged, change);
        }, failures);
        ThrowCleanup(failures);
    }

    private void Focus(Renderable target, FocusChangeReason reason, Action? preparedGain)
    {
        if (ReferenceEquals(focused, target) || !target.IsFocusEligible || target.IsDisposed || !Session.AcceptsSceneOperations) return;
        Renderable? previous = focused;
        Action? acceptGain = preparedGain ?? target.PrepareFocusGain();
        // A derived value getter can change eligibility, retire either node, or
        // interrupt transport. Preserve a structural loss it latched before gain.
        if (!target.IsFocusEligible || target.IsDisposed || !Session.AcceptsSceneOperations) return;
        if (acceptGain is not null && previous is not null && FindFocusLoss(previous) is { Value.AcceptedLoss: true } loss)
        {
            // Keep the captured baseline across the queued loss, whose commit may
            // itself edit the incoming field. New requests from either callback stay FIFO.
            focusQueue.AddAfter(loss, FocusRequest.Gain(target, acceptGain));
            return;
        }
        previous = focused;
        // Native stores one target. Accept it before publishing managed flags and callbacks;
        // there is no need to blur the old handle in a separate native call.
        target.MirrorFocus(true);
        if (previous is not null) previous.SetFocused(false);
        target.SetFocused(true);
        focused = target;
        ReconcileFocusedAncestors();
        previous?.ApplyAcceptedFocus(false);
        target.ApplyAcceptedFocus(true);
        acceptGain?.Invoke();
        Invalidate();
        FocusChangedEventArgs gained = new(previous, target, reason);
        if (previous is not null)
        {
            if (CommitsValue(reason)) previous.CommitFocusValue(reason);
            previous.NotifyFocus(gained, gained: false);
        }
        target.NotifyFocus(gained, gained: true);
        NotifyFocusSubscribers(this, WidgetFocusChanged, gained, gain: target);
    }

    private static void ClearNativeFocus(Renderable target)
    {
        target.MirrorFocus(false);
        target.ApplyAcceptedFocus(false);
    }

    internal void NotifyFocusSubscribers(object sender, EventHandler<FocusChangedEventArgs>? handlers,
        FocusChangedEventArgs change, Renderable? gain = null, Func<bool>? interrupted = null)
    {
        if (handlers is null) return;
        foreach (EventHandler<FocusChangedEventArgs> handler in handlers.GetInvocationList())
        {
            // A queued loss for this target supersedes the rest of its gain, even if a handler
            // has already reattached or shown it. Queued gains are separate FIFO transitions:
            // requesting another target does not by itself invalidate a still-current gain.
            if (interrupted?.Invoke() == true || (IsDisposed && !IsOwnerTeardown) || (gain is not null && !CanPublishGain(gain))) break;
            handler(sender, change);
        }
    }

    private bool CanPublishGain(Renderable target) => ReferenceEquals(focused, target) && target.IsFocusEligible
        && !target.IsDisposed && CanContinueFocusGains
        && FindFocusLoss(target) is null;

    private bool CanContinueFocusGains => Session.AcceptsSceneOperations && Session.OutputFailure is null;

    private void DrainFocus(List<Exception> failures)
    {
        while (focusQueue.First is { } entry)
        {
            FocusRequest request = entry.Value;
            focusQueue.RemoveFirst();
            if (!request.Blur && (request.Target.IsDisposed || !CanContinueFocusGains)) continue;
            TryCleanup(() => RunTransition(request, drain: false), failures);
        }
    }

    private static bool CommitsValue(FocusChangeReason reason) =>
        reason is FocusChangeReason.Explicit or FocusChangeReason.Hidden or FocusChangeReason.Detached;

    /// <summary>Updates the structural chain without raising callbacks partway through the flag change.</summary>
    internal void ReconcileFocusedAncestors()
    {
        if (focused is null && focusAncestors.Count == 0) return;
        foreach (Renderable old in focusAncestors) old.SetFocusedDescendant(false);
        focusAncestors.Clear();
        for (Renderable? node = focused?.StructuralParent; node is not null; node = node.StructuralParent)
        {
            focusAncestors.Add(node);
            node.SetFocusedDescendant(true);
        }
    }

    private readonly record struct FocusRequest(Renderable Target, FocusChangeReason Reason, bool Blur,
        Action<List<Exception>>? RetiredNotice = null, Action? PreparedGain = null, bool AcceptedLoss = false)
    {
        internal static FocusRequest Gain(Renderable target, Action? preparedGain = null) =>
            new(target, FocusChangeReason.Explicit, false, PreparedGain: preparedGain);
        internal static FocusRequest Loss(Renderable target, FocusChangeReason reason) => new(target, reason, true);
    }

    internal void Register(Renderable renderable)
    {
        if (disposing) throw new InvalidOperationException("Cannot create nodes during scene disposal.");
        nodes.Add(renderable.NativeNumber, renderable);
        RefreshBoundsTracking(renderable);
        ChangeHookCounts(0, renderable.HookFlags);
        if (renderable is BufferedRenderable) bufferedNodes++;
        // A newly created node is detached. Invalidate when it changes or joins the tree.
    }

    // The native scene owns placement. This tracks only outstanding ownership
    // claims for defaults that a composite has lent to a renderer callback.
    private Dictionary<Renderable, bool>? reservedCompositeParts;
    internal bool HasReservedCompositeParts => reservedCompositeParts is { Count: > 0 };
    internal bool IsReservedCompositePart(Renderable node) => reservedCompositeParts?.ContainsKey(node) == true;
    internal bool IsAssemblingCompositePart(Renderable node) =>
        reservedCompositeParts?.TryGetValue(node, out bool canWrap) == true && !canWrap;

    internal void ReserveCompositePart(Renderable node, bool canWrap = false) =>
        (reservedCompositeParts ??= new(ReferenceEqualityComparer.Instance)).Add(node, canWrap);

    internal void ReleaseCompositePart(Renderable node) => reservedCompositeParts?.Remove(node);

    internal void CheckReservedCompositeParts(Renderable subtree, Renderable? permitted = null, bool allowDetachedWrappers = false)
    {
        if (reservedCompositeParts is null) return;
        foreach (var (part, canWrap) in reservedCompositeParts)
            if (!(allowDetachedWrappers && canWrap) && !ReferenceEquals(part, permitted) && subtree.ContainsStructuralNode(part))
                throw new InvalidOperationException("A provisional Markdown default belongs to its own render attempt.");
    }

    internal void Unregister(Renderable renderable)
    {
        bool lastGeometry = UnregisterIdentity(renderable);
        List<Exception> failures = [];
        if (lastGeometry && !tearingDown && !Root.IsDisposed)
            TryCleanup(() => Root.SetHook(OT_SCENE_HOOK_LAYOUT_CHANGED, false), failures);
        TryCleanup(() => ReleaseLive(renderable), failures);
        TryCleanup(Invalidate, failures);
        ThrowCleanup(failures);
    }

    private bool UnregisterIdentity(Renderable renderable)
    {
        ReleaseCompositePart(renderable);
        lifecycle.Remove(renderable); // The native node was already retired (except the Session root).
        bool lastGeometry = geometrySubscribers.Remove(renderable) && geometrySubscribers.Count == 0;
        nodes.Remove(renderable.NativeNumber);
        Track(eagerBounds, ref renderable.EagerBoundsEntry, renderable, false);
        TrackScrollLayout(renderable, false);
        ChangeHookCounts(renderable.HookFlags, 0);
        if (renderable is BufferedRenderable) bufferedNodes--;
        return lastGeometry;
    }

    internal void RefreshBoundsTracking(Renderable node) =>
        Track(eagerBounds, ref node.EagerBoundsEntry, node, node.UsesEagerBounds);

    internal void TrackScrollLayout(Renderable node, bool pending) =>
        Track(scrollLayout, ref node.ScrollLayoutEntry, node, pending);

    private static void Track(LinkedList<Renderable> list, ref LinkedListNode<Renderable>? entry, Renderable node, bool track)
    {
        // Enumerate only live entries even after a large detached batch enters a scroll subtree.
        if (track) entry ??= list.AddLast(node);
        else if (entry is not null)
        {
            list.Remove(entry);
            entry = null;
        }
    }

    internal void ChangeHookCounts(uint oldFlags, uint newFlags)
    {
        paintHookNodes += Delta(Renderable.PaintHooks);
        scrollHookNodes += Delta(OT_SCENE_HOOK_SCROLL);
        updateHookNodes += Delta(OT_SCENE_HOOK_UPDATE);

        int Delta(uint flags) => ((newFlags & flags) != 0 ? 1 : 0) - ((oldFlags & flags) != 0 ? 1 : 0);
    }

    public void RequestRender() => RequestRender(null);

    internal void RequestRender(Renderable? node) => Session.WithScene((owner, _, _) =>
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        node?.CheckRenderRequest(owner.InRecording);
        requestedRevision++;
        Invalidated?.Invoke();
        return 0;
    }, NativeOperation.RequestRender);

    internal void Invalidate()
    {
        ResourceContext.Native.State.VerifyOperation(NativeOperation.Mutation);
        revision++;
        Invalidated?.Invoke();
    }

    // Structural membership and visibility can change without a new native layout observation.
    // Mark the change before running any synchronous lifecycle/cleanup callbacks.
    internal void MarkPlacementChanged() { placementRevision++; MarkSelectionGeometryChanged(); }
    internal void MarkSelectionGeometryChanged() => selectionGeometry++;

    /// <summary>Solve the existing Session root without painting or presenting. No hook phases are driven.</summary>
    public void MeasureLayout() => Mutate(() =>
    {
        Session.CheckLayoutAdmission();
        if (Session.PreparingScene) throw new InvalidOperationException("Cannot solve recursively during frame preparation.");
        Session.MeasureScene();
    });

    /// <summary>Explicitly retry a stream stopped by a non-record-local flush failure.</summary>
    public void RetryProperties() => Mutate(() => Session.SceneProperties.Retry());

    /// <summary>Prepare, paint and submit one frame. Await Presentation for delivered cells.</summary>
    /// <remarks>Retirement notification failures may throw after commit. They do not undo an accepted frame.</remarks>
    public FrameSubmission Render(Color? background = null, bool force = false) => Mutate(() =>
    {
        if (Session.Hosted || Session.IsDetached) throw new InvalidOperationException("The host owns frame submission for this scene.");
        FrameSubmission submission = RenderAttempt(background, force, true, static () => false,
            NativeSession.DefaultLayoutRounds, NativeSession.DefaultHostRequests)!;
        ObserveVideos();
        return submission;
    });

    internal void CopyScrollbackFrame(OptimizedBuffer destination, Color background) => Mutate(() =>
        RenderAttempt(background, false, false, static () => false, NativeSession.DefaultLayoutRounds, NativeSession.DefaultHostRequests,
            submit: frame => { frame.CopyTo(destination); return null; }));

    internal FrameSubmission? RenderAttempt(Color? background, bool force, bool useMouse, Func<bool> interrupted,
        uint layoutRounds, uint hostRequests, Action? beforeLayout = null, Action<Exception>? reportPostCommitFailure = null,
        Func<FrameDraft, FrameSubmission?>? submit = null, Action<Renderable>? observeAnimationNode = null,
        Action<FrameDraft>? afterPaint = null)
    {
        CheckMutable();
        Session.CheckLayoutAdmission();
        if (Session.PreparingScene) throw new InvalidOperationException("Cannot render recursively during frame preparation.");
        Session.PreparingScene = true;
        RecordingRetirement? retirements = null;
        try
        {
            SettlePaint();
            beforeLayout?.Invoke();
            if (interrupted()) return null;
            Selection.Reconcile();
            if (interrupted()) return null;
            FrameAttempt++;
            LastFrameBoundsReads = 0;
            LastFrameBoundsVisits = 0;
            // If interruption or a measurement failure consumed a LAYOUT ticket before
            // managed delivery, the callbacks still belong to a later visible attempt.
            foreach (Renderable node in scrollLayout)
                if (node.IsEffectivelyVisibleCore) node.RearmNativeScrollLayout();
            long requestAtStart = requestedRevision;
            long revisionAtDone = revision;
            long selectionGeometryAtDone = selectionGeometry;
            long previousSelectionGeometry = presentedSelectionGeometry;
            bool preparationHooks = updateHookNodes != 0 || geometrySubscribers.Count != 0 || bufferedNodes != 0 || scrollHookNodes != 0;
            FrameSubmission? result = null;
            FrameDraft? frame = null;
            bool completedLayout = false;
            try
            {
                frame = Session.BeginSceneFrame(background, useMouse,
                    () => captured is { } owner && !Selection.OwnsPointer(owner) ? owner.NativeNumber : 0,
                    preparationHooks ? HandleRequest : null, layoutRounds, hostRequests,
                    painted: () =>
                    {
                        completedLayout = true;
                        presentedSelectionGeometry = -1;
                        selectionGeometryAtDone = selectionGeometry;
                        HasCompletedGeometry = true;
                        revisionAtDone = revision;
                        // On a retirement attempt, DONE observations also must not call application
                        // code ahead of the retired focus loss or while the draft can be invalidated.
                        if (retirements?.HasAccepted != true && !interrupted()) ObserveGeometry(eagerBounds, interrupted);
                    }, recordPaint: preparationHooks || paintHookNodes != 0 ? RecordPaint : null,
                    beforePlayback: () =>
                    {
                        if (interrupted()) return false;
                        retirements?.Apply();
                        return !interrupted();
                    });
                if (frame is not null)
                    OptimizedBuffer.RunScope(static () => { }, frame.Dispose, () =>
                    {
                        if (!interrupted()) afterPaint?.Invoke(frame);
                        if (!interrupted()) result = submit is null ? frame.CommitScene(force) : submit(frame);
                    });
                if (frame is not null && result?.Status is FrameStatus.Rendered or FrameStatus.Pending)
                {
                    pendingPaint = (result.Presentation, FrameAttempt, revisionAtDone, requestAtStart, selectionGeometryAtDone, frame.GeometryStamp);
                    SettlePaint();
                }
                else if (result is not null) revision++; // A consumed but unpresented draft is not clean.
            }
            catch (Exception primary)
            {
                // The draft/attempt has already been cancelled (or cancellation attempted).
                try { retirements?.Settle(); }
                catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
                // A post-process exception did not touch the presented cells/hit list. Keep
                // selection against them only if neither managed inputs nor native layout/storage
                // changed. For example, intrinsic measurement can advance native layout alone.
                if (primary is PostProcessCallbackException && previousSelectionGeometry == selectionGeometry &&
                    frame is not null && frame.GeometryStamp == presentedGeometryStamp &&
                    presentedGeometryStamp.StorageEpoch == Session.StorageEpoch && Session.AcceptsSceneOperations)
                    presentedSelectionGeometry = previousSelectionGeometry;
                throw;
            }
            if (retirements?.HasAccepted == true)
            {
                List<Exception> failures = [];
                TryCleanup(retirements.Settle, failures);
                if (completedLayout && !interrupted()) TryCleanup(() => ObserveGeometry(eagerBounds, interrupted), failures);
                try { ThrowCleanup(failures); }
                catch (Exception error) when (result is not null && reportPostCommitFailure is not null)
                { reportPostCommitFailure(error); }
            }
            return result;
        }
        catch { revision++; throw; }
        finally { Session.PreparingScene = false; }

        bool HandleRequest(ot_scene_frame_request ticket, ot_scene_frame_geometry geometry)
        {
            if (interrupted()) return false;
            NativeOwnerState owner = ResourceContext.Native.State;
            if (!nodes.TryGetValue(ticket.num, out Renderable? node) || node.IsDisposed ||
                !node.NodeHandle(owner).Equals(ticket.node) || node.HookGeneration != ticket.hook_generation)
                throw new InvalidDataException("Native frame returned a request without its current managed registration.");
            switch (ticket.kind)
            {
                case OT_SCENE_FRAME_UPDATE:
                    if (node.AnimationFpsCore is not null) observeAnimationNode?.Invoke(node);
                    if (node is BufferedRenderable buffered)
                        buffered.PrepareSurface((geometry.flags & OT_SCENE_GEOMETRY_PAINT) != 0
                            ? new ScenePaintBox(geometry.paint).Cells : node.ObservePaintBox().Cells, sizeChangedOnly: false, interrupted);
                    if (interrupted() || node.IsDisposed) break;
                    if (lifecycle.Contains(node)) node.RunLifecyclePass();
                    break;
                case OT_SCENE_FRAME_LAYOUT_CHANGED:
                    if (!ReferenceEquals(node, Root)) throw new InvalidDataException("Native layout request did not name the root.");
                    ObserveGeometry(geometrySubscribers, interrupted);
                    break;
                case OT_SCENE_FRAME_RESIZE:
                    Func<bool> stopDelivery = GeometryDeliveryGuard(interrupted);
                    ScenePaintBox next = (geometry.flags & OT_SCENE_GEOMETRY_PAINT) != 0
                        ? new(geometry.paint) : node.ObservePaintBox();
                    if (node is BufferedRenderable resized) resized.PrepareSurface(next.Cells, sizeChangedOnly: true, interrupted);
                    if (!stopDelivery() && !node.IsDisposed) PublishGeometry(node, next, stopDelivery);
                    break;
                case OT_SCENE_FRAME_SCROLL:
                    if ((node.HookFlags & OT_SCENE_HOOK_SCROLL) == 0)
                        throw new InvalidDataException("Native scroll request did not name a subscribed node.");
                    node.NotifyNativeScroll(interrupted);
                    break;
                default: throw new InvalidDataException($"Unexpected native scene request {ticket.kind}.");
            }
            return !interrupted();
        }

        bool RecordPaint(SceneRecording recording, ot_scene_paint_slot[] slots)
        {
            NativeOwnerState owner = ResourceContext.Native.State;
            var pending = retirements = new(this);
            using var scope = owner.EnterCallback(NativeCallbackPhase.Record);
            for (int index = 0; index < slots.Length; index++)
            {
                if (interrupted()) return false;
                var slot = slots[index];
                if ((slot.flags & OT_SCENE_GEOMETRY_PAINT) == 0 || slot.hooks == 0 ||
                    !nodes.TryGetValue(slot.num, out Renderable? node) || node.IsDisposed ||
                    !node.NodeHandle(owner).Equals(slot.node) || node.HookGeneration != slot.hook_generation || node.PaintHookFlags != slot.hooks)
                    throw new InvalidDataException("Native paint slot did not match its current managed registration.");
                if (!Run(OT_SCENE_HOOK_RENDER_BEFORE, OT_SCENE_RECORD_PHASE_BEFORE) ||
                    !Run(OT_SCENE_HOOK_RENDER_SELF, OT_SCENE_RECORD_PHASE_SELF) ||
                    !Run(OT_SCENE_HOOK_RENDER_AFTER, OT_SCENE_RECORD_PHASE_AFTER)) return false;

                bool Run(uint hook, uint phase)
                {
                    if ((slot.hooks & hook) == 0 || pending.Contains(node)) return true;
                    recording.StartPhase((uint)index, phase);
                    RecordingSurface surface = new(owner, recording, slot, pending);
                    try { node.RecordPhase(phase, surface); }
                    finally { surface.Revoke(); }
                    recording.CompletePhase();
                    return !interrupted();
                }
            }
            if (pending.HasPendingNodes)
                recording.OmitRetiringPhases(number => nodes.TryGetValue(number, out Renderable? target) && pending.Contains(target));
            return true;
        }
    }

    private void ObserveGeometry(IEnumerable<Renderable> targets, Func<bool> interrupted)
    {
        // Collect one native observation epoch. An accepted move/reorder or visibility
        // transition can supersede even a sibling's geometry, including when a callback
        // restores the original tree before returning. Let the next native request/DONE
        // (or, from DONE callbacks, the next frame) refresh the undispatched observations.
        Func<bool> stopDelivery = GeometryDeliveryGuard(interrupted);
        var observed = targets.Select(node =>
        {
            LastFrameBoundsVisits++;
            if (node.IsAttachedCore) LastFrameBoundsReads++;
            return (Node: node, Box: node.ObservePaintBox());
        }).ToArray();
        foreach (var entry in observed)
        {
            if (stopDelivery()) break;
            if (!entry.Node.IsDisposed) PublishGeometry(entry.Node, entry.Box, stopDelivery);
        }
    }

    private Func<bool> GeometryDeliveryGuard(Func<bool> interrupted)
    {
        long placement = placementRevision;
        // Superseding a snapshot stops only its notification, not native frame preparation.
        return () => interrupted() || placement != placementRevision;
    }

    private static void PublishGeometry(Renderable node, ScenePaintBox box, Func<bool> stopDelivery)
    {
        CellRect previous = node.BoundsCore;
        node.AcceptPaintBox(box);
        node.NotifyGeometry(previous, box.Cells, stopDelivery);
    }

    private void SettlePaint()
    {
        if (pendingPaint is not { } paint || !paint.Endpoint.IsCompleted) return;
        pendingPaint = null;
        if (paint.Endpoint.IsCompletedSuccessfully && paint.Endpoint.Result is not null)
        {
            presentedFrameAttempt = paint.Attempt;
            presentedSelectionGeometry = paint.SelectionGeometry;
            presentedGeometryStamp = paint.GeometryStamp;
            paintedRevision = paint.Revision;
            paintedRequest = paint.Request;
        }
        else
        {
            _ = paint.Endpoint.Exception; // The submission still exposes the original delivery failure.
            revision++;
        }
    }

    /// <summary>Only a renderer borrowing this scene's exact Session can submit it.</summary>
    public FrameSubmission Render(Renderer renderer, Color? background = null, bool force = false)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        if (!ReferenceEquals(Session, renderer.Session)) throw new InvalidOperationException("Renderer and scene must share the same Session.");
        return Render(background, force);
    }

    /// <summary>Return the top presented native hit, or null outside the viewport or if its managed
    /// target is no longer eligible. Does not solve, paint, or search behind a stale hit.</summary>
    public Renderable? HitTest(CellPoint point) => GetPointerHit(point).Target;

    internal unsafe (Renderable? Target, Renderable? Part) GetPointerHit(CellPoint point) => Session.WithScene((owner, session, _) =>
    {
        uint number = 0;
        owner.Check(Native.ot_scene_hit_test(owner.Pointer, &session, point.X, point.Y, &number), "ot_scene_hit_test", session);
        if (nodes.TryGetValue(number, out Renderable? node) && node.IsPointerEligible &&
            node.PointerIdentity is { IsPointerEligible: true } target) return (target, node);
        return ((Renderable?)null, (Renderable?)null);
    }, NativeOperation.Read);

    /// <summary>Read a Context-local hyperlink ID from the native encoder's current cells, or zero
    /// for a miss. An accepted frame can replace these cells before it is presented. The ID does
    /// not retain its URL; use <see cref="GetLinkAt"/> to take an owned copy.</summary>
    public uint GetLinkIdAt(CellPoint point) => Session.WithScene((owner, session, _) => ReadLinkId(owner, session, point), NativeOperation.Read);

    /// <summary>Copy the hyperlink URL in the native encoder's current cell, or return null when
    /// it has no live link. Like <see cref="GetLinkIdAt"/>, this is not a presentation fence.</summary>
    public string? GetLinkAt(CellPoint point) => Session.WithScene((owner, session, _) =>
    {
        uint id = ReadLinkId(owner, session, point);
        // Resolve it in the same owner turn so no frame can retire/reuse the ID between calls.
        return id != 0 && ResourceContext.CopyLinkUrl(owner, id, allowRetired: true) is { Length: > 0 } url ? url : null;
    }, NativeOperation.Read);

    private static unsafe uint ReadLinkId(NativeOwnerState owner, ot_handle session, CellPoint point)
    {
        uint id = 0;
        owner.Check(Native.ot_session_get_link_id(owner.Pointer, &session, point.X, point.Y, &id), "ot_session_get_link_id", session);
        return id;
    }

    internal void SetCaptured(Renderable? renderable, MouseButton button = MouseButton.Left)
    {
        ResourceContext.Native.State.VerifyOperation(NativeOperation.Mutation);
        if (renderable is not null && !renderable.CanCapturePointer) return;
        if (ReferenceEquals(captured, renderable)) return;
        Renderable? previous = captured;
        captured = renderable;
        CapturedButton = renderable is null ? MouseButton.None : button;
        // A capture change during preparation is included by the next step. After DONE,
        // the already-painted hit list cannot change; keep a later frame dirty for repair.
        List<Exception> failures = [];
        TryCleanup(Invalidate, failures);
        TryCleanup(() => Selection.CaptureLost(previous), failures);
        if (previous is not null) TryCleanup(previous.NotifyPointerCaptureLost, failures);
        ThrowCleanup(failures);
    }

    internal void ReleaseHover(Renderable node) => HoverReleased?.Invoke(node);

    internal event Action<Renderable>? HoverReleased;

    public void Dispose() => Session.Dispose();
    internal void DisposeFromHost(object host, TimeSpan? timeout = null) => Session.DisposeFromHost(host, timeout);

    private void RetireFromSession()
    {
        ResourceContext.Native.State.VerifyOperation(NativeOperation.Release);
        List<Exception> failures = [];
        disposing = tearingDown = true;
        try
        {
            TryCleanup(Selection.Retire, failures);
            // Include detached nodes and any nodes detached by cleanup itself.
            foreach (Renderable node in nodes.Values.ToArray())
                TryCleanup(node.DisposeFromContext, failures);
            foreach (var registry in slotRegistries.Values.ToArray()) TryCleanup(registry.Close, failures);
            TryCleanup(() => ReleaseLive(live.ToArray()), failures);
        }
        finally { tearingDown = false; disposed = true; }
        ThrowCleanup(failures);
    }

    // The Session calls this only after its Context owner has exited. The native
    // ledger is already retired; clearing managed references cannot notify application code.
    private void DiscardAfterOwnerExit()
    {
        foreach (Renderable node in nodes.Values) node.DiscardAfterOwnerExit();
        nodes.Clear();
        foreach (var registry in slotRegistries.Values) registry.Discard();
        slotRegistries.Clear();
        reservedCompositeParts?.Clear();
        Selection.DiscardAfterOwnerExit();
        live.Clear();
        videos.Clear();
        PaceVideo = null;
        lifecycle.Clear();
        registrations.Clear();
        geometrySubscribers.Clear();
        eagerBounds.Clear();
        scrollLayout.Clear();
        focusQueue.Clear();
        focusAncestors.Clear();
        focused = captured = null;
        pendingPaint = null;
        Invalidated = null;
        WidgetFocusChanged = null;
        HoverReleased = null;
        HostStopping = default;
        disposed = true;
    }

    internal static void TryCleanup(Action action, List<Exception> failures)
    {
        try { action(); }
        catch (Exception error) { failures.Add(error); }
    }

    internal static void ThrowCleanup(List<Exception> failures)
    {
        if (failures.Count == 1) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count > 1) throw new AggregateException(failures);
    }
}

// Only this pre-commit application failure is recoverable. A draft cancellation or other
// cleanup failure aggregates with it and still goes through the fatal host error boundary.
internal sealed class PostProcessCallbackException(Exception cause) : Exception("A post-process callback failed.", cause);
