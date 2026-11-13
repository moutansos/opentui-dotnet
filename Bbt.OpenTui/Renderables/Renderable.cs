using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Renderables;

/// <summary>Absolute terminal-cell coordinates, distinct from Yoga points and text indices.</summary>
public readonly record struct CellRect(int X, int Y, int Width, int Height)
{
    /// <summary>True when the half-open cell range contains the point.</summary>
    public bool Contains(CellPoint point) =>
        point.X >= X && point.Y >= Y && point.X < X + Width && point.Y < Y + Height;
}

/// <summary>One terminal cell. Absolute frame coordinates and border-box-local coordinates are both this type;
/// the property that carries it says which space it is in.</summary>
public readonly record struct CellPoint(int X, int Y);

/// <summary>A persistent layout node. Dispose recursively; Remove only detaches. Use on one application thread.</summary>
public class Renderable : BaseRenderable
{
    private readonly List<Renderable> children = [];
    private readonly IReadOnlyList<Renderable> childrenView;
    private Renderable? parent;
    private bool disposed, disposing;
    private bool visible = true;
    private bool attached;
    private bool applyingVisibility;
    private bool eligibilityArmed;
    private bool focusable, focused, hasFocusedDescendant;
    private Renderable? focusParent;
    private bool moving;
    private int zIndex;
    private float opacity = 1;
    private LayoutOptions layout = new();
    private Action<Renderable, OptimizedBuffer>? beforeRender, afterRender;
    private EventHandler<AttachmentChangedEventArgs>? attachmentChanged;
    private EventHandler<GeometryChangedEventArgs>? geometryChanged;
    private EventHandler<KeyEventArgs>? keyDown, keyUp;
    private EventHandler<PasteEventArgs>? paste;
    private EventHandler<PointerEventArgs>? pointerDown, pointerUp, pointerMove, pointerDrag, pointerDragEnd, pointerDrop;
    private EventHandler<PointerEventArgs>? pointerOver, pointerOut, pointerScroll;
    private EventHandler<FocusChangedEventArgs>? gotFocus, lostFocus;
    private CellRect bounds;

    protected LayoutNode LayoutNode { get; }
    public RenderContext Context { get; }

    public Renderable(RenderContext context, string? id = null) : base(id)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.CheckMutable();

        Context = context;
        childrenView = children.AsReadOnly();
        LayoutNode = context.LayoutTree.CreateNode();

