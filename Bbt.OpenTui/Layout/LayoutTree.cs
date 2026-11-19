using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Bbt.OpenTui.Interop;

namespace Bbt.OpenTui.Layout;

/// <summary>Owns one authoritative Yoga tree, including detached nodes. Use on one application thread.</summary>
public sealed unsafe class LayoutTree : IDisposable
{
    private sealed class TreeHandle : SafeHandle
    {
        internal readonly HashSet<nint> Nodes = [];

        internal TreeHandle() : base(0, true) { SetHandle(1); }

        public override bool IsInvalid => handle == 0;

        protected override bool ReleaseHandle()
        {
            lock (NativeRuntime.Gate)
                foreach (nint node in Nodes) { Measured.Remove(node); Native.YogaFreeSingle(node); }

            return true;
        }
    }

    private readonly TreeHandle handle = new();

    // Weak routing avoids making every measured tree a permanent GC root.
    private static readonly Dictionary<nint, WeakReference<LayoutNode>> Measured = [];
    [ThreadStatic] private static bool calculating;
    [ThreadStatic] private static ExceptionDispatchInfo? measureError;
    public LayoutNode Root { get; }

    public LayoutTree()
    {
        lock (NativeRuntime.Gate)
        {
            NativeRuntime.EnsureLoaded();
            Native.YogaMeasureCallback((nint)(delegate* unmanaged[Cdecl]<nint, float, uint, float, uint, void>)&Measure);
            Root = CreateNode();
        }
    }

    internal bool IsDisposed => handle.IsClosed;
    internal void Check() => ObjectDisposedException.ThrowIf(IsDisposed, this);

    internal void CheckMutable()
    {
        Check();
        if (calculating) throw new InvalidOperationException("Layout cannot be mutated or recalculated during measurement.");
    }

    public LayoutNode CreateNode()
    {
        lock (NativeRuntime.Gate)
        {
            CheckMutable();
            nint pointer = Native.YogaCreate();
            if (pointer == 0) throw new InvalidOperationException("Yoga allocation failed.");
            handle.Nodes.Add(pointer);
            return new(this, pointer);
        }
    }

    internal void Free(nint pointer)
    {
        Measured.Remove(pointer); handle.Nodes.Remove(pointer); Native.YogaFreeSingle(pointer);
    }

    internal static void Route(LayoutNode node, bool enabled)
    {
        if (enabled) Measured[node.Pointer] = new(node);
        else Measured.Remove(node.Pointer);
        Native.YogaSetMeasure(node.Pointer, enabled ? (byte)1 : (byte)0);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Measure(nint pointer, float width, uint widthMode, float height, uint heightMode)
    {
        try
        {
            if (!Measured.TryGetValue(pointer, out WeakReference<LayoutNode>? reference) || !reference.TryGetTarget(out LayoutNode? node))
                throw new InvalidOperationException("The measured node is unavailable.");
            LayoutSize size = node.Measure!(width, (MeasureMode)widthMode, height, (MeasureMode)heightMode);
            LayoutNode.ValidateSize(size.Width); LayoutNode.ValidateSize(size.Height);
            Native.YogaMeasureResult(size.Width, size.Height);
        }
        catch (Exception error)
        {
            measureError ??= ExceptionDispatchInfo.Capture(error);
            Native.YogaMeasureResult(0, 0);
        }
    }

    public void Calculate(float width, float height)
    {
        LayoutNode.ValidateSize(width); LayoutNode.ValidateSize(height);
        lock (NativeRuntime.Gate)
        {
            CheckMutable(); calculating = true; measureError = null;
            try { Native.YogaCalculate(Root.Pointer, width, height, YogaDirection.LeftToRight); }
            finally { calculating = false; GC.KeepAlive(this); }
            ExceptionDispatchInfo? error = measureError; measureError = null;
            if (error is not null)
            {
                // Failed callbacks must not leave a cached successful zero measurement.
                foreach (WeakReference<LayoutNode> node in Measured.Values)
                    if (node.TryGetTarget(out LayoutNode? target) && target.Tree == this) target.MarkDirty();
                error.Throw();
            }
        }
    }

    public void Dispose()
    {
        lock (NativeRuntime.Gate)
        {
            if (handle.IsClosed) return;
            CheckMutable();
            handle.Dispose();
        }
    }
}

/// <summary>A tree-owned Yoga node. Dispose removes and frees its subtree; detached nodes remain owned by the tree.</summary>
public sealed class LayoutNode : IDisposable
{
    internal LayoutTree Tree { get; }
    private readonly nint pointer;
    private readonly List<LayoutNode> children = [];
    private LayoutNode? parent;
    private bool disposed;
    internal Func<float, MeasureMode, float, MeasureMode, LayoutSize>? Measure { get; private set; }

