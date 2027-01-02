using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Renderables;

public enum EditorChangeKind { Content, Cursor }

/// <summary>A completed editor invalidation, not a snapshot of the text or caret.</summary>
public sealed class EditorChangedEventArgs : EventArgs
{
    internal EditorChangedEventArgs(EditorChangeKind kind) => Kind = kind;
    public EditorChangeKind Kind { get; }
}

public enum EditorCursorShape : uint { Block, Line, Underline, Default }

/// <summary>The terminal caret shape and blink flag. Color is set separately.</summary>
public readonly record struct EditorCursorStyle(EditorCursorShape Shape, bool Blinking = true);

[Flags]
public enum EditorCapture { None = 0, Escape = 1, Navigate = 2, Submit = 4, Tab = 8 }

/// <summary>Application routing/status metadata. Suspend disables default textarea key editing, not paste or explicit edits.</summary>
public readonly record struct EditorTraits(EditorCapture Capture = EditorCapture.None, bool Suspend = false, string? Status = null);

/// <summary>A focusable native editor leaf owning one document and view. The scene owns measurement,
/// viewport size, paint and terminal cursor placement. Keyboard defaults are supplied by subclasses.</summary>
public partial class EditBufferRenderable : Renderable, ILineInfoProvider
{
    private EditBuffer edit = null!;
    private EditorView view = null!;
    private Color foreground = Color.White, background = Color.Transparent, cursorColor = Color.White;
    private TextAttributes attributes;
    private WrapMode wrapMode = WrapMode.Word;
    private float scrollMargin = 0.2f;
    private double scrollSpeed = 16;
    private bool showCursor = true;
    private EditorCursorStyle cursorStyle = new(EditorCursorShape.Block);
    private Rune? tabIndicator;
    private Color? tabIndicatorColor;
    private EditorTraits traits;
    private EventHandler<EditorChangedEventArgs>? changed;
    private DirectedSelection? selectionDirection;
    private long observedResetRevision, observedOccupancyRevision;

    public EditBufferRenderable(RenderContext context, string? id = null) : this(context, id, null) { }

    private protected EditBufferRenderable(RenderContext context, string? id, Action<EditBufferRenderable>? initialize,
        LayoutOptions? layout = null, WrapMode wrap = WrapMode.Word)
        : base(context, id, OT_SCENE_EDITOR,
            initialize: (node, fresh) => ((EditBufferRenderable)node).Initialize(fresh, wrap, initialize),
            abortInitialization: static node => ((EditBufferRenderable)node).ReleaseEditor(),
            initialLayout: layout, initiallyFocusable: true) { }

    private void Initialize(NativeRegistration fresh, WrapMode wrap, Action<EditBufferRenderable>? initialize)
    {
        edit = new(Context.ResourceContext, Context.Session.WidthMethod);
        view = edit.CreateView(80, 24);
        view.SelectionOccupancy = SelectionOccupancy.Boundary;
        observedOccupancyRevision = view.SelectionOccupancyRevision;
        wrapMode = wrap;
        view.SetWrapMode(wrap);
        view.SetScrollMargin(scrollMargin);
        edit.SetStyle(foreground, background, attributes);
        initialize?.Invoke(this);
        Context.Session.SceneProperties.Flush();
        EditorView.Bind(Context.ResourceContext, fresh.GetHandle, view);
        SetCursorOptions(fresh.GetHandle(Context.ResourceContext.Native.State), showCursor, cursorStyle, cursorColor);
        edit.OperationChanged = OnEditOperation;
        edit.SceneContentChanged = OnSceneContentChanged;
        edit.ExtmarkPaintChanged = Context.Invalidate;
        edit.AdmitSceneMutation = AdmitSceneMutation;
        view.SelectionWriting = Context.Selection.CheckLocalSelectionWrite;
        view.SelectionChanged += OnViewSelectionChanged;
    }

    protected override bool CanHaveChildren => false;
    private protected override bool SelectableByDefault => true;
    internal bool HasSelectionView => view.IsLive;

    public override bool HasSelection => Read(() => view.HasSelection);
    public override string GetSelectedText() => Read(view.GetSelectedText);

    /// <summary>The owned native document. Direct edits also invalidate the scene; direct style or view writes
    /// require RequestRender to schedule a hosted frame. Dispose the renderable, not its owned resources.</summary>
    public EditBuffer Buffer => Read(() => edit);
    public EditorView View => Read(() => view);
    public ExtmarksController Extmarks => Read(() => edit.Extmarks);

