using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Text;

public sealed unsafe class EditorView : NativeResource
{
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

    /// <summary>Half-open native display-column offsets.</summary>
    public void Select(uint start, uint end, Color background, Color foreground)
    {
        if (end < start) throw new ArgumentOutOfRangeException(nameof(end));

        lock (NativeRuntime.Gate)
            Native.EditorSelection(Id, start, end, &background, &foreground);
    }

    public void DeleteSelection()
    {
        lock (NativeRuntime.Gate)
            Native.DeleteSelection(Id);
    }

    public void Draw(OptimizedBuffer buffer, int x = 0, int y = 0)
    {
        ArgumentNullException.ThrowIfNull(buffer);

        lock (NativeRuntime.Gate)
            Native.DrawEditor(buffer.Id, Id, x, y);
    }
}
