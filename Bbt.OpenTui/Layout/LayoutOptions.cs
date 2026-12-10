using System.Runtime.InteropServices;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Layout;

[StructLayout(LayoutKind.Sequential)]
public readonly record struct LayoutRect(float Left, float Top, float Right, float Bottom, float Width, float Height);
public enum FlexDirection : uint { Column, ColumnReverse, Row, RowReverse }
public enum LayoutUnit : uint { Undefined, Point, Percent, Auto }

public enum LayoutEdge : uint { Left, Top, Right, Bottom }
public enum FlexWrap : uint { NoWrap, Wrap, WrapReverse }
public enum Align : uint { Auto, FlexStart, Center, FlexEnd, Stretch, Baseline, SpaceBetween, SpaceAround, SpaceEvenly }
public enum JustifyContent : uint { FlexStart, Center, FlexEnd, SpaceBetween, SpaceAround, SpaceEvenly }
public enum PositionType : uint { Static, Relative, Absolute }
/// <summary>Hidden clips with bounded measurement; Scroll also allows intrinsic growth along the flex main axis.
/// Both clip drawing and pointer hits. Scroll offsets are provided by ScrollBoxRenderable.</summary>
public enum Overflow : uint { Visible, Hidden, Scroll }
public enum MeasureMode : uint { Undefined, Exactly, AtMost }
public readonly record struct LayoutSize(float Width, float Height);

public enum LayoutDirection : uint { Inherit = OT_DIRECTION_INHERIT, LeftToRight = OT_DIRECTION_LTR, RightToLeft = OT_DIRECTION_RTL }
public enum LayoutDisplay : uint { Flex = OT_YOGA_DISPLAY_FLEX, None = OT_YOGA_DISPLAY_NONE, Contents = OT_YOGA_DISPLAY_CONTENTS }
public enum LayoutExperimentalFeature : uint { WebFlexBasis = OT_YOGA_EXPERIMENTAL_WEB_FLEX_BASIS }

[Flags]
public enum LayoutErrata : uint
{
    None = OT_YOGA_ERRATA_NONE,
    StretchFlexBasis = OT_YOGA_ERRATA_STRETCH_FLEX_BASIS,
    AbsolutePositionWithoutInsetsExcludesPadding = OT_YOGA_ERRATA_ABSOLUTE_POSITION_WITHOUT_INSETS_EXCLUDES_PADDING,
    AbsolutePercentAgainstInnerSize = OT_YOGA_ERRATA_ABSOLUTE_PERCENT_AGAINST_INNER_SIZE,
    All = OT_YOGA_ERRATA_ALL,
    Classic = OT_YOGA_ERRATA_CLASSIC,
}

/// <summary>Standalone Yoga config. Web defaults and rounding origin are set before the first node is created.</summary>
public sealed record LayoutTreeOptions
{
    public bool UseWebDefaults { get; init; }
    public float PointScaleFactor { get; init; } = 1;
    /// <summary>Rounds node positions from absolute edges instead of the default parent-relative origin.</summary>
    /// <remarks>
    /// The OpenTUI 0.8.4 win-x64 library supports only the default (<see langword="false"/>).
    /// Constructing a <see cref="LayoutTree"/> with this set to <see langword="true"/> on that runtime throws
    /// <see cref="PlatformNotSupportedException"/>, even when <see cref="PointScaleFactor"/> is zero.
    /// This option applies only to standalone layout trees.
    /// </remarks>
    public bool RoundFromAbsoluteEdges { get; init; }
    public LayoutErrata Errata { get; init; }
}

/// <summary>A Yoga value in points (terminal cells after layout), percent, auto, or unspecified.</summary>
public readonly record struct LayoutValue
{
    public float Value { get; }
    public LayoutUnit Unit { get; }

    private LayoutValue(float value, LayoutUnit unit)
    {
        if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        Value = value; Unit = unit;
    }

    public static LayoutValue Points(float value) => new(value, LayoutUnit.Point);
    public static LayoutValue Percent(float value) => new(value, LayoutUnit.Percent);
    public static LayoutValue Auto => new(0, LayoutUnit.Auto);
    public static LayoutValue Undefined => default;
    public static implicit operator LayoutValue(float value) => Points(value);

    internal void Validate(bool auto, bool negative = false)
    {
        if (!auto && Unit == LayoutUnit.Auto) throw new ArgumentException("Auto is not supported for this layout property.");
        if (!negative && Value < 0) throw new ArgumentOutOfRangeException(nameof(Value));
    }
}

