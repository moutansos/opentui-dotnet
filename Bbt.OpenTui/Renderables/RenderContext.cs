using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Renderables;

/// <summary>Owns one Yoga tree and all renderables created in it, including detached nodes. Does not own renderers.</summary>
public sealed class RenderContext : IDisposable
{
    private readonly HashSet<Renderable> nodes = new(ReferenceEqualityComparer.Instance);
    private readonly List<Renderable> lifecycle = [];
    private readonly List<Registration> registrations = [];
    private bool disposed, painting, synchronizing;
    private int followUpPasses;
    private bool followUpConsumed;
    private long revision = 1;
    private long paintedRevision;
    private Func<bool>? checkAccess;
    private readonly List<LiveRegistration> live = [];
    private readonly Queue<FocusRequest> focusQueue = [];
    private Renderable? focused;
    private Renderable? captured;
    private int focusDepth;
    private Renderer? hitRenderer;
    private readonly HitGrid hits = new();
    internal HitGrid Hits => hits;

    internal event Action? Invalidated;
    internal event EventHandler<FocusChangedEventArgs>? WidgetFocusChanged;
    internal bool HasLiveUpdates => live.Any(registration => registration.IsActive);

    /// <summary>Requests continuous hosted frames until the returned lease is disposed. Release on the UI thread while hosted.</summary>
    public IDisposable RequestLive() => RegisterLive(null, null);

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

