using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Renderables;

/// <summary>A directed endpoint in native document display columns, including logical newlines.</summary>
public readonly record struct SelectionEndpoint(Renderable Target, uint Offset);

/// <summary>A half-open range reported by a native text participant.</summary>
public readonly record struct SelectedTextRange(Renderable Target, uint Start, uint End);

/// <summary>A selection endpoint in a participant's local cells, or at a document edge.</summary>
public readonly record struct SelectionPoint(CellPoint Position, SelectionEdge Edge = SelectionEdge.Cell);
public enum SelectionEdge { Cell, Start, End }

/// <summary>The part of a gesture sent to one selectable node. Points are local to that node.</summary>
public readonly record struct LocalSelection(SelectionPoint Anchor, SelectionPoint Focus, SelectionBehavior Behavior, bool IsDragging);

/// <summary>The directed endpoints of a gesture. Points are local to their respective targets.</summary>
public readonly record struct SelectionGesture(Renderable AnchorTarget, CellPoint Anchor, Renderable ExtentTarget,
    CellPoint Focus, SelectionBehavior Behavior, bool IsDragging);

public sealed class SelectionChangedEventArgs : EventArgs
{
    internal SelectionChangedEventArgs(SelectionEndpoint? anchor, SelectionEndpoint? extent, SelectedTextRange[] ranges,
        SelectionGesture? gesture, string text)
        => (Anchor, Extent, Ranges, Gesture, SelectedText) = (anchor, extent, Array.AsReadOnly(ranges), gesture, text);

    public SelectionEndpoint? Anchor { get; }
    public SelectionEndpoint? Extent { get; }
    public IReadOnlyList<SelectedTextRange> Ranges { get; }
    public SelectionGesture? Gesture { get; }
    public string SelectedText { get; }
}

internal readonly record struct SelectionScroller(CellRect Viewport, bool Left, bool Right, bool Up, bool Down,
    Action<int, int> Scroll);

/// <summary>Owns directed endpoints and selection delivery for one scene. Native views own ranges and bytes.</summary>
public sealed class SelectionCoordinator
{
    private static readonly SelectionPoint StartEdge = new(default, SelectionEdge.Start);
    private static readonly SelectionPoint EndEdge = new(default, SelectionEdge.End);
    private readonly RenderContext context;
    private readonly Dictionary<Renderable, LocalSelection?> touched = new(ReferenceEqualityComparer.Instance);
    private SelectionEndpoint? anchor, extent;
    private SelectionGesture? gesture;
    private SelectionChangedEventArgs? current;
    private SelectionChangedEventArgs? lastNotification;
    private EventHandler<SelectionChangedEventArgs>? changed;
    private Renderable? pointerOwner;
    private CellPoint pointer;
    private long? pendingFinishUpdate;
    private bool applying, reconcileAgain, dispatchingStart, resolvingPresentation;
    private long version;
    private long gestureVersion, updateVersion;
    private long mappedGeometry;
    private (long? Anchor, long? Extent) gestureSources;
    private (Renderable Target, CellPoint Point, long Timestamp, SelectionBehavior Behavior)? click;
    private IDisposable? autoScroll;
    private double scrollCells;

    internal SelectionCoordinator(RenderContext context) => this.context = context;

    // The scene ABI doesn't report unexpanded gesture offsets. Gesture targets/cells are available
    // separately, even on a stationary press. Editor caret and explicit offsets are observable.
    public SelectionEndpoint? Anchor => GetSelection()?.Anchor;
    public SelectionEndpoint? Extent => GetSelection()?.Extent;
    public bool IsDragging => GetSelection()?.Gesture?.IsDragging == true;
    public IReadOnlyList<SelectedTextRange> Ranges => GetSelection()?.Ranges ?? [];

    public event EventHandler<SelectionChangedEventArgs>? Changed
    {
        add => context.Mutate(() => { if (value is not null && changed?.GetInvocationList().Contains(value) != true) changed += value; });
        remove => context.Mutate(() => changed -= value);
    }

    internal void RemoveHostSubscriber(EventHandler<SelectionChangedEventArgs> handler) => changed -= handler;

    /// <summary>Returns the current immutable selection snapshot, or null if there is no selection.</summary>
    public SelectionChangedEventArgs? GetSelection() => context.Read(() =>
    {
        var owner = context.ResourceContext.Native.State;
        if (pendingFinishUpdate is not null && !context.Session.Hosted && !applying && !dispatchingStart &&
            !owner.InMeasurementCallback && !owner.InRecording && context.SelectionGeometryPresented)
            Presented();
        return current;
    });

    /// <summary>Copies selected participant text in structural tree order, separated by LF.</summary>
    public string GetSelectedText() => GetSelection()?.SelectedText ?? "";

