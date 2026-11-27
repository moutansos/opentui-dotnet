using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Renderables;

internal readonly record struct DocumentSelectionProjection(uint Start, uint End, LocalSelection? Local);

/// <summary>Shared observations and viewport-local selection for a native text leaf.</summary>
public abstract unsafe class TextFlowRenderable : Renderable, ILineInfoProvider
{
    private Color? selectionBackground = Color.Rgb(0x26, 0x4f, 0x78), selectionForeground = Color.White;
    private long? boundProjectionRevision;
    private long documentMapping, projectedMapping;
    private (uint Start, uint End, (uint Start, uint End)? NativeRange, long Mapping)? documentProjection;

    private protected TextFlowRenderable(RenderContext context, string? id, uint kind,
        Action<Renderable, NativeRegistration>? initialize = null, Action<Renderable>? abortInitialization = null)
        : base(context, id, kind, initialize: initialize, abortInitialization: abortInitialization) { }
    protected override bool CanHaveChildren => false;
    private protected abstract TextBufferView? BoundView { get; }
    private protected abstract (double X, double Y) ReadScroll();
    private protected abstract void ApplyScroll(double x, double y, int viewportWidth, int viewportHeight);
    private protected override bool SelectableByDefault => true;
    internal uint SelectionLength => checked(TextLength + Math.Max(1u, LineCount) - 1);
    internal bool HasSelectionView => BoundView?.IsLive != false;
    internal bool ProjectionOverwritten => BoundView is { } view && boundProjectionRevision is { } revision && view.SelectionRevision != revision;
    internal bool GestureDocumentChanged => documentMapping != projectedMapping;

    internal void MarkDocumentMappingChanged()
    {
        documentMapping++;
        if (IsPointerEligible && SelectableCore) Context.MarkSelectionGeometryChanged();
    }

    public abstract TextAlign TextAlign { get; set; }
    public abstract WrapMode WrapMode { get; set; }
    public abstract bool Truncate { get; set; }

    /// <summary>Native plain text, with logical line endings normalized to LF.</summary>
    public string PlainText => Read(() => BoundView is { } view ? view.Document.Text : ReadText(selected: false));
    /// <summary>Unwrapped display columns including tab expansion, excluding logical newlines.</summary>
    public uint TextLength => Read(() => BoundView is { } view ? view.Document.DisplayLength : Info().text_length);
    public uint LineCount => Read(() => BoundView is { } view ? view.Document.LineCount : Info().line_count);
    public int VirtualLineCount => Read(() => BoundView is { } view ? view.VirtualLineCount : checked((int)Info().virtual_line_count));

    public IReadOnlyList<TextLineInfo> GetLogicalLineInfo() => Read(() => ReadLines(0, int.MaxValue));

    /// <summary>Rows in the vertically visible window; columns and source row indices remain document-relative.</summary>
    public IReadOnlyList<TextLineInfo> GetLineInfo() => Read(() => BoundView is { } view ? view.GetLineInfo() :
        ReadLines((int)ReadScroll().Y, ViewportSize().Height));

    public IReadOnlyList<uint> GetLineSources(int startLine, int lineCount) => Read(() =>
    {
        ArgumentOutOfRangeException.ThrowIfNegative(startLine);
        ArgumentOutOfRangeException.ThrowIfNegative(lineCount);
        IReadOnlyList<TextLineInfo> lines = ReadLines(startLine, lineCount);
        uint[] sources = new uint[lines.Count];
        for (int i = 0; i < sources.Length; i++) sources[i] = lines[i].SourceLine;
        return Array.AsReadOnly(sources);
    });

    /// <summary>Longest unwrapped line in display columns.</summary>
    public uint ScrollWidth => Read(() => BoundView is { } view ? view.Measure(0, 0).MaximumWidth : Info().width_cols_max);
    /// <summary>Content extent in virtual rows, independent of vertical clipping.</summary>
    public int ScrollHeight => VirtualLineCount;
    public double MaxScrollX => Read(() => HorizontalScroll ? MaximumOffset(ScrollWidth, ViewportSize().Width) : 0);
    public double MaxScrollY => Read(() => MaximumOffset(ScrollHeight, ViewportSize().Height));

    /// <summary>Accepted horizontal offset. Paint truncates fractions to display cells.</summary>
    public double ScrollX { get => Read(() => ReadScroll().X); set => ChangeScroll(value, null); }
    /// <summary>Accepted vertical offset. Paint truncates fractions to virtual rows.</summary>
    public double ScrollY { get => Read(() => ReadScroll().Y); set => ChangeScroll(null, value); }
    public void ScrollTo(double x, double y) => ChangeScroll(x, y);