    // Built-in setup uses nonvirtual initialization before the checked node is published.
    private protected EditBuffer EditorDocument => edit;
    private protected EditorView EditorTextView => view;

    /// <summary>Replaces the document and clears undo/redo. <see cref="ReplaceText"/> instead saves an undo point.</summary>
    public virtual string Text
    {
        get => Read(() => edit.Text);
        set => EditDocumentReplacement(() =>
        {
            ArgumentNullException.ThrowIfNull(value);
            if (edit.Text == value) return;
            ResetText(value);
            Publish(EditorChangeKind.Content);
        });
    }

    public virtual void ReplaceText(string text) => EditDocumentReplacement(() =>
    {
        edit.ReplaceText(text);
        ResetSelectionProjection();
        Publish(EditorChangeKind.Content);
    });

    private protected void ResetText(string text)
    {
        edit.Text = text;
        ResetSelectionProjection();
    }

    public Color Foreground { get => Read(() => foreground); set => Mutate(() => SetStyle(value, background, attributes)); }
    public Color Background { get => Read(() => background); set => Mutate(() => SetStyle(foreground, value, attributes)); }
    public TextAttributes Attributes { get => Read(() => attributes); set => Mutate(() => SetStyle(foreground, background, value)); }

    private protected void SetStyle(Color fg, Color bg, TextAttributes flags, bool invalidate = true)
    {
        if ((foreground, background, attributes) == (fg, bg, flags)) return;
        edit.SetStyle(fg, bg, flags);
        (foreground, background, attributes) = (fg, bg, flags);
        if (invalidate) Context.Invalidate();
    }

    public virtual WrapMode WrapMode
    {
        get => Read(() => wrapMode);
        set => Mutate(() =>
        {
            if (wrapMode == value) return;
            view.SetWrapMode(value);
            wrapMode = value;
            Context.Invalidate();
        });
    }

    /// <summary>Fraction of the viewport kept clear around the caret, clamped to [0, 0.5].</summary>
    public float ScrollMargin
    {
        get => Read(() => scrollMargin);
        set => Mutate(() =>
        {
            if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
            float next = Math.Clamp(value, 0, 0.5f);
            if (scrollMargin == next) return;
            view.SetScrollMargin(next);
            scrollMargin = next;
            Context.Invalidate();
        });
    }

    /// <summary>Wheel sensitivity: 16 preserves the reported delta; zero disables default editor wheel scrolling.</summary>
    public double ScrollSpeed
    {
        get => Read(() => scrollSpeed);
        set => Mutate(() =>
        {
            if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
            scrollSpeed = Math.Max(0, value);
        });
    }

    /// <summary>Native viewport row offset; reading settles any pending caret scroll.</summary>
    public int ScrollY => Read(() => view.Viewport?.Y ?? 0);
    double ILineInfoProvider.ScrollY => ScrollY;
    // Width zero reads the active view's unwrapped metrics, including a displayed placeholder,
    // without changing the viewport. The public LineCount still describes the editable document.
    uint ILineInfoProvider.LineCount => Read(() => view.Measure(0, 0).LineCount);

    /// <summary>All virtual rows of the native view, including wrapped rows outside the viewport.</summary>
    public int VirtualLineCount => Read(() => view.TotalVirtualLineCount);
    public IReadOnlyList<TextLineInfo> GetLogicalLineInfo() => Read(() => view.GetLogicalLineInfo());

    /// <inheritdoc cref="ILineInfoProvider.GetLineInfo"/>
    public IReadOnlyList<TextLineInfo> GetLineInfo(int startLine, int lineCount) => Read<IReadOnlyList<TextLineInfo>>(() =>
    {
        ArgumentOutOfRangeException.ThrowIfNegative(startLine);
        ArgumentOutOfRangeException.ThrowIfNegative(lineCount);
        if (lineCount == 0) return [];
        // ABI 2 can copy a visible editor viewport or all rows; it cannot start an editor copy
        // at an arbitrary virtual row. Keep the gutter on the viewport path, even deep in a file.
        if (view.Viewport is { } viewport && startLine >= viewport.Y &&
            (long)startLine + lineCount <= (long)viewport.Y + viewport.Height)
            return ILineInfoProvider.Slice(view.GetLineInfo(), startLine - viewport.Y, lineCount);
        return ILineInfoProvider.Slice(view.GetLogicalLineInfo(), startLine, lineCount);
    });

