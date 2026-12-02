using System.Runtime.ExceptionServices;
using System.Text;
using Bbt.OpenTui.Interop;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Text;

public enum EditChangeKind : uint
{
    CursorChanged = OT_EDIT_CURSOR_CHANGED,
    ContentChanged = OT_EDIT_CONTENT_CHANGED,
    HistoryCursorChanged = OT_EDIT_HISTORY_CURSOR_CHANGED,
}

/// <summary>An editable document. Its views share content and a logical caret, but own their viewport and selection.</summary>
public sealed unsafe class EditBuffer : NativeResource
{
    private sealed class EditLifetime : TextResourceState<EventHandler<EditChangeKind>>
    {
        internal ExtmarksController? Extmarks { get; set; }
        internal override void Retire()
        {
            Extmarks?.Retire();
            Extmarks = null;
            base.Retire();
        }
    }

    private readonly EditLifetime lifetime;
    private readonly WidthMethod widthMethod;
    private readonly Queue<(uint Kind, Action? After)> notifications = new();
    private HashSet<ushort>? manualHighlightReferences;
    private bool delivering;
    private int notificationDepth;
    private int operationDepth;
    private EditChangeKind? pendingChange;

    // One owned widget may observe completed logical operations without installing another
    // native callback. Public subscribers still receive the original ordered native signals.
    internal Action<EditChangeKind>? OperationChanged { get; set; }
    // Mark the scene's presented mapping stale before any editor subscriber can reenter.
    // This observer only marks accepted native content changes; user notifications keep their order.
    internal Action? SceneContentChanged { get; set; }
    internal Action? ExtmarkPaintChanged { get; set; }
    // Shared by the document and every view that can mutate its projected editor state.
    // Admission can provide an acceptance callback for an edit during gesture cleanup.
    internal Func<Action?>? AdmitSceneMutation { get; set; }

    internal T BatchNotifications<T>(Func<T> action)
    {
        notificationDepth++;
        operationDepth++;
        T result = default!;
        Exception? primary = null;
        try { result = action(); }
        catch (Exception error) { primary = error; }
        finally
        {
            if (--operationDepth == 0) QueueOperationChanged();
            notificationDepth--;
        }
        try { PublishNotifications(); }
        catch (Exception delivery) when (primary is not null) { throw new AggregateException(primary, delivery); }
        if (primary is not null) ExceptionDispatchInfo.Capture(primary).Throw();
        return result;
    }

    // A synchronous widget callback can start a new logical edit while the outer batch
    // still defers resource delivery. Seal the completed edit before admitting that work.
    internal void BeforeNotifications(Action callback)
    {
        QueueOperationChanged();
        int previousDepth = operationDepth;
        operationDepth = 0;
        try { callback(); }
        finally { operationDepth = previousDepth; }
    }

    public EditBuffer(ResourceContext owner, WidthMethod widthMethod = WidthMethod.Unicode) : this(owner, widthMethod, new()) { }

    private EditBuffer(ResourceContext owner, WidthMethod method, EditLifetime lifetime)
        : base(owner, Create(owner, method, lifetime)) => (this.lifetime, widthMethod) = (lifetime, method);

