using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Rendering;
using System.Text;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Text;

/// <summary>Owned native view retaining its edit document. Document disposal invalidates this view.</summary>
public sealed unsafe class EditorView : NativeResource
{
    private readonly TextResourceState<Action> lifetime;
    public EditBuffer Document { get; }
    /// <summary>Experimental marks shared with the document and its other views.</summary>
    public ExtmarksController Extmarks => Use(NativeOperation.MeasurementRead, (_, _) => Document.Extmarks);
    // Installed by the owning scene widget; standalone views have no scene guard.
    internal Action? SelectionWriting { get; set; }
    internal event Action? SelectionChanged
    {
        add => lifetime.Add(this, value);
        remove => lifetime.Remove(value);
    }
    internal Color SelectionBackground { get; private set; } = Color.Rgb(0x26, 0x4f, 0x78);
    internal Color SelectionForeground { get; private set; } = Color.White;
    internal long SelectionResetRevision { get; private set; }
    internal long SelectionOccupancyRevision { get; private set; }

    private EditorView(EditBuffer document, NativeRegistration registration, TextResourceState<Action> lifetime)
        : base(document.ResourceContext, registration)
    {
        Document = document;
        this.lifetime = lifetime;
    }

    internal static EditorView Create(EditBuffer owner, ot_handle document, uint width, uint height)
    {
        TextResourceState<Action> lifetime = new();
        return owner.ResourceContext.Native.CreateResource(NativeResourceKind.EditorView, (ot_context* context, ot_handle* result) =>
        {
            ot_handle handle = document;
            return Native.ot_editor_view_create(context, &handle, width, height, result);
        }, registration => new EditorView(owner, registration, lifetime), owningDocument: document, retirement: lifetime);
    }

    private T Mutate<T>(Func<NativeOwnerState, ot_handle, T> action, bool selectionChanged = false, bool sceneProjection = false,
        Func<ExtmarksController, Action<T, bool>>? track = null) =>
        Use(NativeOperation.Mutation, (state, view) =>
        {
            if (selectionChanged && !sceneProjection) SelectionWriting?.Invoke();
            return Document.Mutate((_, _) => action(state, view), selectionChanged ? NotifySelection : null, sceneProjection, track);
        });

