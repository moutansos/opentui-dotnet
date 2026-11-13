using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Renderables;

/// <summary>Why an editor reported a change. Content and cursor notifications are separate, matching the native events.</summary>
public enum EditorChangeKind
{
    /// <summary>The document text changed. The caret may have moved as part of the same edit.</summary>
    Content,
    /// <summary>Only the caret moved. The document text is unchanged.</summary>
    Cursor
}

/// <summary>An editor change observed after the native event was drained. Read <see cref="EditBufferRenderable.Text"/>
/// and <see cref="EditBufferRenderable.VisualCursor"/> for the current values; this payload does not snapshot them.</summary>
public sealed class EditorChangedEventArgs : EventArgs
{
    internal EditorChangedEventArgs(EditorChangeKind kind) => Kind = kind;

    public EditorChangeKind Kind { get; }
}

/// <summary>A focusable, resizable editor that owns one native edit buffer and one native editor view.
/// Yoga layout sets the viewport; the view scrolls to keep the caret visible. Single-line and multiline
/// editors share this edit state and specialize movement and submission themselves.
/// Keyboard editing defaults are not applied here: a focused descendant receives keys and calls the movement
/// and editing operations. Use on the UI thread.</summary>
public class EditBufferRenderable : Renderable
{
    private const int MeasureWidth = 80;
    private const int MeasureHeight = 24;

    private readonly NativeEventSink events;
    private readonly EditBuffer edit;
    private readonly EditorView view;
    private Color foreground = Color.White, background = Color.Transparent;
    private TextAttributes attributes;
    private WrapMode wrapMode = WrapMode.Word;
    private float scrollMargin = 0.2f;
    private bool showCursor = true;
    private bool cursorVisible;
    private int viewportWidth, viewportHeight;
    private EventHandler<EditorChangedEventArgs>? changed;