/// <summary>Physical edges; unspecified values reset previously assigned edges.</summary>
public sealed record LayoutEdges
{
    public LayoutValue Left { get; init; }
    public LayoutValue Top { get; init; }
    public LayoutValue Right { get; init; }
    public LayoutValue Bottom { get; init; }

    public LayoutEdges() { }
    public LayoutEdges(LayoutValue all) { Left = Top = Right = Bottom = all; }

    internal IEnumerable<(LayoutEdge Edge, LayoutValue Value)> Values()
    {
        yield return (LayoutEdge.Left, Left); yield return (LayoutEdge.Top, Top);
        yield return (LayoutEdge.Right, Right); yield return (LayoutEdge.Bottom, Bottom);
    }
}

/// <summary>Immutable complete layout style. Replace with a <c>with</c> expression to update a renderable.</summary>
public sealed record LayoutOptions
{
    public LayoutValue Width { get; init; } = LayoutValue.Auto;
    public LayoutValue Height { get; init; } = LayoutValue.Auto;
    public LayoutValue MinWidth { get; init; }
    public LayoutValue MinHeight { get; init; }
    public LayoutValue MaxWidth { get; init; }
    public LayoutValue MaxHeight { get; init; }
    public LayoutValue FlexBasis { get; init; } = LayoutValue.Auto;
    public FlexDirection FlexDirection { get; init; } = FlexDirection.Column;
    public float FlexGrow { get; init; }
    /// <summary>Default: zero for explicit point width/height, otherwise one, matching OpenTUI.</summary>
    public float? FlexShrink { get; init; }
    public FlexWrap FlexWrap { get; init; }
    public Align AlignItems { get; init; } = Align.Stretch;
    public Align AlignSelf { get; init; } = Align.Auto;
    public Align AlignContent { get; init; } = Align.FlexStart;
    public JustifyContent JustifyContent { get; init; }
    public PositionType Position { get; init; } = PositionType.Relative;
    public LayoutEdges Inset { get; init; } = new();
    public LayoutEdges Margin { get; init; } = new();
    public LayoutValue MarginHorizontal { get; init; }
    public LayoutValue MarginVertical { get; init; }
    public LayoutEdges Padding { get; init; } = new();
    public LayoutValue PaddingHorizontal { get; init; }
    public LayoutValue PaddingVertical { get; init; }
    public LayoutValue Gap { get; init; }
    public LayoutValue RowGap { get; init; }
    public LayoutValue ColumnGap { get; init; }
    public Overflow Overflow { get; init; }

    internal void Validate()
    {
        Width.Validate(true);
        Height.Validate(true);

        FlexBasis.Validate(true);

        MinWidth.Validate(false);
        MinHeight.Validate(false);
        MaxWidth.Validate(false);
        MaxHeight.Validate(false);

        Gap.Validate(false);
        RowGap.Validate(false);
        ColumnGap.Validate(false);

        ValidateSize(FlexGrow);
        if (FlexShrink is { } shrink) ValidateSize(shrink);

        if (!Enum.IsDefined(FlexDirection) || !Enum.IsDefined(FlexWrap) || !Enum.IsDefined(AlignItems)
            || !Enum.IsDefined(AlignSelf) || !Enum.IsDefined(AlignContent) || !Enum.IsDefined(JustifyContent)
            || !Enum.IsDefined(Position) || !Enum.IsDefined(Overflow)) throw new ArgumentException("Invalid layout enum value.");

        if (AlignItems is Align.Auto or >= Align.SpaceBetween || AlignSelf >= Align.SpaceBetween
            || AlignContent is Align.Auto or Align.Baseline) throw new ArgumentException("Alignment is not supported for this property.");

        ArgumentNullException.ThrowIfNull(Inset); ArgumentNullException.ThrowIfNull(Margin); ArgumentNullException.ThrowIfNull(Padding);

        foreach ((LayoutEdge _, LayoutValue value) in Inset.Values()) value.Validate(true, true);
        foreach ((LayoutEdge _, LayoutValue value) in Margin.Values()) value.Validate(true, true);
        foreach ((LayoutEdge _, LayoutValue value) in Padding.Values()) value.Validate(false);
        MarginHorizontal.Validate(true, true);
        MarginVertical.Validate(true, true);
        PaddingHorizontal.Validate(false);
        PaddingVertical.Validate(false);
    }

    internal static void ValidateSize(float value)
    {
        if (!float.IsFinite(value) || value < 0) throw new ArgumentOutOfRangeException(nameof(value));
    }
}