        try
        {
            LayoutNode.Apply(layout);
            context.Register(this);
        }
        catch
        {
            LayoutNode.Dispose();
            throw;
        }
    }

    public override Renderable? Parent { get { Context.VerifyAccess(); return parent; } }
    public override IReadOnlyList<Renderable> Children { get { Context.VerifyAccess(); return childrenView; } }
    // Runtime services must walk the actual tree, not a widget's logical application-child facade.
    internal IReadOnlyList<Renderable> StructuralChildren => childrenView;
    public override bool IsDisposed => disposed;
    /// <summary>Whether the owning context has changes pending since its last successful paint.</summary>
    public override bool IsDirty => Context.IsDirty;
    public CellRect Bounds { get { Context.VerifyAccess(); return bounds; } private set => bounds = value; }

    /// <summary>The rounded Yoga-computed layout rectangle for this node, before managed scrolling/presentation offsets.
    /// Use this for extent calculations that cannot wait for the next geometry pass.</summary>
    internal LayoutRect ComputedLayout => LayoutNode.Layout;

    internal bool IsLiveEligible => IsEffectivelyVisible;

    /// <summary>Whether this node may become the context's focused target. Defaults to false.
    /// Clearing it while focused drops focus without a blur value commit.</summary>
    public bool Focusable
    {
        get { Check(); return focusable; }
        set
        {
            CheckMutable();
            if (focusable == value) return;
            focusable = value;
            if (!value && focused) Context.ReleaseFocus(this, FocusChangeReason.Unfocusable, parent);
            RequestRender();
        }
    }

    /// <summary>Whether this node is the context's single focused target. Read-only; use <see cref="Focus"/> and <see cref="Blur"/>.</summary>
    public bool Focused { get { Check(); return focused; } }

    /// <summary>Whether a descendant, not this node itself, is the focused target.</summary>
    public bool HasFocusedDescendant { get { Check(); return hasFocusedDescendant; } }

    /// <summary>Focuses this node when it is focusable, attached and effectively visible. Already focused or ineligible calls do nothing.
    /// A request made during another focus notification is queued and revalidated.</summary>
    public void Focus()
    {
        CheckMutable();
        Context.RequestFocus(this);
    }

    /// <summary>Clears focus when this node is the focused target. A live unfocused node does nothing.</summary>
    public void Blur()
    {
        CheckMutable();
        if (focused) Context.ReleaseFocus(this, FocusChangeReason.Explicit, parent);
    }

    /// <summary>User key handlers for this node, delivered only while it is the original focused target.
    /// Subscription changes take effect on the next event. Tab is not handled here.</summary>
    public event EventHandler<KeyEventArgs> KeyDown
    {
        add { Check(); keyDown += value; }
        remove { Check(); keyDown -= value; }
    }

    /// <summary>User key-release handlers. There is no text-edit default for a release.</summary>
    public event EventHandler<KeyEventArgs> KeyUp
    {
        add { Check(); keyUp += value; }
        remove { Check(); keyUp -= value; }
    }

    /// <summary>User paste handlers for this node, delivered only while it is the original focused target.</summary>
    public event EventHandler<PasteEventArgs> Paste
    {
        add { Check(); paste += value; }
        remove { Check(); paste -= value; }
    }

    /// <summary>A button press whose hit target is this node, or an ancestor while the event bubbles.
    /// A drag captures the hit node, so later motion does not retarget until release.</summary>
    public event EventHandler<PointerEventArgs> PointerDown
    {
        add { Check(); pointerDown += value; }
        remove { Check(); pointerDown -= value; }
    }

    /// <summary>A button release. Under capture this follows <see cref="PointerDragEnd"/> on the capture owner.</summary>
    public event EventHandler<PointerEventArgs> PointerUp
    {
        add { Check(); pointerUp += value; }
        remove { Check(); pointerUp -= value; }
    }

    /// <summary>Motion with no button held, delivered to the node under the pointer.</summary>
    public event EventHandler<PointerEventArgs> PointerMove
    {
        add { Check(); pointerMove += value; }
        remove { Check(); pointerMove -= value; }
    }

    /// <summary>Motion while a button is held. Once captured, this stays on the capture owner even outside its bounds.</summary>
    public event EventHandler<PointerEventArgs> PointerDrag
    {
        add { Check(); pointerDrag += value; }
        remove { Check(); pointerDrag -= value; }
    }

    /// <summary>The release that ends a captured drag, delivered to the capture owner before <see cref="PointerUp"/>.</summary>
    public event EventHandler<PointerEventArgs> PointerDragEnd
    {
        add { Check(); pointerDragEnd += value; }
        remove { Check(); pointerDragEnd -= value; }
    }

    /// <summary>A captured release delivered to the node currently under the pointer, with <see cref="PointerEventArgs.Source"/>
    /// set to the capture owner. Not raised when the release misses every node.</summary>
    public event EventHandler<PointerEventArgs> PointerDrop
    {
        add { Check(); pointerDrop += value; }
        remove { Check(); pointerDrop -= value; }
    }

    /// <summary>The pointer entered this node. Also raised for the node under a captured pointer when it changes.</summary>
    public event EventHandler<PointerEventArgs> PointerOver
    {
        add { Check(); pointerOver += value; }
        remove { Check(); pointerOver -= value; }
    }

    /// <summary>The pointer left this node. Not raised for the capture owner while it remains captured.</summary>
    public event EventHandler<PointerEventArgs> PointerOut
    {
        add { Check(); pointerOut += value; }
        remove { Check(); pointerOut -= value; }
    }

    /// <summary>A wheel report. Hits the node under the pointer, or the focused node when the wheel misses the tree.</summary>
    public event EventHandler<PointerEventArgs> PointerScroll
    {
        add { Check(); pointerScroll += value; }
        remove { Check(); pointerScroll -= value; }
    }

    /// <summary>Raised after this node becomes the focused target. Observers see the updated focus state.</summary>
    public event EventHandler<FocusChangedEventArgs> GotFocus
    {
        add { Check(); gotFocus += value; }
        remove { Check(); gotFocus -= value; }
    }

    /// <summary>Raised after this node stops being the focused target, including hide, detach and disposal.</summary>
    public event EventHandler<FocusChangedEventArgs> LostFocus
    {
        add { Check(); lostFocus += value; }
        remove { Check(); lostFocus -= value; }
    }

    /// <summary>Runs for a key press or repeat after this node's public handlers, unless default was prevented.
    /// Not called for a key that focused this node during the same dispatch, and not called for releases.</summary>
    protected virtual void OnKeyDown(KeyEventArgs key) { }

    /// <summary>Runs for one paste after this node's public handlers, unless default was prevented.</summary>
    protected virtual void OnPaste(PasteEventArgs paste) { }

    /// <summary>Runs for a pointer event after this node's public handlers of that phase, unless default was prevented.
    /// A handler that stopped propagation still reaches this default; stopping it requires <see cref="InputEventArgs.PreventDefault"/>.</summary>
    protected virtual void OnPointer(PointerEventArgs pointer) { }

    /// <summary>Runs after shared capture leaves this node, even when release defaults were prevented.
    /// Clear gesture state here; this is cleanup, not a cancellable pointer event or a successful drag completion.</summary>
    protected virtual void OnPointerCaptureLost() { }

    internal void NotifyPointerCaptureLost()
    {
        if (!disposed) OnPointerCaptureLost();
    }

    /// <summary>Runs before <see cref="LostFocus"/> when an explicit blur, hide or detach clears focus.
    /// Disposal and making the node unfocusable do not commit. Input widgets override this to commit a changed value.
    /// Focus has already moved, so <see cref="Focused"/> is false.</summary>
    protected virtual void CommitFocusedValue(FocusChangeReason reason) { }

    internal bool IsFocusEligible => focusable && IsEffectivelyVisibleCore && !disposing;

    private bool HasFocusInSubtree => focused || children.Any(child => !child.disposed && child.HasFocusInSubtree);

    internal void SetFocused(bool value) => focused = value;

    internal void SetFocusedDescendant(bool value)
    {
        if (hasFocusedDescendant == value || disposed) return;
        hasFocusedDescendant = value;
        RequestRender();
    }

    internal void NotifyFocus(FocusChangedEventArgs change, bool gained)
    {
        // LostFocus still runs while disposing, before the node is actually disposed.
        // GotFocus never does: a node torn down during this transition is skipped.
        if (disposed || (disposing && gained)) return;
        Notify(gained ? gotFocus : lostFocus, change);
    }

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
        if (!IsCurrentTarget(input) || input.DefaultPrevented || interrupted()) return;
        switch (input)
        {
            case KeyEventArgs key when key.Kind != KeyEventKind.Release: OnKeyDown(key); break;
            case PasteEventArgs pasted: OnPaste(pasted); break;
            case PointerEventArgs pointer:
                pointer.LocalPosition = Local(pointer.Position);
                OnPointer(pointer);
                if (!pointer.DefaultPrevented && ReferenceEquals(pointer.Target, this) && !disposed)
                    Context.Selection.HandlePointer(this, pointer);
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

    internal CellPoint Local(CellPoint position) => new(position.X - bounds.X, position.Y - bounds.Y);

    /// <summary>Walks this node and its ancestors, root last. A node removed during delivery is absent from the next step.</summary>
    internal IEnumerable<Renderable> AncestorChain()
    {
        for (Renderable? node = this; node is not null; node = node.parent)
            yield return node;
    }

    private bool IsCurrentTarget(InputEventArgs input) =>
        input is PointerEventArgs
            ? !disposed && !disposing && ReferenceEquals(input.CurrentTarget, this)
            : !disposed && !disposing && focused && IsFocusEligible
                && ReferenceEquals(Context.Focused, this) && ReferenceEquals(input.Target, this);

    /// <summary>Attached to the context root and visible through every ancestor. Opacity and clipping do not affect it.</summary>
    public bool IsEffectivelyVisible
    {
        get
        {
            Context.VerifyAccess();
            return IsEffectivelyVisibleCore;
        }
    }

    private bool IsEffectivelyVisibleCore => !disposed && attached && visible && (this == Context.Root || parent?.IsEffectivelyVisibleCore == true);

    /// <summary>Requests continuous frames while attached and effectively visible. The lease resumes on reattachment/showing.</summary>
    public IDisposable RequestLive()
    {
        CheckMutable();
        return Context.RegisterLive(this, null);
    }

    /// <summary>Runs before layout on each hosted frame while attached and effectively visible; also requests live frames.
    /// Dispose the registration on the UI thread to remove it. Node disposal releases it automatically.</summary>
    public IDisposable AddFrameCallback(Action<TimeSpan> callback)
    {
        CheckMutable();
        ArgumentNullException.ThrowIfNull(callback);
        return Context.RegisterLive(this, callback);
    }

    public virtual LayoutOptions Layout
    {
        get { Check(); return layout; }
        set
        {
            CheckMutable();
            ArgumentNullException.ThrowIfNull(value);
            LayoutNode.Apply(value);
            layout = value;
            RequestRender();
        }
    }

    public virtual bool Visible
    {
        get { Check(); return visible; }
        set
        {
            CheckMutable();
            if (visible == value) return;
            bool outermost = !applyingVisibility;
            applyingVisibility = true;
            try
            {
                LayoutNode.SetVisible(value);
                Set(ref visible, value);
                // Reconcile before handlers run. A handler that reverses the change reconciles
                // again, instead of the outermost pass observing only the final value.
                ApplyEligibility();
                if (attached) NotifyVisibility(IsEffectivelyVisibleCore, includeSelf: true);
            }
            finally
            {
                if (outermost) applyingVisibility = false;
            }
        }
    }

    private void NotifyVisibility(bool effectivelyVisible, bool includeSelf)
    {
        if (includeSelf)
            NotifyAttachment(parent, parent, effectivelyVisible ? AttachmentReason.Shown : AttachmentReason.Hidden, effectivelyVisible);
        (Renderable Child, bool Visible)[] descendants = children
            .Select(child => (child, effectivelyVisible && child.visible)).ToArray();
        foreach ((Renderable child, bool visible) in descendants)
            if (!child.disposed) child.NotifyVisibility(visible, includeSelf: true);
    }

    public int ZIndex { get { Check(); return zIndex; } set => Set(ref zIndex, value); }

    public float Opacity
    {
        get { Check(); return opacity; }
        set
        {
            CheckMutable();
            if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
            Set(ref opacity, Math.Clamp(value, 0, 1));
        }
    }

    /// <summary>Frame-scoped hook before this node's drawing. Do not retain the buffer or mutate the tree.</summary>
    public event Action<Renderable, OptimizedBuffer> BeforeRender
    {
        add
        {
            CheckMutable();
            beforeRender += value;
            RequestRender();
        }
        remove
        {
            CheckMutable();
            beforeRender -= value;
            RequestRender();
        }
    }

    /// <summary>Frame-scoped hook after this node's drawing, before its children.</summary>
    public event Action<Renderable, OptimizedBuffer> AfterRender
    {
        add
        {
            CheckMutable();
            afterRender += value;
            RequestRender();
        }
        remove
        {
            CheckMutable();
            afterRender -= value;
            RequestRender();
        }
    }

    /// <summary>Raised after an attach, detach, reparent or disposal changes whether this node reaches the context root.
    /// Handlers observe the tree after the mutation. A disposed node can still deliver its own notification.</summary>
    public event EventHandler<AttachmentChangedEventArgs> AttachmentChanged
    {
        add { Check(); attachmentChanged += value; }
        remove { Check(); attachmentChanged -= value; }
    }

    /// <summary>Raised during geometry synchronization when this node's computed border box changes.
    /// A handler may request another render; the current frame runs at most one follow-up layout.</summary>
    public event EventHandler<GeometryChangedEventArgs> GeometryChanged
    {
        add { Check(); geometryChanged += value; }
        remove { Check(); geometryChanged -= value; }
    }

    /// <summary>Participates in the pre-layout update phase while attached and effectively visible.
    /// Registration is released automatically on disposal and is a no-op while already registered.</summary>
    protected void RegisterLifecycle()
    {
        CheckMutable();
        Context.RegisterLifecycle(this);
    }

    /// <summary>Leaves the pre-layout update phase. Safe during disposal and when not registered.</summary>
    protected void UnregisterLifecycle()
    {
        Context.VerifyAccess();
        Context.UnregisterLifecycle(this);
    }

    /// <summary>Registers cleanup shared by focus, capture and live-update state. It runs once when this node
    /// stops being effectively visible and can be restored; disposal or <see cref="IDisposable.Dispose"/> releases it permanently.</summary>
    protected IDisposable RegisterCleanup(Action release)
    {
        CheckMutable();
        return Context.RegisterCleanup(this, release);
    }

    /// <summary>Runs registered cleanup because this node is no longer effectively visible. A later reattachment or showing may restore it.</summary>
    protected void SuspendRegistrations()
    {
        Context.VerifyAccess();
        Context.ReleaseRegistrations(this, permanent: false);
    }

    /// <summary>Allows suspended cleanup to run again the next time this node becomes ineligible.</summary>
    protected void RestoreRegistrations()
    {
        Context.VerifyAccess();
        Context.RestoreRegistrations(this);
    }

    /// <summary>Runs before layout for a registered, attached and effectively visible node. May update content that measurement reads.</summary>
    protected virtual void OnLifecyclePass() { }

    /// <summary>Runs after computed bounds change, before painting. Layout-dependent viewports belong here, not in <see cref="RenderSelf"/>.</summary>
    protected virtual void OnGeometryChanged(GeometryChangedEventArgs change) { }

    internal void RunLifecyclePass() => OnLifecyclePass();

    // Flush derived native state after ALL application lifecycle callbacks, before
    // Yoga (which may skip measuring fully constrained leaves). No tree mutations.
    internal virtual void PrepareLayout() { }

    protected void Check()
    {
        Context.VerifyAccess();
        ObjectDisposedException.ThrowIf(disposed, this);
    }

    protected void CheckMutable()
    {
        Check();
        Context.CheckMutable();
    }

    protected void Set<T>(ref T field, T value)
    {
        CheckMutable();
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        RequestRender();
    }

    public override void RequestRender()
    {
        Check();
        Context.RequestRender();
    }

    protected virtual bool CanHaveChildren => true;

    public override int Add(Renderable child, int? index = null)
    {
        CheckMutable();
        ArgumentNullException.ThrowIfNull(child);
        child.Check();
        if (!CanHaveChildren) throw new InvalidOperationException("This renderable is a leaf.");
        if (child.Context != Context) throw new InvalidOperationException("Reparenting requires the same render context.");
        if (child == Context.Root) throw new InvalidOperationException("The context root cannot be reparented.");
        for (Renderable? ancestor = this; ancestor is not null; ancestor = ancestor.parent)
            if (ancestor == child) throw new InvalidOperationException("A renderable tree cannot contain cycles.");

        int target = index ?? children.Count;
        if (target < 0 || target > children.Count) throw new ArgumentOutOfRangeException(nameof(index));

        Renderable? anchor = target < children.Count ? children[target] : null;
        if (child == anchor) return target;

        bool childWasAttached = child.attached;
        Renderable? previousParent = child.parent;
        bool carriedFocus = child.HasFocusInSubtree;
        Renderable? carriedFrom = child.parent;
        if (carriedFocus) child.moving = true;
        try
        {
            child.parent?.DetachChild(child);
        }
        finally
        {
            child.moving = false;
        }
        int inserted = anchor is null ? children.Count : ChildIndex(anchor);
        LayoutNode.InsertChild(child.LayoutNode, inserted);
        children.Insert(inserted, child);
        child.parent = this;
        bool nowAttached = IsAttachedToRoot;
        child.SetAttached(nowAttached);
        if (child.IsEffectivelyVisibleCore) child.RestoreRegistrations();
        RequestRender();
        if (carriedFocus) Context.MoveFocusedAncestors(carriedFrom, this);
        if (childWasAttached || nowAttached)
            child.NotifyAttachment(previousParent, this, childWasAttached
                ? nowAttached ? AttachmentReason.Reparented : AttachmentReason.ReparentedAway
                : AttachmentReason.Inserted, child.IsEffectivelyVisibleCore);

        return inserted;
    }

    public override int InsertBefore(Renderable child, Renderable? anchor = null)
    {
        CheckMutable();
        if (anchor is null) return Add(child);

        int index = ChildIndex(anchor);
        if (index < 0) throw new ArgumentException("Anchor must be a direct child.", nameof(anchor));

        return Add(child, index);
    }

    public override bool Remove(Renderable child)
    {
        CheckMutable();
        ArgumentNullException.ThrowIfNull(child);

        int index = ChildIndex(child);
        if (index < 0) return false;

        bool wasAttached = child.attached;
        Renderable? previousParent = child.parent;
        DetachChild(child);
        RequestRender();
        if (wasAttached) child.NotifyAttachment(previousParent, null, AttachmentReason.Removed, effectivelyVisible: false);

        return true;
    }

    private void DetachChild(Renderable child)
    {
        LayoutNode.RemoveChild(child.LayoutNode);
        children.RemoveAt(ChildIndex(child));
        // Parent is cleared before the subtree learns it is detached. Remember it so focus clearance
        // can still walk the ancestors that displayed the focused descendant.
        child.focusParent = child.parent;
        child.parent = null;
        child.SetAttached(false);
        child.ClearBounds();
        child.focusParent = null;
    }

    private bool IsAttachedToRoot
    {
        get
        {
            for (Renderable? node = this; node is not null; node = node.parent)
                if (node == Context.Root) return true;
            return false;
        }
    }

    private void SetAttached(bool value)
    {
        if (attached == value) return;
        attached = value;
        foreach (Renderable child in children.ToArray()) child.SetAttached(value);
        ApplyEligibility();
    }

    private void ApplyEligibility()
    {
        // Handlers above may have shown or reparented this node. Reconcile cleanup with
        // the tree as it is now, relative to the last reconciliation.
        bool visibleNow = IsEffectivelyVisibleCore;
        if (visibleNow) RestoreSubtree();
        else if (!moving)
        {
            if (eligibilityArmed) SuspendRegistrations();
            if (ReferenceEquals(Context.CapturedCore, this)) Context.SetCaptured(null);
            Context.ReleaseHover(this);
            if (focused) Context.ReleaseFocus(this, IneligibleReason(), focusParent ?? parent);
            // Hiding does not walk attachment, so descendants must suspend their own registrations.
            // Detach already walks them; the second pass finds them disarmed.
            foreach (Renderable child in children.ToArray())
                if (!child.disposed && !child.disposing) child.ApplyEligibility();
        }
        eligibilityArmed = visibleNow;
    }

    private FocusChangeReason IneligibleReason() => DetachReason();

    internal FocusChangeReason DetachReason()
    {
        if (disposing || disposed || HasDisposingAncestor()) return FocusChangeReason.Disposed;
        if (!attached) return FocusChangeReason.Detached;
        if (!focusable) return FocusChangeReason.Unfocusable;
        return FocusChangeReason.Hidden;
    }

    private void ReleaseFocusedDescendants()
    {
        foreach (Renderable child in children.ToArray())
        {
            child.ReleaseFocusedDescendants();
            if (child.focused) Context.ReleaseFocus(child, FocusChangeReason.Disposed, child.parent);
        }
    }

    private List<Renderable> Descendants()
    {
        List<Renderable> descendants = [];
        foreach (Renderable child in children.ToArray())
        {
            descendants.Add(child);
            descendants.AddRange(child.Descendants());
        }
        return descendants;
    }

    private bool HasDisposingAncestor()
    {
        for (Renderable? node = parent; node is not null; node = node.parent)
            if (node.disposing || node.disposed) return true;
        return false;
    }

    private void RestoreSubtree()
    {
        if (!IsEffectivelyVisibleCore || eligibilityArmed) return;
        eligibilityArmed = true;
        RestoreRegistrations();
        foreach (Renderable child in children.ToArray())
            if (!child.disposed) child.RestoreSubtree();
    }

    private void NotifyAttachment(Renderable? previousParent, Renderable? parent, AttachmentReason reason, bool effectivelyVisible)
    {
        if (!effectivelyVisible) Context.Selection.TargetUnavailable(this);
        // Reparenting detaches only as an intermediate step and does not reach this method until the node
        // is back in its new parent, so focus survives a move that stays effectively visible.
        // Detach clears focus from ApplyEligibility, using the parent captured before the unlink.
        AttachmentChangedEventArgs change = new(this, previousParent, parent, reason, effectivelyVisible);
        Notify(attachmentChanged, change);
        if (reason is AttachmentReason.AncestorAttached or AttachmentReason.AncestorDetached
            or AttachmentReason.Shown or AttachmentReason.Hidden) return;
        AttachmentReason inherited = reason is AttachmentReason.Inserted or AttachmentReason.Reparented
            ? AttachmentReason.AncestorAttached : AttachmentReason.AncestorDetached;
        (Renderable Child, bool Visible)[] descendants = children
            .Select(child => (child, child.IsEffectivelyVisibleCore)).ToArray();
        foreach ((Renderable child, bool visible) in descendants)
            if (!child.disposed) child.NotifyAttachment(child.parent, child.parent, inherited, visible);
        // A descendant handler may have moved this node while its detach was still walking.
        ApplyEligibility();
    }

    private void Notify<T>(EventHandler<T>? handlers, T payload) where T : EventArgs
    {
        if (handlers is null) return;
        foreach (EventHandler<T> handler in handlers.GetInvocationList())
        {
            handler(this, payload);
            if (Context.IsDisposed) break;
        }
    }

    private int ChildIndex(Renderable child) => children.FindIndex(candidate => ReferenceEquals(candidate, child));

    public override Renderable? GetRenderable(string id)
    {
        Check();
        ArgumentNullException.ThrowIfNull(id);

        return children.Find(child => child.Id == id);
    }

    public override Renderable? FindDescendantById(string id)
    {
        Check();
        ArgumentNullException.ThrowIfNull(id);

        foreach (Renderable child in children)
        {
            if (child.Id == id) return child;
            if (child.FindDescendantById(id) is { } found) return found;
        }

        return null;
    }

    private void ClearBounds()
    {
        if (bounds != default) PublishGeometry(default);
        foreach (Renderable child in children) child.ClearBounds();
    }

    internal virtual void SynchronizeBounds(int x, int y)
    {
        if (!visible)
        {
            ClearBounds();
            return;
        }

        LayoutRect rect = LayoutNode.Layout;
        CellRect next = new(
            checked(x + (int)MathF.Round(rect.Left)),
            checked(y + (int)MathF.Round(rect.Top)),
            Math.Max(0, (int)MathF.Round(rect.Width)),
            Math.Max(0, (int)MathF.Round(rect.Height)));
        if (next != bounds) PublishGeometry(next);

        foreach (Renderable child in children.ToArray())
            if (!child.disposed) child.SynchronizeBounds(Bounds.X, Bounds.Y);
    }

    protected void PublishGeometry(CellRect next)
    {
        GeometryChangedEventArgs change = new(this, bounds, next);
        Bounds = next;
        OnGeometryChanged(change);
        if (!disposed) Notify(geometryChanged, change);
    }

    internal void SizeRoot(int width, int height)
    {
        LayoutNode.SetWidth(width);
        LayoutNode.SetHeight(height);
    }

    internal void AttachRoot()
    {
        // The root cannot observe Context.Root during its own construction, so attachment starts here.
        attached = true;
        Context.LayoutTree.Root.InsertChild(LayoutNode, 0);
    }

    internal void Paint(OptimizedBuffer buffer, Renderer? hits)
    {
        if (!visible || opacity == 0) return;

        bool clip = Layout.Overflow != Overflow.Visible;
        if (clip && (Bounds.Width == 0 || Bounds.Height == 0)) return;

        buffer.PushOpacity(opacity);

        try
        {
            if (clip)
            {
                buffer.PushClip(Bounds.X, Bounds.Y, Bounds.Width, Bounds.Height);
                hits?.PushHitClip(Bounds.X, Bounds.Y, Bounds.Width, Bounds.Height);
                Context.Hits.PushClip(Bounds);
            }

            try
            {
                beforeRender?.Invoke(this, buffer);
                if (Bounds.Width > 0 && Bounds.Height > 0) RenderSelf(buffer);
                afterRender?.Invoke(this, buffer);
                // Sample after hooks: a hook may have moved the node, and the hit must match what was drawn.
                PublishHit(hits);
                // Stable paint ordering never changes Yoga's layout order. Later regions win the hit.
                foreach (Renderable child in children.OrderBy(child => child.ZIndex)) child.Paint(buffer, hits);
            }
            finally
            {
                if (clip)
                {
                    buffer.PopClip();
                    hits?.PopHitClip();
                    Context.Hits.PopClip();
                }
            }
        }
        finally
        {
            buffer.PopOpacity();
        }
    }

    private void PublishHit(Renderer? hits)
    {
        if (hits is null || Bounds.Width <= 0 || Bounds.Height <= 0 || Num > uint.MaxValue) return;
        // The capture owner is omitted, matching upstream, so a drag can hit whatever is underneath it.
        bool captured = ReferenceEquals(Context.Captured, this);
        Context.Hits.Add(this, Bounds, captured);
        if (captured) return;
        hits.AddHitRegion(Bounds.X, Bounds.Y, Bounds.Width, Bounds.Height, (uint)Num);
    }

    protected virtual void RenderSelf(OptimizedBuffer buffer) { }

    internal virtual bool SupportsSelection => false;
    internal virtual uint SelectionLength => 0;
    internal virtual long SelectionRevision => 0;
    internal virtual CellRect SelectionBounds => Bounds;
    internal virtual uint SelectionOffsetAt(CellPoint point) => 0;
    internal virtual string ExtractSelection(uint start, uint end) => "";
    internal virtual void ProjectSelection(SelectedTextRange? range) { }

    protected virtual void DisposeResources() { }

    public override void Dispose()
    {
        if (disposed || disposing) return;

        CheckMutable();
        disposing = true;
        foreach (Renderable node in Descendants()) node.disposing = true;
        ReleaseFocusedDescendants();
        Renderable? previousParent = parent;
        bool wasAttached = attached;
        parent?.DetachChild(this);
        foreach (Renderable node in Descendants()) node.disposing = false;
        if (wasAttached) NotifyAttachment(previousParent, null, AttachmentReason.Disposed, effectivelyVisible: false);
        Context.ReleaseRegistrations(this, permanent: true);
        foreach (Renderable child in children.ToArray()) child.Dispose();
        DisposeResources();
        LayoutNode.Dispose();
        if (bounds != default) Bounds = default;
        beforeRender = afterRender = null;
        attachmentChanged = null;
        geometryChanged = null;
        keyDown = keyUp = null;
        paste = null;
        pointerDown = pointerUp = pointerMove = pointerDrag = pointerDragEnd = pointerDrop = null;
        pointerOver = pointerOut = pointerScroll = null;
        gotFocus = lostFocus = null;
        disposed = true;
        Context.Unregister(this);
    }
}