    internal LayoutNode(LayoutTree tree, nint pointer)
    {
        Tree = tree;
        this.pointer = pointer;
    }

    internal nint Pointer
    {
        get
        {
            Check();
            return pointer;
        }
    }

    private void Check()
    {
        Tree.Check();
        ObjectDisposedException.ThrowIf(disposed, this);
    }

    private void CheckMutable()
    {
        Check();
        Tree.CheckMutable();
    }

    public LayoutNode AddChild()
    {
        lock (NativeRuntime.Gate)
        {
            CheckMutable();
            if (Measure is not null) throw new InvalidOperationException("Measured nodes cannot have children.");

            LayoutNode child = Tree.CreateNode();
            InsertChild(child, children.Count);
            return child;
        }
    }

    public void InsertChild(LayoutNode child, int index)
    {
        ArgumentNullException.ThrowIfNull(child);

        lock (NativeRuntime.Gate)
        {
            CheckMutable();
            child.Check();

            if (Tree != child.Tree || child == Tree.Root)
                throw new ArgumentException("Child must be a non-root node from this tree.", nameof(child));
            if (Measure is not null) throw new InvalidOperationException("Measured nodes cannot have children.");
            if (index < 0 || index > children.Count) throw new ArgumentOutOfRangeException(nameof(index));

            for (LayoutNode? ancestor = this; ancestor is not null; ancestor = ancestor.parent)
                if (ancestor == child) throw new InvalidOperationException("Layout trees cannot contain cycles.");

            if (child.parent == this && children.IndexOf(child) < index) index--;

            child.parent?.RemoveChild(child);
            Native.YogaInsert(pointer, child.pointer, (uint)index);
            children.Insert(index, child);
            child.parent = this;
        }
    }

    public bool RemoveChild(LayoutNode child)
    {
        ArgumentNullException.ThrowIfNull(child);

        lock (NativeRuntime.Gate)
        {
            CheckMutable();
            if (!children.Remove(child)) return false;

            Native.YogaRemove(pointer, child.pointer);
            child.parent = null;
            return true;
        }
    }

    public LayoutRect Layout
    {
        get
        {
            lock (NativeRuntime.Gate)
            {
                Native.YogaLayout(Pointer, out LayoutRect layout);
                return layout;
            }
        }
    }

    public float GetComputedPadding(LayoutEdge edge)
    {
        if (!Enum.IsDefined(edge)) throw new ArgumentOutOfRangeException(nameof(edge));

        lock (NativeRuntime.Gate) return Native.YogaLayoutEdge(Pointer, 1, edge);
    }

    public void SetFlexDirection(FlexDirection direction)
    {
        if (!Enum.IsDefined(direction)) throw new ArgumentOutOfRangeException(nameof(direction));

        lock (NativeRuntime.Gate)
        {
            CheckMutable();
            Native.YogaEnum(pointer, YogaStyleEnum.FlexDirection, (uint)direction);
        }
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

        lock (NativeRuntime.Gate)
        {
            CheckMutable();
            Native.YogaValue(pointer, kind, YogaEdge.Unused, (uint)unit, value);
        }
    }

    public void SetBorder(LayoutEdge edge, float value)
    {
        if (!Enum.IsDefined(edge)) throw new ArgumentOutOfRangeException(nameof(edge));
        ValidateSize(value);

        lock (NativeRuntime.Gate)
        {
            CheckMutable();
            Native.YogaBorder(pointer, edge, value);
        }
    }

    public void SetVisible(bool visible)
    {
        lock (NativeRuntime.Gate)
        {
            CheckMutable();
            Native.YogaEnum(pointer, YogaStyleEnum.Display, visible ? 0u : 1u);
        }
    }