    private bool HorizontalScroll => WrapMode == WrapMode.None && !Truncate;
    private static double MaximumOffset(double extent, int viewportSize) => Math.Clamp(extent - viewportSize, 0, int.MaxValue - viewportSize);

    private void ChangeScroll(double? x, double? y) => Mutate(() =>
    {
        if (x.HasValue && !double.IsFinite(x.Value)) throw new ArgumentOutOfRangeException(nameof(x));
        if (y.HasValue && !double.IsFinite(y.Value)) throw new ArgumentOutOfRangeException(nameof(y));
        var (oldX, oldY) = ReadScroll();
        var (width, height) = ViewportSize();
        double nextX = x.HasValue ? Math.Clamp(x.Value, 0, HorizontalScroll ? MaximumOffset(ScrollWidth, width) : 0) : oldX;
        double nextY = y.HasValue ? Math.Clamp(y.Value, 0, MaximumOffset(ScrollHeight, height)) : oldY;
        if (nextX == oldX && nextY == oldY) return;
        ApplyScroll(nextX, nextY, width, height);
        Context.MarkSelectionGeometryChanged();
    });

    // At offset-write time use the checked paint observation, not requested Layout and
    // not a managed viewport synchronized on geometry notifications. Native prepares size.
    private protected (int Width, int Height) ViewportSize()
    {
        var layout = GetLayout(LayoutObservation.Paint).Local;
        return (checked((int)layout.Width), checked((int)layout.Height));
    }

    /// <summary>Background for the next local selection. Null selects native reverse colors and ignores <see cref="SelectionForeground"/>.</summary>
    public Color? SelectionBackground { get => Read(() => selectionBackground); set => Mutate(() => selectionBackground = value); }
    /// <summary>Foreground for the next local selection; used only when <see cref="SelectionBackground"/> is set.</summary>
    public Color? SelectionForeground { get => Read(() => selectionForeground); set => Mutate(() => selectionForeground = value); }

    /// <summary>Half-open native display-column offsets; each logical newline counts as one position.</summary>
    public (uint Start, uint End)? Selection => Read<(uint Start, uint End)?>(() =>
    {
        FlushTextProperties();
        if (BoundView is { } view) return view.Selection;
        var owner = Context.ResourceContext.Native.State;
        var node = NodeHandle(owner);
        ulong packed;
        owner.Check(Native.ot_scene_get_text_selection(owner.Pointer, &node, &packed), "ot_scene_get_text_selection", node);
        return packed == ulong.MaxValue ? null : ((uint)(packed >> 32), (uint)packed);
    });

    public override bool HasSelection => Selection.HasValue;
    public override string GetSelectedText() => Read(() => BoundView is { } view ? view.GetSelectedText() : ReadText(selected: true));

