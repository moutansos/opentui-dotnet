using Bbt.OpenTui.Animation;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Renderables;

/// <summary>Absolute terminal-cell coordinates, distinct from Yoga points and text indices.</summary>
public readonly record struct CellRect(int X, int Y, int Width, int Height)
{
    /// <summary>True when the half-open cell range contains the point.</summary>
    public bool Contains(CellPoint point) =>
        point.X >= X && point.Y >= Y && point.X < (long)X + Width && point.Y < (long)Y + Height;
}

/// <summary>One terminal cell. Absolute frame coordinates and border-box-local coordinates are both this type;
/// the property that carries it says which space it is in.</summary>
public readonly record struct CellPoint(int X, int Y);

// Copy the prepared native paint box before projecting to public terminal cells. A native
// body can add a local cell offset before truncating the fractional screen coordinates.
internal readonly record struct ScenePaintBox(double X, double Y, float Width, float Height)
{
    internal ScenePaintBox(ot_scene_layout layout) : this(layout.screen_x, layout.screen_y, layout.width, layout.height) { }
    internal CellRect Cells => new(checked((int)X), checked((int)Y), checked((int)Width), checked((int)Height));
}

/// <summary>A Session-owned scene node. Dispose recursively; Remove only detaches.</summary>
public partial class Renderable : BaseRenderable
{
    private readonly List<Renderable> children = [];
    private Renderable? parent;
    private volatile bool disposed;
    private bool disposing;
    private bool visible = true;
    private bool attached, scrollDescendant;
    private readonly bool nativeScroll;
    private bool eligibilityArmed;
    private long eligibilityEpoch, attachmentRevision, visibilityRevision;
    private long focusableRevision;
    private bool focusable, focused, hasFocusedDescendant;
    private bool? selectable;
    private int zIndex;
    private float opacity = 1;
    private double translateX, translateY;
    private LayoutOptions layout = new();
    private EventHandler<AttachmentChangedEventArgs>? attachmentChanged;
    private EventHandler<GeometryChangedEventArgs>? geometryChanged;
    private ulong hookGeneration;
    private uint hookFlags;
    private EventHandler<KeyEventArgs>? keyDown, keyUp;
    private EventHandler<PasteEventArgs>? paste;
    private EventHandler<PointerEventArgs>? pointerDown, pointerUp, pointerMove, pointerDrag, pointerDragEnd, pointerDrop;
    private EventHandler<PointerEventArgs>? pointerOver, pointerOut, pointerScroll;
    private EventHandler<FocusChangedEventArgs>? gotFocus, lostFocus;
    private ScenePaintBox paintBox;

    private NativeRegistration? registration;
    private ot_handle rootHandle;
    internal uint NativeNumber { get; }
    public RenderContext Context { get; }

    public Renderable(RenderContext context, string? id = null) : this(context, id, OT_SCENE_BOX) { }

    /// <summary>Create a custom node whose body is supplied by <see cref="RenderSelf"/> when opted in.</summary>
    protected Renderable(RenderContext context, bool recordSelf, string? id = null)
        : this(context, id, OT_SCENE_CUSTOM, recordSelf ? OT_SCENE_HOOK_RENDER_SELF : 0) { }

    internal unsafe Renderable(RenderContext context, string? id, uint kind, uint initialHooks = 0,
        Action<Renderable, NativeRegistration>? initialize = null, Action<Renderable>? abortInitialization = null,
        LayoutOptions? initialLayout = null, bool initiallyFocusable = false, bool initiallyVisible = true, bool nativeScroll = false) : base(id)
    {
        ArgumentNullException.ThrowIfNull(context);
        Context = context;
        this.nativeScroll = nativeScroll;
        layout = initialLayout ?? layout;
        focusable = initiallyFocusable;
        visible = initiallyVisible;
        bool isRoot = kind == OT_SCENE_ROOT;
        NativeNumber = isRoot ? 1u : checked((uint)Num + 1);
        context.Session.WithScene((owner, session, root) =>
        {
            context.CheckMutable();
            void Publish(ot_handle node, NativeRegistration? fresh = null)
            {
                context.Session.SceneProperties.AddRange(SceneStyle.Encode(node, NativeNumber, layout, omitPadding: nativeScroll));
                try
                {
                    if (initiallyFocusable)
                        context.Session.SceneProperties.Add(ScenePropertyStream.Record.Paint(node, NativeNumber,
                            nameof(Focusable), OT_SCENE_PROPERTY_FOCUSABLE, 1u));
                    if (!initiallyVisible) context.Session.SceneProperties.Add(DisplayRecord(node, false));
                    if (initialHooks != 0) PublishHooks(owner, node, initialHooks);
                    // Built-in setup must finish before the scene can reach this object, including
                    // during disposal. The only rollback here is native registration + private state.
                    if (fresh is not null)
                    {
                        registration = fresh;
                        initialize?.Invoke(this, fresh);
                    }
                    context.Register(this);
                }
                catch (Exception primary)
                {
                    try { context.Session.SceneProperties.Discard(node); }
                    catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
                    throw;
                }
            }
            if (isRoot)
            {
                rootHandle = root;
                attached = true;
                Publish(root);
            }
            else
            {
                try
                {
                    registration = context.ResourceContext.Native.CreateResource(NativeResourceKind.SceneNode,
                        (pointer, output) =>
                        {
                            ot_handle ownSession = session;
                            return Native.ot_scene_create_node(pointer, &ownSession, kind, NativeNumber, output);
                        }, native => { Publish(native.GetHandle(owner), native); return native; }, owningSession: session, retirement: nativeLifetime);
                }
                catch (Exception primary)
                {
                    // CreateResource already attempted to retire the unpublished node. Independently
                    // release any resources acquired by built-in initialization, even on release failure.
                    try { abortInitialization?.Invoke(this); }
                    catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
                    throw;
                }
            }
            return 0;
        });
    }

    public override Renderable? Parent => IsDisposed ? null : Context.Read(() => parent);
    public override IReadOnlyList<Renderable> Children => IsDisposed ? [] : Context.Read<IReadOnlyList<Renderable>>(() => Array.AsReadOnly(children.ToArray()));
    // Runtime services must walk the actual tree, not a widget's logical application-child facade.
    internal Renderable? StructuralParent => parent;
    internal IReadOnlyList<Renderable> StructuralChildren => IsDisposed ? [] : Context.Read(() => Array.AsReadOnly(children.ToArray()));

    private Renderable? partOwner;
    private bool protectPartPlacementOnly;
    private bool ownerUpdatingPart;
    private bool wrapsOwnedPart;
    private Renderable? retiringCompositeParent;
    internal bool IsOwnedPart => partOwner is not null && !protectPartPlacementOnly;
    internal bool HasPartOwner => partOwner is not null;
    internal bool HasPlacementOnlyOwner => partOwner is not null && protectPartPlacementOnly;

    // Owned parts still participate in the native scene and selection. Only their composite
    // can change source, configuration or placement through the ordinary renderable setters.
    private protected void OwnPart(Renderable part)
    {
        Context.CheckReservedCompositeParts(part);
        part.partOwner = this;
        part.protectPartPlacementOnly = false;
    }

    private protected void ClaimDetachedCompositePart(Renderable part, bool placementOnly = false, Renderable? reservedDefault = null)
    {
        CheckMutable();
        CheckDetachedCompositePart(part, expectedOwner: null);
        Context.CheckReservedCompositeParts(part, reservedDefault);
        if (reservedDefault is not null)
        {
            if (!Context.IsReservedCompositePart(reservedDefault) || !part.ContainsStructuralNode(reservedDefault))
                throw new InvalidOperationException("The Markdown default left its wrapper during the render attempt.");
            if (!ReferenceEquals(part, reservedDefault)) OwnWrappedPart(reservedDefault, part);
        }

        // No application code runs between checking the returned subtree and claiming it.
        part.partOwner = this;
        part.protectPartPlacementOnly = placementOnly;
        if (reservedDefault is not null) Context.ReleaseCompositePart(reservedDefault);
    }