    /// <summary>Sets directed half-open document offsets. For owned Text, use a cell gesture for ranges
    /// the pinned scene cannot express as local cell endpoints.</summary>
    public void Set(SelectionEndpoint anchor, SelectionEndpoint extent) => context.Mutate(() =>
    {
        CheckMutation();
        Validate(anchor);
        Validate(extent);
        if (!ReferenceEquals(anchor.Target, extent.Target) && (anchor.Target is EditBufferRenderable || extent.Target is EditBufferRenderable))
            throw new ArgumentException("Editor selections must stay within one editor.");
        Dictionary<TextFlowRenderable, DocumentSelectionProjection>? plans = null;
        if (anchor.Target is not EditBufferRenderable)
        {
            var nodes = Between(anchor.Target, extent.Target, nativeOnly: true).ToArray();
            plans = PlanDocument(anchor, extent, nodes, force: true) ??
                throw new NotSupportedException("The pinned scene Text ABI cannot express this half-open range. Use a cell gesture or a bound TextBufferView.");
        }
        long plannedGeometry = context.SelectionGeometryRevision;
        Apply(() =>
        {
            DiscardGesture();
            // Independent writes already ended our ownership of those views. Leave unrelated
            // writes intact and let this explicit request acquire its own participants.
            foreach (TextFlowRenderable lost in touched.Keys.OfType<TextFlowRenderable>().Where(node => node.ProjectionOverwritten).ToArray())
                touched.Remove(lost);
            click = null;
            this.anchor = anchor;
            this.extent = extent;
            if (anchor.Target is EditBufferRenderable editor)
            {
                Track(editor);
                editor.SetDirectedSelection(anchor.Offset, extent.Offset, sceneProjection: true);
            }
        }, documentPlans: plans, plannedGeometry: plannedGeometry);
    });

    public void Clear() => context.Mutate(() => { CheckMutation(); Reset(); });

    /// <summary>Starts a cell, word or line gesture at a presented hit in screen cells.</summary>
    public bool Start(Renderable target, CellPoint position, SelectionBehavior behavior = SelectionBehavior.Cell) => context.Mutate(() =>
    {
        CheckMutation();
        ArgumentNullException.ThrowIfNull(target);
        if (!ReferenceEquals(target.Context, context)) throw new ArgumentException("Target belongs to another context.", nameof(target));
        if (!Enum.IsDefined(behavior)) throw new ArgumentOutOfRangeException(nameof(behavior));
        return StartCore(target, position, behavior, fromPointer: false, static () => false);
    });

    /// <summary>Updates a gesture from a screen cell using the presented hit grid. An update after
    /// finishing or clearing the gesture has no effect.</summary>
    public void Update(CellPoint position, bool finishDragging = false) => context.Mutate(() =>
    {
        CheckMutation();
        RequestMove(position, finishDragging);
    });

    private void RequestMove(CellPoint position, bool finishDragging)
    {
        if (gesture is not { IsDragging: true }) return;
        long startingGesture = gestureVersion;
        long update = ++updateVersion;
        pendingFinishUpdate = null;
        bool resolved = Move(position);
        if (!finishDragging || !IsCurrentUpdate(startingGesture, update)) return;
        if (resolved) Finish();
        else pendingFinishUpdate = update;
    }

    private bool IsCurrentUpdate(long startingGesture, long update) =>
        startingGesture == gestureVersion && update == updateVersion && gesture is { IsDragging: true };

    private void CheckMutation()
    {
        if (applying || dispatchingStart) throw new InvalidOperationException("A selection hook is already running.");
    }

    internal void CheckLocalSelectionWrite() => CheckMutation();

    internal bool CheckEditorMutation(EditBufferRenderable editor)
    {
        if (!applying && !dispatchingStart) return false;
        if (ReferenceEquals(anchor?.Target, editor) || ReferenceEquals(gesture?.AnchorTarget, editor) || touched.ContainsKey(editor))
            CheckMutation();
        return true;
    }

    internal void LocalSelectionWritten(TextFlowRenderable node)
    {
        // The caller successfully wrote its own selection into this view. Release the
        // shared scope while leaving that independent local selection in place.
        if (touched.Remove(node)) Reset();
    }

    internal void BoundSelectionWritten(TextFlowRenderable node)
    {
        // Occupancy changes the native projection without replacing its ownership.
        // Other direct writes advance the ownership revision and Reconcile drops it.
        if (touched.ContainsKey(node)) Reconcile();
    }

