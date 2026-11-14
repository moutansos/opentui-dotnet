using System.Text;
using System.Runtime.InteropServices;
using Bbt.OpenTui.Interop;

namespace Bbt.OpenTui.Text;

public sealed unsafe class EditBuffer : NativeResource
{
    private sealed class ReplacementMemory
    {
        internal GCHandle Pin;
        internal byte? Slot;
        internal void Clear() { if (Pin.IsAllocated) Pin.Free(); }
    }

    // Retain the sink until this editor is collected. Explicit sink disposal safely
    // disconnects consumers in native destroyEventSink; editing remains available.
    private readonly NativeEventSink? events;
    private readonly ReplacementMemory replacement;

    public EditBuffer(NativeEventSink? events = null) : this(events, new()) { }

    private EditBuffer(NativeEventSink? events, ReplacementMemory replacement)
        : base(Create(events), h => { Native.DestroyEdit(h); replacement.Clear(); })
    {
        this.events = events;
        this.replacement = replacement;
    }

    private static uint Create(NativeEventSink? events)
    {
        lock (NativeRuntime.Gate)
        {
            NativeRuntime.EnsureLoaded();
            return Native.CreateEdit(WidthMethod.Unicode, events?.Id ?? 0);
        }
    }

    /// <summary>Document text. Replacement reuses retained native storage, clears undo/redo and resets
    /// the caret. CRLF and CR logical line breaks are serialized as LF, matching the native parser.</summary>
    public string Text
    {
        get
        {
            lock (NativeRuntime.Gate)
                return TextBuffer.ReadText(Native.EditTextBuffer(Id));
        }
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            // Match the pinned native text parser: CRLF and lone CR are logical line breaks,
            // and plain-text read-back serializes every logical break as LF.
            byte[] bytes = Encoding.UTF8.GetBytes(value.Replace("\r\n", "\n").Replace('\r', '\n'));

            lock (NativeRuntime.Gate)
            {
                uint id = Id, text = Native.EditTextBuffer(id);
                GCHandle pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                try
                {
                    // Do not reset the text registry: the native editor retains its own AddBuffer
                    // pointer in it. Drop rope/history references before reusing our one borrowed slot.
                    Native.ClearEditHistory(id);
                    Native.ClearEdit(id);
                    byte* p = (byte*)pin.AddrOfPinnedObject();
                    if (replacement.Slot is { } slot)
                    {
                        if (Native.ReplaceTextMemory(text, slot, p, (uint)bytes.Length, 0) == 0)
                            throw new InvalidOperationException("Native edit-buffer replacement failed.");
                    }
                    else
                    {
                        ushort registered = Native.RegisterTextMemory(text, p, (uint)bytes.Length, 0);
                        if (registered == ushort.MaxValue)
                            throw new InvalidOperationException("Native edit-buffer memory registry is full.");
                        replacement.Slot = checked((byte)registered);
                    }
                    replacement.Clear();
                    replacement.Pin = pin;
                    pin = default;
                    Native.SetEditTextFromMemory(id, replacement.Slot.Value);
                    if (TextBuffer.ReadText(text) != Encoding.UTF8.GetString(bytes))
                        throw new InvalidOperationException("Native edit-buffer replacement did not store the requested text.");
                }
                finally { if (pin.IsAllocated) pin.Free(); }
            }
        }
    }

    public void SetStyle(Color foreground, Color background, TextAttributes attributes = TextAttributes.None)
    {
        lock (NativeRuntime.Gate)
            TextBuffer.ApplyStyle(Native.EditTextBuffer(Id), foreground, background, attributes);
    }

    /// <summary>Native document display length, including one position per logical newline.</summary>
    public uint DocumentLength
    {
        get
        {
            lock (NativeRuntime.Gate)
            {
                uint text = Native.EditTextBuffer(Id);
                return checked(Native.TextLength(text) + Native.TextLineCount(text) - 1);
            }
        }
    }

    public void Insert(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        lock (NativeRuntime.Gate)
            fixed (byte* p = bytes) Native.InsertText(Id, p, (uint)bytes.Length);
    }

    /// <summary>Zero-based logical row, native display column and flattened display-column offset.</summary>
    public LogicalCursor CursorPosition
    {
        get
        {
            lock (NativeRuntime.Gate)
            {
                LogicalCursor cursor;
                Native.GetEditCursorPosition(Id, &cursor);
                return cursor;
            }
        }
    }

    /// <summary>Logical end of the cursor's current line: row, display column and flattened offset.</summary>
    public LogicalCursor EndOfLine
    {
        get
        {
            lock (NativeRuntime.Gate)
            {
                LogicalCursor cursor;
                Native.GetEditEol(Id, &cursor);
                return cursor;
            }
        }
    }

    /// <summary>Maps a flattened display-column offset to a logical position. Returns false when the offset
    /// is past the buffer; the output is then zero and is not a position.</summary>
    public bool TryOffsetToPosition(uint offset, out LogicalCursor position)
    {
        LogicalCursor cursor;
        byte found;
        lock (NativeRuntime.Gate)
            found = Native.OffsetToPosition(Id, offset, &cursor);
        position = cursor;
        return found != 0;
    }

    /// <summary>Flattened display-column offset of a logical position, or 0 when the position is not in the buffer.</summary>
    public uint PositionToOffset(uint row, uint column)
    {
        lock (NativeRuntime.Gate)
            return Native.PositionToOffset(Id, row, column);
    }

    /// <summary>Moves the cursor to a flattened display-column offset, clamping through the native mapping.</summary>
    public void SetCursorByOffset(uint offset)
    {
        lock (NativeRuntime.Gate)
            Native.SetEditCursorByOffset(Id, offset);
    }

    /// <summary>Copies a half-open range of native display-column offsets, not UTF-16 indexes.
    /// Native clamps to the document and includes whole graphemes intersecting the range.
    /// Never use these offsets as C# string indexes.</summary>
    public string GetTextRange(uint start, uint end)
    {
        if (end < start) throw new ArgumentOutOfRangeException(nameof(end));
        lock (NativeRuntime.Gate)
        {
            byte[] bytes = new byte[checked((int)Native.TextByteSize(Native.EditTextBuffer(Id)))];
            fixed (byte* p = bytes)
                return Encoding.UTF8.GetString(bytes, 0, checked((int)Native.EditTextRange(Id, start, end, p, (uint)bytes.Length)));
        }
    }

    /// <summary>Discards undo and redo history without replacing the document or moving its caret.</summary>
    public void ClearHistory() { lock (NativeRuntime.Gate) Native.ClearEditHistory(Id); }

    /// <summary>Zero-based logical row and native display-column position. A wrapped visual row is a different coordinate space;
    /// use <see cref="EditorView.VisualCursor"/> for that.</summary>
    public (uint Row, uint Column) Cursor
    {
        get
        {
            lock (NativeRuntime.Gate)
            {
                Native.GetEditCursor(Id, out uint row, out uint col);
                return (row, col);
            }
        }
        set
        {
            lock (NativeRuntime.Gate)
                Native.SetEditCursor(Id, value.Row, value.Column);
        }
    }

    /// <summary>Native grapheme-aware movement; a wide cluster is one step, not one column.</summary>
    public void MoveLeft() { lock (NativeRuntime.Gate) Native.MoveLeft(Id); }
    public void MoveRight() { lock (NativeRuntime.Gate) Native.MoveRight(Id); }
    public void MoveUp() { lock (NativeRuntime.Gate) Native.MoveUp(Id); }
    public void MoveDown() { lock (NativeRuntime.Gate) Native.MoveDown(Id); }
    public void NewLine() { lock (NativeRuntime.Gate) Native.NewLine(Id); }

    public void DeleteLine() { lock (NativeRuntime.Gate) Native.DeleteLine(Id); }

    public void DeleteRange(uint startRow, uint startCol, uint endRow, uint endCol)
    {
        lock (NativeRuntime.Gate)
            Native.DeleteRange(Id, startRow, startCol, endRow, endCol);
    }

    public void GotoLine(uint line) { lock (NativeRuntime.Gate) Native.GotoLine(Id, line); }

    public LogicalCursor NextWordBoundary()
    {
        LogicalCursor cursor;
        lock (NativeRuntime.Gate)
            Native.GetNextWordBoundary(Id, &cursor);
        return cursor;
    }

    public LogicalCursor PrevWordBoundary()
    {
        LogicalCursor cursor;
        lock (NativeRuntime.Gate)
            Native.GetPrevWordBoundary(Id, &cursor);
        return cursor;
    }

    public void Backspace() { lock (NativeRuntime.Gate) Native.Backspace(Id); }
    public void Delete() { lock (NativeRuntime.Gate) Native.Delete(Id); }
    public bool CanUndo { get { lock (NativeRuntime.Gate) return Native.CanUndo(Id) != 0; } }
    public bool CanRedo { get { lock (NativeRuntime.Gate) return Native.CanRedo(Id) != 0; } }

    public void Undo()
    {
        byte metadata;
        lock (NativeRuntime.Gate) Native.Undo(Id, &metadata, 1);
    }

    public void Redo()
    {
        byte metadata;
        lock (NativeRuntime.Gate) Native.Redo(Id, &metadata, 1);
    }

    public EditorView CreateView(int width, int height)
    {
        Rendering.OptimizedBuffer.Dimensions(width, height);
        lock (NativeRuntime.Gate) return new EditorView(this, width, height);
    }
}