        public void Dispose() => Release(permanent: true);
    }

    private sealed class LiveRegistration(RenderContext context, Renderable? owner, Action<TimeSpan>? callback, object? lifetime) : IDisposable
    {
        private bool released;
        internal Action<TimeSpan>? Callback { get; } = callback;
        internal Renderable? Owner { get; } = owner;
        internal object? Lifetime { get; } = lifetime;
        internal bool IsActive => !released && (Owner is null || Owner.IsLiveEligible);

        public void Dispose()
        {
            if (released) return;
            context.VerifyAccess();
            released = true;
            context.live.Remove(this);
            context.Invalidated?.Invoke();
        }
    }

    internal LayoutTree LayoutTree { get; } = new();
    public Renderable Root { get; }
    public SelectionCoordinator Selection { get; }
    /// <summary>The single focused renderable, or null. The hosting <c>CliRenderer</c> exposes the same reference.</summary>
    public Renderable? Focused { get { VerifyAccess(); return focused; } }
    /// <summary>The node that owns the current drag, or null. Motion stays addressed to it until release,
    /// and its hit region is omitted so the pointer can still identify what is underneath.</summary>
    public Renderable? Captured { get { VerifyAccess(); return captured; } }
    internal Renderable? CapturedCore => captured;
    internal MouseButton CapturedButton { get; private set; } = MouseButton.None;
    public bool IsDirty { get { VerifyAccess(); return revision != paintedRevision; } }
    internal bool IsDisposed => disposed;

    internal void AcquireExecution(Func<bool> access)
    {
        lock (nodes)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (checkAccess is not null) throw new InvalidOperationException("The context already belongs to a running host.");
            checkAccess = access;
        }
    }

    internal void ReleaseExecution()
    {
        lock (nodes) checkAccess = null;
    }

    internal void VerifyAccess()
    {
        Func<bool>? access = Volatile.Read(ref checkAccess);
        if (access is not null && !access())
            throw new InvalidOperationException("Use CliRenderer.Post or InvokeAsync to access a running tree.");
    }

    public RenderContext()
    {
        Selection = new(this);
        try
        {
            Root = new(this, "root");
            Root.AttachRoot();
        }
        catch
        {
            LayoutTree.Dispose();
            throw;
        }
    }

    internal void CheckMutable()
    {
        VerifyAccess();
        ObjectDisposedException.ThrowIf(disposed, this);
        if (painting) throw new InvalidOperationException("Tree and style mutations are not allowed during a render pass.");
    }

    /// <summary>True while computed bounds are being synchronized. Geometry callbacks may request one bounded follow-up pass.</summary>
    internal bool IsSynchronizing => synchronizing;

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
        foreach (Registration registration in owned)
            if (registrations.Contains(registration)) registration.Release(permanent);
    }

    internal void RestoreRegistrations(Renderable owner)
    {
        foreach (Registration registration in registrations)
            if (ReferenceEquals(registration.Owner, owner)) registration.Restore();
    }

    internal void RunLifecyclePasses()
    {
        foreach (Renderable renderable in lifecycle.ToArray())
        {
            if (!lifecycle.Contains(renderable) || renderable.IsDisposed || !renderable.IsEffectivelyVisible) continue;
            renderable.RunLifecyclePass();
        }
        foreach (Renderable renderable in nodes.ToArray())
            if (!renderable.IsDisposed && renderable.IsEffectivelyVisible) renderable.PrepareLayout();
    }

    private void SynchronizeGeometry(int width, int height)
    {
        synchronizing = true;
        try
        {
            Root.SizeRoot(width, height);
            CalculateScrollLayout(width, height);
            Root.SynchronizeBounds(0, 0);
        }
        finally
        {
            synchronizing = false;
        }
    }

    private void CalculateScrollLayout(int width, int height)
    {
        // Start from the gutter-free layout so old gutters cannot sustain their own overflow after
        // content shrinks (including text that wraps only because of the old vertical gutter).
        // Each iteration adds at least one gutter, so this takes at most 1 + automatic-bar-count
        // native calculations even for nested containers. No second tree, measurement model or
        // public visibility/focus transitions are involved in these transient Yoga-only probes.
        (ScrollBoxRenderable Box, ScrollBarRenderable Bar)[] automatic = nodes.OfType<ScrollBoxRenderable>()
            .Where(box => !box.IsDisposed && box.IsEffectivelyVisible)
            .SelectMany(box => box.AutomaticScrollBars.Select(bar => (box, bar))).ToArray();
        HashSet<ScrollBarRenderable> shown = new(ReferenceEqualityComparer.Instance);
        try
        {
            foreach ((_, ScrollBarRenderable bar) in automatic) bar.SetLayoutVisibility(false);
            bool added;
            do
            {
                LayoutTree.Calculate(width, height);
                added = false;
                foreach ((ScrollBoxRenderable box, ScrollBarRenderable bar) in automatic)
                {
                    if (shown.Contains(bar) || !box.NeedsScrollBar(bar)) continue;
                    shown.Add(bar);
                    bar.SetLayoutVisibility(true);
                    added = true;
                }
            } while (added);

            foreach ((ScrollBoxRenderable box, ScrollBarRenderable bar) in automatic)
                if (!box.IsDisposed && !bar.IsDisposed) bar.ResolveAutoVisibility(shown.Contains(bar));
        }
        finally
        {
            // Restore native display even when a measurement fails, or visibility callbacks mutate
            // the tree while the final result is published. No probe state may leak to a later frame.
            foreach ((_, ScrollBarRenderable bar) in automatic)
                if (!bar.IsDisposed) bar.SetLayoutVisibility(bar.Visible);
        }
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
    internal void MoveFocusedAncestors(Renderable? previousParent, Renderable newParent) =>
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
        nodes.Add(renderable);
        RequestRender();
    }

    internal void Unregister(Renderable renderable)
    {
        ReleaseLive(renderable);
        UnregisterLifecycle(renderable);
        nodes.Remove(renderable);
        RequestRender();
    }

    public void RequestRender()
    {
        VerifyAccess();
        ObjectDisposedException.ThrowIf(disposed, this);
        revision++;
        // The first geometry-phase request schedules the one allowed follow-up. A request
        // during that follow-up is not consumed, so the frame stays dirty for a later pass.
        if (synchronizing && !followUpConsumed) followUpPasses++;
        Invalidated?.Invoke();
    }

    /// <summary>Calculates layout and paints synchronously. The caller owns clearing and committing the supplied buffer.</summary>
    public void Paint(OptimizedBuffer buffer)
    {
        CheckMutable();
        ArgumentNullException.ThrowIfNull(buffer);
        ObjectDisposedException.ThrowIf(Root.IsDisposed, Root);

        try
        {
            // Update, layout, geometry, then paint. A geometry callback may schedule one
            // follow-up of layout and geometry; a request during that follow-up stays dirty
            // for a later frame instead of looping.
            long settled = revision;
            RunLifecyclePasses();
            SynchronizeGeometry(buffer.Width, buffer.Height);
            if (followUpPasses > 0)
            {
                followUpPasses = 0;
                followUpConsumed = true;
                settled = revision; // The request that scheduled this follow-up is satisfied by it.
                RunLifecyclePasses();
                SynchronizeGeometry(buffer.Width, buffer.Height);
            }

            // A request made while the follow-up was synchronizing stays dirty for a later frame.
            long current = followUpConsumed ? settled : revision;
            Selection.AfterLayout();
            painting = true;
            hits.Begin();
            hitRenderer?.ClearHitClips();
            Root.Paint(buffer, hitRenderer);
            paintedRevision = current;
        }
        catch
        {
            followUpPasses = 0;
            // Disposal during the pass already invalidated the context. Requesting again would
            // replace that failure, and the snapshot above must not count as a completed paint.
            if (!disposed) RequestRender();
            throw;
        }
        finally
        {
            painting = false;
            followUpPasses = 0;
            followUpConsumed = false;
        }
    }

    /// <summary>Clears, lays out, paints and commits one frame, using the renderer's current dimensions.</summary>
    public FrameStatus Render(Renderer renderer, Color? background = null, bool force = false)
        => Render(renderer, background, force, static (backend, forced) => backend.RenderOnce(forced));

    // Inject only the commit outcome for backpressure tests; layout and painting still use production native wrappers.
    internal FrameStatus Render(Renderer renderer, Color? background, bool force, Func<Renderer, bool, FrameStatus> commit)
    {
        CheckMutable();
        ArgumentNullException.ThrowIfNull(renderer);

        BindHits(renderer);
        try
        {
            // The next buffer stays borrowed across the commit: releasing it first finalizes the frame
            // and drops the hit regions this paint just published.
            using OptimizedBuffer buffer = renderer.NextBuffer;
            buffer.Clear(background ?? Color.Transparent);
            Paint(buffer);

            FrameStatus status = commit(renderer, force);
            if (status == FrameStatus.Skipped) RequestRender();
            else hits.Publish();
            return status;
        }
        catch
        {
            RequestRender();
            throw;
        }
        finally { BindHits(null); }
    }

    /// <summary>Publishes this paint's hit regions to <paramref name="renderer"/>. Nested paints keep the outer binding,
    /// and a null binding paints without touching a hit grid. The host binds its backend for every scheduled frame.</summary>
    internal void BindHits(Renderer? renderer) => hitRenderer = renderer;

    internal void SetCaptured(Renderable? renderable, MouseButton button = MouseButton.Left)
    {
        if (ReferenceEquals(captured, renderable)) return;
        Renderable? previous = captured;
        captured = renderable;
        CapturedButton = renderable is null ? MouseButton.None : button;
        Selection.CaptureLost(previous);
        previous?.NotifyPointerCaptureLost();
    }

    internal void ReleaseHover(Renderable node) => HoverReleased?.Invoke(node);

    internal event Action<Renderable>? HoverReleased;

    public void Dispose()
    {
        if (disposed) return;

        CheckMutable();
        foreach (Renderable node in nodes.ToArray()) node.Dispose();
        foreach (LiveRegistration registration in live.ToArray()) registration.Dispose();
        LayoutTree.Dispose();
        disposed = true;
    }
}
