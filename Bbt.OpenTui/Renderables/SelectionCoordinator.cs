using Bbt.OpenTui.Input;

namespace Bbt.OpenTui.Renderables;

/// <summary>A directed endpoint owned by a text widget. Offset is a native document display position,
/// including logical newlines, never a UTF-16 index. Ranges are half-open.</summary>
public readonly record struct SelectionEndpoint(Renderable Target, uint Offset);

public readonly record struct SelectedTextRange(Renderable Target, uint Start, uint End);

public sealed class SelectionChangedEventArgs : EventArgs
{
    internal SelectionChangedEventArgs(SelectionEndpoint? anchor, SelectionEndpoint? extent, IReadOnlyList<SelectedTextRange> ranges)
        => (Anchor, Extent, Ranges) = (anchor, extent, ranges);
    public SelectionEndpoint? Anchor { get; }
    public SelectionEndpoint? Extent { get; }
    public IReadOnlyList<SelectedTextRange> Ranges { get; }
}

/// <summary>One context's text selection. Native views project these ranges; editor-local view operations
/// are adopted into this same coordinator. Read-only nodes use tree preorder, separated by LF on extraction.
/// Editors own an exclusive local selection and never join a read-only multi-node range.</summary>
public sealed class SelectionCoordinator
{
    private readonly RenderContext context;
    private SelectionEndpoint? anchor, extent;
    private SelectedTextRange[] ranges = [];
    // Projection cache only, never an authoritative range: content rebuilds can invalidate
    // the native projection even when the directed document endpoints are unchanged.
    private readonly Dictionary<Renderable, long> projectedRevisions = new(ReferenceEqualityComparer.Instance);
    private string selectedText = "";
    private bool applying;
    private Renderable? dragOwner;
    private CellPoint pointer;
    private IDisposable? autoScroll;
    private double scrollCells;

    internal SelectionCoordinator(RenderContext context) => this.context = context;

    public SelectionEndpoint? Anchor { get { context.VerifyAccess(); return anchor; } }
    public SelectionEndpoint? Extent { get { context.VerifyAccess(); return extent; } }
    public bool IsDragging { get { context.VerifyAccess(); return dragOwner is not null; } }
    public IReadOnlyList<SelectedTextRange> Ranges { get { context.VerifyAccess(); return Array.AsReadOnly(ranges); } }
    public event EventHandler<SelectionChangedEventArgs>? Changed;

    /// <summary>Copies native text ranges, preserving logical newlines but inserting none for soft wraps.
    /// A single LF separates participating read-only nodes, independent of drag direction or paint Z order.</summary>
    public string GetSelectedText() { context.CheckMutable(); Refresh(); return selectedText; }

    public void Set(SelectionEndpoint anchor, SelectionEndpoint extent)
    {
        context.CheckMutable();
        Validate(anchor); Validate(extent);
        if ((anchor.Target is EditBufferRenderable || extent.Target is EditBufferRenderable)
            && !ReferenceEquals(anchor.Target, extent.Target))
            throw new ArgumentException("Editor selections must stay within one editor.");
        EndDrag();
        Store(anchor, extent);
    }

    public void Clear()
    {
        context.CheckMutable();
        EndDrag();
        Store(null, null);
    }