    private void CheckDetachedCompositePart(Renderable part, Renderable? expectedOwner, string source = "Markdown renderer")
    {
        if (!ReferenceEquals(part.Context, Context) || part.disposed || part.parent is not null || part.attached ||
            part.retiringCompositeParent is not null || !ReferenceEquals(part.partOwner, expectedOwner) || part.wrapsOwnedPart ||
            part.ContainsStructuralNode(this) || ReferenceEquals(part, Context.Root))
            throw new InvalidOperationException(expectedOwner is null
                ? $"A {source} must return a live, detached, unowned node in the same scene."
                : "Expected a detached root owned by this composite before native placement.");
        part.CheckMutable(allowOwnedPart: true);
    }

    private protected void DisposeUnpublishedCompositePart(Renderable part)
    {
        if (ReferenceEquals(part.partOwner, this) && part.parent is null && !part.attached && part.retiringCompositeParent is null)
            part.DisposeFromContext();
    }

    // Slot roots retain independent widget state. Only their placement is leased to the mount.
    private protected void ClaimSlotChild(Renderable child)
    {
        CheckDetachedCompositePart(child, expectedOwner: null, source: "slot contribution, fallback, or placeholder");
        Context.CheckReservedCompositeParts(child);
        child.partOwner = this;
        child.protectPartPlacementOnly = true;
    }

    private protected bool OwnsSlotChild(Renderable child) => ReferenceEquals(child.partOwner, this);

    private protected void DetachSlotChild(Renderable child, bool release)
    {
        if (!OwnsSlotChild(child)) return;
        if (ReferenceEquals(child.parent, this) && !Context.IsOwnerTeardown)
        {
            child.MoveNative(null, 0);
            if (release) child.partOwner = null;
            child.Unlink(AttachmentReason.Removed);
        }
        else if (release) child.partOwner = null;
    }

    private void OwnWrappedPart(Renderable part, Renderable wrapper)
    {
        // An inner composite can replace its own blocks without the public placement
        // guards. A default cannot be claimed through a path already owned by one.
        for (Renderable? node = part; node is not null && !ReferenceEquals(node, wrapper); node = node.parent)
        {
            if (node.HasPartOwner || node.wrapsOwnedPart)
                throw new InvalidOperationException("A default renderable cannot be wrapped through a part owned by another composite.");
        }

        part.partOwner = this;
        // A move or retirement anywhere along this path would take the owned
        // part with it. Other descendants and the wrappers' mutable state remain free.
        for (var node = part.parent; node is not null && !ReferenceEquals(node, wrapper); node = node.parent)
            node.wrapsOwnedPart = true;
    }

    private protected void UpdateOwnedPart(Renderable part, Action update)
    {
        Context.VerifyAccess();
        if (!ReferenceEquals(part.partOwner, this) || part.ownerUpdatingPart)
            throw new InvalidOperationException("Expected an owned renderable part.");
        part.ownerUpdatingPart = true;
        try { update(); }
        finally { part.ownerUpdatingPart = false; }
    }

    internal void CheckOwnedPartMutation(bool placement = false, Renderable? destination = null)
    {
        bool owned = placement ? HasPartOwner && !ReferenceEquals(partOwner, destination) : IsOwnedPart;
        if ((placement && wrapsOwnedPart) || (owned && !ownerUpdatingPart))
            throw new InvalidOperationException("Change this renderable through its owning composite.");
    }

    internal bool ContainsStructuralNode(Renderable node)
    {
        for (Renderable? ancestor = node; ancestor is not null; ancestor = ancestor.parent)
            if (ReferenceEquals(ancestor, this)) return true;
        return false;
    }

    private protected Renderable? StructuralChildAt(int index) => (uint)index < (uint)children.Count ? children[index] : null;
    public override bool IsDisposed => disposed || Context.IsDisposed;
    internal event Action? Retired;
    /// <summary>Whether the owning context has changes pending since its last successful paint.</summary>
    public override bool IsDirty => Context.IsDirty;
    /// <summary>Absolute native paint cells; this never runs layout. Unsubscribed scroll descendants
    /// read native paint geometry on demand instead of being observed once per frame.</summary>
    public CellRect Bounds => IsDisposed ? default : Context.Read(() => PaintBoxCore.Cells);
    internal LayoutRect ComputedLayout => GetLayout(LayoutObservation.Yoga).Local;

    internal ot_handle NodeHandle(NativeOwnerState owner)
    {
        Check();
        return registration is null ? rootHandle : registration.GetHandle(owner);
    }

    internal bool HasNativeNode => registration?.Record.Retired != true;

    public SceneLayout GetLayout(LayoutObservation observation = LayoutObservation.Public) => Context.Read<SceneLayout>(() =>
    {
        if (!Enum.IsDefined(observation)) throw new ArgumentOutOfRangeException(nameof(observation));
        ot_scene_layout value = ReadNativeLayout(observation, flush: true);
        return new(new(value.left, value.top, value.right, value.bottom, value.width, value.height), value.screen_x, value.screen_y);
    });

    internal unsafe ot_scene_layout ReadNativeLayout(LayoutObservation observation, bool flush)
    {
        NativeOwnerState owner = Context.ResourceContext.Native.State;
        ot_handle node = NodeHandle(owner);
        if (flush && !owner.InMeasurementCallback && !owner.InRecording) Context.Session.SceneProperties.Flush();
        ot_scene_layout value = ot_scene_layout.Init();
        owner.Check(Native.ot_scene_get_layout(owner.Pointer, &node, (uint)observation, &value), "ot_scene_get_layout", node);
        return value;
    }

    internal unsafe ot_scene_style_value ReadNativeStyle(uint group, uint kind, uint edge = OT_EDGE_NONE) => Context.Read(() =>
    {
        NativeOwnerState owner = Context.ResourceContext.Native.State;
        ot_handle node = NodeHandle(owner);
        if (!owner.InMeasurementCallback && !owner.InRecording) Context.Session.SceneProperties.Flush();
        ot_scene_style_value result = ot_scene_style_value.Init();
        owner.Check(Native.ot_scene_get_style(owner.Pointer, &node, group, kind, edge, &result), "ot_scene_get_style", node);
        return result;
    });

    internal ScenePaintBox ObservePaintBox() => attached ? new(ReadNativeLayout(LayoutObservation.Paint, flush: false)) : default;
    internal bool IsAttachedCore => attached;

    internal void AcceptPaintBox(ScenePaintBox value) => paintBox = value;
    internal ScenePaintBox PaintBoxCore => !scrollDescendant || geometryChanged is not null
        ? paintBox : Context.HasCompletedGeometry || Context.Session.PreparingScene ? ObservePaintBox() : default;
    internal CellRect BoundsCore => paintBox.Cells;
    internal bool UsesEagerBounds => !scrollDescendant || geometryChanged is not null;
    internal LinkedListNode<Renderable>? EagerBoundsEntry, ScrollLayoutEntry;
    internal ulong HookGeneration => hookGeneration;
    internal uint HookFlags => hookFlags;
    internal unsafe void SetHook(uint flag, bool enabled)
    {
        uint flags = enabled ? hookFlags | flag : hookFlags & ~flag;
        if (flags == hookFlags) return;
        NativeOwnerState owner = Context.ResourceContext.Native.State;
        uint previous = hookFlags;
        PublishHooks(owner, NodeHandle(owner), flags);
        Context.ChangeHookCounts(previous, hookFlags);
    }

    private unsafe void PublishHooks(NativeOwnerState owner, ot_handle node, uint flags)
    {
        ot_scene_hooks hooks = ot_scene_hooks.Init();
        hooks.flags = flags;
        hooks.generation = checked(hookGeneration + 1);
        hooks.initial_width = BoundsCore.Width;
        hooks.initial_height = BoundsCore.Height;
        owner.Check(Native.ot_scene_set_hooks(owner.Pointer, &node, &hooks), "ot_scene_set_hooks", node);
        hookFlags = flags;
        hookGeneration = hooks.generation;
    }

    /// <summary>Receives changed native paint bounds on the owner during preparation, or at DONE
    /// for changes without a native geometry request. DONE handlers affect later frames only.
    /// Topology or visibility changes stop delivery of the superseded observation.</summary>
    public event EventHandler<GeometryChangedEventArgs> GeometryChanged
    {
        add => Mutate(() => ChangeGeometryHandlers(geometryChanged + value));
        remove => Mutate(() => ChangeGeometryHandlers(geometryChanged - value));
    }