    private static NativeRegistration Create(ResourceContext owner, WidthMethod method, EditLifetime lifetime)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var options = TextAbi.DocumentOptions(method);
        return owner.Native.Invoke(NativeOperation.Mutation, state =>
        {
            state.EnsureEditObserver();
            return owner.Native.CreateResource(NativeResourceKind.EditBuffer, (ot_context* context, ot_handle* result) =>
            {
                var args = options;
                return Native.ot_edit_buffer_create(context, &args, result);
            }, static registration => registration, retirement: lifetime);
        });
    }

    /// <summary>Native notifications delivered on the Context owner after native returns, in document order.
    /// They are invalidation signals, not snapshots. Reentrant edits queue their notifications behind the current batch.
    /// Subscriptions are dropped on retirement. Adding after release is requested or retirement throws; removing is harmless.</summary>
    public event EventHandler<EditChangeKind>? Changed
    {
        add => lifetime.Add(this, value);
        remove => lifetime.Remove(value);
    }

    /// <summary>Experimental marks shared by this document and its views.</summary>
    public ExtmarksController Extmarks => Use(NativeOperation.MeasurementRead, (_, _) => lifetime.Extmarks ??= new(this));
    internal bool HasVirtualExtmarks => lifetime.Extmarks is { HasVirtual: true };

    internal T Mutate<T>(Func<NativeOwnerState, ot_handle, T> operation, Action? after = null, bool sceneProjection = false,
        Func<ExtmarksController, Action<T, bool>>? track = null) =>
        Use(NativeOperation.Mutation, (state, handle) =>
        {
            Action? acceptSceneMutation = sceneProjection ? null : AdmitSceneMutation?.Invoke();
            var complete = lifetime.Extmarks is { } extmarks ? track?.Invoke(extmarks) : null;
            T result = default!;
            return state.RunEditMutation(handle, () => result = operation(state, handle), (events, accepted) =>
            {
                if (accepted) acceptSceneMutation?.Invoke();
                Deliver(events, accepted ? after : null, accepted && complete is not null ? changed => complete(result, changed) : null);
            });
        });

    private void Deliver(List<uint>? events, Action? after, Action<bool>? complete)
    {
        if (!IsLive) return;
        bool contentChanged = false;
        if (events is not null) foreach (uint kind in events)
        {
            notifications.Enqueue((kind, null));
            if (kind == OT_EDIT_CONTENT_CHANGED)
            {
                contentChanged = true;
                pendingChange = EditChangeKind.ContentChanged;
            }
            else if (kind is OT_EDIT_CURSOR_CHANGED or OT_EDIT_HISTORY_CURSOR_CHANGED)
                pendingChange ??= EditChangeKind.CursorChanged;
        }
        if (contentChanged) SceneContentChanged?.Invoke();
        if (after is not null) notifications.Enqueue((0, after));
        if (operationDepth == 0) QueueOperationChanged();
        // Accepted marker state must be visible even to the first raw observer. If only
        // native highlight projection fails, the accepted edit must still be published.
        Exception? primary = null;
        try { complete?.Invoke(contentChanged); }
        catch (Exception error) { primary = error; }
        try { PublishNotifications(); }
        catch (Exception delivery) when (primary is not null) { throw new AggregateException(primary, delivery); }
        if (primary is not null) ExceptionDispatchInfo.Capture(primary).Throw();
    }

    private void QueueOperationChanged()
    {
        if (pendingChange is { } kind && OperationChanged is { } operationChanged)
            notifications.Enqueue((0, () => operationChanged(kind)));
        pendingChange = null;
    }

    private void PublishNotifications()
    {
        if (notificationDepth != 0) return;
        if (delivering) return;

        List<Exception>? errors = null;
        void Run(Action action)
        {
            try { action(); }
            catch (Exception error) { (errors ??= []).Add(error); }
        }

        delivering = true;
        try
        {
            while (IsLive && notifications.TryDequeue(out var next))
            {
                if (next.After is { } notify) Run(notify);
                else if (lifetime.Snapshot() is { } handlers)
                    foreach (EventHandler<EditChangeKind> handler in handlers.GetInvocationList())
                    {
                        if (!IsLive) break;
                        Run(() => handler(this, (EditChangeKind)next.Kind));
                    }
            }
        }
        finally { notifications.Clear(); delivering = false; }
        if (errors is { Count: 1 }) ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors is not null) throw new AggregateException(errors);
    }

    private static ot_edit_buffer_info Info(NativeOwnerState state, ot_handle handle)
    {
        var info = ot_edit_buffer_info.Init();
        state.Check(Native.ot_edit_buffer_get_info(state.Pointer, &handle, &info), "ot_edit_buffer_get_info", handle);
        return info;
    }

    /// <summary>Replacement clears undo/redo and resets the caret. Native named highlights on surviving rows are retained.
    /// Logical line breaks read back as LF.</summary>
    public string Text
    {
        get => Use(NativeOperation.MeasurementRead, static (state, handle) => TextAbi.ReadUtf8(state, "ot_edit_buffer_get_text", handle,
            (bytes, capacity, count) => { ot_handle id = handle; return Native.ot_edit_buffer_get_text(state.Pointer, &id, bytes, capacity, count); }));
        set => SetText(value, preserveHistory: false);
    }

    /// <summary>Replaces the entire document and resets the caret, creating an undo point.
    /// Native named highlights on surviving rows are retained.</summary>
    public void ReplaceText(string text) => SetText(text, preserveHistory: true);

    private void SetText(string text, bool preserveHistory)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        Mutate((state, handle) =>
        {
            fixed (byte* data = bytes)
                state.Check(Native.ot_edit_buffer_set_text(state.Pointer, &handle, data, (uint)bytes.Length, preserveHistory ? 1u : 0),
                    "ot_edit_buffer_set_text", handle);
            return 0;
        }, track: marks => (_, _) => marks.ReplaceDocument(preserveHistory));
    }

    public void Insert(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        Mutate((state, handle) =>
        {
            fixed (byte* data = bytes) state.Check(Native.ot_edit_buffer_insert_text(state.Pointer, &handle, data, (uint)bytes.Length), "ot_edit_buffer_insert_text", handle);
            return 0;
        }, track: marks => marks.TrackSplice<int>(CursorPosition.Offset));
    }

    public uint LineCount => Use(NativeOperation.MeasurementRead, static (state, handle) => Info(state, handle).line_count);
    public byte TabWidth
    {
        get => (byte)Use(NativeOperation.MeasurementRead, static (state, handle) => Info(state, handle).tab_width);
        set => Mutate((state, handle) =>
        {
            state.Check(Native.ot_edit_buffer_set_tab_width(state.Pointer, &handle, value), "ot_edit_buffer_set_tab_width", handle);
            return 0;
        }, track: marks =>
        {
            byte old = TabWidth;
            return (_, _) => { if (TabWidth != old) marks.TabWidthChanged(); };
        });
    }

    /// <summary>Native display length including one position per newline. Does not lay out a view.</summary>
    public uint DocumentLength => Position(OT_EDIT_POSITION_END).Offset;

    /// <summary>Zero-based logical row, display column and flattened offset. Does not lay out a view.</summary>
    public LogicalCursor CursorPosition => Use(NativeOperation.MeasurementRead, static (state, handle) =>
    {
        var info = Info(state, handle);
        return new LogicalCursor(info.cursor_row, info.cursor_col, info.cursor_offset);
    });

    public LogicalCursor EndOfLine => Position(OT_EDIT_POSITION_EOL);
    internal LogicalCursor PreviousCharacterBoundary => Position(OT_EDIT_POSITION_PREV_CHAR);

    internal uint NextCharacterOffset(uint offset) => CharacterRangeAt(offset).End;
    internal uint PreviousCharacterBoundaryAt(uint offset) => offset == 0 ? 0 : CharacterRangeAt(offset - 1).Start;

    // ABI 2 has no cursor-unit query at an arbitrary offset. A one-cell native range
    // copies the whole intersected grapheme. Find its start without moving the live caret.
    private (uint Start, uint End) CharacterRangeAt(uint offset)
    {
        uint exclusive = offset + 1;
        string grapheme = GetTextRange(offset, exclusive);
        if (grapheme.Length == 0) return (offset, offset);
        uint width = MeasureText(grapheme);
        if (width <= 1) return (offset, offset + width);

        uint start = offset - Math.Min(offset, width - 1);
        uint last = offset;
        while (start < last)
        {
            uint middle = start + (last - start) / 2;
            // Moving before the grapheme adds an occupied cell. A copied range can
            // pick up leading zero-width bytes without changing its measured span.
            string probe = GetTextRange(middle, exclusive);
            if (probe == grapheme || MeasureText(probe) == width) last = middle;
            else start = middle + 1;
        }

        if (widthMethod != WidthMethod.WcWidth) return (start, start + width);

        // WcWidth moves by code point, while the range reader still copies graphemes.
        // Ask the same native width method for each scalar's contribution.
        foreach (Rune rune in grapheme.EnumerateRunes())
        {
            uint end = start + MeasureText(rune.ToString());
            if (offset < end) return (start, end);
            start = end;
        }
        return (offset, offset);
    }
    public LogicalCursor NextWordBoundary() => Position(OT_EDIT_POSITION_NEXT_WORD);
    public LogicalCursor PrevWordBoundary() => Position(OT_EDIT_POSITION_PREV_WORD);

    /// <summary>Returns false (and a zero result) when past the document.</summary>
    public bool TryOffsetToPosition(uint offset, out LogicalCursor position)
    {
        var result = QueryPosition(OT_EDIT_POSITION_OFFSET, offset, 0);
        position = new(result.row, result.col, result.offset);
        return result.valid != 0;
    }

    /// <summary>Flattened display-column offset, or 0 for an invalid position.</summary>
    public uint PositionToOffset(uint row, uint column) => QueryPosition(OT_EDIT_POSITION_COORDS, row, column).offset;
    /// <summary>Start of a logical line in flattened display columns, or 0 for an invalid row.</summary>
    public uint GetLineStartOffset(uint row) => QueryPosition(OT_EDIT_POSITION_LINE_START, row, 0).offset;

    private LogicalCursor Position(uint query)
    {
        var result = QueryPosition(query, 0, 0);
        return new(result.row, result.col, result.offset);
    }

    private ot_edit_position QueryPosition(uint query, uint first, uint second) => Use(NativeOperation.MeasurementRead, (state, handle) =>
    {
        var result = ot_edit_position.Init();
        state.Check(Native.ot_edit_buffer_get_position(state.Pointer, &handle, query, first, second, &result), "ot_edit_buffer_get_position", handle);
        return result;
    });

    /// <summary>Zero-based logical row and native display column, never a wrapped visual row.</summary>
    public (uint Row, uint Column) Cursor
    {
        get { var cursor = CursorPosition; return (cursor.Row, cursor.Column); }
        set => Mutate((state, handle) =>
        {
            state.Check(Native.ot_edit_buffer_set_cursor(state.Pointer, &handle, value.Row, value.Column), "ot_edit_buffer_set_cursor", handle);
            return 0;
        });
    }

    /// <summary>Copies intersected whole graphemes from a half-open flattened display-column range.</summary>
    public string GetTextRange(uint start, uint end)
    {
        if (end < start) throw new ArgumentOutOfRangeException(nameof(end));
        return ReadRange(0, 0, start, 0, end);
    }

    /// <summary>Copies a half-open range by zero-based logical rows and display columns.</summary>
    public string GetTextRangeByCoords(uint startRow, uint startColumn, uint endRow, uint endColumn) =>
        ReadRange(1, startRow, startColumn, endRow, endColumn);

    private string ReadRange(uint byCoords, uint startRow, uint startColumn, uint endRow, uint endColumn) =>
        Use(NativeOperation.MeasurementRead, (state, handle) => TextAbi.ReadUtf8(state, "ot_edit_buffer_get_range", handle,
            (bytes, capacity, count) =>
            {
                ot_handle id = handle;
                return Native.ot_edit_buffer_get_range(state.Pointer, &id, byCoords, startRow, startColumn, endRow, endColumn, bytes, capacity, count);
            }));

    public uint MeasureText(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        return Use(NativeOperation.MeasurementRead, (state, handle) =>
        {
            uint width;
            fixed (byte* data = bytes)
                state.Check(Native.ot_edit_buffer_measure_text(state.Pointer, &handle, data, (uint)bytes.Length, &width), "ot_edit_buffer_measure_text", handle);
            return width;
        });
    }

    public void SetCursorByOffset(uint offset) => SetCursorByOffset(offset, respectVirtual: true);
    internal void SetCursorByOffset(uint offset, bool respectVirtual) => MoveCommand(OT_EDIT_CURSOR_OFFSET, offset, respectVirtual);
    public void MoveLeft() => MoveHorizontal(false, respectVirtual: true);
    public void MoveRight() => MoveHorizontal(true, respectVirtual: true);
    internal void MoveHorizontal(bool right, bool respectVirtual) => MoveCommand(right ? OT_EDIT_MOVE_RIGHT : OT_EDIT_MOVE_LEFT, 0, respectVirtual);
    public void MoveUp() => Command(OT_EDIT_MOVE_UP);
    public void MoveDown() => Command(OT_EDIT_MOVE_DOWN);
    public void GotoLine(uint line) => Command(OT_EDIT_GOTO_LINE, line);
    public void NewLine() => Command(OT_EDIT_NEW_LINE, track: marks => marks.TrackSplice<int>(CursorPosition.Offset));
    public void DeleteLine() => Command(OT_EDIT_DELETE_LINE, track: marks =>
    {
        uint row = CursorPosition.Row;
        uint start = GetLineStartOffset(row);
        if (row + 1 < LineCount) return marks.TrackSplice<int>(start, GetLineStartOffset(row + 1));
        return marks.TrackSplice<int>(row == 0 ? start : start - 1, DocumentLength);
    });
    public void Backspace() => DeleteAtCaret(backward: true);
    public void Delete() => DeleteAtCaret(backward: false);
    public void Clear() => Command(OT_EDIT_CLEAR, track: marks => (_, _) => marks.ClearDocument());
    public void ClearHistory() => Command(OT_EDIT_CLEAR_HISTORY, track: marks => (_, _) => marks.ClearHistory());

    private void DeleteAtCaret(bool backward)
    {
        Extmark? virtualMark = null;
        Mutate((state, handle) =>
        {
            if (virtualMark is { } mark && TryOffsetToPosition(mark.Start, out var start) && TryOffsetToPosition(mark.End, out var end))
                DeleteNativeRange(state, handle, start.Row, start.Column, end.Row, end.Column);
            else
                ExecuteCommand(state, handle, backward ? OT_EDIT_BACKSPACE : OT_EDIT_DELETE_FORWARD, 0);
            return 0;
        }, track: marks =>
        {
            LogicalCursor cursor = CursorPosition;
            virtualMark = marks.VirtualDeletion(cursor.Offset, backward);
            if (virtualMark is { } mark) return marks.TrackSplice<int>(mark.Start, mark.End);
            if (backward) return marks.TrackSplice<int>(PreviousCharacterBoundary.Offset, cursor.Offset);
            return marks.TrackSplice<int>(cursor.Offset, NextCharacterOffset(cursor.Offset));
        });
    }

    private void MoveCommand(uint command, uint argument, bool respectVirtual) => Mutate((state, handle) =>
    {
        void Move(uint offset) => ExecuteCommand(state, handle, command, offset);
        if (respectVirtual) MoveWithVirtual(Move, argument, byOffset: command == OT_EDIT_CURSOR_OFFSET);
        else Move(argument);
        return 0;
    });

    // Runs inside the existing native event capture. Cursor correction uses the same checked
    // document caret; it does not prepare another view or publish an intermediate callback.
    internal void MoveWithVirtual(Action<uint> move, uint argument, bool byOffset, bool nearest = false)
    {
        if (lifetime.Extmarks is not { HasVirtual: true } marks) { move(argument); return; }
        uint before = CursorPosition.Offset;
        if (byOffset)
        {
            move(marks.MoveOutsideVirtual(before, argument));
            return;
        }
        move(argument);
        uint current = CursorPosition.Offset;
        uint target = marks.MoveOutsideVirtual(before, current, nearest);
        if (target != current) Use(NativeOperation.Mutation, (state, handle) =>
        {
            ExecuteCommand(state, handle, OT_EDIT_CURSOR_OFFSET, target);
            return 0;
        });
    }

    private void Command(uint command, uint argument = 0, Func<ExtmarksController, Action<int, bool>>? track = null) => Mutate((state, handle) =>
    {
        ExecuteCommand(state, handle, command, argument);
        return 0;
    }, track: track);

    private static void ExecuteCommand(NativeOwnerState state, ot_handle handle, uint command, uint argument) =>
        state.Check(Native.ot_edit_buffer_command(state.Pointer, &handle, command, argument), "ot_edit_buffer_command", handle);

    public void DeleteRange(uint startRow, uint startCol, uint endRow, uint endCol) => Mutate((state, handle) =>
    {
        DeleteNativeRange(state, handle, startRow, startCol, endRow, endCol);
        return 0;
    }, track: marks =>
    {
        uint start = PositionToOffset(startRow, startCol), end = PositionToOffset(endRow, endCol);
        return marks.TrackSplice<int>(Math.Min(start, end), Math.Max(start, end));
    });

    private static void DeleteNativeRange(NativeOwnerState state, ot_handle handle, uint startRow, uint startCol, uint endRow, uint endCol) =>
        state.Check(Native.ot_edit_buffer_delete_range(state.Pointer, &handle, startRow, startCol, endRow, endCol), "ot_edit_buffer_delete_range", handle);

    public bool CanUndo => Use(NativeOperation.MeasurementRead, static (state, handle) => Info(state, handle).can_undo != 0);
    public bool CanRedo => Use(NativeOperation.MeasurementRead, static (state, handle) => Info(state, handle).can_redo != 0);
    public void Undo() => History(false);
    public void Redo() => History(true);

    private void History(bool redo) => Mutate((state, handle) =>
    {
        const uint capacity = 64;
        byte* bytes = stackalloc byte[(int)capacity];
        uint count;
        state.Check(Native.ot_edit_buffer_history(state.Pointer, &handle, redo ? 1u : 0, bytes, capacity, &count), "ot_edit_buffer_history", handle);
        return 0;
    }, track: marks => (_, changed) => { if (changed) marks.History(redo); });

    public void SetStyle(Color foreground, Color background, TextAttributes attributes = TextAttributes.None) => SetDefaults(foreground, background, attributes);

    public void SetDefaults(Color? foreground, Color? background, TextAttributes? attributes) =>
        Use(NativeOperation.Mutation, (state, handle) =>
        {
            var style = TextAbi.Style(foreground, background, attributes);
            state.Check(Native.ot_edit_buffer_set_defaults(state.Pointer, &handle, 7, &style), "ot_edit_buffer_set_defaults", handle);
            return 0;
        });

    internal SyntaxStyle? AttachedSyntaxStyle => Use(NativeOperation.MeasurementRead, (_, _) =>
        lifetime.SyntaxStyle is { IsLive: true } style ? style : null);

    /// <summary>Attach a shared table, or detach with null. Existing highlight IDs are not rewritten.</summary>
    public void SetSyntaxStyle(SyntaxStyle? style)
    {
        if (style is not null) RequireSameContext(style);
        Use(NativeOperation.Mutation, (state, document) =>
        {
            void Attach(ot_handle* table)
            {
                ot_handle handle = document;
                state.Check(Native.ot_edit_buffer_set_syntax_style(state.Pointer, &handle, table), "ot_edit_buffer_set_syntax_style", handle);
            }
            if (style is null) Attach(null);
            else style.Use(NativeOperation.Mutation, (_, handle) => { Attach(&handle); return 0; });
            lifetime.SyntaxStyle = style;
            lifetime.Extmarks?.RefreshHighlights();
            return 0;
        });
    }

    /// <summary>Half-open global display-column range excluding line breaks.</summary>
    public void AddHighlight(uint start, uint end, TextHighlightStyle style, byte priority = 2, ushort reference = 0) =>
        Add(OT_EDIT_HIGHLIGHT_ADD_RANGE, 0, start, end, style, priority, reference);

    /// <summary>Half-open display columns in one logical line.</summary>
    public void AddLineHighlight(uint line, uint start, uint end, TextHighlightStyle style, byte priority = 2, ushort reference = 0) =>
        Add(OT_EDIT_HIGHLIGHT_ADD_LINE, line, start, end, style, priority, reference);

    private void Add(uint operation, uint argument, uint start, uint end, TextHighlightStyle style, byte priority, ushort reference)
    {
        ArgumentNullException.ThrowIfNull(style);
        if (end < start) throw new ArgumentOutOfRangeException(nameof(end));
        Use(NativeOperation.Mutation, (state, handle) =>
        {
            CheckManualHighlightReference(reference);
            Highlight(state, handle, operation, argument, style, start, end, priority, reference);
            (manualHighlightReferences ??= []).Add(reference);
            return 0;
        });
    }

    public void RemoveHighlights(ushort reference) => Use(NativeOperation.Mutation, (state, handle) =>
    {
        CheckManualHighlightReference(reference);
        Highlight(state, handle, OT_EDIT_HIGHLIGHT_REMOVE_REF, reference);
        manualHighlightReferences?.Remove(reference);
        return 0;
    });
    public void ClearLineHighlights(uint line) => Use(NativeOperation.Mutation, (state, handle) =>
    {
        Highlight(state, handle, OT_EDIT_HIGHLIGHT_CLEAR_LINE, line);
        return 0;
    });
    public void ClearHighlights() => Use(NativeOperation.Mutation, (state, handle) =>
    {
        Highlight(state, handle, OT_EDIT_HIGHLIGHT_CLEAR_ALL, 0);
        manualHighlightReferences?.Clear();
        return 0;
    });

    private void CheckManualHighlightReference(ushort reference)
    {
        if (lifetime.Extmarks?.HighlightReference == reference)
            throw new ArgumentException("This highlight reference belongs to the document's extmarks.", nameof(reference));
    }

    internal ushort ReserveExtmarkHighlightReference()
    {
        for (int candidate = ushort.MaxValue; candidate >= 0; candidate--)
            if (manualHighlightReferences?.Contains((ushort)candidate) != true) return (ushort)candidate;
        throw new InvalidOperationException("No highlight reference is available for extmarks.");
    }

    internal void RemoveExtmarkHighlights(ushort reference) => Use(NativeOperation.Mutation, (state, handle) =>
    {
        Highlight(state, handle, OT_EDIT_HIGHLIGHT_REMOVE_REF, reference);
        return 0;
    });

    internal void AddExtmarkHighlight(uint start, uint end, TextHighlightStyle style, byte priority, ushort reference) =>
        Use(NativeOperation.Mutation, (state, handle) =>
        {
            Highlight(state, handle, OT_EDIT_HIGHLIGHT_ADD_RANGE, 0, style, start, end, priority, reference);
            return 0;
        });

    private void Highlight(NativeOwnerState state, ot_handle handle, uint operation, uint argument,
        TextHighlightStyle? style = null, uint start = 0, uint end = 0, byte priority = 0, ushort reference = 0)
    {
        ot_edit_highlight record = new() { start = start, end = end, style_id = style?.RequireBound(lifetime.SyntaxStyle) ?? 0, priority = priority, @ref = reference };
        state.Check(Native.ot_edit_buffer_highlight(state.Pointer, &handle, operation, argument, style is null ? null : &record),
            "ot_edit_buffer_highlight", handle);
    }

    public IReadOnlyList<TextHighlight> GetLineHighlights(uint line) => Use(NativeOperation.MeasurementRead, (state, handle) =>
        TextAbi.ReadHighlights(state, handle, line, "ot_edit_buffer_get_highlights", Native.ot_edit_buffer_get_highlights));

    public EditorView CreateView(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width); ArgumentOutOfRangeException.ThrowIfNegative(height);
        return Use(NativeOperation.Mutation, (_, document) => EditorView.Create(this, document, (uint)width, (uint)height));
    }
}
