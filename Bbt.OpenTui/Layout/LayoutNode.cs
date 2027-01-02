using Bbt.OpenTui.Interop;
using static Bbt.OpenTui.Interop.NativeConstants;
using static Bbt.OpenTui.Layout.LayoutTree;

namespace Bbt.OpenTui.Layout;

/// <summary>A tree-owned Yoga node. Disposal removes its subtree. Detached nodes remain owned by the tree.</summary>
public sealed unsafe class LayoutNode : IDisposable
{
    private readonly LayoutTree tree;
    private nint address;
    private Func<float, MeasureMode, float, MeasureMode, LayoutSize>? measure;
    private Action<LayoutNode>? dirtied;

    internal LayoutNode(LayoutTree tree) => this.tree = tree;
    internal void Initialize(nint value) => address = value;

    internal ot_yoga_node* Pointer
    {
        get
        {
            ObjectDisposedException.ThrowIf(address == 0, this);
            return (ot_yoga_node*)address;
        }
    }

    public LayoutNode AddChild() => tree.Invoke(true, () =>
    {
        uint count = Native.yogaNodeGetChildCount(Pointer);
        RequireUnmeasured();
        LayoutNode child = tree.CreateNode();
        try
        {
            Check(Native.yogaNodeInsertChildChecked(Pointer, child.Pointer, count));
            // Publication is part of AddChild: if this operation throws the caller has no child handle.
            tree.ThrowCallbackErrors();
        }
        catch (Exception primary)
        {
            try { tree.RollBackUnpublishedChild(child); }
            catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
        return child;
    });

    public void InsertChild(LayoutNode child, int index)
    {
        ArgumentNullException.ThrowIfNull(child);
        tree.Mutate(() =>
        {
            ot_yoga_node* parent = Pointer;
            if (tree != child.tree || child == tree.Root)
                throw new ArgumentException("Child must be a non-root node from this tree.", nameof(child));
            ot_yoga_node* moving = child.Pointer;
            RequireUnmeasured();
            uint count = Native.yogaNodeGetChildCount(parent);
            if (index < 0 || index > count) throw new ArgumentOutOfRangeException(nameof(index));

            ot_yoga_node* previous = Native.yogaNodeGetParent(moving);
            if (previous == null) Check(Native.yogaNodeInsertChildChecked(parent, moving, (uint)index));
            else
            {
                // The public index is evaluated before removal; the bridge takes the final index.
                if (parent == previous)
                    for (uint i = 0; i < index; i++)
                        if (ChildAt(i) == child) { index--; break; }
                Check(Native.yogaNodeMoveChildChecked(parent, moving, (uint)index));
            }
        });
    }

    private void RequireUnmeasured()
    {
        if (measure is not null) throw new InvalidOperationException("Measured nodes cannot have children.");
    }

    public bool RemoveChild(LayoutNode child)
    {
        ArgumentNullException.ThrowIfNull(child);
        return tree.Invoke(true, () =>
        {
            ot_yoga_node* parent = Pointer;
            if (tree != child.tree || child.address == 0 || Native.yogaNodeGetParent(child.Pointer) != parent) return false;
            Check(Native.yogaNodeRemoveChildChecked(parent, child.Pointer));
            return true;
        });
    }

    private LayoutNode ChildAt(uint index)
    {
        ot_yoga_node* child;
        Check(Native.yogaNodeGetChildChecked(Pointer, index, &child));
        return tree.NodeAt(child);
    }

    public LayoutRect Layout => tree.Invoke(false, () =>
    {
        ot_yoga_layout layout;
        Check(Native.yogaNodeGetComputedLayoutChecked(Pointer, &layout));
        return new LayoutRect(layout.left, layout.top, layout.right, layout.bottom, layout.width, layout.height);
    });

    public float GetComputedMargin(LayoutEdge edge) => GetEdge(edge, OT_YOGA_LAYOUT_EDGE_MARGIN);
    public float GetComputedPadding(LayoutEdge edge) => GetEdge(edge, OT_YOGA_LAYOUT_EDGE_PADDING);
    public float GetComputedBorder(LayoutEdge edge) => GetEdge(edge, OT_YOGA_LAYOUT_EDGE_BORDER);

    private float GetEdge(LayoutEdge edge, uint kind)
    {
        if (!Enum.IsDefined(edge)) throw new ArgumentOutOfRangeException(nameof(edge));
        return tree.Invoke(false, () =>
        {
            float value;
            Check(Native.yogaNodeLayoutGetEdgeChecked(Pointer, kind, (uint)edge, &value));
            return value;
        });
    }

    public void SetFlexDirection(FlexDirection direction) => SetEnum(OT_STYLE_ENUM_FLEX_DIRECTION, direction);

    public void SetWidth(float value, LayoutUnit unit = LayoutUnit.Point) => SetSize(OT_STYLE_VALUE_WIDTH, value, unit);
    public void SetHeight(float value, LayoutUnit unit = LayoutUnit.Point) => SetSize(OT_STYLE_VALUE_HEIGHT, value, unit);

    private void SetSize(uint kind, float value, LayoutUnit unit)
    {
        LayoutOptions.ValidateSize(value);
        if (!Enum.IsDefined(unit)) throw new ArgumentOutOfRangeException(nameof(unit));
        tree.Mutate(() => Check(Native.yogaNodeStyleSetValueChecked(Pointer, kind, OT_EDGE_NONE, (uint)unit, value)));
    }

    public void SetBorder(LayoutEdge edge, float value)
    {
        if (!Enum.IsDefined(edge)) throw new ArgumentOutOfRangeException(nameof(edge));
        LayoutOptions.ValidateSize(value);
        tree.Mutate(() => Check(Native.yogaNodeStyleSetBorderChecked(Pointer, (uint)edge, value)));
    }

    public void SetVisible(bool visible) => Display = visible ? LayoutDisplay.Flex : LayoutDisplay.None;

    public LayoutDisplay Display
    {
        get => tree.Invoke(false, () =>
        {
            uint value;
            Check(Native.yogaNodeStyleGetEnumChecked(Pointer, OT_STYLE_ENUM_DISPLAY, &value));
            return (LayoutDisplay)value;
        });
        set => SetEnum(OT_STYLE_ENUM_DISPLAY, value);
    }

    public bool IsReferenceBaseline
    {
        get => tree.Invoke(false, () =>
        {
            uint value;
            Check(Native.yogaNodeIsReferenceBaselineChecked(Pointer, &value));
            return value != 0;
        });
        set => tree.Mutate(() => Check(Native.yogaNodeSetIsReferenceBaselineChecked(Pointer, Flag(value))));
    }

    public bool AlwaysFormsContainingBlock
    {
        get => tree.Invoke(false, () =>
        {
            uint value;
            Check(Native.yogaNodeGetAlwaysFormsContainingBlockChecked(Pointer, &value));
            return value != 0;
        });
        set => tree.Mutate(() => Check(Native.yogaNodeSetAlwaysFormsContainingBlockChecked(Pointer, Flag(value))));
    }

    public bool IsDirty => tree.Invoke(false, () =>
    {
        uint value;
        Check(Native.yogaNodeIsDirtyChecked(Pointer, &value));
        return value != 0;
    });

    public void SetDirtiedFunc(Action<LayoutNode>? callback) => tree.Mutate(() =>
    {
        Check(Native.yogaNodeSetDirtiedFuncChecked(Pointer, Flag(callback is not null)));
        dirtied = callback;
    });

    internal void NotifyDirtied() => dirtied?.Invoke(this);

    public void SetMeasureFunc(Func<float, MeasureMode, float, MeasureMode, LayoutSize>? measure) => tree.Mutate(() =>
    {
        ot_yoga_node* node = Pointer;
        if (measure is not null && Native.yogaNodeGetChildCount(node) != 0)
            throw new InvalidOperationException("Only leaf nodes can be measured.");

        // Unsetting doesn't invalidate cached sizes. Dirty while the old provider is still installed.
        if (this.measure is not null && measure is null) MarkDirtyCore();
        Check(Native.yogaNodeSetMeasureFuncChecked(node, Flag(measure is not null)));
        this.measure = measure;
        if (measure is not null) MarkDirtyCore();
    });

    internal LayoutSize MeasureCore(float width, MeasureMode widthMode, float height, MeasureMode heightMode) =>
        measure!(width, widthMode, height, heightMode);

    public void MarkDirty() => tree.Mutate(MarkDirtyCore);

    internal void MarkDirtyCore() => Check(Native.yogaNodeMarkDirtyChecked(Pointer));

    public void Apply(LayoutOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        tree.Mutate(() =>
        {
            ot_yoga_node* node = Pointer;
            SetValue(node, OT_STYLE_VALUE_WIDTH, options.Width);
            SetValue(node, OT_STYLE_VALUE_HEIGHT, options.Height);
            SetValue(node, OT_STYLE_VALUE_MIN_WIDTH, options.MinWidth);
            SetValue(node, OT_STYLE_VALUE_MIN_HEIGHT, options.MinHeight);
            SetValue(node, OT_STYLE_VALUE_MAX_WIDTH, options.MaxWidth);
            SetValue(node, OT_STYLE_VALUE_MAX_HEIGHT, options.MaxHeight);
            SetValue(node, OT_STYLE_VALUE_FLEX_BASIS, options.FlexBasis);

            Check(Native.yogaNodeStyleSetFloatChecked(node, OT_STYLE_FLOAT_FLEX_GROW, options.FlexGrow));
            float shrink = options.FlexShrink ?? (options.Width.Unit == LayoutUnit.Point || options.Height.Unit == LayoutUnit.Point ? 0 : 1);
            Check(Native.yogaNodeStyleSetFloatChecked(node, OT_STYLE_FLOAT_FLEX_SHRINK, shrink));
            Check(Native.yogaNodeStyleSetEnumChecked(node, OT_STYLE_ENUM_FLEX_DIRECTION, (uint)options.FlexDirection));
            Check(Native.yogaNodeStyleSetEnumChecked(node, OT_STYLE_ENUM_FLEX_WRAP, (uint)options.FlexWrap));
            Check(Native.yogaNodeStyleSetEnumChecked(node, OT_STYLE_ENUM_ALIGN_ITEMS, (uint)options.AlignItems));
            Check(Native.yogaNodeStyleSetEnumChecked(node, OT_STYLE_ENUM_ALIGN_SELF, (uint)options.AlignSelf));
            Check(Native.yogaNodeStyleSetEnumChecked(node, OT_STYLE_ENUM_ALIGN_CONTENT, (uint)options.AlignContent));
            Check(Native.yogaNodeStyleSetEnumChecked(node, OT_STYLE_ENUM_JUSTIFY_CONTENT, (uint)options.JustifyContent));
            Check(Native.yogaNodeStyleSetEnumChecked(node, OT_STYLE_ENUM_POSITION_TYPE, (uint)options.Position));
            Check(Native.yogaNodeStyleSetEnumChecked(node, OT_STYLE_ENUM_OVERFLOW, (uint)options.Overflow));

            foreach ((LayoutEdge edge, LayoutValue value) in options.Inset.Values()) SetValue(node, OT_STYLE_VALUE_POSITION, value, (uint)edge);
            SetValue(node, OT_STYLE_VALUE_MARGIN, options.MarginHorizontal, OT_EDGE_HORIZONTAL);
            SetValue(node, OT_STYLE_VALUE_MARGIN, options.MarginVertical, OT_EDGE_VERTICAL);
            foreach ((LayoutEdge edge, LayoutValue value) in options.Margin.Values()) SetValue(node, OT_STYLE_VALUE_MARGIN, value, (uint)edge);
            SetValue(node, OT_STYLE_VALUE_PADDING, options.PaddingHorizontal, OT_EDGE_HORIZONTAL);
            SetValue(node, OT_STYLE_VALUE_PADDING, options.PaddingVertical, OT_EDGE_VERTICAL);
            foreach ((LayoutEdge edge, LayoutValue value) in options.Padding.Values()) SetValue(node, OT_STYLE_VALUE_PADDING, value, (uint)edge);
            SetValue(node, OT_STYLE_VALUE_GAP, options.Gap, OT_GUTTER_ALL);
            SetValue(node, OT_STYLE_VALUE_GAP, options.ColumnGap, OT_GUTTER_COLUMN);
            SetValue(node, OT_STYLE_VALUE_GAP, options.RowGap, OT_GUTTER_ROW);
        });
    }

    private void SetEnum<T>(uint kind, T value) where T : struct, Enum
    {
        if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
        tree.Mutate(() => Check(Native.yogaNodeStyleSetEnumChecked(Pointer, kind, Convert.ToUInt32(value))));
    }

    private static void SetValue(ot_yoga_node* node, uint kind, LayoutValue value, uint edge = OT_EDGE_NONE) =>
        Check(Native.yogaNodeStyleSetValueChecked(node, kind, edge, (uint)value.Unit, value.Value));

    public void Dispose()
    {
        if (this == tree.Root) { tree.Dispose(); return; }
        // No early return while closing: disposal inside a Yoga callback must still be rejected.
        if (tree.IsClosed) return;
        try { tree.Mutate(DisposeCore); }
        catch (ObjectDisposedException) when (tree.IsClosingOrClosed) { }
    }

    private void DisposeCore()
    {
        if (address == 0) return;
        ot_yoga_node* node = Pointer;
        ot_yoga_node* parent = Native.yogaNodeGetParent(node);
        if (parent != null) Check(Native.yogaNodeRemoveChildChecked(parent, node));
        while (Native.yogaNodeGetChildCount(node) != 0) ChildAt(0).DisposeCore();
        tree.Free(node);
        Forget();
    }

    internal void Forget()
    {
        address = 0;
        measure = null;
        dirtied = null;
    }
}