    private void ChangeGeometryHandlers(EventHandler<GeometryChangedEventArgs>? handlers)
    {
        if (scrollDescendant && geometryChanged is null && handlers is not null) AcceptPaintBox(PaintBoxCore);
        if ((geometryChanged is null) != (handlers is null)) Context.SetGeometrySubscription(this, handlers is not null);
        geometryChanged = handlers;
        Context.RefreshBoundsTracking(this);
    }

    internal void NotifyGeometry(CellRect previous, CellRect current, Func<bool> stopDelivery)
    {
        if (geometryChanged is not { } handlers || previous == current) return;
        GeometryChangedEventArgs args = new(this, previous, current);
        foreach (EventHandler<GeometryChangedEventArgs> handler in handlers.GetInvocationList())
        {
            if (stopDelivery() || IsDisposed || BoundsCore != current) return;
            if (geometryChanged?.GetInvocationList().Contains(handler) == true) handler(this, args);
        }
    }

    internal bool IsLiveEligible => IsEffectivelyVisible;

    /// <summary>Whether this node may become the context's focused target. Defaults to false.
    /// Clearing it while focused drops focus without a blur value commit.</summary>
    public bool Focusable
    {
        get => Read(() => focusable);
        set => Mutate(() =>
        {
            if (focusable == value) return;
            StagePaint(nameof(Focusable), OT_SCENE_PROPERTY_FOCUSABLE, value ? 1u : 0u);
            focusable = value;
            focusableRevision++;
            List<Exception> failures = [];
            if (!value && CaptureRequiresFocusable && ReferenceEquals(Context.CapturedCore, this))
                RenderContext.TryCleanup(() => Context.ReconcileIneligibleFocus(this, checkpoint =>
                {
                    Context.SetCaptured(null);
                    checkpoint?.Invoke(this);
                }), failures);
            else if (!value && focused)
                RenderContext.TryCleanup(() => Context.ReleaseFocus(this, FocusChangeReason.Unfocusable), failures);
            RenderContext.TryCleanup(Context.Invalidate, failures);
            RenderContext.ThrowCleanup(failures);
        });
    }

    /// <summary>Whether this node is the context's single focused target. Read-only; use <see cref="Focus"/> and <see cref="Blur"/>.</summary>
    public bool Focused => Read(() => focused);

    /// <summary>Whether a descendant, not this node itself, is the focused target.</summary>
    public bool HasFocusedDescendant => Read(() => hasFocusedDescendant);

    /// <summary>Focuses this node when it is focusable, attached and effectively visible. Already focused or ineligible calls do nothing.
    /// A request made during another focus notification is queued and revalidated.</summary>
    public void Focus() => Mutate(() => Context.RequestFocus(this));

    /// <summary>Clears focus when this node is the focused target. A live unfocused node does nothing.</summary>
    public void Blur() => Mutate(() =>
    {
        if (focused) Context.ReleaseFocus(this, FocusChangeReason.Explicit);
    });

    /// <summary>User key handlers for this node, delivered only while it is the original focused target.
    /// Subscription changes take effect on the next event. Tab is not handled here.</summary>
    public event EventHandler<KeyEventArgs> KeyDown
    {
        add => Mutate(() => keyDown += value);
        remove => Mutate(() => keyDown -= value);
    }

    /// <summary>User key-release handlers. There is no text-edit default for a release.</summary>
    public event EventHandler<KeyEventArgs> KeyUp
    {
        add => Mutate(() => keyUp += value);
        remove => Mutate(() => keyUp -= value);
    }

    /// <summary>User paste handlers for this node, delivered only while it is the original focused target.</summary>
    public event EventHandler<PasteEventArgs> Paste
    {
        add => Mutate(() => paste += value);
        remove => Mutate(() => paste -= value);
    }

    /// <summary>A button press whose hit target is this node, or an ancestor while the event bubbles.
    /// A drag captures the hit node, so later motion does not retarget until release.</summary>
    public event EventHandler<PointerEventArgs> PointerDown
    {
        add => Mutate(() => pointerDown += value);
        remove => Mutate(() => pointerDown -= value);
    }

    /// <summary>A button release. Under capture this follows <see cref="PointerDragEnd"/> on the capture owner.</summary>
    public event EventHandler<PointerEventArgs> PointerUp
    {
        add => Mutate(() => pointerUp += value);
        remove => Mutate(() => pointerUp -= value);
    }

    /// <summary>Motion with no button held, delivered to the node under the pointer.</summary>
    public event EventHandler<PointerEventArgs> PointerMove
    {
        add => Mutate(() => pointerMove += value);
        remove => Mutate(() => pointerMove -= value);
    }

    /// <summary>Motion while a button is held. Once captured, this stays on the capture owner even outside its bounds.</summary>
    public event EventHandler<PointerEventArgs> PointerDrag
    {
        add => Mutate(() => pointerDrag += value);
        remove => Mutate(() => pointerDrag -= value);
    }

    /// <summary>The release that ends a captured drag, delivered to the capture owner before <see cref="PointerUp"/>.</summary>
    public event EventHandler<PointerEventArgs> PointerDragEnd
    {
        add => Mutate(() => pointerDragEnd += value);
        remove => Mutate(() => pointerDragEnd -= value);
    }

    /// <summary>A captured release delivered to the node currently under the pointer, with <see cref="PointerEventArgs.Source"/>
    /// set to the capture owner. Not raised when the release misses every node.</summary>
    public event EventHandler<PointerEventArgs> PointerDrop
    {
        add => Mutate(() => pointerDrop += value);
        remove => Mutate(() => pointerDrop -= value);
    }

    /// <summary>The pointer entered this node. Also raised for the node under a captured pointer when it changes.</summary>
    public event EventHandler<PointerEventArgs> PointerOver
    {
        add => Mutate(() => pointerOver += value);
        remove => Mutate(() => pointerOver -= value);
    }

    /// <summary>The pointer left this node. Not raised for the capture owner while it remains captured.</summary>
    public event EventHandler<PointerEventArgs> PointerOut
    {
        add => Mutate(() => pointerOut += value);
        remove => Mutate(() => pointerOut -= value);
    }

    /// <summary>A wheel report. Hits the node under the pointer, or the focused node when the wheel misses the tree.</summary>
    public event EventHandler<PointerEventArgs> PointerScroll
    {
        add => Mutate(() => pointerScroll += value);
        remove => Mutate(() => pointerScroll -= value);
    }

    /// <summary>Raised after this node becomes the focused target. Observers see the updated focus state.</summary>
    public event EventHandler<FocusChangedEventArgs> GotFocus
    {
        add => Mutate(() => gotFocus += value);
        remove => Mutate(() => gotFocus -= value);
    }

    /// <summary>Raised after this node stops being the focused target, including hide, detach and disposal.</summary>
    public event EventHandler<FocusChangedEventArgs> LostFocus
    {
        add => Mutate(() => lostFocus += value);
        remove => Mutate(() => lostFocus -= value);
    }

    /// <summary>Runs for a key press or repeat after this node's public handlers, unless default was prevented.
    /// Not called for a key that focused this node during the same dispatch, and not called for releases.</summary>
    protected virtual void OnKeyDown(KeyEventArgs key) { }

    /// <summary>Runs for a key release after this node's public handlers, unless default was prevented.</summary>
    protected virtual void OnKeyUp(KeyEventArgs key) { }

    /// <summary>Runs for one paste after this node's public handlers, unless default was prevented.</summary>
    protected virtual void OnPaste(PasteEventArgs paste) { }

    /// <summary>Runs for a pointer event after this node's public handlers of that phase, unless default was prevented.
    /// A handler that stopped propagation still reaches this default; stopping it requires <see cref="InputEventArgs.PreventDefault"/>.</summary>
    protected virtual void OnPointer(PointerEventArgs pointer) { }