    private void Validate(SelectionEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint.Target);
        if (!ReferenceEquals(endpoint.Target.Context, context) || !Eligible(endpoint.Target) ||
            endpoint.Target is not (TextFlowRenderable or EditBufferRenderable))
            throw new ArgumentException("Document endpoints require selectable native text attached to this context.");
        if (endpoint.Offset > Length(endpoint.Target)) throw new ArgumentOutOfRangeException(nameof(endpoint));
    }

    private static uint Length(Renderable node) => node is TextFlowRenderable text ? text.SelectionLength : ((EditBufferRenderable)node).Buffer.DocumentLength;
    private static bool Eligible(Renderable? node) => node is { IsPointerEligible: true, SelectableCore: true }
        && node is not (TextFlowRenderable { HasSelectionView: false } or EditBufferRenderable { HasSelectionView: false });

    private static IEnumerable<Renderable> Participants(Renderable node)
    {
        if (!node.IsPointerEligible) yield break;
        if (Eligible(node) && node is not EditBufferRenderable) yield return node;
        foreach (Renderable child in node.StructuralChildren)
            foreach (Renderable candidate in Participants(child)) yield return candidate;
    }

    private IEnumerable<Renderable> Between(Renderable first, Renderable last, bool nativeOnly = false)
    {
        if (ReferenceEquals(first, last)) { yield return first; yield break; }
        bool inside = false;
        foreach (Renderable node in Participants(context.Root))
        {
            bool endpoint = ReferenceEquals(node, first) || ReferenceEquals(node, last);
            if (endpoint || (inside && (!nativeOnly || node is TextFlowRenderable))) yield return node;
            if (!endpoint) continue;
            if (inside) yield break;
            inside = true;
        }
    }

    private void Reset()
    {
        Apply(() =>
        {
            DiscardGesture();
            anchor = extent = null;
            click = null;
        });
    }

    private void DiscardGesture()
    {
        gesture = null;
        pendingFinishUpdate = null;
        gestureVersion++;
        ReleasePointer();
    }

    internal void EligibilityChanged()
    {
        if (click is { } press && !Eligible(press.Target)) click = null;
        if ((gesture is { } g && (!Eligible(g.AnchorTarget) || !Eligible(g.ExtentTarget))) ||
            (anchor is { } a && (!Eligible(a.Target) || !Eligible(extent?.Target))))
        {
            // Invalidate the gesture at acceptance, even if the same callback reattaches/reveals
            // the endpoint before we can finish delivering the current selection pass.
            gesture = null;
            pendingFinishUpdate = null;
            gestureVersion++;
            anchor = extent = null;
        }
        Reconcile();
    }

    internal void Reconcile()
    {
        if (context.IsOwnerTeardown || !context.Session.AcceptsSceneOperations) return;
        if (applying) { reconcileAgain = true; return; }
        if (anchor is null && gesture is null && current is null && touched.Count == 0 && pointerOwner is null) return;
        Apply(static () => { });
    }

    internal void TerminalViewportChanged(EmbeddedTerminalRenderable terminal)
    {
        if (touched.ContainsKey(terminal) || (gesture is { } active &&
            (ReferenceEquals(active.AnchorTarget, terminal) || ReferenceEquals(active.ExtentTarget, terminal))))
            Reconcile();
    }

    // Record source revisions with the admitted hit, before a participant's callback
    // can replace an endpoint that has not yet been added to touched.
    private static long? GestureSource(Renderable target) => target switch
    {
        ASCIIFontRenderable font => font.SelectionSourceRevision,
        EmbeddedTerminalRenderable terminal => terminal.SelectionSourceRevision,
        _ => null,
    };

    private bool ProjectionInvalidated() =>
        (gesture is { } active && (gestureSources.Anchor != GestureSource(active.AnchorTarget) ||
            gestureSources.Extent != GestureSource(active.ExtentTarget))) || touched.Keys.Any(node => node switch
    {
        TextFlowRenderable text => text.ProjectionOverwritten || gesture is not null && text.GestureDocumentChanged,
        TextTableRenderable table => gesture is not null && table.GestureDocumentChanged,
        ASCIIFontRenderable font => gesture is not null && font.GestureDocumentChanged,
        EmbeddedTerminalRenderable terminal => gesture is not null && terminal.GestureDocumentChanged,
        _ => false,
    });

    // Application hooks run only on the owner, outside native callbacks. Tree changes during hooks
    // invalidate the pass, then reconcile before publishing any observable snapshot.
    private void Apply(Action initialize, bool remapFocus = false,
        Dictionary<TextFlowRenderable, DocumentSelectionProjection>? documentPlans = null, long plannedGeometry = -1)
    {
        SelectedTextRange[] ranges = [];
        string text = "";
        List<Exception> failures = [];
        applying = true;
        try
        {
            initialize();
            do
            {
                reconcileAgain = false;
                Renderable[] nodes = [];
                if (ProjectionInvalidated()) ClearProjection();
                else if (gesture is { } selection && Eligible(selection.AnchorTarget) && Eligible(selection.ExtentTarget))
                {
                    nodes = Between(selection.AnchorTarget, selection.ExtentTarget).ToArray();
                    ProjectGesture(selection, nodes, remapFocus);
                }
                else if (gesture is null && anchor is { } first && extent is { } last && Eligible(first.Target) && Eligible(last.Target))
                {
                    nodes = Between(first.Target, last.Target, nativeOnly: true).ToArray();
                    if (!ProjectDocument(first, last, nodes, plannedGeometry == context.SelectionGeometryRevision ? documentPlans : null))
                    {
                        ClearProjection();
                        nodes = [];
                    }
                    documentPlans = null;
                }
                else ClearProjection();
                if (!reconcileAgain) (ranges, text) = Observe(nodes);
            } while (reconcileAgain && context.Session.AcceptsSceneOperations);
        }
        catch (Exception error)
        {
            failures.Add(error);
            RenderContext.TryCleanup(ClearProjection, failures);
        }
        finally { applying = false; }
        if (failures.Count == 0) Publish(ranges, text);
        else RenderContext.TryCleanup(() => Publish([], ""), failures);
        RenderContext.ThrowCleanup(failures);

        void ClearProjection()
        {
            if (gesture is not null || pointerOwner is not null) DiscardGesture();
            anchor = extent = null;
            DropExcept([]);
        }
    }

    private bool ProjectDocument(SelectionEndpoint first, SelectionEndpoint last, Renderable[] nodes,
        Dictionary<TextFlowRenderable, DocumentSelectionProjection>? plans)
    {
        long geometry = context.SelectionGeometryRevision;
        DropExcept(nodes);
        if (reconcileAgain || first.Target is EditBufferRenderable) return true;
        anchor = first = first with { Offset = Math.Min(first.Offset, Length(first.Target)) };
        extent = last = last with { Offset = Math.Min(last.Offset, Length(last.Target)) };
        if (plans is null || geometry != context.SelectionGeometryRevision)
            plans = PlanDocument(first, last, nodes, force: false);
        if (plans is null) return false;
        foreach (var (node, projection) in plans)
        {
            Track(node);
            node.ApplyDocumentProjection(projection);
        }
        return true;
    }

    private Dictionary<TextFlowRenderable, DocumentSelectionProjection>? PlanDocument(SelectionEndpoint first, SelectionEndpoint last,
        Renderable[] nodes, bool force)
    {
        var plans = new Dictionary<TextFlowRenderable, DocumentSelectionProjection>(ReferenceEqualityComparer.Instance);
        if (!ReferenceEquals(nodes[0], first.Target)) (first, last) = (last, first);
        foreach (TextFlowRenderable node in nodes.Cast<TextFlowRenderable>())
        {
            uint start = ReferenceEquals(node, first.Target) ? first.Offset : 0;
            uint end = ReferenceEquals(node, last.Target) ? last.Offset : node.SelectionLength;
            if (ReferenceEquals(first.Target, last.Target) && end < start) (start, end) = (end, start);
            bool owned = touched.TryGetValue(node, out var old) && old is null;
            if (!force && owned && node.HasDocumentProjection(start, end)) continue;
            if (node.PlanDocumentProjection(start, end) is not { } projection) return null;
            plans.Add(node, projection);
        }
        return plans;
    }

    private void ProjectGesture(SelectionGesture selection, Renderable[] nodes, bool remapFocus)
    {
        Renderable first = selection.AnchorTarget, last = selection.ExtentTarget;
        DropExcept(nodes);
        bool forward = ReferenceEquals(nodes[0], first);
        foreach (Renderable node in nodes)
        {
            if (!Eligible(node) || reconcileAgain) return;
            // Keep an existing terminal projection while a frame is pending. A new
            // intermediate participant must wait for its own composed source to present.
            if (node is EmbeddedTerminalRenderable { CanProjectSelection: false }) continue;
            var local = new LocalSelection(ReferenceEquals(node, first) ? new(selection.Anchor) : forward ? StartEdge : EndEdge,
                ReferenceEquals(node, last) ? new(selection.Focus) : forward ? EndEdge : StartEdge,
                ReferenceEquals(node, first) || ReferenceEquals(node, last) ? selection.Behavior : SelectionBehavior.Cell,
                selection.IsDragging);
            bool owned = touched.TryGetValue(node, out var old) && old is not null;
            bool remap = remapFocus && ReferenceEquals(node, last);
            touched[node] = local;
            if (node is TextFlowRenderable text)
            {
                if (!owned || remap || old!.Value with { IsDragging = local.IsDragging } != local)
                    text.ApplyLocalSelection(local, preserveAnchor: owned && ReferenceEquals(node, first));
            }
            else if (node is EditBufferRenderable editor)
            {
                if (!owned || remap || old!.Value.Focus != local.Focus) ApplyEditorGesture(editor, local, owned);
            }
            else if (node is TextTableRenderable table)
            {
                if (!owned || remapFocus || old!.Value with { IsDragging = local.IsDragging } != local)
                    table.ApplyTableSelection(local);
            }
            if ((!owned || old != local) && Eligible(node))
            {
                if (node is ASCIIFontRenderable font) font.ApplyFontSelection(local);
                else node.OnSelectionChanged(local);
            }
        }
    }

    private void ApplyEditorGesture(EditBufferRenderable editor, LocalSelection local, bool update)
    {
        editor.ApplyLocalSelection(local, update);
        if (!Eligible(editor)) return;
        ObserveEditorGesture(editor, local.Behavior, preserveAnchor: update);
    }

    private void ObserveEditorGesture(EditBufferRenderable editor, SelectionBehavior behavior, bool preserveAnchor)
    {
        uint caret = editor.Buffer.CursorPosition.Offset;
        uint start = preserveAnchor ? anchor?.Offset ?? caret : caret;
        // Word/line expansion owns the full native range; a later Shift action can infer its
        // opposite edge from that range rather than re-expanding a stale word/line anchor.
        if (editor.SelectionOccupancy == SelectionOccupancy.Boundary && behavior == SelectionBehavior.Cell)
            editor.RememberSelectionDirection(start, caret);
        anchor = new(editor, start);
        extent = new(editor, caret);
    }

    private void Track(Renderable node) => touched[node] = null;

    private void DropExcept(Renderable[] keep)
    {
        List<Exception> failures = [];
        if (touched.Count == 0) return;
        var retained = new HashSet<Renderable>(keep, ReferenceEqualityComparer.Instance);
        foreach (Renderable node in touched.Keys.ToArray())
        {
            if (retained.Contains(node)) continue;
            touched.Remove(node);
            if (node is TextFlowRenderable text) RenderContext.TryCleanup(text.ResetSelectionProjection, failures);
            else if (node is EditBufferRenderable editor && node.HasNativeNode && !node.IsDisposed)
                RenderContext.TryCleanup(editor.ResetSelectionProjection, failures);
            else if (node is TextTableRenderable table && node.HasNativeNode && !node.IsDisposed)
                RenderContext.TryCleanup(() => table.ApplyTableSelection(null), failures);
            if (!node.IsDisposed && node.HasNativeNode) RenderContext.TryCleanup(() => node.OnSelectionChanged(null), failures);
        }
        RenderContext.ThrowCleanup(failures);
    }

    private (SelectedTextRange[] Ranges, string Text) Observe(Renderable[] nodes)
    {
        var ranges = new List<SelectedTextRange>();
        var copies = new List<string>();
        foreach (Renderable node in nodes)
        {
            if (reconcileAgain) break;
            if (!Eligible(node)) continue;
            var range = node switch { TextFlowRenderable text => text.Selection, EditBufferRenderable edit => edit.View.Selection, _ => null };
            if (range is { } part) ranges.Add(new(node, part.Start, part.End));
            if (node.HasSelection && Eligible(node) && !reconcileAgain && node.GetSelectedText() is { Length: > 0 } copy) copies.Add(copy);
        }
        return (ranges.ToArray(), string.Join('\n', copies));
    }

    private void Publish(SelectedTextRange[] ranges, string selected)
    {
        if (current?.Anchor == anchor && current?.Extent == extent && current?.Gesture == gesture &&
            (current?.SelectedText ?? "") == selected && (current?.Ranges ?? []).SequenceEqual(ranges)) return;
        var change = new SelectionChangedEventArgs(anchor, extent, ranges, gesture, selected);
        lastNotification = change;
        current = anchor is null && gesture is null ? null : change;
        long published = ++version;
        context.RequestRender();
        NotifySubscribers(this, changed, change, () => published != version);
    }

    internal void NotifySubscribers(object sender, EventHandler<SelectionChangedEventArgs>? handlers,
        SelectionChangedEventArgs change, Func<bool> interrupted)
    {
        if (handlers is null) return;
        foreach (EventHandler<SelectionChangedEventArgs> handler in handlers.GetInvocationList())
        {
            if (interrupted() || !context.Session.AcceptsSceneOperations || !ReferenceEquals(lastNotification, change)) return;
            handler(sender, change);
        }
    }

    internal void EditorChanged(EditBufferRenderable editor, bool reset = false, bool occupancyChanged = false)
    {
        if (applying || !Eligible(editor) || !context.Session.AcceptsSceneOperations) return;
        if (!reset && occupancyChanged && gesture is { } active && ReferenceEquals(active.AnchorTarget, editor))
        {
            // Native occupancy updates keep the local endpoints and may move the caret.
            // Adopt the result without replacing the gesture or writing selection again.
            Apply(() => ObserveEditorGesture(editor, active.Behavior, preserveAnchor: true));
            return;
        }
        var range = editor.View.Selection;
        var directed = editor.ObserveSelectionDirection(range);
        if (!reset && gesture is { AnchorTarget: var target } && ReferenceEquals(target, editor) &&
            current?.Ranges.FirstOrDefault().Equals(range is { } part ? new SelectedTextRange(editor, part.Start, part.End) : default) == true &&
            extent?.Offset == editor.Buffer.CursorPosition.Offset) return;
        if (directed is null && !ReferenceEquals(anchor?.Target, editor)) return;
        Apply(() =>
        {
            DiscardGesture();
            anchor = directed is { } ends ? new(editor, ends.Anchor) : null;
            extent = directed is { } pair ? new(editor, pair.Extent) : null;
            if (directed is null) touched.Remove(editor); // Already cleared by the checked editor operation.
            else Track(editor);
        });
    }

    internal void Press(Renderable? target, CellPoint position, Func<bool> interrupted)
    {
        if (applying || dispatchingStart || !context.SelectionGeometryPresented) return;
        long before = version;
        if (target is null || !StartCore(target, position, null, fromPointer: true, interrupted))
            if (!interrupted() && before == version) Reset();
    }

    private bool StartCore(Renderable target, CellPoint position, SelectionBehavior? behavior, bool fromPointer, Func<bool> interrupted)
    {
        if (fromPointer && context.CapturedCore is not null) return false;
        if (!Eligible(target) || !context.SelectionGeometryPresented || !ReferenceEquals(context.HitTest(position), target)) return false;
        var stillCurrent = target.CapturePointerVisibility();
        long eligibility = target.SelectionEligibilityRevision;
        CellPoint local = Local(target, position);
        long geometry = context.SelectionGeometryRevision;
        long before = version;
        bool accepted;
        dispatchingStart = true;
        try { accepted = target.ShouldStartSelection(local); }
        finally { dispatchingStart = false; }
        if (!accepted || !StartTargetCurrent() || before != version) return false;
        if (target is EditBufferRenderable editor)
        {
            if (!editor.IsFocusEligible) return false;
            editor.Focus();
            if (!StartTargetCurrent() || !ReferenceEquals(context.Focused, editor) || before != version) return false;
        }
        if (!StartHitCurrent()) return false;

        long startingGesture = gestureVersion + 1;
        // A new gesture always establishes a new native anchor, even on the last participant.
        Apply(() =>
        {
            anchor = extent = null;
            DiscardGesture();
            DropExcept([]);
            // Old participants and capture-loss handlers may change content, placement or
            // focus. Don't publish a new gesture from the earlier hit in that case.
            if (gestureVersion != startingGesture || !StartTargetCurrent() || !StartHitCurrent() ||
                (fromPointer && context.CapturedCore is not null) ||
                (target is EditBufferRenderable candidate && (!candidate.IsFocusEligible || !ReferenceEquals(context.Focused, candidate))))
            {
                click = null;
                return;
            }
            long? source = GestureSource(target);
            gesture = new(target, local, target, local, behavior ?? NextClick(target, position), true);
            gestureSources = (source, source);
            pointer = position;
            mappedGeometry = geometry;
        });
        if (gestureVersion != startingGesture || gesture is not { } active || !ReferenceEquals(active.AnchorTarget, target)) return false;
        // A subscriber may extend or finish this gesture during initial delivery.
        if (!fromPointer || !active.IsDragging) return true;
        if (!StartTargetCurrent() || context.CapturedCore is not null)
        {
            Finish();
            return false;
        }
        pointerOwner = target;
        context.SetCaptured(target);
        if (ReferenceEquals(context.CapturedCore, target)) UpdateAutoScroll();
        else Finish();
        return true;

        bool StartTargetCurrent() => !interrupted() && context.Session.AcceptsSceneOperations &&
            eligibility == target.SelectionEligibilityRevision && stillCurrent() && Eligible(target);
        bool StartHitCurrent() => geometry == context.SelectionGeometryRevision && context.SelectionGeometryPresented &&
            target is not EmbeddedTerminalRenderable { SelectionContentPresented: false } &&
            ReferenceEquals(context.HitTest(position), target);
    }

    private SelectionBehavior NextClick(Renderable target, CellPoint position)
    {
        var clock = context.ResourceContext.Native.State.Clock;
        long now = clock.GetTimestamp();
        SelectionBehavior next = SelectionBehavior.Cell;
        if (click is { } last && ReferenceEquals(target, last.Target) && clock.GetElapsedTime(last.Timestamp, now).TotalMilliseconds <= 500 &&
            Math.Abs((long)position.X - last.Point.X) <= 1 && Math.Abs((long)position.Y - last.Point.Y) <= 1)
            next = last.Behavior == SelectionBehavior.Cell ? SelectionBehavior.Word : SelectionBehavior.Line;
        click = (target, position, now, next);
        return next;
    }

    internal bool OwnsPointer(Renderable target) => ReferenceEquals(pointerOwner, target);

    internal void Drag(CellPoint position) { if (!applying && !dispatchingStart) RequestMove(position, finishDragging: false); }

    internal void Release(CellPoint position, bool extend)
    {
        if (applying || dispatchingStart) return;
        long startingGesture = gestureVersion;
        if (extend) Move(position);
        if (startingGesture == gestureVersion) Finish(releaseCapture: false);
    }

    private bool Move(CellPoint position)
    {
        if (gesture is not { IsDragging: true } active) return false;
        if (ProjectionInvalidated()) { Reset(); return false; }
        if (pointer != position) click = null;
        pointer = position;
        if (!context.SelectionGeometryPresented || active.AnchorTarget is EmbeddedTerminalRenderable { SelectionContentPresented: false })
            return false;
        Renderable? hit = context.HitTest(position);
        if (active.AnchorTarget is EditBufferRenderable editor)
        {
            position = Clamp(position, editor.PaintBoxCore.Cells);
            foreach (var (_, scroll) in ScrollAncestors(active)) position = Clamp(position, scroll.Viewport);
            hit = ReferenceEquals(context.HitTest(position), editor) ? editor : null;
        }
        else if (!Eligible(hit) || hit is EditBufferRenderable)
        {
            var candidate = ScrollAncestors(active, hit).FirstOrDefault();
            if (candidate.Node is not null)
            {
                position = Clamp(position, candidate.Scroll.Viewport);
                hit = context.HitTest(position);
                if (hit?.AncestorChain().Contains(candidate.Node) != true) hit = null;
            }
        }
        if (!Eligible(hit) && active.AnchorTarget is TextTableRenderable table && ReferenceEquals(active.ExtentTarget, table) &&
            (hit is null || table.AncestorChain().Contains(hit)) && context.Root.PaintBoxCore.Cells.Contains(position))
            hit = table; // The table can extend its grid/column drag through blank viewport cells.
        if (hit is EmbeddedTerminalRenderable { SelectionContentPresented: false }) return false;
        if (Eligible(hit) && (hit is not EditBufferRenderable || ReferenceEquals(hit, active.AnchorTarget)))
        {
            var next = active with { ExtentTarget = hit!, Focus = Local(hit!, position) };
            gesture = next;
            gestureSources.Extent = GestureSource(hit!);
            long geometry = context.SelectionGeometryRevision;
            bool remap = mappedGeometry != geometry;
            mappedGeometry = geometry;
            Apply(static () => { }, remapFocus: remap);
        }
        UpdateAutoScroll();
        return true;
    }

    private static CellPoint Local(Renderable node, CellPoint point)
    {
        CellRect box = node.PaintBoxCore.Cells;
        return new(checked(point.X - box.X), checked(point.Y - box.Y));
    }

    private static CellPoint Clamp(CellPoint point, CellRect box) => box.Width <= 0 || box.Height <= 0 ? point :
        new(Math.Clamp(point.X, box.X, box.X + box.Width - 1), Math.Clamp(point.Y, box.Y, box.Y + box.Height - 1));

    private static IEnumerable<(Renderable Node, SelectionScroller Scroll)> ScrollAncestors(SelectionGesture active, Renderable? hit = null)
    {
        var path = active.AnchorTarget is EditBufferRenderable ? active.AnchorTarget.AncestorChain()
            : (hit?.AncestorChain() ?? []).Concat(active.ExtentTarget.AncestorChain()).Concat(active.AnchorTarget.AncestorChain());
        foreach (Renderable node in path.Distinct<Renderable>(ReferenceEqualityComparer.Instance))
        {
            if (!node.IsPointerEligible || node.GetSelectionScroller() is not { } scroll) continue;
            CellRect viewport = scroll.Viewport;
            // A nested scroller can extend past its ancestor's viewport. Use the visible
            // scroll edge for direction and sampling; only the native hit can name a target.
            for (Renderable? parent = node.StructuralParent; parent is not null; parent = parent.StructuralParent)
                if (parent.GetSelectionScroller() is { } outer) viewport = IntersectViewports(viewport, outer.Viewport);
            if (viewport is { Width: > 0, Height: > 0 }) yield return (node, scroll with { Viewport = viewport });
        }
    }

    private static CellRect IntersectViewports(CellRect inner, CellRect outer)
    {
        int x = Math.Max(inner.X, outer.X), y = Math.Max(inner.Y, outer.Y);
        long right = Math.Min((long)inner.X + inner.Width, (long)outer.X + outer.Width);
        long bottom = Math.Min((long)inner.Y + inner.Height, (long)outer.Y + outer.Height);
        return new(x, y, (int)Math.Max(0, right - x), (int)Math.Max(0, bottom - y));
    }

    private (SelectionScroller Scroll, int X, int Y)? ScrollTarget()
    {
        if (pointerOwner is null || gesture is not { IsDragging: true } active) return null;
        foreach (var (_, scroll) in ScrollAncestors(active, context.HitTest(pointer)))
        {
            var bounds = scroll.Viewport;
            int x = scroll.Left && pointer.X < bounds.X ? -1 : scroll.Right && pointer.X >= (long)bounds.X + bounds.Width ? 1 : 0;
            int y = scroll.Up && pointer.Y < bounds.Y ? -1 : scroll.Down && pointer.Y >= (long)bounds.Y + bounds.Height ? 1 : 0;
            if (x != 0 || y != 0) return (scroll, x, y);
        }
        return null;
    }

    private void UpdateAutoScroll()
    {
        if (ScrollTarget() is null) { StopAutoScroll(); return; }
        autoScroll ??= context.RegisterLive(pointerOwner, Tick, this);
    }

    private void Tick(TimeSpan elapsed)
    {
        if (ScrollTarget() is not { } target) { StopAutoScroll(); return; }
        scrollCells += Math.Clamp(elapsed.TotalSeconds, 0, 0.1) * 20;
        int cells = (int)scrollCells;
        scrollCells -= cells;
        if (cells > 0) target.Scroll.Scroll(target.X * cells, target.Y * cells);
    }

    internal void Presented()
    {
        if (resolvingPresentation) return;
        long startingGesture = gestureVersion;
        long update = updateVersion;
        bool finish = pendingFinishUpdate == update;
        // Move publishes changes synchronously. A listener can request another update
        // at the same cell or against a later frame, and that request owns its finish.
        resolvingPresentation = true;
        try
        {
            if (Move(pointer) && finish && IsCurrentUpdate(startingGesture, update)) Finish();
        }
        finally { resolvingPresentation = false; }
    }

    internal void EditorScrolled(EditBufferRenderable editor)
    {
        if (gesture is { IsDragging: true } active && ReferenceEquals(active.AnchorTarget, editor) &&
            touched.TryGetValue(editor, out var local) && local is { } selection)
            Apply(() => ApplyEditorGesture(editor, selection, update: true));
    }

    private void StopAutoScroll()
    {
        if (autoScroll is null) return;
        autoScroll = null;
        scrollCells = 0;
        context.ReleaseLive(this);
    }

    private void ReleasePointer()
    {
        Renderable? previous = pointerOwner;
        pointerOwner = null;
        StopAutoScroll();
        if (previous is not null && ReferenceEquals(context.CapturedCore, previous)) context.SetCaptured(null);
    }

    internal void Finish(bool releaseCapture = true)
    {
        pendingFinishUpdate = null;
        if (gesture is { IsDragging: true } active) gesture = active with { IsDragging = false };
        if (releaseCapture) ReleasePointer();
        Reconcile();
    }

    internal void CaptureLost(Renderable? previous)
    {
        if (previous is not null && ReferenceEquals(previous, pointerOwner))
        {
            pointerOwner = null;
            pendingFinishUpdate = null;
            StopAutoScroll();
            if (gesture is { } active) gesture = active with { IsDragging = false };
            Reconcile();
        }
    }

    internal void Retire()
    {
        StopAutoScroll();
        ClearManagedState();
        List<Exception> failures = [];
        foreach (TextFlowRenderable text in touched.Keys.OfType<TextFlowRenderable>())
            RenderContext.TryCleanup(text.ResetBoundSelectionProjection, failures);
        touched.Clear();
        RenderContext.ThrowCleanup(failures);
    }

    internal void DiscardAfterOwnerExit()
    {
        ClearManagedState();
        touched.Clear();
    }

    private void ClearManagedState()
    {
        pointerOwner = null;
        pendingFinishUpdate = null;
        autoScroll = null;
        anchor = extent = null;
        gesture = null;
        current = null;
        lastNotification = null;
        click = null;
        changed = null;
    }
}
