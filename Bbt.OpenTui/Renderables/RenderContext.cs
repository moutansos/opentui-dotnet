using Bbt.OpenTui.Input;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Renderables;

/// <summary>Owns one native Session scene and the identities of all of its nodes, including detached nodes.</summary>
public sealed class RenderContext : IDisposable
{
    private readonly Dictionary<uint, Renderable> nodes = [];
    private readonly List<Renderable> lifecycle = [];
    private readonly List<Registration> registrations = [];
    private volatile bool disposed;
    private bool disposing;
    private long revision = 1;
    private long paintedRevision;
    private readonly List<LiveRegistration> live = [];
    private readonly Queue<FocusRequest> focusQueue = [];
    private Renderable? focused;
    private Renderable? captured;
    private int focusDepth;

    internal event Action? Invalidated;
    internal event EventHandler<FocusChangedEventArgs>? WidgetFocusChanged;
    internal bool HasLiveUpdates => live.Any(registration => registration.IsActive);

    /// <summary>Registers demand for continuous hosted frames. The hook-free one-frame API does not drive pacing.</summary>
    public IDisposable RequestLive() => Mutate(() => RegisterLive(null, null));

    internal IDisposable RegisterLive(Renderable? owner, Action<TimeSpan>? callback, object? lifetime = null)
    {
        CheckMutable();
        LiveRegistration registration = new(this, owner, callback, lifetime ?? owner);
        live.Add(registration);
        Invalidated?.Invoke();
        return registration;
    }

    internal void InvokeFrameCallbacks(TimeSpan elapsed, Func<bool> interrupted)
    {
        foreach (LiveRegistration registration in live.ToArray())
        {
            if (interrupted()) break;
            if (registration.IsActive) registration.Callback?.Invoke(elapsed);
        }
    }

    internal void ReleaseLive(object lifetime)
    {
        foreach (LiveRegistration registration in live.Where(item => ReferenceEquals(item.Lifetime, lifetime)).ToArray()) registration.Dispose();
    }

    private sealed class Registration(RenderContext context, Renderable owner, Action release) : IDisposable
    {
        private bool released, suspended;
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

        internal void Restore() => suspended = false;

        public void Dispose() => context.Mutate(() => Release(permanent: true));
    }

    private sealed class LiveRegistration(RenderContext context, Renderable? owner, Action<TimeSpan>? callback, object? lifetime) : IDisposable
    {
        private bool released;
        internal Action<TimeSpan>? Callback { get; } = callback;
        internal Renderable? Owner { get; } = owner;
        internal object? Lifetime { get; } = lifetime;
        internal bool IsActive => !released && (Owner is null || Owner.IsLiveEligible);

        public void Dispose() => context.Mutate(() =>
        {
            if (released) return;
            released = true;
            context.live.Remove(this);
            context.Invalidated?.Invoke();
        });
    }

    public NativeSession Session { get; }
    public ResourceContext ResourceContext => Session.ResourceContext;
    public Renderable Root { get; }
    /// <summary>The single focused renderable, or null. The hosting <c>CliRenderer</c> exposes the same reference.</summary>
    public Renderable? Focused => Read(() => focused);
    /// <summary>The node that owns the current drag, or null. Motion stays addressed to it until release,
    /// and its hit region is omitted so the pointer can still identify what is underneath.</summary>
    public Renderable? Captured => Read(() => captured);
    internal Renderable? CapturedCore => captured;
    internal MouseButton CapturedButton { get; private set; } = MouseButton.None;
    public bool IsDirty => Read(() => revision != paintedRevision);
    internal bool IsDisposed => disposed || Session.IsDestroyed;

    internal void VerifyAccess()
    {
        ResourceContext.Native.State.VerifyOwner();
    }