    /// <summary>Whether this node can participate in the context's text selection.</summary>
    public bool Selectable
    {
        get => Read(() => SelectableCore);
        set => Mutate(() =>
        {
            if (SelectableCore == value) return;
            selectable = value;
            SelectionEligibilityRevision++;
            Context.Selection.EligibilityChanged();
        });
    }

    private protected virtual bool SelectableByDefault => false;
    internal bool SelectableCore => selectable ?? SelectableByDefault;
    internal long SelectionEligibilityRevision { get; private set; }

    /// <summary>Accept or reject a gesture starting at a local cell. Pointer starts also require a presented native hit.</summary>
    public virtual bool ShouldStartSelection(CellPoint position) => true;

    /// <summary>Apply the local portion of a context selection. Null clears the portion previously sent to this node.</summary>
    public virtual void OnSelectionChanged(LocalSelection? selection) { }

    /// <summary>Whether this node currently contributes to selection.</summary>
    public virtual bool HasSelection => false;

    /// <summary>Returns this node's selected text, with logical newlines.</summary>
    public virtual string GetSelectedText() => "";

    internal virtual SelectionScroller? GetSelectionScroller() => null;

    /// <summary>Runs after shared capture leaves this node, even when release defaults were prevented.
    /// Clear gesture state here; this is cleanup, not a cancellable pointer event or a successful drag completion.</summary>
    protected virtual void OnPointerCaptureLost() { }

    internal virtual bool CaptureRequiresFocusable => false;

    internal void NotifyPointerCaptureLost()
    {
        if (!disposed) OnPointerCaptureLost();
    }

    /// <summary>Runs before <see cref="LostFocus"/> when an explicit blur, hide or detach clears focus.
    /// Disposal and making the node unfocusable do not commit. Input widgets override this to commit a changed value.
    /// Focus has already moved, so <see cref="Focused"/> is false.</summary>
    protected virtual void CommitFocusedValue(FocusChangeReason reason) { }

    internal bool IsFocusEligible => focusable && IsEffectivelyVisibleCore && !disposing;

    internal unsafe void MirrorFocus(bool value)
    {
        NativeOwnerState owner = Context.ResourceContext.Native.State;
        owner.VerifyOperation(NativeOperation.Mutation);
        // Ordinary and recorded destruction clear the exact native focus handle. Scene
        // teardown can also arrive after the Session has already retired all its nodes.
        if (!value && (Context.Session.IsDestroyed || registration?.Record.Retired == true)) return;
        ot_handle node = NodeHandle(owner);
        owner.Check(Native.ot_scene_set_focus(owner.Pointer, &node, value ? 1u : 0u), "ot_scene_set_focus", node);
    }

    internal void SetFocused(bool value) => focused = value;

    // Capture any application-defined value before native focus changes. The returned
    // action only publishes the captured built-in state after the gain is accepted.
    internal virtual Action? PrepareFocusGain() => null;

    // Built-in state only. Scene focus uses this before publishing any callbacks.
    internal virtual void ApplyAcceptedFocus(bool value) { }

    internal void SetFocusedDescendant(bool value)
    {
        if (hasFocusedDescendant == value || disposed) return;
        hasFocusedDescendant = value;
    }

    internal void NotifyFocus(FocusChangedEventArgs change, bool gained)
    {
        // LostFocus still runs while disposing, before the node is actually disposed.
        // GotFocus never does: a node torn down during this transition is skipped.
        if (disposed) return;
        Context.NotifyFocusSubscribers(this, gained ? gotFocus : lostFocus, change, gain: gained ? this : null);
    }

    internal EventHandler<FocusChangedEventArgs>? SnapshotLostFocus() => lostFocus;

    internal void CommitFocusValue(FocusChangeReason reason)
    {
        if (!disposed && !disposing) CommitFocusedValue(reason);
    }

    /// <summary>Captures this node's user handlers before global dispatch. Changes during this event wait for the next one.</summary>
    internal Delegate[]? CaptureInputHandlers(InputEventArgs input)
    {
        Delegate? handlers = input switch
        {
            KeyEventArgs key => key.Kind == KeyEventKind.Release ? keyUp : keyDown,
            PasteEventArgs => paste,
            PointerEventArgs pointer => PointerHandlers(pointer.Kind),
            _ => null
        };
        return handlers?.GetInvocationList();
    }

    /// <summary>Delivers one keyboard or paste event snapshotted for this node. Stops if this node
    /// is no longer the original focused target. PreventDefault skips only the default; StopPropagation skips later listeners.</summary>
    internal void DeliverInput(InputEventArgs input, Delegate[]? handlers, Func<bool> interrupted)
    {
        if (!IsCurrentTarget(input)) return;
        input.CurrentTarget = this;
        Func<bool>? pressCurrent = CaptureRequiresFocusable && input is PointerEventArgs { Kind: PointerEventKind.Down, Button: MouseButton.Left }
            ? CapturePressEligibility() : null;
        if (handlers is not null)
        {
            foreach (Delegate handler in handlers)
            {
                if (!IsCurrentTarget(input) || interrupted()) return;
                switch (handler)
                {
                    case EventHandler<KeyEventArgs> keyHandler when input is KeyEventArgs key:
                        keyHandler(this, key);
                        break;
                    case EventHandler<PasteEventArgs> pasteHandler when input is PasteEventArgs pasted:
                        pasteHandler(this, pasted);
                        break;
                    case EventHandler<PointerEventArgs> pointerHandler when input is PointerEventArgs pointer:
                        pointer.LocalPosition = Local(pointer.Position);
                        pointerHandler(this, pointer);
                        break;
                }
                if (input.PropagationStopped) break;
            }
        }
        if (!IsCurrentTarget(input) || input.DefaultPrevented || interrupted() || pressCurrent?.Invoke() == false) return;
        switch (input)
        {
            case KeyEventArgs { Kind: KeyEventKind.Release } key: OnKeyUp(key); break;
            case KeyEventArgs key: OnKeyDown(key); break;
            case PasteEventArgs pasted: OnPaste(pasted); break;
            case PointerEventArgs pointer:
                pointer.LocalPosition = Local(pointer.Position);
                OnPointer(pointer);
                break;
        }
    }

    private EventHandler<PointerEventArgs>? PointerHandlers(PointerEventKind kind) => kind switch
    {
        PointerEventKind.Down => pointerDown,
        PointerEventKind.Up => pointerUp,
        PointerEventKind.Move => pointerMove,
        PointerEventKind.Drag => pointerDrag,
        PointerEventKind.DragEnd => pointerDragEnd,
        PointerEventKind.Drop => pointerDrop,
        PointerEventKind.Over => pointerOver,
        PointerEventKind.Out => pointerOut,
        PointerEventKind.Scroll => pointerScroll,
        _ => null
    };

    internal CellPoint Local(CellPoint position)
    {
        CellRect bounds = PaintBoxCore.Cells;
        return new(position.X - bounds.X, position.Y - bounds.Y);
    }

    /// <summary>Walks this node and its ancestors, root last. A node removed during delivery is absent from the next step.</summary>
    internal IEnumerable<Renderable> AncestorChain()
    {
        for (Renderable? node = this; node is not null; node = node.parent)
            yield return node;
    }

    private bool IsCurrentTarget(InputEventArgs input) =>
        input is PointerEventArgs
            ? IsPointerEligible && input.Target is { IsPointerEligible: true } && ReferenceEquals(input.CurrentTarget, this)
            : !disposed && !disposing && focused && IsFocusEligible
                && ReferenceEquals(Context.Focused, this) && ReferenceEquals(input.Target, this);

    /// <summary>Attached to the context root and visible through every ancestor. Opacity and clipping do not affect it.</summary>
    public bool IsEffectivelyVisible => !IsDisposed && Context.Read(() => IsEffectivelyVisibleCore);