    private void Validate(SelectionEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint.Target);
        if (!ReferenceEquals(endpoint.Target.Context, context) || !Eligible(endpoint.Target))
            throw new ArgumentException("Selection endpoints must be selectable, visible text widgets attached to this context.");
        if (endpoint.Offset > endpoint.Target.SelectionLength) throw new ArgumentOutOfRangeException(nameof(endpoint));
    }

    private static bool Eligible(Renderable node) => !node.IsDisposed && node.IsEffectivelyVisible && node.SupportsSelection;

    private IEnumerable<Renderable> TextNodes(Renderable node)
    {
        if (Eligible(node)) yield return node;
        foreach (Renderable child in node.StructuralChildren)
            foreach (Renderable text in TextNodes(child)) yield return text;
    }

    private void Store(SelectionEndpoint? nextAnchor, SelectionEndpoint? nextExtent)
    {
        bool changed = anchor != nextAnchor || extent != nextExtent;
        anchor = nextAnchor; extent = nextExtent;
        Refresh(changed);
    }

    internal void Refresh(bool changed = false)
    {
        if (applying) return;
        applying = true;
        try
        {
            List<SelectedTextRange> next = [];
            if (anchor is { } a && extent is { } e)
            {
                if (!Eligible(a.Target) || !Eligible(e.Target))
                {
                    EndDrag(); anchor = extent = null; changed = true;
                }
                else
                {
                    anchor = a = a with { Offset = Math.Min(a.Offset, a.Target.SelectionLength) };
                    extent = e = e with { Offset = Math.Min(e.Offset, e.Target.SelectionLength) };
                    if (ReferenceEquals(a.Target, e.Target))
                        next.Add(new(a.Target, Math.Min(a.Offset, e.Offset), Math.Max(a.Offset, e.Offset)));
                    else
                    {
                        Renderable[] nodes = TextNodes(context.Root).Where(node => node is not EditBufferRenderable).ToArray();
                        int first = Array.IndexOf(nodes, a.Target), last = Array.IndexOf(nodes, e.Target);
                        if (first > last) { (first, last) = (last, first); (a, e) = (e, a); }
                        for (int i = first; i <= last; i++)
                            next.Add(new(nodes[i], i == first ? a.Offset : 0, i == last ? e.Offset : nodes[i].SelectionLength));
                    }
                }
            }
            SelectedTextRange[] current = next.ToArray();
            string text = string.Join("\n", current.Where(range => range.Start < range.End)
                .Select(range => range.Target.ExtractSelection(range.Start, range.End)));
            changed |= !ranges.SequenceEqual(current) || selectedText != text;
            foreach (SelectedTextRange previous in ranges)
                if (!current.Any(range => ReferenceEquals(range.Target, previous.Target)))
                {
                    if (!previous.Target.IsDisposed) previous.Target.ProjectSelection(null);
                    projectedRevisions.Remove(previous.Target);
                }
            foreach (SelectedTextRange range in current)
                if (!ranges.Contains(range) || !projectedRevisions.TryGetValue(range.Target, out long projected)
                    || projected != range.Target.SelectionRevision)
                {
                    range.Target.ProjectSelection(range);
                    projectedRevisions[range.Target] = range.Target.SelectionRevision;
                }
            ranges = current;
            selectedText = text;
        }
        finally { applying = false; }
        if (!changed) return;
        context.RequestRender();
        Changed?.Invoke(this, new(anchor, extent, Array.AsReadOnly(ranges)));
    }

    internal void EditorSelectionChanged(EditBufferRenderable editor, bool force = false)
    {
        if (applying || editor.IsDisposed) return;
        (uint Start, uint End)? native = editor.View.Selection;
        SelectedTextRange? projected = ranges.Where(range => ReferenceEquals(range.Target, editor)).Cast<SelectedTextRange?>().FirstOrDefault();
        if (!force && projected is { } expected && (native is { } actual
            ? expected.Start == actual.Start && expected.End == actual.End
            : expected.Start == expected.End && editor.Buffer.CursorPosition.Offset == expected.End)) return;
        if (native is { } selection && Eligible(editor))
            Store(new(editor, selection.Start), new(editor, selection.End));
        else if (ReferenceEquals(anchor?.Target, editor)) Store(null, null);
    }

    internal void ExtendEditor(EditBufferRenderable editor, uint fallbackAnchor, uint current)
    {
        if (!Eligible(editor))
        {
            // Detached/hidden editors still support public local editing. There is no context-owned
            // endpoint until attachment; infer direction from the native range and pre-movement caret.
            uint localAnchor = editor.View.Selection is { } local
                ? fallbackAnchor == local.Start ? local.End : local.Start : fallbackAnchor;
            editor.View.Select(Math.Min(localAnchor, current), Math.Max(localAnchor, current),
                editor.View.SelectionBackground, editor.View.SelectionForeground);
            return;
        }
        // Edits/caret operations can precede the next native-event drain. A prior collapsed
        // selection is an anchor only while its extent is still the pre-movement caret.
        uint start = ReferenceEquals(anchor?.Target, editor) && extent?.Offset == fallbackAnchor ? anchor.Value.Offset : fallbackAnchor;
        Store(new(editor, start), new(editor, current));
    }

    internal void TargetUnavailable(Renderable node)
    {
        if (ReferenceEquals(anchor?.Target, node) || ReferenceEquals(extent?.Target, node)) Clear();
    }

    internal void HandlePointer(Renderable target, PointerEventArgs input)
    {
        if (input.Kind == PointerEventKind.Down && input.Button == MouseButton.Left)
        {
            Clear();
            if (!Eligible(target) || !VisibleBounds(target).Contains(input.Position)) return;
            pointer = input.Position;
            uint offset = target.SelectionOffsetAt(pointer);
            Store(new(target, offset), new(target, offset));
            if (!Eligible(target) || anchor?.Target != target) return; // A change observer may remove the target.
            if (target is EditBufferRenderable editor)
            {
                editor.Focus();
                if (!Eligible(target) || anchor?.Target != target) return;
                editor.Buffer.SetCursorByOffset(offset);
            }
            dragOwner = target;
            context.SetCaptured(target);
        }
        else if (ReferenceEquals(target, dragOwner))
        {
            if (input.Kind == PointerEventKind.Drag && input.Button == MouseButton.Left)
            { pointer = input.Position; UpdateDrag(); UpdateAutoScroll(); }
            else if (input.Kind == PointerEventKind.Up && input.Button is MouseButton.Left or MouseButton.None)
            { pointer = input.Position; UpdateDrag(); EndDrag(releaseCapture: false); }
        }
    }

    private static CellRect VisibleBounds(Renderable node)
    {
        CellRect bounds = node.SelectionBounds;
        foreach (Renderable ancestor in node.AncestorChain().Skip(1))
            if (ancestor is ScrollBoxRenderable scroll) bounds = TextSelectionGeometry.Intersect(bounds, scroll.Viewport.Bounds);
            else if (ancestor.Layout.Overflow != Layout.Overflow.Visible || ReferenceEquals(ancestor, node.Context.Root))
                bounds = TextSelectionGeometry.Intersect(bounds, ancestor.Bounds);
        return bounds;
    }

    private void UpdateDrag()
    {
        if (dragOwner is null || anchor is null) return;
        Renderable? target;
        if (dragOwner is EditBufferRenderable) target = dragOwner;
        else
        {
            Renderable? hit = context.HitTest(pointer);
            target = hit is not null && hit is not EditBufferRenderable && Eligible(hit) && VisibleBounds(hit).Contains(pointer)
                ? hit : TextNodes(context.Root).Where(node => node is not EditBufferRenderable)
                    .Select(node => (Node: node, Bounds: VisibleBounds(node)))
                    .Where(item => item.Bounds.Width > 0 && item.Bounds.Height > 0)
                    .OrderBy(item => Distance(item.Bounds, pointer)).Select(item => item.Node).FirstOrDefault();
        }
        if (target is null) return;
        CellRect visible = VisibleBounds(target);
        if (visible.Width <= 0 || visible.Height <= 0) { EndDrag(); return; }
        CellPoint clamped = new(Math.Clamp(pointer.X, visible.X, visible.X + visible.Width),
            Math.Clamp(pointer.Y, visible.Y, visible.Y + visible.Height - 1));
        uint offset = target.SelectionOffsetAt(clamped);
        if (target is EditBufferRenderable editor) editor.Buffer.SetCursorByOffset(offset);
        Store(anchor, new(target, offset));
    }

    private static (long Vertical, long Horizontal) Distance(CellRect bounds, CellPoint point)
    {
        long dx = Math.Max(bounds.X - (long)point.X, Math.Max(0, (long)point.X - bounds.X - bounds.Width + 1));
        long dy = Math.Max(bounds.Y - (long)point.Y, Math.Max(0, (long)point.Y - bounds.Y - bounds.Height + 1));
        return (dy, dx);
    }

    private (Renderable Owner, int X, int Y)? ScrollTarget()
    {
        if (dragOwner is null) return null;
        if (dragOwner is EditBufferRenderable editor && editor.View.Viewport is { } viewport)
        {
            CellRect bounds = VisibleBounds(editor);
            int x = pointer.X < bounds.X ? -1 : pointer.X >= bounds.X + bounds.Width ? 1 : 0;
            int y = pointer.Y < bounds.Y ? -1 : pointer.Y >= bounds.Y + bounds.Height ? 1 : 0;
            int maxY = Math.Max(0, editor.View.TotalVirtualLineCount - viewport.Height);
            long maxX = Math.Max(0, (long)editor.View.GetLogicalLineInfo().Select(line => line.Width).DefaultIfEmpty().Max() - viewport.Width);
            if (editor.WrapMode != Text.WrapMode.None || (x < 0 ? viewport.X == 0 : viewport.X >= maxX)) x = 0;
            if (y < 0 ? viewport.Y == 0 : viewport.Y >= maxY) y = 0;
            if (x != 0 || y != 0) return (editor, x, y);
        }
        IEnumerable<Renderable> chain = (extent?.Target ?? dragOwner).AncestorChain().Concat(dragOwner.AncestorChain());
        foreach (ScrollBoxRenderable box in chain.OfType<ScrollBoxRenderable>().Distinct())
        {
            CellRect bounds = TextSelectionGeometry.Intersect(VisibleBounds(box), box.Viewport.Bounds);
            if (bounds.Width <= 0 || bounds.Height <= 0) continue;
            int x = pointer.X < bounds.X ? -1 : pointer.X >= bounds.X + bounds.Width ? 1 : 0;
            int y = pointer.Y < bounds.Y ? -1 : pointer.Y >= bounds.Y + bounds.Height ? 1 : 0;
            if (!box.ScrollX || (x < 0 ? box.ScrollLeft == 0 : box.ScrollLeft >= box.HorizontalScrollBar.Maximum)) x = 0;
            if (!box.ScrollY || (y < 0 ? box.ScrollTop == 0 : box.ScrollTop >= box.VerticalScrollBar.Maximum)) y = 0;
            if (x != 0 || y != 0) return (box, x, y);
        }
        return null;
    }

    private void UpdateAutoScroll()
    {
        if (ScrollTarget() is null) { StopAutoScroll(); return; }
        autoScroll ??= context.RegisterLive(dragOwner, Tick, this);
    }

    private void Tick(TimeSpan elapsed)
    {
        if (ScrollTarget() is not { } target) { StopAutoScroll(); return; }
        // 20 cells/sec, at most two cells per frame, even after a long pause. No timers or background tree access.
        scrollCells += Math.Clamp(elapsed.TotalSeconds, 0, 0.1) * 20;
        int cells = (int)scrollCells;
        scrollCells -= cells;
        if (cells > 0)
        {
            if (target.Owner is ScrollBoxRenderable box) box.ScrollBy(target.X * cells, target.Y * cells);
            else if (target.Owner is EditBufferRenderable editor && editor.View.Viewport is { } viewport)
            {
                int maxX = (int)Math.Min(int.MaxValue, Math.Max(0, (long)editor.View.GetLogicalLineInfo()
                    .Select(line => line.Width).DefaultIfEmpty().Max() - viewport.Width));
                editor.View.SetViewport(Math.Clamp(viewport.X + target.X * cells, 0, maxX), Math.Clamp(viewport.Y + target.Y * cells,
                    0, Math.Max(0, editor.View.TotalVirtualLineCount - viewport.Height)), viewport.Width, viewport.Height);
                UpdateDrag();
                editor.RequestRender();
            }
        }
        UpdateAutoScroll();
    }

    internal void AfterLayout()
    {
        if (dragOwner is not null) { UpdateDrag(); UpdateAutoScroll(); }
        Refresh();
    }

    private void StopAutoScroll() { autoScroll?.Dispose(); autoScroll = null; scrollCells = 0; }

    internal void EndDrag(bool releaseCapture = true)
    {
        Renderable? previous = dragOwner;
        dragOwner = null;
        StopAutoScroll();
        if (releaseCapture && previous is not null && ReferenceEquals(context.CapturedCore, previous)) context.SetCaptured(null);
    }

    internal void CaptureLost(Renderable? previous)
    {
        if (ReferenceEquals(previous, dragOwner)) EndDrag();
    }
}