    public RenderContext() : this(1, 1) { }
    public RenderContext(int width, int height) : this(new NativeSession(width, height)) { }
    /// <summary>Own a separate Session, sharing the specified Context and its owner thread.</summary>
    public RenderContext(ResourceContext owner, int width, int height) : this(new NativeSession(owner, width, height)) { }
    private RenderContext(NativeSession session)
    {
        Session = session;
        try
        {
            Root = new(this, "root", OT_SCENE_ROOT);
            Session.SceneLayoutCompleted = ObserveCompletedLayout;
        }
        catch (Exception primary)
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

    internal void CheckMutable()
    {
        ResourceContext.Native.State.VerifyOperation(NativeOperation.Mutation);
        ObjectDisposedException.ThrowIf(IsDisposed, this);
    }

    internal void RegisterLifecycle(Renderable renderable)
    {
        CheckMutable();
        if (!lifecycle.Contains(renderable)) lifecycle.Add(renderable);
    }

    internal void UnregisterLifecycle(Renderable renderable) => lifecycle.Remove(renderable);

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

    internal void ReleaseRegistrations(Renderable owner, bool permanent)
    {
        // Snapshot membership, not indexes: a cleanup may dispose a later registration.
        Registration[] owned = registrations.Where(registration => ReferenceEquals(registration.Owner, owner)).ToArray();
        List<Exception> failures = [];
        foreach (Registration registration in owned)
            if (registrations.Contains(registration)) TryCleanup(() => registration.Release(permanent), failures);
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
        var completed = nodes.Values.Select(node => (Node: node, Bounds: node.ObserveBounds())).ToArray();
        foreach (var entry in completed) entry.Node.AcceptBounds(entry.Bounds);
    }

    internal void RequestFocus(Renderable target)
    {
        CheckMutable();
        if (focusDepth > 0) focusQueue.Enqueue(FocusRequest.Gain(target));
        else RunTransition(FocusRequest.Gain(target));
    }

    internal void ReleaseFocus(Renderable target, FocusChangeReason reason, Renderable? previousParent)
    {
        VerifyAccess();
        if (!ReferenceEquals(focused, target) && !target.Focused) return;
        if (focusDepth > 0)
        {
            // The tree can notice the same loss twice (dispose, then the transition's own revalidation).
            // The first reason is the one that made the node ineligible. Keep the parent captured
            // before the unlink so ancestor flags can still be cleared.
            if (focusQueue.Any(request => request.Blur && ReferenceEquals(request.Target, target))) return;
            focusQueue.Enqueue(FocusRequest.Loss(target, reason, previousParent));
        }
        else RunTransition(FocusRequest.Loss(target, reason, previousParent));
    }

    private void RunTransition(FocusRequest request)
    {
        focusDepth++;
        try
        {
            if (request.Blur) Blur(request.Target, request.Reason, request.PreviousParent);
            else Focus(request.Target, request.Reason);
        }
        finally
        {
            focusDepth--;
            if (focusDepth == 0) DrainFocus();
        }
    }

    private void Blur(Renderable target, FocusChangeReason reason, Renderable? previousParent)
    {
        if (!ReferenceEquals(focused, target)) return;
        focused = null;
        target.SetFocused(false);
        RetargetDescendants(previousParent, null);
        RequestRender(); // Focus-dependent styling repaints even when no ancestor flag changed.
        if (CommitsValue(reason)) target.CommitFocusValue(reason);
        FocusChangedEventArgs change = new(target, null, reason);
        target.NotifyFocus(change, gained: false);
        WidgetFocusChanged?.Invoke(this, change);
    }

    private void Focus(Renderable target, FocusChangeReason reason)
    {
        if (ReferenceEquals(focused, target) || !target.IsFocusEligible || target.IsDisposed) return;
        Renderable? previous = focused;
        if (previous is not null) previous.SetFocused(false);
        target.SetFocused(true);
        focused = target;
        RetargetDescendants(previous?.Parent as Renderable, target.Parent as Renderable);
        if (previous is { IsDisposed: false }) previous.RequestRender();
        target.RequestRender();
        FocusChangedEventArgs gained = new(previous, target, reason);
        if (previous is not null)
        {
            if (CommitsValue(reason)) previous.CommitFocusValue(reason);
            previous.NotifyFocus(gained, gained: false);
        }
        // A notification may have disposed or hidden the node this transition just focused.
        // Its own queued clear owns the host event, so this transition does not announce a target
        // that is already gone.
        if (!ReferenceEquals(focused, target) || !target.IsFocusEligible || target.IsDisposed) return;
        target.NotifyFocus(gained, gained: true);
        if (ReferenceEquals(focused, target)) WidgetFocusChanged?.Invoke(this, gained);
    }

    private void DrainFocus()
    {
        while (focusQueue.TryDequeue(out FocusRequest request))
        {
            if (request.Target.IsDisposed && !request.Blur) continue;
            RunTransition(request);
        }
    }

    private static bool CommitsValue(FocusChangeReason reason) =>
        reason is FocusChangeReason.Explicit or FocusChangeReason.Hidden or FocusChangeReason.Detached;

    /// <summary>Moves ancestor flags after a focused subtree is inserted under a new parent.</summary>
    internal void MoveFocusedAncestors(Renderable? previousParent, Renderable? newParent) =>
        RetargetDescendants(previousParent, newParent);

    private static void RetargetDescendants(Renderable? previousParent, Renderable? currentParent)
    {
        HashSet<Renderable> shared = new(ReferenceEqualityComparer.Instance);
        for (Renderable? node = currentParent; node is not null; node = node.Parent as Renderable)
            shared.Add(node);
        for (Renderable? node = previousParent; node is not null; node = node.Parent as Renderable)
            if (!shared.Remove(node)) node.SetFocusedDescendant(false);
        foreach (Renderable node in shared)
            if (!node.IsDisposed) node.SetFocusedDescendant(true);
    }

    private readonly record struct FocusRequest(Renderable Target, FocusChangeReason Reason, Renderable? PreviousParent, bool Blur)
    {
        internal static FocusRequest Gain(Renderable target) => new(target, FocusChangeReason.Explicit, null, false);
        internal static FocusRequest Loss(Renderable target, FocusChangeReason reason, Renderable? previousParent) =>
            new(target, reason, previousParent, true);
    }

    internal void Register(Renderable renderable)
    {
        if (disposing) throw new InvalidOperationException("Cannot create nodes during scene disposal.");
        nodes.Add(renderable.NativeNumber, renderable);
        revision++;
    }

    internal void Unregister(Renderable renderable)
    {
        ReleaseLive(renderable);
        UnregisterLifecycle(renderable);
        nodes.Remove(renderable.NativeNumber);
        RequestRender();
    }

    public void RequestRender() => Mutate(() => { revision++; Invalidated?.Invoke(); });

    /// <summary>Solve the existing Session root without painting or presenting. No hook phases are driven.</summary>
    public void MeasureLayout() => Mutate(() => Session.MeasureScene());

    /// <summary>Explicitly retry a stream stopped by a non-record-local flush failure.</summary>
    public void RetryProperties() => Mutate(() => Session.SceneProperties.Retry());

    /// <summary>Lay out, paint and submit one hook-free frame. Await Presentation for delivered cells.</summary>
    public FrameSubmission Render(Color? background = null, bool force = false) => Mutate(() =>
    {
        long current = revision;
        FrameDraft frame = Session.BeginSceneFrame(background, useMouse: true, captured?.NativeNumber ?? 0);
        FrameSubmission submission;
        try { submission = frame.Commit(force); }
        catch (Exception primary)
        {
            try { frame.Dispose(); }
            catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
        frame.Dispose();
        if (submission.Status is FrameStatus.Rendered or FrameStatus.Pending) paintedRevision = current;
        return submission;
    });

    /// <summary>Only a renderer borrowing this scene's exact Session can submit it.</summary>
    public FrameSubmission Render(Renderer renderer, Color? background = null, bool force = false)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        if (!ReferenceEquals(Session, renderer.Session)) throw new InvalidOperationException("Renderer and scene must share the same Session.");
        return Render(background, force);
    }

    /// <summary>Map a presented native hit to a live managed identity. No managed hit rectangles are built.</summary>
    public unsafe Renderable? HitTest(CellPoint point) => Session.WithScene((owner, session, _) =>
    {
        uint number = 0;
        owner.Check(Native.ot_scene_hit_test(owner.Pointer, &session, point.X, point.Y, &number), "ot_scene_hit_test", session);
        return nodes.TryGetValue(number, out Renderable? target) && target.IsEffectivelyVisibleCore ? target : null;
    }, NativeOperation.Read);

    internal void SetCaptured(Renderable? renderable, MouseButton button = MouseButton.Left)
    {
        if (ReferenceEquals(captured, renderable)) return;
        Renderable? previous = captured;
        captured = renderable;
        CapturedButton = renderable is null ? MouseButton.None : button;
        previous?.NotifyPointerCaptureLost();
    }

    internal void ReleaseHover(Renderable node) => HoverReleased?.Invoke(node);

    internal event Action<Renderable>? HoverReleased;

    public void Dispose()
    {
        if (disposed) return;
        if (NativeOwnerState.Current is not null) throw new InvalidOperationException("Scene shutdown cannot join a native owner thread.");
        List<Exception> failures = [];
        if (!Session.IsDestroyed)
        {
            try { Mutate(() =>
            {
                disposing = true;
                // Attached tree, then detached roots. A failed cleanup must not strand independent nodes.
                foreach (Renderable node in nodes.Values.Where(node => node.Parent is null).ToArray())
                    TryCleanup(node.DisposeFromContext, failures);
                foreach (LiveRegistration registration in live.ToArray()) TryCleanup(registration.Dispose, failures);
            }); }
            catch (Exception error) { failures.Add(error); }
        }
        // The Session also bulk-destroys any native nodes not explicitly retired above.
        bool sessionClosed = false;
        TryCleanup(() => { Session.Dispose(); sessionClosed = true; }, failures);
        if (Session.IsDestroyed)
        {
            Session.SceneLayoutCompleted = null;
            nodes.Clear();
            live.Clear(); lifecycle.Clear(); registrations.Clear(); focusQueue.Clear();
            focused = captured = null;
        }
        // Session destruction and owned Context completion are different boundaries. If the
        // latter timed out, retain a retry path through NativeSession.Dispose.
        disposed = sessionClosed;
        ThrowCleanup(failures);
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
