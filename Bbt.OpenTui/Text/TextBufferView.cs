using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Rendering;
using System.Runtime.InteropServices;
using System.Text;

namespace Bbt.OpenTui.Text;

public enum WrapMode : byte { None, Character, Word }

[StructLayout(LayoutKind.Sequential)]
public readonly record struct TextMeasurement(uint LineCount, uint MaximumWidth);

/// <summary>Content-cell origin of a viewport. Width and height are the viewport size in cells.</summary>
public readonly record struct EditorViewport(int X, int Y, int Width, int Height);

/// <summary>One visual line: document-global display-column start (including newlines),
/// display width, source logical line and wrap index.</summary>
public readonly record struct TextLineInfo(uint StartColumn, uint Width, uint SourceLine, uint WrapIndex);

/// <summary>Owned native view retaining its text buffer. Parent disposal invalidates this view.</summary>
public sealed unsafe class TextBufferView : NativeResource
{
    internal TextBufferView(TextBuffer owner) :
        base(Native.CreateTextView(owner.Id), Native.DestroyTextView, owner)
    { owner.RegisterViewSlot(); }

    public int VirtualLineCount
    {
        get
        {
            lock (NativeRuntime.Gate)
                return checked((int)Native.TextLines(Id));
        }
    }

    /// <summary>Copies viewport-visible visual lines. Snapshots remain valid after mutation/disposal.</summary>
    public IReadOnlyList<TextLineInfo> GetLineInfo() => GetLines(false);

    /// <summary>Copies all visual lines, independent of viewport clipping (upstream's logical line info).</summary>
    public IReadOnlyList<TextLineInfo> GetLogicalLineInfo() => GetLines(true);

    private IReadOnlyList<TextLineInfo> GetLines(bool all)
    {
        lock (NativeRuntime.Gate)
        {
            return ReadLines(Id, all);
        }
    }

    // The editor's borrowed text-view handle is read only while its owner is validated under the native gate.
    internal static IReadOnlyList<TextLineInfo> ReadLines(uint id, bool all)
    {
        // Reentrant for existing callers, which also hold the gate while validating the owner
        // and obtaining its handle. Never expose/copy native borrowed arrays outside this gate.
        lock (NativeRuntime.Gate)
        {
            NativeLineInfo info;
            if (all) Native.TextLogicalLineInfo(id, out info);
            else Native.TextLineInfo(id, out info);
            if (info.StartsLength != info.WidthsLength || info.StartsLength != info.SourcesLength || info.StartsLength != info.WrapsLength)
                throw new InvalidOperationException("Native text line arrays have inconsistent lengths.");
            TextLineInfo[] lines = new TextLineInfo[checked((int)info.StartsLength)];
            for (int i = 0; i < lines.Length; i++)
                lines[i] = new(info.Starts[i], info.Widths[i], info.Sources[i], info.Wraps[i]);
            return Array.AsReadOnly(lines);
        }
    }

    public void SetTruncate(bool value)
    {
        lock (NativeRuntime.Gate) Native.TextTruncate(Id, value ? (byte)1 : (byte)0);
    }

    /// <summary>Sets a native tab marker (one Unicode scalar), or null to hide it.</summary>
    public void SetTabIndicator(Rune? indicator)
    {
        lock (NativeRuntime.Gate) Native.TextTabIndicator(Id, (uint)(indicator?.Value ?? 0));
    }

    public void SetTabIndicatorColor(Color color)
    {
        lock (NativeRuntime.Gate) Native.TextTabIndicatorColor(Id, &color);
    }

    /// <summary>Native measurement without changing the viewport. Width zero requests intrinsic (unwrapped) size.</summary>
    public TextMeasurement Measure(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width); ArgumentOutOfRangeException.ThrowIfNegative(height);

        lock (NativeRuntime.Gate)
        {
            if (Native.MeasureText(Id, (uint)width, (uint)height, out TextMeasurement result) == 0)
                throw new InvalidOperationException("Native text measurement failed.");

            return result;
        }
    }

    public void SetWrapMode(WrapMode mode)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));

        lock (NativeRuntime.Gate)
            Native.TextWrap(Id, (byte)mode);
    }

    public void SetViewport(int x, int y, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(x); ArgumentOutOfRangeException.ThrowIfNegative(y);
        OptimizedBuffer.Dimensions(width, height);

        lock (NativeRuntime.Gate)
            Native.TextViewport(Id, (uint)x, (uint)y, (uint)width, (uint)height);
    }

    /// <summary>Selects a half-open range of native display-column offsets, not UTF-16 or UTF-8 indices.</summary>
    public void Select(uint start, uint end, Color background, Color foreground)
    {
        if (end < start) throw new ArgumentOutOfRangeException(nameof(end));

        lock (NativeRuntime.Gate)
            Native.TextSelection(Id, start, end, &background, &foreground);
    }

    public void ClearSelection()
    {
        lock (NativeRuntime.Gate)
            Native.ResetTextSelection(Id);
    }

    public void Draw(OptimizedBuffer buffer, int x = 0, int y = 0)
    {
        ArgumentNullException.ThrowIfNull(buffer);

        lock (NativeRuntime.Gate)
            Native.DrawTextView(buffer.Id, Id, x, y);
    }
}