    public IReadOnlyList<uint> GetLineSources(int startLine, int lineCount) =>
        ILineInfoProvider.Sources(GetLineInfo(startLine, lineCount));

    public bool ShowCursor { get => Read(() => showCursor); set => Mutate(() => ChangeCursor(value, cursorStyle, cursorColor)); }
    public EditorCursorStyle CursorStyle { get => Read(() => cursorStyle); set => Mutate(() => ChangeCursor(showCursor, value, cursorColor)); }
    public Color CursorColor { get => Read(() => cursorColor); set => Mutate(() => ChangeCursor(showCursor, cursorStyle, value)); }

    private void ChangeCursor(bool show, EditorCursorStyle style, Color color)
    {
        if ((showCursor, cursorStyle, cursorColor) == (show, style, color)) return;
        var owner = Context.ResourceContext.Native.State;
        Context.Session.SceneProperties.Flush();
        SetCursorOptions(NodeHandle(owner), show, style, color);
        (showCursor, cursorStyle, cursorColor) = (show, style, color);
        Context.Invalidate();
    }

    private unsafe void SetCursorOptions(ot_handle node, bool show, EditorCursorStyle style, Color color)
    {
        if (!Enum.IsDefined(style.Shape)) throw new ArgumentOutOfRangeException(nameof(style));
        var owner = Context.ResourceContext.Native.State;
        var options = ot_scene_editor_options.Init();
        options.show_cursor = show ? 1u : 0u;
        options.style = (uint)style.Shape;
        options.blinking = style.Blinking ? 1u : 0u;
        options.mouse_pointer = OT_MOUSE_POINTER_TEXT;
        OptimizedBuffer.Pack(options.color, color);
        owner.Check(Native.ot_scene_set_editor_options(owner.Pointer, &node, &options), "ot_scene_set_editor_options", node);
    }

    public SyntaxStyle? SyntaxStyle
    {
        get => Read(() => edit.AttachedSyntaxStyle);
        set => PaintOption(() => edit.SetSyntaxStyle(value));
    }

    public void AddHighlight(uint start, uint end, TextHighlightStyle style, byte priority = 2, ushort reference = 0) =>
        PaintOption(() => edit.AddHighlight(start, end, style, priority, reference));
    public void AddLineHighlight(uint line, uint start, uint end, TextHighlightStyle style, byte priority = 2, ushort reference = 0) =>
        PaintOption(() => edit.AddLineHighlight(line, start, end, style, priority, reference));
    public void RemoveHighlights(ushort reference) => PaintOption(() => edit.RemoveHighlights(reference));
    public void ClearLineHighlights(uint line) => PaintOption(() => edit.ClearLineHighlights(line));
    public void ClearHighlights() => PaintOption(() => edit.ClearHighlights());
    public IReadOnlyList<TextHighlight> GetLineHighlights(uint line) => Read(() => edit.GetLineHighlights(line));

