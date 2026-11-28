using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Rendering;
using System.Text;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Text;

public readonly record struct TextMeasurement(uint LineCount, uint MaximumWidth);

/// <summary>Content-cell origin and size of a viewport.</summary>
public readonly record struct EditorViewport(int X, int Y, int Width, int Height);

/// <summary>One visual line: document-global display-column start (including newlines),
/// display width, source logical line and wrap index.</summary>
public readonly record struct TextLineInfo(uint StartColumn, uint Width, uint SourceLine, uint WrapIndex);

public enum TextAlign : byte { Left, Center, Right }
public enum SelectionBehavior : byte { Cell, Word, Line }
public enum SelectionOccupancy : byte { Cell, Boundary }

/// <summary>Owned native view retaining its text buffer. Document disposal invalidates this view.</summary>
public sealed unsafe class TextBufferView : NativeResource
{
    public TextBuffer Document { get; }

    // Accepted options, for a bound facade. ABI 2 has no option/offset getters.
    // No viewport size or layout is cached here: the native scene prepares those.
    internal WrapMode AcceptedWrap { get; private set; } = WrapMode.None;
    internal TextAlign AcceptedAlign { get; private set; }
    internal bool AcceptedTruncate { get; private set; }
    internal Rune? AcceptedTabIndicator { get; private set; }
    internal Color? AcceptedTabColor { get; private set; }
    internal (double X, double Y) AcceptedOffset { get; private set; }
    internal long SelectionRevision { get; private set; }
    internal event Action? SelectionWriting;
    internal event Action? SelectionWritten;
    // Observe the exact checked binding without retaining the node/Session wrapper.
    private NativeReleaseRecord? boundNode;

    private TextBufferView(TextBuffer document, NativeRegistration registration) : base(document.ResourceContext, registration) => Document = document;

    internal static TextBufferView Create(TextBuffer owner, ot_handle document) =>
        owner.ResourceContext.Native.CreateResource(NativeResourceKind.TextView, (ot_context* context, ot_handle* result) =>
        {
            ot_handle handle = document;
            return Native.ot_text_buffer_view_create(context, &handle, result);
        }, registration => new TextBufferView(owner, registration), owningDocument: document);

    private static ot_editor_view_info Info(NativeOwnerState state, ot_handle handle)
    {
        var info = ot_editor_view_info.Init();
        state.Check(Native.ot_text_buffer_view_get_info(state.Pointer, &handle, &info), "ot_text_buffer_view_get_info", handle);
        return info;
    }

    public int VirtualLineCount => checked((int)Use(NativeOperation.MeasurementRead, static (state, handle) => Info(state, handle).virtual_line_count));

    /// <summary>Copies viewport-visible visual lines.</summary>
    public IReadOnlyList<TextLineInfo> GetLineInfo() => GetLines(false);

    /// <summary>Copies all visual lines, independent of viewport clipping (upstream's logical line info).</summary>
    public IReadOnlyList<TextLineInfo> GetLogicalLineInfo() => GetLines(true);

    internal IReadOnlyList<TextLineInfo> GetLogicalLineInfo(int start, int count) => Use(NativeOperation.MeasurementRead, (state, handle) =>
        TextAbi.ReadLines(state, handle, "ot_text_buffer_view_get_lines", start, count, (first, lines, capacity, total) =>
        {
            ot_handle id = handle;
            var info = ot_editor_measure.Init();
            int status = Native.ot_text_buffer_view_get_lines(state.Pointer, &id, 1, first, lines, capacity, &info);
            *total = info.line_count;
            return status;
        }));

    private IReadOnlyList<TextLineInfo> GetLines(bool all) => Use(NativeOperation.MeasurementRead, (state, handle) =>
        TextAbi.ReadLines(state, handle, "ot_text_buffer_view_get_lines", (lines, capacity, info) =>
        {
            ot_handle id = handle;
            return Native.ot_text_buffer_view_get_lines(state.Pointer, &id, all ? 1u : 0, 0, lines, capacity, info);
        }));

