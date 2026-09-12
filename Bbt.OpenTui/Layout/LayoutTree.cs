using System.Runtime.InteropServices;
using Bbt.OpenTui.Interop;

namespace Bbt.OpenTui.Layout;

[StructLayout(LayoutKind.Sequential)]
public readonly record struct LayoutRect(float Left, float Top, float Right, float Bottom, float Width, float Height);
public enum FlexDirection : uint { Column, ColumnReverse, Row, RowReverse }
public enum LayoutUnit : uint { Undefined, Point, Percent, Auto }

/// <summary>Owns an entire Yoga tree. Layout units are native points, mapped to terminal cells by the caller.</summary>
public sealed class LayoutTree : IDisposable
{
    private sealed class TreeHandle : SafeHandle
    {
        internal TreeHandle(nint value) : base(0, true)
        {
            if (value == 0) throw new InvalidOperationException("Yoga allocation failed.");
            SetHandle(value);
        }
        public override bool IsInvalid => handle == 0;
        protected override bool ReleaseHandle() { lock (NativeRuntime.Gate) Native.YogaFree(handle); return true; }
    }
    private readonly TreeHandle handle;
    public LayoutNode Root { get; }
    public LayoutTree()
    {
        lock (NativeRuntime.Gate)
        {
            NativeRuntime.EnsureLoaded();
            var node = Native.YogaCreate(); handle = new(node); Root = new(this, node);
        }
    }
    internal void Check() => ObjectDisposedException.ThrowIf(handle.IsClosed, this);
    public void Calculate(float width, float height)
    {
        LayoutNode.ValidateSize(width); LayoutNode.ValidateSize(height);
        lock (NativeRuntime.Gate) { Check(); Native.YogaCalculate(Root.Pointer, width, height, YogaDirection.LeftToRight); }
    }
    public void Dispose() { lock (NativeRuntime.Gate) handle.Dispose(); }
}

/// <summary>A node borrowed from its tree. Disposing the tree invalidates every node.</summary>
public sealed class LayoutNode
{
    private readonly LayoutTree tree;
    private readonly nint pointer;
    private uint children;
    internal LayoutNode(LayoutTree tree, nint pointer) { this.tree = tree; this.pointer = pointer; }
    internal nint Pointer { get { tree.Check(); return pointer; } }
    public LayoutNode AddChild()
    {
        lock (NativeRuntime.Gate)
        {
            tree.Check(); var child = Native.YogaCreate();
            if (child == 0) throw new InvalidOperationException("Yoga allocation failed.");
            Native.YogaInsert(pointer, child, children++);
            return new(tree, child);
        }
    }
    public LayoutRect Layout { get { lock (NativeRuntime.Gate) { Native.YogaLayout(Pointer, out var layout); return layout; } } }
    public void SetFlexDirection(FlexDirection direction)
    {
        if (!Enum.IsDefined(direction)) throw new ArgumentOutOfRangeException(nameof(direction));
        lock (NativeRuntime.Gate) Native.YogaEnum(Pointer, YogaStyleEnum.FlexDirection, (uint)direction);
    }
    internal static void ValidateSize(float value)
    {
        if (!float.IsFinite(value) || value < 0) throw new ArgumentOutOfRangeException(nameof(value));
    }
    public void SetWidth(float value, LayoutUnit unit = LayoutUnit.Point) => SetSize(YogaDimension.Width, value, unit);
    public void SetHeight(float value, LayoutUnit unit = LayoutUnit.Point) => SetSize(YogaDimension.Height, value, unit);
    private void SetSize(YogaDimension kind, float value, LayoutUnit unit)
    {
        ValidateSize(value);
        if (!Enum.IsDefined(unit)) throw new ArgumentOutOfRangeException(nameof(unit));
        lock (NativeRuntime.Gate) Native.YogaValue(Pointer, kind, YogaEdge.Unused, (uint)unit, value);
    }
}