    public SelectionOccupancy SelectionOccupancy
    {
        get => Read(() => view.SelectionOccupancy);
        set => PaintOption(() =>
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (view.SelectionOccupancy != value) view.SelectionOccupancy = value;
        });
    }

    public Rune? TabIndicator
    {
        get => Read(() => tabIndicator);
        set => PaintOption(() =>
        {
            view.SetTabIndicator(value);
            tabIndicator = value is { Value: 0 } ? null : value;
        });
    }

    public Color? TabIndicatorColor
    {
        get => Read(() => tabIndicatorColor);
        set => PaintOption(() => { view.SetTabIndicatorColor(value); tabIndicatorColor = value; });
    }

    public EditorTraits Traits
    {
        get => Read(() => traits);
        set => Mutate(() =>
        {
            if (traits == value) return;
            traits = value;
            TraitsChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    public event EventHandler? TraitsChanged;

    public uint LineCount => Read(() => edit.LineCount);
    public LogicalCursor LogicalCursor => Read(() => edit.CursorPosition);
    public VisualCursor VisualCursor => Read(() => view.VisualCursor);
    /// <summary>Logical display-column offset, without preparing the view or following the caret.</summary>
    public uint CursorOffset => LogicalCursor.Offset;
    public string GetTextRangeByCoords(uint startRow, uint startColumn, uint endRow, uint endColumn) =>
        Read(() => edit.GetTextRangeByCoords(startRow, startColumn, endRow, endColumn));
    public void GotoLine(uint line) => Edit(() => { ClearEditorSelection(); edit.GotoLine(line); Publish(EditorChangeKind.Cursor); });

    /// <summary>Delivered on the owner after a completed logical edit, independent of visibility. Content
    /// takes precedence over cursor signals in an operation. Subscribe to Buffer.Changed for raw native order.</summary>
    public event EventHandler<EditorChangedEventArgs> Changed
    {
        add => Mutate(() => changed += value);
        remove => Mutate(() => changed -= value);
    }

    private void OnEditOperation(EditChangeKind kind)
    {
        if (IsDisposed || !Context.Session.AcceptsSceneOperations) return;
        Context.Selection.EditorChanged(this);
        if (IsDisposed || !Context.Session.AcceptsSceneOperations) return;
        Context.Invalidate();
        if (changed is not { } handlers) return;
        EditorChangedEventArgs args = new(kind == EditChangeKind.ContentChanged ? EditorChangeKind.Content : EditorChangeKind.Cursor);
        foreach (EventHandler<EditorChangedEventArgs> handler in handlers.GetInvocationList())
        {
            if (IsDisposed) return;
            handler(this, args);
        }
    }

    private void OnSceneContentChanged()
    {
        if (IsPointerEligible && SelectableCore) Context.MarkSelectionGeometryChanged();
    }

    private Action? AdmitSceneMutation() => Context.Selection.CheckEditorMutation(this) ? InvalidateHookMutation : null;

    private void InvalidateHookMutation()
    {
        // Cleanup may edit an editor before it receives the new projection. A successful
        // caret/viewport write can change its mapping too, even without a content event.
        OnSceneContentChanged();
        if (IsPointerEligible && Context.Session.AcceptsSceneOperations) Context.Invalidate();
    }

    private void OnViewSelectionChanged()
    {
        long revision = view.SelectionResetRevision;
        bool reset = observedResetRevision != revision;
        observedResetRevision = revision;
        long occupancy = view.SelectionOccupancyRevision;
        bool occupancyChanged = observedOccupancyRevision != occupancy;
        observedOccupancyRevision = occupancy;
        Context.Selection.EditorChanged(this, reset, occupancyChanged);
    }

    protected void Edit(Action action) => Edit(() => { action(); return 0; });
    protected T Edit<T>(Func<T> action) => Edit(action, replacingDocument: false);
    private protected void EditDocumentReplacement(Action action) => Edit(() => { action(); return 0; }, replacingDocument: true);

    private T Edit<T>(Func<T> action, bool replacingDocument) => Mutate(() =>
    {
        // Widget commands can move the caret or edit the document before they set or
        // clear the selection. Reject at the operation boundary, before either part.
        // A whole replacement can still invalidate the hit during old-participant cleanup,
        // before the coordinator starts projecting selection on this editor.
        if (replacingDocument) Context.Selection.CheckEditorMutation(this);
        else Context.Selection.CheckLocalSelectionWrite();
        return edit.BatchNotifications(action);
    });
    private void PaintOption(Action apply) => Mutate(() => { apply(); Context.Invalidate(); });

    public void InsertText(string text) => Edit(() =>
    {
        ArgumentNullException.ThrowIfNull(text);
        text = PrepareInsertion(text);
        if (text.Length == 0) return;
        InsertPreparedText(text);
        Publish(EditorChangeKind.Content);
    });

    public virtual void NewLine() => Edit(() =>
    {
        if (!AllowsNewLine) return;
        DeleteEditorSelection();
        edit.NewLine();
        Publish(EditorChangeKind.Content);
    });

    public void Backspace() => Edit(() => { if (!DeleteEditorSelection()) BackspaceAtCaret(); Publish(EditorChangeKind.Content); });
    public void Delete() => Edit(() => { if (!DeleteEditorSelection()) DeleteAtCaret(); Publish(EditorChangeKind.Content); });
    public void MoveLeft() => MoveCaret(() => edit.MoveHorizontal(right: false, respectVirtual: edit.HasVirtualExtmarks && !view.HasSelection));
    public void MoveRight() => MoveCaret(() => edit.MoveHorizontal(right: true, respectVirtual: edit.HasVirtualExtmarks && !view.HasSelection));
    public void MoveUp() => MoveCaret(view.MoveUpVisual);
    public void MoveDown() => MoveCaret(view.MoveDownVisual);
    public void MoveToLineStart() => MoveCaret(() => { var start = view.VisualLineStart; edit.Cursor = (start.LogicalRow, start.LogicalColumn); });
    public void MoveToLineEnd() => MoveCaret(view.GotoVisualLineEnd);

    private void MoveCaret(Action move) => Edit(() => { move(); Publish(EditorChangeKind.Cursor); });

    /// <summary>Selects a half-open native display-column range.</summary>
    public void Select(uint start, uint end, Color background, Color foreground) => Edit(() =>
    {
        selectionDirection = null;
        view.Select(start, end, background, foreground);
        Context.Invalidate();
    });

    public void ClearSelection() => Edit(() => { ClearEditorSelection(); Context.Invalidate(); });

    private protected void ClearEditorSelection()
    {
        selectionDirection = null;
        view.ClearSelection();
    }

    private protected void ExtendEditorSelection(uint before, uint current)
    {
        var selection = view.Selection;
        // The caret can move independently of the selection (e.g. Selection.Set), so a matching direction may not end at it.
        uint anchor = selectionDirection is { } direction && direction.Extent == before &&
            direction.Matches(view.SelectionResetRevision, selection, before)
            ? direction.Anchor : selection is { } range ? (before == range.Start ? range.End : range.Start) : before;
        SetDirectedSelection(anchor, current, sceneProjection: false);
        Context.Invalidate();
    }

    internal void SetDirectedSelection(uint anchor, uint extent, bool sceneProjection)
    {
        RememberSelectionDirection(anchor, extent);
        view.SelectDocumentRange(Math.Min(anchor, extent), Math.Max(anchor, extent), view.SelectionBackground, view.SelectionForeground, sceneProjection);
    }

    internal void RememberSelectionDirection(uint anchor, uint extent) =>
        selectionDirection = new(anchor, extent, view.SelectionResetRevision);

    internal (uint Anchor, uint Extent)? ObserveSelectionDirection((uint Start, uint End)? range)
    {
        if (selectionDirection is { } direction &&
            direction.Matches(view.SelectionResetRevision, range, edit.CursorPosition.Offset)) return (direction.Anchor, direction.Extent);
        selectionDirection = null;
        return range is { } native ? (native.Start, native.End) : null;
    }

    internal void ApplyLocalSelection(LocalSelection selection, bool update)
    {
        selectionDirection = null;
        CellPoint a = selection.Anchor.Position, e = selection.Focus.Position;
        var options = TextAbi.LocalSelection(update, a.X, a.Y, e.X, e.Y, view.SelectionBackground, view.SelectionForeground, selection.Behavior);
        options.update_cursor = 1;
        view.SelectForScene(options);
    }

    internal void ResetSelectionProjection()
    {
        if (!view.IsLive) return;
        selectionDirection = null;
        view.SelectForScene(TextAbi.Selection(OT_SELECT_DOCUMENT_RESET));
    }

    internal override SelectionScroller? GetSelectionScroller()
    {
        if (!view.IsLive || view.Viewport is not { Width: > 0, Height: > 0 } viewport) return null;
        var bounds = ObservePaintBox().Cells;
        int maxX = wrapMode == WrapMode.None ? checked((int)Math.Max(0, (long)view.Measure(0, 0).MaximumWidth - viewport.Width)) : 0;
        int maxY = Math.Max(0, view.TotalVirtualLineCount - viewport.Height);
        return new(bounds, viewport.X > 0, viewport.X < maxX, viewport.Y > 0, viewport.Y < maxY, (x, y) =>
        {
            view.SetViewport((int)Math.Clamp((long)viewport.X + x, 0, maxX), (int)Math.Clamp((long)viewport.Y + y, 0, maxY),
                viewport.Width, viewport.Height);
            Context.Selection.EditorScrolled(this);
            Context.Invalidate();
        });
    }

    /// <summary>Compatibility only. Native places the cursor during the scene frame, not at this call.</summary>

    private protected bool DeleteEditorSelection()
    {
        if (view.Selection is not { } selection) return false;
        if (selection.End <= edit.DocumentLength) DeleteSelectedText(selection.Start, selection.End);
        ClearEditorSelection();
        return true;
    }

    private protected virtual void DeleteSelectedText(uint start, uint end) => view.DeleteSelection();

    private protected virtual void BackspaceAtCaret() => edit.Backspace();
    private protected virtual void DeleteAtCaret() => edit.Delete();

    private protected virtual void DeleteDocumentRange(LogicalCursor start, LogicalCursor end) =>
        edit.DeleteRange(start.Row, start.Column, end.Row, end.Column);

    protected virtual string PrepareInsertion(string text) => text;
    protected virtual void InsertPreparedText(string text)
    {
        // With zero display extent (even if the document has bytes), a placeholder's
        // selection is outside the document. Native inserts but leaves that range alive.
        bool outsideDocument = view.Selection is { } selection && selection.End > edit.DocumentLength;
        view.ReplaceSelection(text);
        if (outsideDocument) ClearEditorSelection();
    }
    protected virtual bool AllowsNewLine => true;
    protected virtual void Publish(EditorChangeKind kind) => Context.Invalidate();

    protected override void OnPointer(PointerEventArgs pointer)
    {
        base.OnPointer(pointer);
        if (pointer.Kind != PointerEventKind.Scroll || pointer.DefaultPrevented || scrollSpeed == 0 ||
            view.Viewport is not { Width: > 0, Height: > 0 } viewport) return;
        ScrollDirection direction = pointer.Scroll;
        if ((pointer.Modifiers & KeyModifiers.Shift) != 0)
            direction = direction switch { ScrollDirection.Up => ScrollDirection.Left, ScrollDirection.Down => ScrollDirection.Right, _ => direction };
        int delta = (int)Math.Min(int.MaxValue, Math.Round(pointer.ScrollDelta * (scrollSpeed / 16), MidpointRounding.AwayFromZero));
        if (delta <= 0) return;
        int x = viewport.X, y = viewport.Y;
        bool horizontal = direction is ScrollDirection.Left or ScrollDirection.Right;
        if (direction == ScrollDirection.Up) y = Math.Max(0, y - delta);
        if (direction == ScrollDirection.Down)
            y = (int)Math.Min((long)y + delta, Math.Max(y, view.TotalVirtualLineCount - viewport.Height));
        if (wrapMode == WrapMode.None)
        {
            if (direction == ScrollDirection.Left) x = Math.Max(0, x - delta);
            if (direction == ScrollDirection.Right)
                x = (int)Math.Min((long)x + delta, Math.Max(x, (long)view.Measure(0, 0).MaximumWidth - viewport.Width));
        }
        if ((x, y) == (viewport.X, viewport.Y)) return;
        view.SetViewport(x, y, viewport.Width, viewport.Height, moveCursor: !horizontal);
        if (horizontal)
        {
            // The pinned move_cursor flag only moves the caret vertically. Horizontal
            // paint preparation can clamp this offset back to the caret, so let native
            // settle it now and consume the wheel only if that axis actually moved.
            view.PrepareForRender();
        }
        if (view.Viewport is not { } accepted || (accepted.X, accepted.Y) == (viewport.X, viewport.Y)) return;
        Context.MarkSelectionGeometryChanged();
        Context.Invalidate();
        pointer.PreventDefault();
    }

    protected override void DisposeResources()
    {
        ReleaseEditor();
        base.DisposeResources();
    }

    private void ReleaseEditor()
    {
        if (view is not null) view.SelectionWriting = null;
        if (edit is not null)
        {
            edit.OperationChanged = null;
            edit.SceneContentChanged = null;
            edit.ExtmarkPaintChanged = null;
            edit.AdmitSceneMutation = null;
            edit.Dispose(); // checked owning edge also retires the view, after the node unbinds
        }
        changed = null;
        TraitsChanged = null;
    }

    /// <summary>Remembers which end of the native range is the anchor. A view reset invalidates it.</summary>
    private readonly record struct DirectedSelection(uint Anchor, uint Extent, long ResetRevision)
    {
        // A collapsed selection has no native range, so only the caret can confirm it.
        public bool Matches(long resetRevision, (uint Start, uint End)? range, uint caret) => ResetRevision == resetRevision &&
            (range == (Math.Min(Anchor, Extent), Math.Max(Anchor, Extent)) || (range is null && Anchor == Extent && caret == Extent));
    }
}