    private void NotifySelection()
    {
        if (lifetime.Snapshot() is not { } handlers) return;
        List<Exception>? errors = null;
        foreach (Action handler in handlers.GetInvocationList())
        {
            if (!IsLive || !Document.IsLive) break;
            try { handler(); }
            catch (Exception error) { (errors ??= []).Add(error); }
        }
        if (errors is { Count: 1 }) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is not null) throw new AggregateException(errors);
    }

    public void SetWrapMode(WrapMode mode)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        Command(OT_EDITOR_WRAP_MODE, (uint)mode);
    }

    public void SetViewport(int x, int y, int width, int height, bool moveCursor = false) =>
        SetViewport(TextAbi.Viewport(x, y, width, height), sizeOnly: false, moveCursor);

    public void SetViewportSize(int width, int height) => SetViewport(TextAbi.Viewport(0, 0, width, height), sizeOnly: true, moveCursor: false);

    private void SetViewport(ot_editor_viewport viewport, bool sizeOnly, bool moveCursor) => Mutate((state, handle) =>
    {
        var options = viewport;
        state.Check(Native.ot_editor_view_set_viewport(state.Pointer, &handle, &options, sizeOnly ? 1u : 0, moveCursor ? 1u : 0),
            "ot_editor_view_set_viewport", handle);
        return 0;
    });

    /// <summary>Current content viewport. Reading it may apply a pending scroll to the caret.</summary>
    public EditorViewport? Viewport => Use(NativeOperation.MeasurementRead, static (state, handle) =>
    {
        var options = ot_editor_viewport.Init();
        state.Check(Native.ot_editor_view_get_viewport(state.Pointer, &handle, &options), "ot_editor_view_get_viewport", handle);
        return (EditorViewport?)new EditorViewport((int)options.x, (int)options.y, (int)options.width, (int)options.height);
    });

    /// <summary>Fraction of the viewport, clamped by native to [0, 0.5].</summary>
    public void SetScrollMargin(float margin)
    {
        if (!float.IsFinite(margin)) throw new ArgumentOutOfRangeException(nameof(margin));
        Mutate((state, handle) =>
        {
            state.Check(Native.ot_editor_view_set_scroll_margin(state.Pointer, &handle, margin), "ot_editor_view_set_scroll_margin", handle);
            return 0;
        });
    }

    private static ot_editor_view_info Info(NativeOwnerState state, ot_handle handle, bool followCursor)
    {
        var info = ot_editor_view_info.Init();
        state.Check(Native.ot_editor_view_get_info(state.Pointer, &handle, followCursor ? 1u : 0, &info), "ot_editor_view_get_info", handle);
        return info;
    }

    public int VirtualLineCount => checked((int)Use(NativeOperation.MeasurementRead, static (state, handle) => Info(state, handle, true).virtual_line_count));
    public int TotalVirtualLineCount => checked((int)Use(NativeOperation.MeasurementRead, static (state, handle) => Info(state, handle, false).total_virtual_line_count));

    // Use the same native follow-caret preparation as paint before accepting a wheel offset.
    internal void PrepareForRender() => Use(NativeOperation.MeasurementRead, static (state, handle) => Info(state, handle, true));

    /// <summary>Native measurement without changing the viewport. Width zero requests intrinsic size.</summary>
    public TextMeasurement Measure(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width); ArgumentOutOfRangeException.ThrowIfNegative(height);
        return Use(NativeOperation.MeasurementRead, (state, handle) =>
        {
            var result = ot_editor_measure.Init();
            state.Check(Native.ot_editor_view_measure(state.Pointer, &handle, (uint)width, (uint)height, &result), "ot_editor_view_measure", handle);
            return new TextMeasurement(result.line_count, result.width_cols_max);
        });
    }

    /// <summary>Viewport-relative caret. Reading it can lay out text and apply a due scroll.
    /// Use <see cref="LogicalCursor"/> if only document coordinates are needed.</summary>
    public VisualCursor VisualCursor => Position(OT_EDITOR_POSITION_CURSOR);
    public VisualCursor VisualLineStart => Position(OT_EDITOR_POSITION_VISUAL_SOL);
    public VisualCursor VisualLineEnd => Position(OT_EDITOR_POSITION_VISUAL_EOL);
    public LogicalCursor LogicalCursor => Use(NativeOperation.MeasurementRead, (_, _) => Document.CursorPosition);
    public uint CursorOffset => LogicalCursor.Offset;

    private VisualCursor Position(uint query) => Use(NativeOperation.MeasurementRead, (state, handle) =>
    {
        var cursor = ot_editor_position.Init();
        state.Check(Native.ot_editor_view_get_position(state.Pointer, &handle, query, &cursor), "ot_editor_view_get_position", handle);
        return new VisualCursor(cursor.visual_row, cursor.visual_col, cursor.logical_row, cursor.logical_col, cursor.offset);
    });

    public void MoveUpVisual() => MoveVertical(down: false, respectVirtual: true);
    public void MoveDownVisual() => MoveVertical(down: true, respectVirtual: true);
    internal void MoveVertical(bool down, bool respectVirtual) =>
        MoveCommand(down ? OT_EDITOR_MOVE_DOWN : OT_EDITOR_MOVE_UP, 0, respectVirtual);
    public void GotoVisualLineEnd() => Command(OT_EDITOR_GOTO_LINE_END);
    /// <summary>Moves the logical caret; scrolling remains due until a native view observation or render.</summary>
    public void SetCursorByOffset(uint offset) => MoveCommand(OT_EDITOR_CURSOR_OFFSET, offset, respectVirtual: true);
    public void SetTabIndicator(Rune? indicator) => Use(NativeOperation.Mutation, (state, handle) =>
    {
        state.Check(Native.ot_editor_view_command(state.Pointer, &handle, OT_EDITOR_TAB_INDICATOR, (uint)(indicator?.Value ?? 0)),
            "ot_editor_view_command", handle);
        return 0;
    });
    public void DeleteSelection() => Command(OT_EDITOR_DELETE_SELECTION, selectionChanged: true,
        track: marks => Selection is { } range ? marks.TrackSplice<int>(range.Start, range.End) : marks.TrackSplice<int>(0));

    private void MoveCommand(uint command, uint argument, bool respectVirtual) => Mutate((state, handle) =>
    {
        void Move(uint offset) => ExecuteCommand(state, handle, command, offset);
        if (respectVirtual && Document.HasVirtualExtmarks && !HasSelection)
            Document.MoveWithVirtual(Move, argument, byOffset: command == OT_EDITOR_CURSOR_OFFSET, nearest: true);
        else Move(argument);
        return 0;
    });

    private void Command(uint command, uint argument = 0, bool selectionChanged = false,
        Func<ExtmarksController, Action<int, bool>>? track = null) => Mutate((state, handle) =>
    {
        ExecuteCommand(state, handle, command, argument);
        return 0;
    }, selectionChanged, track: track);

    private static void ExecuteCommand(NativeOwnerState state, ot_handle handle, uint command, uint argument) =>
        state.Check(Native.ot_editor_view_command(state.Pointer, &handle, command, argument), "ot_editor_view_command", handle);

    public void SetTabIndicatorColor(Color? color) => Use(NativeOperation.Mutation, (state, handle) =>
    {
        ushort* packed = stackalloc ushort[4];
        if (color is { } value) OptimizedBuffer.Pack(packed, value);
        state.Check(Native.ot_editor_view_set_tab_color(state.Pointer, &handle, color.HasValue ? packed : null), "ot_editor_view_set_tab_color", handle);
        return 0;
    });

    /// <summary>Half-open native display-column selection, or null for no selection. Does not lay out text.</summary>
    public (uint Start, uint End)? Selection => Use(NativeOperation.MeasurementRead, static (state, handle) => TextAbi.SelectionRange(SelectionInfo(state, handle)));
    public bool HasSelection => Selection.HasValue;

    private static ot_editor_view_info SelectionInfo(NativeOwnerState state, ot_handle handle)
    {
        var info = ot_editor_view_info.Init();
        state.Check(Native.ot_editor_view_get_selection(state.Pointer, &handle, &info), "ot_editor_view_get_selection", handle);
        return info;
    }

    /// <summary>Half-open native display-column offsets, with explicit colors.</summary>
    public void Select(uint start, uint end, Color background, Color foreground) => Select(start, end, (Color?)background, foreground);

    /// <summary>Half-open native display-column offsets.</summary>
    public void Select(uint start, uint end, Color? background = null, Color? foreground = null)
        => SelectDocumentRange(start, end, background, foreground, sceneProjection: false);

    internal void SelectDocumentRange(uint start, uint end, Color? background, Color? foreground, bool sceneProjection)
    {
        if (end < start) throw new ArgumentOutOfRangeException(nameof(end));
        var selection = TextAbi.Selection(OT_SELECT_DOCUMENT_SET, background, foreground);
        selection.start = start; selection.end = end;
        Select(selection, background, foreground, sceneProjection);
    }

    public void ClearSelection() => Select(TextAbi.Selection(OT_SELECT_DOCUMENT_RESET));

    /// <summary>Native viewport-local cell columns (x) and virtual rows (y).</summary>
    public bool SetLocalSelection(int anchorX, int anchorY, int focusX, int focusY, Color? background = null, Color? foreground = null,
        SelectionBehavior behavior = SelectionBehavior.Cell, bool updateCursor = false, bool followCursor = false) =>
        SelectLocal(false, anchorX, anchorY, focusX, focusY, background, foreground, behavior, updateCursor, followCursor);

    public bool UpdateLocalSelection(int anchorX, int anchorY, int focusX, int focusY, Color? background = null, Color? foreground = null,
        SelectionBehavior behavior = SelectionBehavior.Cell, bool updateCursor = false, bool followCursor = false) =>
        SelectLocal(true, anchorX, anchorY, focusX, focusY, background, foreground, behavior, updateCursor, followCursor);

    private bool SelectLocal(bool update, int anchorX, int anchorY, int focusX, int focusY, Color? background, Color? foreground,
        SelectionBehavior behavior, bool updateCursor, bool followCursor)
    {
        var selection = TextAbi.LocalSelection(update, anchorX, anchorY, focusX, focusY, background, foreground, behavior);
        selection.update_cursor = updateCursor ? 1u : 0;
        selection.follow_cursor = followCursor ? 1u : 0;
        return Select(selection, background, foreground);
    }

    public void ClearLocalSelection() => Select(TextAbi.Selection(OT_SELECT_VIEWPORT_RESET));

    public SelectionOccupancy SelectionOccupancy
    {
        get => Use(NativeOperation.MeasurementRead, static (state, handle) => (SelectionOccupancy)SelectionInfo(state, handle).selection_occupancy);
        set { var options = TextAbi.Selection(OT_EDITOR_SELECT_OCCUPANCY); options.behavior = (uint)value; Select(options); }
    }

    internal void SelectForScene(ot_editor_selection selection) => Select(selection, sceneProjection: true);

    private bool Select(ot_editor_selection selection, Color? background = null, Color? foreground = null,
        bool sceneProjection = false) => Mutate((state, handle) =>
    {
        var options = selection;
        uint changed;
        state.Check(Native.ot_editor_view_select(state.Pointer, &handle, &options, &changed), "ot_editor_view_select", handle);
        if (options.operation is OT_SELECT_DOCUMENT_RESET or OT_SELECT_VIEWPORT_RESET) SelectionResetRevision++;
        if (options.operation == OT_EDITOR_SELECT_OCCUPANCY) SelectionOccupancyRevision++;
        if (background is { } bg) SelectionBackground = bg;
        if (foreground is { } fg) SelectionForeground = fg;
        return changed != 0;
    }, selectionChanged: true, sceneProjection: sceneProjection);

    /// <summary>Copies the selected view text, including placeholder text when shown, without changing the edit document.</summary>
    public string GetSelectedText() => Use(NativeOperation.MeasurementRead, static (state, handle) =>
        TextAbi.ReadUtf8(state, "ot_editor_view_get_selected_text", handle, (bytes, capacity, count) =>
        { ot_handle id = handle; return Native.ot_editor_view_get_selected_text(state.Pointer, &id, bytes, capacity, count); }));

    /// <summary>Atomically replaces the selection (or inserts at the caret) using native editor history.</summary>
    public void ReplaceSelection(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        Mutate((state, handle) =>
        {
            uint steps;
            fixed (byte* data = bytes)
                state.Check(Native.ot_editor_view_replace_selection(state.Pointer, &handle, data, (uint)bytes.Length, &steps),
                    "ot_editor_view_replace_selection", handle);
            return steps;
        }, selectionChanged: true, track: marks => marks.TrackSelectionReplacement(Selection, bytes.Length != 0));
    }

    public IReadOnlyList<TextLineInfo> GetLineInfo() => GetLines(false);
    /// <summary>Copies all native visual lines, including rows outside the editor viewport.</summary>
    public IReadOnlyList<TextLineInfo> GetLogicalLineInfo() => GetLines(true);

    private IReadOnlyList<TextLineInfo> GetLines(bool all) => Use(NativeOperation.MeasurementRead, (state, handle) =>
        TextAbi.ReadLines(state, handle, "ot_editor_view_get_lines", (lines, capacity, info) =>
        {
            ot_handle id = handle;
            return Native.ot_editor_view_get_lines(state.Pointer, &id, all ? 1u : 0, lines, capacity, info);
        }));

    /// <summary>Sets copied styled placeholder text shown while the document has zero native display extent,
    /// including a non-empty string of zero-width text. Selection may copy the placeholder without editing the document.
    /// Pass an empty styled value to clear the placeholder. Links are not supported.</summary>
    public void SetPlaceholder(StyledText value)
    {
        var (bytes, chunks, _) = TextAbi.EncodeStyled(value, allowLinks: false);
        Mutate((state, handle) =>
        {
            fixed (byte* data = bytes)
            fixed (ot_styled_text_chunk* records = chunks)
                state.Check(Native.ot_editor_view_set_placeholder(state.Pointer, &handle, data, (uint)bytes.Length, records, (uint)chunks.Length),
                    "ot_editor_view_set_placeholder", handle);
            return 0;
        });
    }

    public void Draw(OptimizedBuffer buffer, int x = 0, int y = 0)
    {
        RequireSameContext(buffer);
        Use(NativeOperation.Mutation, (_, view) => buffer.Use(NativeOperation.Mutation, (state, destination) =>
        {
            ot_handle handle = view;
            state.Check(Native.ot_buffer_draw_editor_view(state.Pointer, &destination, null, &handle, x, y), "ot_buffer_draw_editor_view", handle);
            return 0;
        }));
    }

    internal static void Bind(ResourceContext owner, Func<NativeOwnerState, ot_handle> nodeHandle, EditorView? view) =>
        TextAbi.BindEditorView(owner, nodeHandle, view);
}