    public void SetTruncate(bool value) => SetHorizontalMode(truncate: value);
    public void SetFirstLineOffset(uint columns) => Command(OT_TEXT_VIEW_FIRST_LINE_OFFSET, columns);
    public void SetTextAlign(TextAlign alignment) => Command(OT_TEXT_VIEW_TEXT_ALIGN, (uint)alignment, () => AcceptedAlign = alignment);
    public void SetWrapWidth(uint? width) => Command(OT_TEXT_VIEW_WRAP_WIDTH, width ?? 0);
    public void SetWrapMode(WrapMode mode)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        SetHorizontalMode(wrap: mode);
    }

    private void SetHorizontalMode(WrapMode? wrap = null, bool? truncate = null) =>
        Use(NativeOperation.Mutation, (state, handle) =>
        {
            var nextWrap = wrap ?? AcceptedWrap;
            var nextTruncate = truncate ?? AcceptedTruncate;
            if (IsSceneBound(handle))
            {
                CheckHorizontalOffset(AcceptedOffset.X, nextWrap, nextTruncate);
                // Native invalidates measurement even for a repeated wrap-mode command.
                if (nextWrap == AcceptedWrap && nextTruncate == AcceptedTruncate) return 0;
            }
            if (wrap.HasValue) ApplyCommand(state, handle, OT_TEXT_VIEW_WRAP_MODE, (uint)nextWrap);
            else ApplyCommand(state, handle, OT_TEXT_VIEW_TRUNCATE, nextTruncate ? 1u : 0u);
            AcceptedWrap = nextWrap;
            AcceptedTruncate = nextTruncate;
            return 0;
        });

    private bool IsSceneBound(ot_handle view) => boundNode is { Retired: false, BoundTextView: { } bound } && bound.Equals(view);

    private static void CheckHorizontalOffset(double x, WrapMode wrap, bool truncate)
    {
        if (x != 0 && (wrap != WrapMode.None || truncate))
            throw new InvalidOperationException("A scene-bound text view requires zero horizontal offset when wrapping or truncating. Reset the offset before changing mode or binding.");
    }

    /// <summary>Sets a native tab marker (one Unicode scalar), or null to hide it.</summary>
    public void SetTabIndicator(Rune? indicator) => Command(OT_TEXT_VIEW_TAB_INDICATOR, (uint)(indicator?.Value ?? 0),
        () => AcceptedTabIndicator = indicator is { Value: 0 } ? null : indicator);

    public void SetTabIndicatorColor(Color color) => SetTabIndicatorColor((Color?)color);

    /// <summary>Sets a tab color, or resets it with null.</summary>
    public void SetTabIndicatorColor(Color? color) => Use(NativeOperation.Mutation, (state, handle) =>
    {
        ushort* packed = stackalloc ushort[4];
        if (color is { } value) OptimizedBuffer.Pack(packed, value);
        state.Check(Native.ot_text_buffer_view_set_tab_color(state.Pointer, &handle, color.HasValue ? packed : null),
            "ot_text_buffer_view_set_tab_color", handle);
        AcceptedTabColor = color;
        return 0;
    });

    private void Command(uint command, uint argument, Action? accept = null) => Use(NativeOperation.Mutation, (state, handle) =>
    {
        ApplyCommand(state, handle, command, argument);
        accept?.Invoke();
        return 0;
    });

    private static void ApplyCommand(NativeOwnerState state, ot_handle handle, uint command, uint argument) =>
        state.Check(Native.ot_text_buffer_view_command(state.Pointer, &handle, command, argument), "ot_text_buffer_view_command", handle);

    /// <summary>Native measurement without changing the viewport. Width zero requests intrinsic size.</summary>
    public TextMeasurement Measure(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width); ArgumentOutOfRangeException.ThrowIfNegative(height);
        return Use(NativeOperation.MeasurementRead, (state, handle) =>
        {
            var result = ot_editor_measure.Init();
            state.Check(Native.ot_text_buffer_view_measure(state.Pointer, &handle, (uint)width, (uint)height, &result),
                "ot_text_buffer_view_measure", handle);
            return new TextMeasurement(result.line_count, result.width_cols_max);
        });
    }

    public void SetViewport(int x, int y, int width, int height) => SetBoundOffset(x, y, width, height);
    public void SetViewportSize(int width, int height) => SetViewport(TextAbi.Viewport(0, 0, width, height), null);

    internal void SetBoundOffset(double x, double y, int width, int height) =>
        SetViewport(TextAbi.Viewport((int)x, (int)y, width, height), (x, y));

    private void SetViewport(ot_editor_viewport viewport, (double X, double Y)? offset) => Use(NativeOperation.Mutation, (state, handle) =>
    {
        if (offset is { } next && IsSceneBound(handle)) CheckHorizontalOffset(next.X, AcceptedWrap, AcceptedTruncate);
        var options = viewport;
        state.Check(Native.ot_text_buffer_view_set_viewport(state.Pointer, &handle, &options, offset.HasValue ? 0u : 1u),
            "ot_text_buffer_view_set_viewport", handle);
        if (offset.HasValue) AcceptedOffset = offset.Value;
        return 0;
    });

    /// <summary>Half-open native display-column offsets, with explicit colors.</summary>
    public void Select(uint start, uint end, Color background, Color foreground) => Select(start, end, (Color?)background, foreground);

    /// <summary>Half-open native display-column offsets, counting one per logical newline.</summary>
    public void Select(uint start, uint end, Color? background = null, Color? foreground = null)
    {
        if (end < start) throw new ArgumentOutOfRangeException(nameof(end));
        var selection = TextAbi.Selection(OT_SELECT_DOCUMENT_SET, background, foreground);
        selection.start = start; selection.end = end;
        Select(selection);
    }

    public void ClearSelection() => Select(TextAbi.Selection(OT_SELECT_DOCUMENT_RESET));
    public (uint Start, uint End)? Selection => Use(NativeOperation.MeasurementRead, static (state, handle) => TextAbi.SelectionRange(Info(state, handle)));
    public bool HasSelection => Selection.HasValue;

    public string GetSelectedText() => Use(NativeOperation.MeasurementRead, static (state, handle) =>
        TextAbi.ReadUtf8(state, "ot_text_buffer_view_get_selected_text", handle, (bytes, capacity, count) =>
        { ot_handle id = handle; return Native.ot_text_buffer_view_get_selected_text(state.Pointer, &id, bytes, capacity, count); }));

    /// <summary>Native viewport-local cell columns (x) and virtual rows (y).</summary>
    public bool SetLocalSelection(int anchorX, int anchorY, int focusX, int focusY, Color? background = null, Color? foreground = null,
        SelectionBehavior behavior = SelectionBehavior.Cell) => Select(TextAbi.LocalSelection(false, anchorX, anchorY, focusX, focusY, background, foreground, behavior));

    public bool UpdateLocalSelection(int anchorX, int anchorY, int focusX, int focusY, Color? background = null, Color? foreground = null,
        SelectionBehavior behavior = SelectionBehavior.Cell) => Select(TextAbi.LocalSelection(true, anchorX, anchorY, focusX, focusY, background, foreground, behavior));

    public void ClearLocalSelection() => Select(TextAbi.Selection(OT_SELECT_VIEWPORT_RESET));

    public SelectionOccupancy SelectionOccupancy
    {
        get => Use(NativeOperation.MeasurementRead, static (state, handle) => (SelectionOccupancy)Info(state, handle).selection_occupancy);
        set { var options = TextAbi.Selection(OT_EDITOR_SELECT_OCCUPANCY); options.behavior = (uint)value; Select(options); }
    }

    // The scene records ownership of its own checked writes. Only application
    // writes go through its additional bound selection admission and notification.
    internal bool SelectForScene(ot_editor_selection selection) => Select(selection, notifyScene: false);

    private bool Select(ot_editor_selection selection, bool notifyScene = true) => Use(NativeOperation.Mutation, (state, handle) =>
    {
        bool bound = notifyScene && IsSceneBound(handle);
        if (bound) SelectionWriting?.Invoke();
        var options = selection;
        uint changed;
        state.Check(Native.ot_text_buffer_view_select(state.Pointer, &handle, &options, &changed), "ot_text_buffer_view_select", handle);
        // Occupancy transforms the current selection. The other operations take ownership
        // of its range/anchor, even if the resulting packed offsets happen to be equal.
        if (options.operation != OT_EDITOR_SELECT_OCCUPANCY) SelectionRevision++;
        if (bound) SelectionWritten?.Invoke();
        return changed != 0;
    });

    public void Draw(OptimizedBuffer buffer, int x = 0, int y = 0)
    {
        RequireSameContext(buffer);
        Use(NativeOperation.Mutation, (_, view) => buffer.Use(NativeOperation.Mutation, (state, destination) =>
        {
            ot_handle handle = view;
            state.Check(Native.ot_buffer_draw_text_view(state.Pointer, &destination, null, &handle, x, y), "ot_buffer_draw_text_view", handle);
            return 0;
        }));
    }

    // Native enforces a single binding and clears it on either destroy. The record
    // stores only the accepted identity needed to apply the option guard.
    internal static void Bind(ResourceContext owner, Func<NativeOwnerState, ot_handle> nodeHandle, TextBufferView? view)
    {
        if (view is not null && !ReferenceEquals(owner, view.ResourceContext))
            throw owner.Native.State.Error(OT_WRONG_CONTEXT, "managed view binding Context check", query: false);
        owner.Native.Invoke(NativeOperation.Mutation, state =>
        {
            var node = nodeHandle(state);
            var record = state.SceneNodeRecord(node);
            void SetView(ot_handle* handle)
            {
                ot_handle id = node;
                state.Check(Native.ot_scene_set_text_view(state.Pointer, &id, handle), "ot_scene_set_text_view", id);
                record.BoundTextView = handle is null ? null : *handle;
            }
            if (view is null) SetView(null);
            else view.Use(NativeOperation.Mutation, (_, handle) =>
            {
                CheckHorizontalOffset(view.AcceptedOffset.X, view.AcceptedWrap, view.AcceptedTruncate);
                SetView(&handle);
                view.boundNode = record;
                return 0;
            });
            return 0;
        });
    }
}