    public EditBufferRenderable(RenderContext context, string? id = null) : base(context, id)
    {
        try
        {
            events = new();
            edit = new(events);
            view = edit.CreateView(MeasureWidth, MeasureHeight);
            view.SelectionChanged += () => Context.Selection.EditorSelectionChanged(this, force: true);
            view.SetWrapMode(wrapMode);
            view.SetScrollMargin(scrollMargin);
            ApplyStyle();
            LayoutNode.SetMeasureFunc(Measure);
            Focusable = true;
            RegisterLifecycle();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    protected override bool CanHaveChildren => false;

    internal override bool SupportsSelection => true;
    internal override uint SelectionLength => edit.DocumentLength;
    internal override CellRect SelectionBounds
    {
        get { ContentBox(Bounds, out int x, out int y, out int width, out int height); return new(x, y, Math.Max(0, width), Math.Max(0, height)); }
    }
    internal override uint SelectionOffsetAt(CellPoint point)
    {
        EditorViewport viewport = view.Viewport ?? default;
        return TextSelectionGeometry.OffsetAt(view.GetLogicalLineInfo(), new(
            point.X - SelectionBounds.X + (wrapMode == WrapMode.None ? viewport.X : 0),
            point.Y - SelectionBounds.Y + viewport.Y), SelectionLength);
    }
    internal override string ExtractSelection(uint start, uint end) => edit.GetTextRange(start, end);
    internal override void ProjectSelection(SelectedTextRange? range)
    {
        if (range is { } value) view.Select(value.Start, value.End, view.SelectionBackground, view.SelectionForeground);
        else view.ClearSelection();
    }

    /// <summary>The native document. Editing operations on it update this renderable once its events are drained,
    /// which happens before layout and before <see cref="Changed"/> is raised. The renderable owns this buffer
    /// and its view: disposing the buffer separately frees the view natively, so dispose the renderable instead.</summary>
    public EditBuffer Buffer { get { Check(); return edit; } }

    /// <summary>The native view. Its viewport is owned by layout: set <see cref="WrapMode"/> and <see cref="ScrollMargin"/>
    /// here rather than resizing the view directly.</summary>
    public EditorView View { get { Check(); return view; } }

    /// <summary>Document text. Assignment replaces the native document and resets its undo history.</summary>
    public virtual string Text
    {
        get { Check(); return edit.Text; }
        set
        {
            CheckMutable();
            ArgumentNullException.ThrowIfNull(value);
            if (edit.Text == value) return;
            ReplaceText(value);
            Publish(EditorChangeKind.Content);
        }
    }

    public Color Foreground
    {
        get { Check(); return foreground; }
        set
        {
            Set(ref foreground, value);
            ApplyStyle();
        }
    }

    public Color Background
    {
        get { Check(); return background; }
        set
        {
            Set(ref background, value);
            ApplyStyle();
        }
    }

    public TextAttributes Attributes
    {
        get { Check(); return attributes; }
        set
        {
            Set(ref attributes, value);
            ApplyStyle();
        }
    }

    /// <summary>How logical lines become visual lines. Changing it remeasures and repositions the caret.</summary>
    public virtual WrapMode WrapMode
    {
        get { Check(); return wrapMode; }
        set
        {
            CheckMutable();
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (wrapMode == value) return;
            view.SetWrapMode(value);
            wrapMode = value;
            LayoutNode.MarkDirty();
            RequestRender();
        }
    }

    /// <summary>Fraction of the viewport, from 0 to 0.5, kept clear around the caret while it scrolls.
    /// Nonfinite values throw; native clamps the rest.</summary>
    public float ScrollMargin
    {
        get { Check(); return scrollMargin; }
        set
        {
            CheckMutable();
            if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (scrollMargin == value) return;
            view.SetScrollMargin(value);
            scrollMargin = value;
            RequestRender();
        }
    }

    /// <summary>Whether a focused editor places the terminal cursor on its caret. Unfocused editors never do.</summary>
    public bool ShowCursor
    {
        get { Check(); return showCursor; }
        set
        {
            CheckMutable();
            if (showCursor == value) return;
            showCursor = value;
            if (!value) cursorVisible = false;
            RequestRender();
        }
    }

    /// <summary>Zero-based logical caret. A wrapped visual row is <see cref="VisualCursor"/>.</summary>
    public LogicalCursor LogicalCursor { get { Check(); return edit.CursorPosition; } }

    /// <summary>Viewport-relative visual caret. Reading it scrolls the view so the caret stays inside <see cref="ScrollMargin"/>.</summary>
    public VisualCursor VisualCursor { get { Check(); return view.VisualCursor; } }

    /// <summary>Flattened native display-column offset of the caret. Not a UTF-16 index or a cell coordinate.</summary>
    public uint CursorOffset => VisualCursor.Offset;

    /// <summary>Raised on the UI thread after a drained native content or cursor event, once the change is stored.
    /// A programmatic <see cref="Text"/> assignment raises <see cref="EditorChangeKind.Content"/> directly.
    /// Handlers may edit again; those edits are drained and notified before the next layout.</summary>
    public event EventHandler<EditorChangedEventArgs> Changed
    {
        add { Check(); changed += value; }
        remove { Check(); changed -= value; }
    }

    /// <summary>Inserts text at the caret, replacing a selection first when one is active.</summary>
    public void InsertText(string text)
    {
        CheckMutable();
        ArgumentNullException.ThrowIfNull(text);
        text = PrepareInsertion(text);
        if (text.Length == 0) return;
        InsertPreparedText(text);
        Publish(EditorChangeKind.Content);
    }

    /// <summary>Inserts a line break at the caret. Single-line editors disable it with AllowsNewLine.</summary>
    public virtual void NewLine()
    {
        CheckMutable();
        if (!AllowsNewLine) return;
        DeleteSelection();
        edit.NewLine();
        Publish(EditorChangeKind.Content);
    }

    /// <summary>Deletes the selection, or the grapheme before the caret when there is none.</summary>
    public void Backspace()
    {
        CheckMutable();
        if (!DeleteSelection()) edit.Backspace();
        Publish(EditorChangeKind.Content);
    }

    /// <summary>Deletes the selection, or the grapheme after the caret when there is none.</summary>
    public void Delete()
    {
        CheckMutable();
        if (!DeleteSelection()) edit.Delete();
        Publish(EditorChangeKind.Content);
    }

    /// <summary>Moves one grapheme left. Wide clusters are one step.</summary>
    public void MoveLeft()
    {
        CheckMutable();
        edit.MoveLeft();
        Publish(EditorChangeKind.Cursor);
    }

    /// <summary>Moves one grapheme right. Wide clusters are one step.</summary>
    public void MoveRight()
    {
        CheckMutable();
        edit.MoveRight();
        Publish(EditorChangeKind.Cursor);
    }

    /// <summary>Moves one wrapped visual line up, keeping the display column.</summary>
    public void MoveUp()
    {
        CheckMutable();
        view.MoveUpVisual();
        Publish(EditorChangeKind.Cursor);
    }

    /// <summary>Moves one wrapped visual line down, keeping the display column.</summary>
    public void MoveDown()
    {
        CheckMutable();
        view.MoveDownVisual();
        Publish(EditorChangeKind.Cursor);
    }

    /// <summary>Moves to the start of the current wrapped visual line.</summary>
    public void MoveToLineStart()
    {
        CheckMutable();
        VisualCursor start = view.VisualLineStart;
        edit.Cursor = (start.LogicalRow, start.LogicalColumn);
        Publish(EditorChangeKind.Cursor);
    }

    /// <summary>Moves to the end of the current wrapped visual line.</summary>
    public void MoveToLineEnd()
    {
        CheckMutable();
        view.GotoVisualLineEnd();
        Publish(EditorChangeKind.Cursor);
    }

    /// <summary>Selects a half-open range of native display-column offsets.</summary>
    public void Select(uint start, uint end, Color background, Color foreground)
    {
        CheckMutable();
        view.Select(start, end, background, foreground);
        RequestRender();
    }

    /// <summary>Clears the selection without changing the document.</summary>
    public void ClearSelection()
    {
        CheckMutable();
        view.ClearSelection();
        RequestRender();
    }

    /// <summary>Places the terminal cursor for a focused editor, or hides one this editor was showing.
    /// The renderer converts the zero-based cell to a one-based terminal position. Call after painting,
    /// once layout and scrolling are current. Clipping and focus hide the cursor; the caret cell itself is
    /// still drawn by the view.</summary>
    public void PlaceCursor(Renderer renderer)
    {
        Check();
        ArgumentNullException.ThrowIfNull(renderer);
        if (!cursorVisible && !(showCursor && Focused && IsEffectivelyVisible)) return;

        ContentBox(Bounds, out int x, out int y, out int width, out int height);
        VisualCursor caret = view.VisualCursor;
        bool visible = showCursor && Focused && IsEffectivelyVisible
            && width > 0 && height > 0
            && caret.VisualColumn < (uint)width && caret.VisualRow < (uint)height
            && !Clipped(x + (int)caret.VisualColumn, y + (int)caret.VisualRow);
        renderer.SetCursor(
            checked(x + (int)caret.VisualColumn + 1),
            checked(y + (int)caret.VisualRow + 1),
            visible);
        cursorVisible = visible;
    }

    private void ApplyStyle() => edit.SetStyle(foreground, background, attributes);

    /// <summary>Replaces the native text and restores style without publishing callbacks, so a specialization
    /// can finish its caret/selection/constraint changes before notifying observers.</summary>
    protected void ReplaceText(string value)
    {
        edit.Text = value;
        ApplyStyle();
    }

    private bool DeleteSelection()
    {
        // A selection occupies at least one display column. Deleting an empty range is not an edit.
        if (view.Selection is not { } selection || selection.End <= selection.Start) return false;
        view.DeleteSelection();
        return true;
    }

    /// <summary>Specializations may normalize or reject inserted text before a selection is deleted.</summary>
    protected virtual string PrepareInsertion(string text) => text;

    /// <summary>Applies a prepared insertion through this editor's authoritative native state.</summary>
    protected virtual void InsertPreparedText(string text)
    {
        DeleteSelection();
        edit.Insert(text);
    }

    protected virtual bool AllowsNewLine => true;

    protected virtual void Publish(EditorChangeKind kind)
    {
        LayoutNode.MarkDirty();
        RequestRender();
        // An edit made while the node cannot run its lifecycle pass must still notify now.
        // The pass drains the same sink again, so this notification is not repeated there.
        if (!IsEffectivelyVisible) Drain(kind);
    }

    /// <summary>Drains native events before measurement and painting can observe the document.
    /// A hidden or detached editor has nothing to measure, so it notifies from the edit instead.</summary>
    protected override void OnLifecyclePass() => Drain(kind: null);

    private void Drain(EditorChangeKind? kind)
    {
        foreach (NativeEvent native in events.Drain())
        {
            if (native.Name == "eb_content-changed") kind = EditorChangeKind.Content;
            else if (native.Name == "eb_cursor-changed" && kind is null) kind = EditorChangeKind.Cursor;
        }
        Context.Selection.EditorSelectionChanged(this);
        if (kind is { } change) Raise(new(change));
    }

    private void Raise(EditorChangedEventArgs change)
    {
        if (changed is null) return;
        foreach (EventHandler<EditorChangedEventArgs> handler in changed.GetInvocationList().Cast<EventHandler<EditorChangedEventArgs>>())
        {
            if (IsDisposed) return;
            handler(this, change);
        }
    }

    private LayoutSize Measure(float width, MeasureMode widthMode, float height, MeasureMode heightMode)
    {
        // The constraint is the content box. Reporting the longest wrapped line would let a
        // percent-sized editor grow back to its intrinsic width, so a definite width is kept.
        int available = widthMode == MeasureMode.Undefined ? 0 : Math.Max(0, checked((int)MathF.Floor(width)));
        TextMeasurement result = view.Measure(available, 0);
        float measuredWidth = widthMode == MeasureMode.Undefined ? result.MaximumWidth : width;
        float measuredHeight = heightMode switch
        {
            MeasureMode.Exactly => height,
            MeasureMode.AtMost => Math.Min(result.LineCount, height),
            _ => result.LineCount
        };
        return new(measuredWidth, measuredHeight);
    }

    protected override void OnGeometryChanged(GeometryChangedEventArgs change)
        => SynchronizeViewport(change.Bounds);

    internal override void SynchronizeBounds(int x, int y)
    {
        base.SynchronizeBounds(x, y);
        SynchronizeViewport(Bounds);
    }

    private void SynchronizeViewport(CellRect bounds)
    {
        ContentBox(bounds, out int _, out int _, out int width, out int height);
        width = Math.Max(0, width);
        height = Math.Max(0, height);
        if (width == viewportWidth && height == viewportHeight) return;
        viewportWidth = width;
        viewportHeight = height;
        // A collapsed box keeps the last native viewport: a zero size would drop every virtual line,
        // and the next real size replaces it before anything is drawn.
        if (width > 0 && height > 0) view.SetViewportSize(width, height);
    }

    protected override void RenderSelf(OptimizedBuffer buffer)
    {
        ContentBox(Bounds, out int x, out int y, out int width, out int height);
        if (width <= 0 || height <= 0) return;

        buffer.PushClip(x, y, width, height);
        try
        {
            view.Draw(buffer, x, y);
        }
        finally
        {
            buffer.PopClip();
        }
    }

    private bool Clipped(int x, int y)
    {
        for (Renderable? node = this; node is not null; node = node.Parent as Renderable)
        {
            if (node.Layout.Overflow == Overflow.Visible) continue;
            if (!node.Bounds.Contains(new(x, y))) return true;
        }
        return false;
    }

    protected void ContentBox(CellRect bounds, out int x, out int y, out int width, out int height)
    {
        int left = (int)MathF.Round(LayoutNode.GetComputedPadding(LayoutEdge.Left));
        int top = (int)MathF.Round(LayoutNode.GetComputedPadding(LayoutEdge.Top));
        width = bounds.Width - left - (int)MathF.Round(LayoutNode.GetComputedPadding(LayoutEdge.Right));
        height = bounds.Height - top - (int)MathF.Round(LayoutNode.GetComputedPadding(LayoutEdge.Bottom));
        x = checked(bounds.X + left);
        y = checked(bounds.Y + top);
    }

    protected override void DisposeResources()
    {
        // Drop the measure callback before the view it reads. The view is a native child of the
        // buffer, so it is released first and exactly once.
        LayoutNode.SetMeasureFunc(null);
        view?.Dispose();
        edit?.Dispose();
        events?.Dispose();
        changed = null;
    }
}