    public void SetMeasureFunc(Func<float, MeasureMode, float, MeasureMode, LayoutSize>? measure)
    {
        lock (NativeRuntime.Gate)
        {
            CheckMutable();
            if (measure is not null && children.Count > 0)
                throw new InvalidOperationException("Only leaf nodes can be measured.");

            // The pinned Yoga unset operation does not invalidate cached measurements.
            // Explicit dirtying is legal only while the old measure function is installed.
            if (Measure is not null && measure is null) Native.YogaMarkDirty(pointer);

            Measure = measure;
            LayoutTree.Route(this, measure is not null);

            if (measure is not null) Native.YogaMarkDirty(pointer);
        }
    }

    public void MarkDirty()
    {
        lock (NativeRuntime.Gate)
        {
            CheckMutable();
            if (Measure is null) throw new InvalidOperationException("Only measured nodes can be explicitly marked dirty.");
            Native.YogaMarkDirty(pointer);
        }
    }

    public void Apply(LayoutOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        lock (NativeRuntime.Gate)
        {
            CheckMutable();

            Value(YogaDimension.Width, options.Width);
            Value(YogaDimension.Height, options.Height);
            Value(YogaDimension.MinWidth, options.MinWidth);
            Value(YogaDimension.MinHeight, options.MinHeight);
            Value(YogaDimension.MaxWidth, options.MaxWidth);
            Value(YogaDimension.MaxHeight, options.MaxHeight);
            Value(YogaDimension.FlexBasis, options.FlexBasis);

            Native.YogaFloat(pointer, 1, options.FlexGrow);
            Native.YogaFloat(pointer, 2, options.FlexShrink ?? (options.Width.Unit == LayoutUnit.Point || options.Height.Unit == LayoutUnit.Point ? 0 : 1));
            Native.YogaEnum(pointer, YogaStyleEnum.FlexDirection, (uint)options.FlexDirection);
            Native.YogaEnum(pointer, YogaStyleEnum.Wrap, (uint)options.FlexWrap);
            Native.YogaEnum(pointer, YogaStyleEnum.AlignItems, (uint)options.AlignItems);
            Native.YogaEnum(pointer, YogaStyleEnum.AlignSelf, (uint)options.AlignSelf);
            Native.YogaEnum(pointer, YogaStyleEnum.AlignContent, (uint)options.AlignContent);
            Native.YogaEnum(pointer, YogaStyleEnum.JustifyContent, (uint)options.JustifyContent);
            Native.YogaEnum(pointer, YogaStyleEnum.Position, (uint)options.Position);
            Native.YogaEnum(pointer, YogaStyleEnum.Overflow, (uint)options.Overflow);

            foreach ((LayoutEdge edge, LayoutValue value) in options.Inset.Values()) Value(YogaDimension.Position, value, (uint)edge);
            // The standalone Yoga API shares requested options, not hosted scene nodes.
            Value(YogaDimension.Margin, options.MarginHorizontal, 6);
            Value(YogaDimension.Margin, options.MarginVertical, 7);
            foreach ((LayoutEdge edge, LayoutValue value) in options.Margin.Values()) Value(YogaDimension.Margin, value, (uint)edge);
            Value(YogaDimension.Padding, options.PaddingHorizontal, 6);
            Value(YogaDimension.Padding, options.PaddingVertical, 7);
            foreach ((LayoutEdge edge, LayoutValue value) in options.Padding.Values()) Value(YogaDimension.Padding, value, (uint)edge);

            Value(YogaDimension.Gap, options.Gap, 2);
            Value(YogaDimension.Gap, options.ColumnGap, 0);
            Value(YogaDimension.Gap, options.RowGap, 1);
        }
    }

    private void Value(YogaDimension kind, LayoutValue value, uint edge = 0) => Native.YogaValue(pointer, kind, (YogaEdge)edge, (uint)value.Unit, value.Value);

    public void Dispose()
    {
        lock (NativeRuntime.Gate)
        {
            if (disposed) return;

            if (Tree.IsDisposed)
            {
                disposed = true;
                Measure = null;
                return;
            }

            CheckMutable();

            if (this == Tree.Root)
            {
                Tree.Dispose();
                disposed = true;
                return;
            }

            parent?.RemoveChild(this);

            foreach (LayoutNode child in children.ToArray())
                child.Dispose();

            Tree.Free(pointer);
            Measure = null;
            disposed = true;
        }
    }
}