    internal bool IsEffectivelyVisibleCore => !disposed && attached && visible && (ReferenceEquals(this, Context.Root) || parent?.IsEffectivelyVisibleCore == true);
    internal bool IsPointerEligible => !disposing && !IsDisposed && IsEffectivelyVisibleCore;
    internal bool CanCapturePointer => IsPointerEligible && (!CaptureRequiresFocusable || IsFocusEligible);
    internal virtual Renderable? PointerIdentity => this;
    // Private composite placements can have native hits without independently entering selection.
    internal virtual bool SharesSelectionIdentity => false;
    internal virtual bool TryScrollKey(KeyEventArgs key) => false;
    internal virtual void NotifyNativeScroll(Func<bool> interrupted) =>
        throw new InvalidDataException("Native scroll request did not name a scroll box.");
    internal virtual void RearmNativeScrollLayout() =>
        throw new InvalidOperationException("Only a scroll box can schedule native after-layout callbacks.");
    internal virtual void ReconcileNativeScrollAnchor() { }
    internal virtual long PointerPartsRevision => 0;

    private protected Func<bool> CapturePressEligibility()
    {
        var path = CaptureVisibilityPath();
        long focus = focusableRevision, parts = PointerPartsRevision;
        return () => IsFocusEligible && focusableRevision == focus && PointerPartsRevision == parts && path.All(stamp => stamp.VisibilityIsCurrent);
    }

    internal Func<bool> CapturePointerVisibility()
    {
        var path = CaptureVisibilityPath();
        return () => IsPointerEligible && path.All(stamp => stamp.VisibilityIsCurrent);
    }

    /// <summary>Requests continuous frames while attached and effectively visible. The lease resumes on reattachment/showing.</summary>
    public IDisposable RequestLive() => Mutate(() => Context.RegisterLive(this, null));

    private double? animationFps;
    internal double? AnimationFpsCore => animationFps;
    internal ulong AnimationRateVersion { get; private set; }

    /// <summary>Requests ticks on the active host's shared clock after native preparation selects this node.
    /// Set to null to stop. Does not change the ordinary lifecycle pass.</summary>
    public double? AnimationFps
    {
        get => Read(() => animationFps);
        set => Mutate(() =>
        {
            if (animationFps == value) return;
            if (value is { } fps) AnimationTiming.IntervalMilliseconds(fps);
            Context.SetAnimationHook(this, value.HasValue);
            animationFps = value;
            AnimationRateVersion++;
            Context.RequestRender();
        });
    }

    /// <summary>Runs on the Context owner before native preparation when the node's ticker is due.</summary>
    protected virtual void OnAnimationTick(TimeSpan elapsed, long ticks, TimeSpan time) { }

    internal void RunAnimationTick(TimeSpan elapsed, long ticks, TimeSpan time) => OnAnimationTick(elapsed, ticks, time);

    /// <summary>Registers a hosted callback and live-frame demand. The hook-free one-frame API does not run hosted callbacks.</summary>
    public IDisposable AddFrameCallback(Action<TimeSpan> callback) => Mutate(() =>
    {
        ArgumentNullException.ThrowIfNull(callback);
        return Context.RegisterLive(this, callback);
    });

    public virtual LayoutOptions Layout
    {
        get => Read(() => layout);
        set => Mutate(() => ReplaceLayout(value));
    }

    private protected void ReplaceLayout(LayoutOptions value, ScenePropertyStream.Record[]? related = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        var records = SceneStyle.Encode(NodeHandle(Context.ResourceContext.Native.State), NativeNumber, value, omitPadding: nativeScroll);
        Context.Session.SceneProperties.AddRange(related is null ? records : [.. records, .. related]);
        if (layout != value) Context.MarkSelectionGeometryChanged();
        layout = value;
        Context.Invalidate();
    }

    public virtual bool Visible
    {
        get => Read(() => visible);
        set => Mutate(() =>
        {
            if (visible == value) return;
            Context.Session.SceneProperties.Add(DisplayRecord(NodeHandle(Context.ResourceContext.Native.State), value));
            visible = value;
            visibilityRevision++;
            Context.MarkPlacementChanged();
            // Local show/hide is meaningful only under this exact ancestry/visibility path.
            // Capture it before cleanup or notifications can make a reentrant change.
            var path = attached ? CaptureVisibilityPath() : null;
            bool StillCurrent() => path is not null && path.All(stamp => stamp.VisibilityIsCurrent);
            List<Exception> failures = [];
            RenderContext.TryCleanup(ApplyEligibility, failures);
            RenderContext.TryCleanup(Context.Invalidate, failures);
            if (StillCurrent()) RenderContext.TryCleanup(() => NotifyVisibility(StillCurrent), failures);
            RenderContext.ThrowCleanup(failures);
        });
    }

    internal ScenePropertyStream.Record DisplayRecord(ot_handle node, bool value) => ScenePropertyStream.Record.Style(node, NativeNumber,
        nameof(Visible), OT_STYLE_ENUM, OT_STYLE_ENUM_DISPLAY, OT_EDGE_NONE, OT_UNIT_UNDEFINED, value ? OT_DISPLAY_FLEX : OT_DISPLAY_NONE);

    private List<AttachmentStamp> CaptureVisibilityPath()
    {
        List<AttachmentStamp> path = [];
        for (Renderable? node = this; node is not null; node = node.parent) path.Add(node.Stamp());
        return path;
    }

    private void NotifyVisibility(Func<bool> stillCurrent)
    {
        bool effectivelyVisible = IsEffectivelyVisibleCore;
        var descendants = SnapshotChildren();
        List<Exception> failures = [];
        var change = new AttachmentChangedEventArgs(this, parent, parent,
            effectivelyVisible ? AttachmentReason.Shown : AttachmentReason.Hidden, effectivelyVisible);
        NotifyAttachmentHandlers(change, stillCurrent, failures);
        foreach (AttachmentStamp stamp in descendants)
        {
            if (!stillCurrent()) break;
            if (stamp.VisibilityIsCurrent)
                RenderContext.TryCleanup(() => stamp.Node.NotifyVisibility(() => stillCurrent() && stamp.VisibilityIsCurrent), failures);
        }
        RenderContext.ThrowCleanup(failures);
    }

    public int ZIndex { get => Read(() => zIndex); set => Mutate(() => SetPaint(ref zIndex, value, nameof(ZIndex), OT_SCENE_PROPERTY_Z_INDEX)); }

    public float Opacity
    {
        get => Read(() => opacity);
        set => Mutate(() =>
        {
            if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
            SetPaint(ref opacity, Math.Clamp(value, 0, 1), nameof(Opacity), OT_SCENE_PROPERTY_OPACITY);
        });
    }

    /// <summary>Native paint translation; does not change Yoga layout.</summary>
    public double TranslateX
    {
        get => Read(() => translateX);
        set => Mutate(() => SetTranslation(ref translateX, value, nameof(TranslateX), OT_SCENE_PROPERTY_TRANSLATE_X));
    }

    public double TranslateY
    {
        get => Read(() => translateY);
        set => Mutate(() => SetTranslation(ref translateY, value, nameof(TranslateY), OT_SCENE_PROPERTY_TRANSLATE_Y));
    }

    private void SetTranslation(ref double field, double value, string property, uint mask)
    {
        if (!double.IsFinite(value) || Math.Abs(value) > float.MaxValue) throw new ArgumentOutOfRangeException(nameof(value));
        if (field == value) return;
        SetPaint(ref field, value, property, mask);
        Context.MarkSelectionGeometryChanged();
    }

    /// <summary>Raised after an attach, detach, reparent or disposal changes whether this node reaches the context root.
    /// Handlers observe the tree after the mutation. A disposed node can still deliver its own notification.</summary>
    public event EventHandler<AttachmentChangedEventArgs> AttachmentChanged
    {
        add => Mutate(() => attachmentChanged += value);
        remove => Mutate(() => attachmentChanged -= value);
    }

    /// <summary>Participates in native preparation updates while selected by the native scene.
    /// Registration is released automatically on disposal and is a no-op while already registered.</summary>
    protected void RegisterLifecycle() => Mutate(() => Context.RegisterLifecycle(this));

    /// <summary>Leaves the pre-layout update phase. Safe during disposal and when not registered.</summary>
    protected void UnregisterLifecycle() => Context.MutateCleanup(() => Context.UnregisterLifecycle(this));

    /// <summary>Registers cleanup shared by focus, capture and live-update state. It runs once when this node
    /// stops being effectively visible and can be restored; disposal or <see cref="IDisposable.Dispose"/> releases it permanently.</summary>
    protected IDisposable RegisterCleanup(Action release) => Mutate(() => Context.RegisterCleanup(this, release));

