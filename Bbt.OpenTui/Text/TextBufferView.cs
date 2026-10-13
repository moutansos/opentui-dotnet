using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Rendering;
using System.Runtime.InteropServices;

namespace Bbt.OpenTui.Text;

public enum WrapMode : byte { None, Character, Word }

[StructLayout(LayoutKind.Sequential)]
public readonly record struct TextMeasurement(uint LineCount, uint MaximumWidth);

/// <summary>Content-cell origin of a viewport. Width and height are the viewport size in cells.</summary>
public readonly record struct EditorViewport(int X, int Y, int Width, int Height);

/// <summary>Owned native view retaining its text buffer. Parent disposal invalidates this view.</summary>
public sealed unsafe class TextBufferView : NativeResource
{
    internal TextBufferView(TextBuffer owner) :
        base(Native.CreateTextView(owner.Id), Native.DestroyTextView, owner)
    { }

    public int VirtualLineCount
    {
        get
        {
            lock (NativeRuntime.Gate)
                return checked((int)Native.TextLines(Id));
        }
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