    /// <summary>Occupancy of a native cell drag. ABI 2 owned Text supports Cell only; bound views support both modes.</summary>
    public SelectionOccupancy SelectionOccupancy
    {
        get => Read(() => BoundView?.SelectionOccupancy ?? SelectionOccupancy.Cell);
        set => Mutate(() =>
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (BoundView is { } view) view.SelectionOccupancy = value;
            else if (value != SelectionOccupancy.Cell)
                throw new NotSupportedException("The scene Text ABI does not expose boundary occupancy.");
            Context.Selection.Reconcile();
            Context.Invalidate();
        });
    }

    /// <summary>Starts a native selection using viewport-local cell columns and virtual rows.</summary>
    public bool SetLocalSelection(int anchorX, int anchorY, int focusX, int focusY, SelectionBehavior behavior = SelectionBehavior.Cell) =>
        ChangeSelection(OT_SCENE_TEXT_SELECTION_SET, anchorX, anchorY, focusX, focusY, behavior);

    /// <summary>Updates the native extent, preserving the original document anchor when there is one.</summary>
    public bool UpdateLocalSelection(int anchorX, int anchorY, int focusX, int focusY, SelectionBehavior behavior = SelectionBehavior.Cell) =>
        ChangeSelection(OT_SCENE_TEXT_SELECTION_UPDATE, anchorX, anchorY, focusX, focusY, behavior);

    public void ClearSelection() => ChangeSelection(OT_SCENE_TEXT_SELECTION_RESET, 0, 0, 0, 0, SelectionBehavior.Cell);

    private bool ChangeSelection(uint operation, int ax, int ay, int fx, int fy, SelectionBehavior behavior) => Mutate(() =>
    {
        if (!Enum.IsDefined(behavior)) throw new ArgumentOutOfRangeException(nameof(behavior));
        Context.Selection.CheckLocalSelectionWrite(this);
        bool changed = WriteSelection(operation, new(ax, ay), new(fx, fy), behavior);
        Context.Invalidate();
        ForgetSelectionProjection();
        Context.Selection.LocalSelectionWritten(this);
        return changed;
    });

    private bool WriteSelection(uint operation, CellPoint anchor, CellPoint focus, SelectionBehavior behavior)
    {
        FlushTextProperties();
        bool changed;
        if (BoundView is { } view)
        {
            var options = operation == OT_SCENE_TEXT_SELECTION_RESET ? TextAbi.Selection(OT_SELECT_VIEWPORT_RESET) :
                TextAbi.LocalSelection(operation == OT_SCENE_TEXT_SELECTION_UPDATE, anchor.X, anchor.Y, focus.X, focus.Y,
                    selectionBackground, selectionForeground, behavior);
            changed = view.SelectForScene(options);
        }
        else
        {
            var native = ot_scene_text_selection_options.Init();
            native.operation = operation;
            native.behavior = (uint)behavior;
            native.anchor_x = anchor.X; native.anchor_y = anchor.Y; native.focus_x = focus.X; native.focus_y = focus.Y;
            if (operation != OT_SCENE_TEXT_SELECTION_RESET)
            {
                if (selectionBackground is { } bg) { native.flags |= OT_SCENE_TEXT_SELECTION_BACKGROUND; OptimizedBuffer.Pack(native.background, bg); }
                if (selectionForeground is { } fg) { native.flags |= OT_SCENE_TEXT_SELECTION_FOREGROUND; OptimizedBuffer.Pack(native.foreground, fg); }
            }
            var owner = Context.ResourceContext.Native.State;
            var node = NodeHandle(owner);
            uint updated;
            owner.Check(Native.ot_scene_set_text_selection(owner.Pointer, &node, &native, &updated), "ot_scene_set_text_selection", node);
            changed = updated != 0;
        }
        return changed;
    }

    internal void ResetSelectionProjection()
    {
        if (BoundView is not null) ResetBoundSelectionProjection();
        else if (HasNativeNode && !IsDisposed) WriteSelection(OT_SCENE_TEXT_SELECTION_RESET, default, default, SelectionBehavior.Cell);
        ForgetSelectionProjection();
    }

    // The checked view may outlive the node/Session. Use only its independent handle, and
    // release the projection only if a later application write hasn't taken it over.
    internal void ResetBoundSelectionProjection()
    {
        if (BoundView is { IsLive: true } view && boundProjectionRevision == view.SelectionRevision)
            view.SelectForScene(TextAbi.Selection(OT_SELECT_VIEWPORT_RESET));
        boundProjectionRevision = null;
    }

    private void ForgetSelectionProjection()
    {
        boundProjectionRevision = null;
        documentProjection = null;
    }

    internal void ApplyLocalSelection(LocalSelection selection, bool preserveAnchor)
    {
        WriteSelection(preserveAnchor ? OT_SCENE_TEXT_SELECTION_UPDATE : OT_SCENE_TEXT_SELECTION_SET,
            Resolve(selection.Anchor), Resolve(selection.Focus), selection.Behavior);
        boundProjectionRevision = BoundView?.SelectionRevision;
        projectedMapping = documentMapping;
        documentProjection = null;
    }

    private CellPoint Resolve(SelectionPoint point) => point.Edge switch
    {
        SelectionEdge.Start => new(-1, -1),
        SelectionEdge.End => new(0, VirtualLineCount),
        _ => point.Position
    };

    internal bool HasDocumentProjection(uint start, uint end) => documentProjection is { } previous &&
        previous.Start == start && previous.End == end && previous.NativeRange == Selection &&
        previous.Mapping == documentMapping && !ProjectionOverwritten;

    internal void ApplyDocumentProjection(DocumentSelectionProjection plan)
    {
        if (plan.Local is { } local) ApplyLocalSelection(local, preserveAnchor: false);
        else if (BoundView is { } view)
        {
            if (plan.Start == plan.End) view.SelectForScene(TextAbi.Selection(OT_SELECT_VIEWPORT_RESET));
            else
            {
                var options = TextAbi.Selection(OT_SELECT_DOCUMENT_SET, selectionBackground, selectionForeground);
                options.start = plan.Start;
                options.end = plan.End;
                view.SelectForScene(options);
            }
            boundProjectionRevision = view.SelectionRevision;
        }
        else ResetSelectionProjection();
        documentProjection = (plan.Start, plan.End, Selection, documentMapping);
    }

    internal DocumentSelectionProjection? PlanDocumentProjection(uint start, uint end)
    {
        if (start == end) return new(start, end, null);
        selectionBackground?.ValidatePacked(nameof(SelectionBackground));
        selectionForeground?.ValidatePacked(nameof(SelectionForeground));
        if (BoundView is not null) return new(start, end, null);
        if (start == 0 && end == SelectionLength)
            return new(start, end, new(new(default, SelectionEdge.Start), new(default, SelectionEdge.End), SelectionBehavior.Cell, false));
        if (TextAlign != TextAlign.Left || Truncate) return null;

        // The scene setter accepts cells only. Use a detached checked view to ask native
        // both what the exact document range snaps to and what the candidate cells select.
        // This preflight doesn't touch the live scene or its stored directed anchor.
        var lines = GetLogicalLineInfo();
        using TextBuffer document = new(Context.ResourceContext, Context.Session.WidthMethod);
        ((TextRenderable)this).CopySelectionDocument(document);
        using TextBufferView reference = document.CreateView();
        reference.Select(start, end);
        if (reference.Selection is not { } expected) return null;
        reference.SetWrapMode(WrapMode);
        var (width, height) = ViewportSize();
        var (scrollX, scrollY) = ReadScroll();
        reference.SetViewport((int)scrollX, (int)scrollY, width, height);
        if (!lines.SequenceEqual(reference.GetLogicalLineInfo())) return null;

        CellPoint? first = expected.Start == 0 ? new(-1, -1) : DocumentCell(lines, expected.Start);
        CellPoint? last = expected.End == SelectionLength ? new(0, lines.Count) : DocumentCell(lines, expected.End - 1);
        if (first is { } a && last is { } b && a != b)
        {
            reference.SetLocalSelection(a.X, a.Y, b.X, b.Y);
            if (reference.Selection == expected) return new(start, end, new(new(a), new(b), SelectionBehavior.Cell, false));
        }
        // Cell occupancy cannot select one interior one-cell glyph via two identical endpoints.
        // A native word selection can express this range if the glyph constitutes a whole word.
        if (expected.End - expected.Start == 1 && DocumentCell(lines, expected.Start) is { } word)
        {
            reference.SetLocalSelection(word.X, word.Y, word.X, word.Y, behavior: SelectionBehavior.Word);
            if (reference.Selection == expected) return new(start, end, new(new(word), new(word), SelectionBehavior.Word, false));
        }
        return null;
    }

    // This translates the legacy document API using copied native row starts. Gesture mapping
    // always goes directly through the checked native local selection call.
    private CellPoint? DocumentCell(IReadOnlyList<TextLineInfo> lines, uint offset)
    {
        for (int i = lines.Count - 1; i >= 0; i--)
        {
            TextLineInfo row = lines[i];
            if (offset < row.StartColumn) continue;
            if (offset - row.StartColumn > row.Width) break;
            var (scrollX, scrollY) = ReadScroll();
            int x = checked((int)(offset - row.StartColumn) - (WrapMode == WrapMode.None ? (int)scrollX : 0));
            int y = i - (int)scrollY;
            return x >= 0 && y >= 0 ? new(x, y) : null;
        }
        return null;
    }

    private protected void FlushTextProperties()
    {
        var owner = Context.ResourceContext.Native.State;
        if (!owner.InMeasurementCallback && !owner.InRecording) Context.Session.SceneProperties.Flush();
    }

    private string ReadText(bool selected)
    {
        FlushTextProperties();
        var owner = Context.ResourceContext.Native.State;
        var node = NodeHandle(owner);
        string name = selected ? "ot_scene_get_selected_text" : "ot_scene_get_text";
        return TextAbi.ReadUtf8(owner, name, node, (bytes, capacity, count) =>
        {
            ot_handle id = node;
            return selected ? Native.ot_scene_get_selected_text(owner.Pointer, &id, bytes, capacity, count) :
                Native.ot_scene_get_text(owner.Pointer, &id, bytes, capacity, count);
        });
    }

    private ot_scene_text_info Info()
    {
        FlushTextProperties();
        var owner = Context.ResourceContext.Native.State;
        var node = NodeHandle(owner);
        var info = ot_scene_text_info.Init();
        owner.Check(Native.ot_scene_get_text_info(owner.Pointer, &node, &info), "ot_scene_get_text_info", node);
        return info;
    }

    private IReadOnlyList<TextLineInfo> ReadLines(int start, int count)
    {
        FlushTextProperties();
        if (BoundView is { } view) return view.GetLogicalLineInfo(start, count);
        var owner = Context.ResourceContext.Native.State;
        var node = NodeHandle(owner);
        return TextAbi.ReadLines(owner, node, "ot_scene_get_text_lines", start, count,
            (first, lines, capacity, total) =>
            {
                ot_handle id = node;
                return Native.ot_scene_get_text_lines(owner.Pointer, &id, first, lines, capacity, total);
            });
    }
}