    /// <summary>Runs registered cleanup because this node is no longer effectively visible. A later reattachment or showing may restore it.</summary>
    protected void SuspendRegistrations() => Context.MutateCleanup(() => Context.ReleaseRegistrations(this, permanent: false));

    /// <summary>Allows suspended cleanup to run again the next time this node becomes ineligible.</summary>
    protected void RestoreRegistrations() => Context.MutateCleanup(() => Context.RestoreRegistrations(this));

    /// <summary>Runs at most once per attempt on native UPDATE. Yoga may already have solved;
    /// layout-affecting mutations can require another preparation round.</summary>
    protected virtual void OnLifecyclePass() { }

    internal void RunLifecyclePass() => OnLifecyclePass();

    protected T Read<T>(Func<T> action) => Context.Read(() => { Check(); return action(); });
    protected T Mutate<T>(Func<T> action) => Context.Mutate(() => { CheckMutable(); return action(); });
    protected void Mutate(Action action) => Context.Mutate(() => { CheckMutable(); action(); });

    protected void Check()
    {
        Context.VerifyAccess();
        ObjectDisposedException.ThrowIf(disposed, this);
    }

    protected void CheckMutable() => CheckMutable(allowOwnedPart: false);

    private void CheckMutable(bool allowOwnedPart)
    {
        Check();
        Context.CheckMutable();
        if (!allowOwnedPart) CheckOwnedPartMutation();
        if (IsDisposingBranch)
            throw new InvalidOperationException("Cannot mutate a node being disposed.");
    }

    protected void Set<T>(ref T field, T value)
    {
        CheckMutable();
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Context.Invalidate();
    }

    private protected void StagePaint<T>(string property, uint mask, T value) where T : unmanaged =>
        Context.Session.SceneProperties.Add(ScenePropertyStream.Record.Paint(NodeHandle(Context.ResourceContext.Native.State), NativeNumber, property, mask, value));

