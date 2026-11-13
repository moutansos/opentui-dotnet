using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Text;

public sealed unsafe class EditorView : NativeResource
{
    internal event Action? SelectionChanged;
    internal Color SelectionBackground { get; private set; } = Color.Rgb(0x26, 0x4f, 0x78);
    internal Color SelectionForeground { get; private set; } = Color.White;
    internal EditorView(EditBuffer owner, int width, int height) :
        base(Native.CreateEditor(owner.Id, (uint)width, (uint)height), Native.DestroyEditor, owner)
    { }

    public void SetWrapMode(WrapMode mode)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));

        lock (NativeRuntime.Gate)
            Native.EditorWrap(Id, (byte)mode);
    }

    public void SetViewport(int x, int y, int width, int height, bool moveCursor = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(x); ArgumentOutOfRangeException.ThrowIfNegative(y);
        OptimizedBuffer.Dimensions(width, height);

        lock (NativeRuntime.Gate)
            Native.EditorViewport(Id, (uint)x, (uint)y, (uint)width, (uint)height, (byte)(moveCursor ? 1 : 0));
    }

    /// <summary>Changes the viewport size and keeps the current content offsets. Native scrolling then
    /// keeps the caret inside the new size.</summary>
    public void SetViewportSize(int width, int height)
    {
        OptimizedBuffer.Dimensions(width, height);
        lock (NativeRuntime.Gate)
            Native.EditorViewportSize(Id, (uint)width, (uint)height);
    }

    /// <summary>The current content viewport, or null when the view has none. Offsets are content cells, not frame cells.</summary>
    public EditorViewport? Viewport
    {
        get
        {
            lock (NativeRuntime.Gate)
            {
                if (Native.EditorGetViewport(Id, out uint x, out uint y, out uint width, out uint height) == 0) return null;
                return new((int)x, (int)y, (int)width, (int)height);
            }
        }
    }

    /// <summary>Fraction of the viewport, from 0 to 0.5, kept clear around the caret when native scrolling follows it.
    /// Values outside that range are clamped by native.</summary>
    public void SetScrollMargin(float margin)
    {
        if (!float.IsFinite(margin)) throw new ArgumentOutOfRangeException(nameof(margin));
        lock (NativeRuntime.Gate)
            Native.EditorScrollMargin(Id, margin);
    }

    /// <summary>Wrapped lines currently inside the viewport.</summary>
    public int VirtualLineCount
    {
        get
        {
            lock (NativeRuntime.Gate)
                return checked((int)Native.EditorVirtualLines(Id));
        }
    }

    /// <summary>Wrapped lines in the whole document, including lines scrolled out of the viewport.</summary>
    public int TotalVirtualLineCount
    {
        get
        {
            lock (NativeRuntime.Gate)
                return checked((int)Native.EditorTotalVirtualLines(Id));
        }
    }

    /// <summary>Native measurement of the wrapped document without changing the viewport.
    /// Width zero requests the intrinsic (unwrapped) size.</summary>
    public TextMeasurement Measure(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width); ArgumentOutOfRangeException.ThrowIfNegative(height);

        lock (NativeRuntime.Gate)
        {
            if (Native.MeasureText(Native.EditorTextView(Id), (uint)width, (uint)height, out TextMeasurement result) == 0)
                throw new InvalidOperationException("Native editor measurement failed.");

            return result;
        }
    }

    /// <summary>Viewport-relative visual position of the caret, with the matching logical position and display-column offset.
    /// Visual row 0 is the first line currently visible, not the first line of the document. Reading it also scrolls
    /// the viewport so the caret stays inside the scroll margin.</summary>
    public VisualCursor VisualCursor
    {
        get
        {
            lock (NativeRuntime.Gate)
            {
                VisualCursor cursor;
                Native.EditorVisualCursor(Id, &cursor);
                return cursor;
            }
        }
    }

    /// <summary>Start of the caret's current wrapped line, in viewport-relative visual coordinates.</summary>
    public VisualCursor VisualLineStart
    {
        get
        {
            lock (NativeRuntime.Gate)
            {
                VisualCursor cursor;
                Native.EditorVisualSol(Id, &cursor);
                return cursor;
            }
        }
    }

    /// <summary>End of the caret's current wrapped line, in viewport-relative visual coordinates.</summary>
    public VisualCursor VisualLineEnd
    {
        get
        {
            lock (NativeRuntime.Gate)
            {
                VisualCursor cursor;
                Native.EditorVisualEol(Id, &cursor);
                return cursor;
            }
        }
    }

    /// <summary>Moves one wrapped visual line up, keeping the display column, and scrolls to keep the caret visible.</summary>
    public void MoveUpVisual() { lock (NativeRuntime.Gate) Native.EditorMoveUp(Id); }

    /// <summary>Moves one wrapped visual line down, keeping the display column, and scrolls to keep the caret visible.</summary>
    public void MoveDownVisual() { lock (NativeRuntime.Gate) Native.EditorMoveDown(Id); }

    /// <summary>Moves to the end of the caret's current wrapped line and scrolls to keep it visible.</summary>
    public void GotoVisualLineEnd() { lock (NativeRuntime.Gate) Native.EditorGotoVisualLineEnd(Id); }

    /// <summary>Moves the caret to a flattened display-column offset and scrolls to keep it visible.</summary>
    public void SetCursorByOffset(uint offset)
    {
        lock (NativeRuntime.Gate)
            Native.EditorCursorByOffset(Id, offset);
    }

    public void ClearSelection()
    {
        lock (NativeRuntime.Gate)
            Native.ResetEditorSelection(Id);
        SelectionChanged?.Invoke();
    }

    /// <summary>The half-open native display-column selection, or null when there is none.
    /// A zero-width native selection is reported as none.</summary>
    public (uint Start, uint End)? Selection
    {
        get
        {
            lock (NativeRuntime.Gate)
            {
                ulong packed = Native.EditorGetSelection(Id);
                if (packed == ulong.MaxValue) return null;
                return ((uint)(packed >> 32), (uint)packed);
            }
        }
    }

    /// <summary>Half-open native display-column offsets.</summary>
    public void Select(uint start, uint end, Color background, Color foreground)
    {
        if (end < start) throw new ArgumentOutOfRangeException(nameof(end));

        lock (NativeRuntime.Gate)
        {
            Native.EditorSelection(Id, start, end, &background, &foreground);
            SelectionBackground = background;
            SelectionForeground = foreground;
        }
        SelectionChanged?.Invoke();
    }

    public void DeleteSelection()
    {
        lock (NativeRuntime.Gate)
            Native.DeleteSelection(Id);
        SelectionChanged?.Invoke();
    }

    /// <summary>Copies all native visual lines, including rows outside the editor viewport.</summary>
    public IReadOnlyList<TextLineInfo> GetLogicalLineInfo()
    {
        lock (NativeRuntime.Gate) return TextBufferView.ReadLines(Native.EditorTextView(Id), all: true);
    }

    public void Draw(OptimizedBuffer buffer, int x = 0, int y = 0)
    {
        ArgumentNullException.ThrowIfNull(buffer);

        lock (NativeRuntime.Gate)
            Native.DrawEditor(buffer.Id, Id, x, y);
    }
}