    private protected void SetPaint<T>(ref T field, T value, string property, uint mask) where T : unmanaged
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        StagePaint(property, mask, value);
        field = value;
        Context.Invalidate();
    }

    public override void RequestRender() => Context.RequestRender(this);

    internal void CheckRenderRequest(bool recording)
    {
        if (recording) Check(); // Disposal/staging cannot begin in a RECORD callback.
        else CheckMutable(allowOwnedPart: true);
    }

    protected virtual bool CanHaveChildren => true;

    public override int Add(Renderable child, int? index = null) => Mutate(() =>
    {
        ArgumentNullException.ThrowIfNull(child);
        if (!CanHaveChildren) throw new InvalidOperationException("This renderable is a leaf.");
        if (Context.IsAssemblingCompositePart(this))
            throw new InvalidOperationException("Cannot change children while a Markdown default is being assembled.");
        return AddStructuralChild(child, index);
    });

    // Owned pieces of a composite participate in the real scene even when its public API is a leaf.
    private protected int AddStructuralChild(Renderable child, int? index = null) => AddStructuralChild(child, index, null);

    private protected void AddDetachedCompositeChild(Renderable parent, Renderable child)
    {
        if (!ReferenceEquals(parent.Context, Context) || parent.attached)
            throw new InvalidOperationException("Expected detached nodes for composite assembly.");
        parent.CheckMutable();
        CheckDetachedCompositePart(child, expectedOwner: this);
        parent.AddStructuralChild(child, null, this);
    }

    private int AddStructuralChild(Renderable child, int? index, Renderable? assemblyOwner)
    {
        if (nativeLifetime.Provider is not null) throw new InvalidOperationException("A measured renderable cannot have children.");
        if (!ReferenceEquals(child.Context, Context)) throw new InvalidOperationException("Reparenting requires the same render context and Session.");
        Renderable placementOwner = assemblyOwner ?? this;
        child.CheckMutable(allowOwnedPart: ReferenceEquals(child.partOwner, placementOwner));
        child.CheckOwnedPartMutation(placement: true, destination: placementOwner);
        if (ReferenceEquals(child, Context.Root)) throw new InvalidOperationException("The context root cannot be reparented.");
        if (child.ContainsStructuralNode(this)) throw new InvalidOperationException("A renderable tree cannot contain cycles.");
        if (assemblyOwner is not null) Context.CheckReservedCompositeParts(child);
        else if (Context.HasReservedCompositeParts)
        {
            bool detachedWrapper = !attached && !AncestorChain().Any(node =>
                node.HasPartOwner || node.wrapsOwnedPart || Context.IsReservedCompositePart(node));
            Context.CheckReservedCompositeParts(child, allowDetachedWrappers: detachedWrapper);
        }

        int target = index ?? children.Count;
        if (target < 0 || target > children.Count) throw new ArgumentOutOfRangeException(nameof(index));

        Renderable? anchor = target < children.Count ? children[target] : null;
        if (ReferenceEquals(child, anchor)) return target;

        bool childWasAttached = child.attached;
        Renderable? previousParent = child.parent;
        int previousIndex = previousParent?.ChildIndex(child) ?? -1;
        bool sameParent = ReferenceEquals(previousParent, this);
        int inserted = target - (sameParent && previousIndex < target ? 1 : 0);
        if (sameParent && previousIndex == inserted) return inserted;
        if (!sameParent) children.EnsureCapacity(children.Count + 1);
        child.MoveNative(this, inserted);
        previousParent?.children.RemoveAt(previousIndex);
        children.Insert(inserted, child);
        Context.MarkPlacementChanged();
        if (sameParent)
        {
            // A Yoga reorder changes child order, not attachment, ancestor path or eligibility.
            Context.Invalidate();
            return inserted;
        }
        child.parent = this;
        child.SetScrollAncestry(scrollDescendant || nativeScroll);
        // Internal detached assembly has no membership change in the input scene.
        // Reconcile eligibility and publish notifications at the composite commit.
        if (assemblyOwner is not null) return inserted;
        child.SetAttached(attached);
        long revision = ++child.attachmentRevision;
        Context.ReconcileFocusedAncestors();
        List<Exception> failures = [];
        ReconcilePreviousScrollAnchors(previousParent, failures);
        RenderContext.TryCleanup(child.ApplyEligibility, failures);
        RenderContext.TryCleanup(Context.Invalidate, failures);
        if (child.IsCurrentAttachment(revision) && (childWasAttached || attached))
            RenderContext.TryCleanup(() => child.NotifyAttachment(previousParent, this, childWasAttached
                ? attached ? AttachmentReason.Reparented : AttachmentReason.ReparentedAway
                : AttachmentReason.Inserted, child.IsEffectivelyVisibleCore), failures);
        RenderContext.ThrowCleanup(failures);

        return inserted;
    }

    // A composite's new roots are detached. Its retained roots are already in the desired
    // relative order. Only publish placement after all checked moves have succeeded.
    private protected Action<List<Exception>> ReplaceCompositeChildren(Renderable[] next, int[] previousIndices)
    {
        CheckMutable();
        var previous = children.ToArray();
        foreach (var child in previous)
            if (!ReferenceEquals(child.parent, this) || !ReferenceEquals(child.partOwner, this) || child.attached != attached)
                throw new InvalidOperationException("Expected the current children to belong to this composite before native placement.");
        var retained = new bool[previous.Length];
        List<(Renderable Node, int Before)> additions = [];
        int before = previous.Length;
        for (int i = next.Length - 1; i >= 0; i--)
        {
            if (previousIndices[i] < 0)
            {
                CheckDetachedCompositePart(next[i], expectedOwner: this);
                Context.CheckReservedCompositeParts(next[i]);
                additions.Add((next[i], before));
            }
            else
            {
                int index = previousIndices[i];
                if (index >= before || !ReferenceEquals(previous[index], next[i]))
                    throw new InvalidOperationException("Retained composite children must match the current native tree order.");
                retained[before = index] = true;
            }
        }
        additions.Reverse();
        var removals = Enumerable.Range(0, previous.Length).Where(i => !retained[i]).ToArray();
        if (additions.Count == 0 && removals.Length == 0) return static _ => { };

        children.EnsureCapacity(next.Length);
        var insertedRevisions = new long[additions.Count];
        int added = 0, removed = removals.Length;
        try
        {
            // Add before detaching so a rejected incoming move leaves every old root
            // in its original native placement. No callbacks run during staging.
            for (; added < additions.Count; added++)
                additions[added].Node.MoveNative(this, additions[added].Before + added);
            while (removed > 0)
            {
                previous[removals[removed - 1]].MoveNative(null, 0);
                removed--;
            }
        }
        catch (Exception primary)
        {
            List<Exception> failures = [primary];
            for (int i = added - 1; i >= 0; i--)
                RenderContext.TryCleanup(() => additions[i].Node.MoveNative(null, 0), failures);
            for (int i = removed; i < removals.Length; i++)
            {
                int oldIndex = removals[i];
                RenderContext.TryCleanup(() => previous[oldIndex].MoveNative(this, oldIndex), failures);
            }
            RenderContext.ThrowCleanup(failures);
            throw;
        }

        children.Clear();
        children.AddRange(next);
        foreach (int index in removals)
        {
            var child = previous[index];
            child.parent = null;
            // Keep the original attachment provenance for normal Disposed delivery.
            // The root is already ineligible, and its subtree cannot be moved out.
            child.retiringCompositeParent = this;
            child.attachmentRevision++;
            child.SetScrollAncestry(false);
        }
        for (int i = 0; i < additions.Count; i++)
        {
            var child = additions[i].Node;
            child.parent = this;
            child.SetScrollAncestry(scrollDescendant || nativeScroll);
            child.SetAttached(attached);
            insertedRevisions[i] = ++child.attachmentRevision;
        }
        Context.MarkPlacementChanged();

        return failures =>
        {
            Context.ReconcileFocusedAncestors();
            foreach (var (child, _) in additions) RenderContext.TryCleanup(child.RestoreSubtree, failures);
            RenderContext.TryCleanup(Context.Invalidate, failures);
            // Selection observes the final tree, even if a subscriber throws or changes
            // selection. Independent disposal and attachment notices still finish.
            if (Context.Focused?.AncestorChain().LastOrDefault() is { } focusedBranch &&
                ReferenceEquals(focusedBranch.retiringCompositeParent, this))
            {
                // Match ordinary detach: clear native focus before selection can notify,
                // then deliver focus loss after the retiring branch's eligibility cleanup.
                RenderContext.TryCleanup(() => Context.ReconcileIneligibleFocus(focusedBranch, settleFocus =>
                {
                    RenderContext.TryCleanup(Context.Selection.EligibilityChanged, failures);
                    focusedBranch.ApplyEligibilityCore(settleFocus);
                }), failures);
            }
            else RenderContext.TryCleanup(Context.Selection.EligibilityChanged, failures);
            foreach (int index in removals) RenderContext.TryCleanup(previous[index].DisposeFromContext, failures);
            for (int i = 0; i < additions.Count; i++)
            {
                var child = additions[i].Node;
                if (child.attached && child.IsCurrentAttachment(insertedRevisions[i]))
                    RenderContext.TryCleanup(() => child.NotifyAttachment(null, this, AttachmentReason.Inserted, child.IsEffectivelyVisibleCore), failures);
            }
        };
    }

    public override int InsertBefore(Renderable child, Renderable? anchor = null) => Mutate(() =>
    {
        if (anchor is null) return Add(child);

        int index = ChildIndex(anchor);
        if (index < 0) throw new ArgumentException("Anchor must be a direct child.", nameof(anchor));

        return Add(child, index);
    });

    public override bool Remove(Renderable child) => Mutate(() =>
    {
        ArgumentNullException.ThrowIfNull(child);
        if (Context.IsAssemblingCompositePart(this))
            throw new InvalidOperationException("Cannot change children while a Markdown default is being assembled.");

        int index = ChildIndex(child);
        if (index < 0) return false;

        child.CheckMutable();
        child.CheckOwnedPartMutation(placement: true);
        child.MoveNative(null, 0);
        child.Unlink(AttachmentReason.Removed);

        return true;
    });

    private unsafe void MoveNative(Renderable? destination, int index)
    {
        NativeOwnerState owner = Context.ResourceContext.Native.State;
        ot_handle node = NodeHandle(owner), parentHandle = destination?.NodeHandle(owner) ?? default;
        if (scrollDescendant && destination is not ({ scrollDescendant: true } or { nativeScroll: true }))
            PreserveLazyBounds();
        owner.Check(Native.ot_scene_move_node(owner.Pointer, &node, destination is null ? null : &parentHandle, checked((uint)index)),
            "ot_scene_move_node", node);
    }

    private void PreserveLazyBounds()
    {
        // Once this subtree leaves scroll ancestry, Bounds reads the eager cache. Snapshot
        // the old native observation while the old placement still exists; DONE will replace it.
        if (!UsesEagerBounds) AcceptPaintBox(PaintBoxCore);
        if (!nativeScroll)
            foreach (Renderable child in children) child.PreserveLazyBounds();
    }

    private void Unlink(AttachmentReason reason)
    {
        bool wasAttached = attached;
        if (parent is { } current) current.children.RemoveAt(current.ChildIndex(this));
        Renderable? previous = parent ?? retiringCompositeParent;
        parent = retiringCompositeParent = null;
        SetScrollAncestry(false);
        SetAttached(false);
        Context.MarkPlacementChanged();
        long revision = ++attachmentRevision;
        List<Exception> failures = [];
        Context.ReconcileFocusedAncestors();
        if (reason != AttachmentReason.Disposed) ReconcilePreviousScrollAnchors(previous, failures);
        RenderContext.TryCleanup(ApplyEligibility, failures);
        RenderContext.TryCleanup(Context.Invalidate, failures);
        if (wasAttached && IsCurrentAttachment(revision))
            RenderContext.TryCleanup(() => NotifyAttachment(previous, null, reason, effectivelyVisible: false), failures);
        RenderContext.ThrowCleanup(failures);
    }

    private static void ReconcilePreviousScrollAnchors(Renderable? previous, List<Exception> failures)
    {
        // Check only scroll ancestors losing potentially anchored descendants. Membership is
        // already accepted, and no attachment/focus subscriber can reattach the target yet.
        for (Renderable? node = previous; node is { scrollDescendant: true } or { nativeScroll: true }; node = node.parent)
            if (node.nativeScroll) RenderContext.TryCleanup(node.ReconcileNativeScrollAnchor, failures);
    }

    private void SetAttached(bool value)
    {
        if (attached == value) return;
        attached = value;
        attachmentRevision++;
        foreach (Renderable child in children) child.SetAttached(value);
    }

    private void SetScrollAncestry(bool value)
    {
        if (scrollDescendant == value) return;
        scrollDescendant = value;
        Context.RefreshBoundsTracking(this);
        if (!nativeScroll)
            foreach (Renderable child in children) child.SetScrollAncestry(value);
    }

    private void ApplyEligibility() => Context.ReconcileIneligibleFocus(this, settleFocus =>
    {
        List<Exception> failures = [];
        if (!SharesSelectionIdentity) RenderContext.TryCleanup(Context.Selection.EligibilityChanged, failures);
        // A held control leaves capture at the accepted hide/detach. An ancestor's cleanup
        // may immediately reveal or reattach it before the eligibility walk reaches it.
        if (Context.CapturedCore is { CaptureRequiresFocusable: true, IsPointerEligible: false } held && held.AncestorChain().Contains(this))
            RenderContext.TryCleanup(() => Context.SetCaptured(null), failures);
        RenderContext.TryCleanup(() => ApplyEligibilityCore(settleFocus), failures);
        RenderContext.ThrowCleanup(failures);
    });

    private void ApplyEligibilityCore(Action<Renderable>? settleFocus)
    {
        // Handlers above may have shown or reparented this node. Reconcile cleanup with
        // the tree as it is now, relative to the last reconciliation.
        bool visibleNow = IsEffectivelyVisibleCore;
        if (visibleNow) RestoreSubtree();
        else
        {
            List<Exception> failures = [];
            bool armed = eligibilityArmed;
            eligibilityArmed = false;
            long epoch = armed ? ++eligibilityEpoch : eligibilityEpoch;
            bool StillIneligible() => !disposed && eligibilityEpoch == epoch && !IsEffectivelyVisibleCore;
            if (armed) RenderContext.TryCleanup(() => Context.ReleaseRegistrations(this, permanent: false, StillIneligible), failures);
            if (StillIneligible() && ReferenceEquals(Context.CapturedCore, this)) RenderContext.TryCleanup(() => Context.SetCaptured(null), failures);
            if (armed && StillIneligible()) RenderContext.TryCleanup(() => Context.ReleaseHover(this), failures);
            settleFocus?.Invoke(this);
            foreach (Renderable child in children.ToArray())
            {
                if (!StillIneligible()) break;
                if (!child.disposed && ReferenceEquals(child.parent, this))
                    RenderContext.TryCleanup(() => child.ApplyEligibilityCore(settleFocus), failures);
            }
            RenderContext.ThrowCleanup(failures);
        }
    }

    internal FocusChangeReason DetachReason()
    {
        if (disposing || disposed || retiringCompositeParent is not null || HasDisposingAncestor()) return FocusChangeReason.Disposed;
        if (!attached) return FocusChangeReason.Detached;
        if (!focusable) return FocusChangeReason.Unfocusable;
        return FocusChangeReason.Hidden;
    }

    private bool HasDisposingAncestor()
    {
        for (Renderable? node = parent; node is not null; node = node.parent)
            if (node.disposing || node.disposed || node.retiringCompositeParent is not null) return true;
        return false;
    }

    private protected bool IsDisposingBranch => disposing || retiringCompositeParent is not null || HasDisposingAncestor();

    private void RestoreSubtree()
    {
        if (!IsEffectivelyVisibleCore || eligibilityArmed) return;
        eligibilityArmed = true;
        eligibilityEpoch++;
        RestoreRegistrations();
        foreach (Renderable child in children.ToArray())
            if (!child.disposed) child.RestoreSubtree();
    }

    private bool IsCurrentAttachment(long revision) => !disposed && attachmentRevision == revision;
    private readonly record struct AttachmentStamp(Renderable Node, long Attachment, long Visibility)
    {
        internal bool AttachmentIsCurrent => Node.IsCurrentAttachment(Attachment);
        internal bool VisibilityIsCurrent => AttachmentIsCurrent && Node.visibilityRevision == Visibility;
    }
    private AttachmentStamp Stamp() => new(this, attachmentRevision, visibilityRevision);
    private AttachmentStamp[] SnapshotChildren() => children.Select(child => child.Stamp()).ToArray();

    private void NotifyAttachment(Renderable? previousParent, Renderable? parent, AttachmentReason reason, bool effectivelyVisible,
        Func<bool>? ancestorCurrent = null)
    {
        long revision = attachmentRevision;
        bool StillCurrent() => IsCurrentAttachment(revision) && (ancestorCurrent?.Invoke() ?? true);
        var descendants = SnapshotChildren();
        List<Exception> failures = [];
        AttachmentChangedEventArgs change = new(this, previousParent, parent, reason, effectivelyVisible);
        // A nested show/hide can invalidate this payload's visibility without consuming the
        // structural transition owed to descendants, which get their own current payloads.
        NotifyAttachmentHandlers(change, () => StillCurrent() && IsEffectivelyVisibleCore == effectivelyVisible, failures);
        AttachmentReason inherited = reason is AttachmentReason.Inserted or AttachmentReason.Reparented or AttachmentReason.AncestorAttached
            ? AttachmentReason.AncestorAttached : AttachmentReason.AncestorDetached;
        foreach (AttachmentStamp stamp in descendants)
        {
            if (!StillCurrent()) break;
            if (stamp.AttachmentIsCurrent)
            {
                Renderable child = stamp.Node;
                RenderContext.TryCleanup(() => child.NotifyAttachment(this, this, inherited, child.IsEffectivelyVisibleCore, StillCurrent), failures);
            }
        }
        RenderContext.ThrowCleanup(failures);
    }

    private void NotifyAttachmentHandlers(AttachmentChangedEventArgs change, Func<bool> stillCurrent, List<Exception> failures)
    {
        if (attachmentChanged is not { } handlers) return;
        foreach (EventHandler<AttachmentChangedEventArgs> handler in handlers.GetInvocationList())
        {
            if (!stillCurrent() || (Context.IsDisposed && !(disposing && Context.IsOwnerTeardown))) break;
            RenderContext.TryCleanup(() => handler(this, change), failures);
        }
    }

    private int ChildIndex(Renderable child) => children.FindIndex(candidate => ReferenceEquals(candidate, child));

    public override Renderable? GetRenderable(string id) => Read(() =>
    {
        ArgumentNullException.ThrowIfNull(id);

        return children.Find(child => child.Id == id);
    });

    public override Renderable? FindDescendantById(string id) => Read(() => FindDescendant(id));

    private Renderable? FindDescendant(string id)
    {
        ArgumentNullException.ThrowIfNull(id);

        foreach (Renderable child in children)
        {
            if (!ReferenceEquals(child.PointerIdentity, child)) continue; // Private parts are not application lookups.
            if (child.Id == id) return child;
            if (child.FindDescendant(id) is { } found) return found;
        }

        return null;
    }

    private protected virtual void BeforeDisposeChildren() { }
    internal virtual bool CanRetireFromRecording => true;
    protected virtual void DisposeResources() { }

    public override void Dispose()
    {
        if (IsDisposed) return;
        if (ReferenceEquals(this, Context.Root)) { Context.Dispose(); return; }
        Context.Mutate(() =>
        {
            CheckOwnedPartMutation(placement: true);
            Context.CheckReservedCompositeParts(this);
            DisposeFromContext();
        });
    }

    internal void DisposeFromContext()
    {
        if (disposed || disposing) return;
        disposing = true;
        List<Exception> failures = [];
        try
        {
            BeforeDisposeChildren();
            // Destruction of one native node alone would orphan its children.
            foreach (Renderable child in children.ToArray()) RenderContext.TryCleanup(child.DisposeFromContext, failures);
            if (children.Count != 0) { RenderContext.ThrowCleanup(failures); return; }
            ot_handle handle = registration?.Record.Handle ?? rootHandle;
            try
            {
                // Session retirement already retired this registration. Dispose then suppresses
                // the release token finalizer without calling native on a stale handle.
                if (registration is not null) registration.Dispose();
                // Root stays Session-owned and is destroyed by the Session close path.
            }
            catch (Exception error) { failures.Add(error); RenderContext.ThrowCleanup(failures); throw; }
            Context.Session.SceneProperties.Discard(handle);
            RenderContext.TryCleanup(() => Unlink(AttachmentReason.Disposed), failures);
            Context.PreserveFocusLossOnDisposal(this);
            RenderContext.TryCleanup(() => Context.ReleaseRegistrations(this, permanent: true), failures);
            RenderContext.TryCleanup(DisposeResources, failures);
            if (this is BufferedRenderable buffered) RenderContext.TryCleanup(buffered.ReleaseSurface, failures);
            disposed = true;
            paintBox = default;
            RenderContext.TryCleanup(() => Context.Unregister(this), failures);
        }
        finally { disposing = false; }
        if (Retired is { } retired)
            foreach (Action listener in retired.GetInvocationList()) RenderContext.TryCleanup(listener, failures);
        ClearHandlers();
        RenderContext.ThrowCleanup(failures);
    }

    internal void DiscardAfterOwnerExit()
    {
        parent = retiringCompositeParent = null;
        children.Clear();
        ClearHandlers();
    }

    private void ClearHandlers()
    {
        partOwner = null;
        Retired = null;
        attachmentChanged = null;
        geometryChanged = null;
        beforeRender = afterRender = null;
        keyDown = keyUp = null;
        paste = null;
        pointerDown = pointerUp = pointerMove = pointerDrag = pointerDragEnd = pointerDrop = null;
        pointerOver = pointerOut = pointerScroll = null;
        gotFocus = lostFocus = null;
    }
}
