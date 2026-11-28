using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Layout;
using static Bbt.OpenTui.Interop.NativeConstants;
using Record = Bbt.OpenTui.Rendering.ScenePropertyStream.Record;

namespace Bbt.OpenTui.Renderables;

/// <summary>Native observations, not requests to solve layout.</summary>
public enum LayoutObservation : uint { Public = OT_LAYOUT_PUBLIC, Yoga = OT_LAYOUT_YOGA, Paint = OT_LAYOUT_PAINT }

/// <summary>Local layout in native units and absolute screen coordinates. Yoga mode sets screen coordinates to zero.</summary>
public readonly record struct SceneLayout(LayoutRect Local, double ScreenX, double ScreenY);

internal static class SceneStyle
{
    internal static Record[] Encode(ot_handle node, uint num, LayoutOptions layout, uint flags = 0, bool omitPadding = false)
    {
        layout.Validate(); // Validate the entire replacement before adding any record.
        List<Record> records = new(34);
        void Scalar(string name, uint group, uint kind, float value) =>
            records.Add(Record.Style(node, num, name, group, kind, OT_EDGE_NONE, OT_UNIT_UNDEFINED, value, flags));
        void Value(string name, uint kind, LayoutValue value, uint edge = OT_EDGE_NONE, uint group = OT_STYLE_VALUE) =>
            records.Add(Record.Style(node, num, name, group, kind, edge, (uint)value.Unit, value.Value, flags));
        void Edges(string name, uint kind, LayoutEdges edges)
        {
            foreach ((LayoutEdge edge, LayoutValue value) in edges.Values()) Value(name + "." + edge, kind, value, (uint)edge);
        }

        Value(nameof(layout.Width), OT_DIMENSION_WIDTH, layout.Width, group: OT_STYLE_DIMENSION);
        Value(nameof(layout.Height), OT_DIMENSION_HEIGHT, layout.Height, group: OT_STYLE_DIMENSION);
        Value(nameof(layout.MinWidth), OT_STYLE_VALUE_MIN_WIDTH, layout.MinWidth);
        Value(nameof(layout.MinHeight), OT_STYLE_VALUE_MIN_HEIGHT, layout.MinHeight);
        Value(nameof(layout.MaxWidth), OT_STYLE_VALUE_MAX_WIDTH, layout.MaxWidth);
        Value(nameof(layout.MaxHeight), OT_STYLE_VALUE_MAX_HEIGHT, layout.MaxHeight);
        Value(nameof(layout.FlexBasis), OT_STYLE_VALUE_FLEX_BASIS, layout.FlexBasis);
        Scalar(nameof(layout.FlexGrow), OT_STYLE_FLOAT, OT_STYLE_FLOAT_FLEX_GROW, layout.FlexGrow);
        Scalar(nameof(layout.FlexShrink), OT_STYLE_FLOAT, OT_STYLE_FLOAT_FLEX_SHRINK,
            layout.FlexShrink ?? (layout.Width.Unit == LayoutUnit.Point || layout.Height.Unit == LayoutUnit.Point ? 0 : 1));
        Scalar(nameof(layout.FlexDirection), OT_STYLE_ENUM, OT_STYLE_ENUM_FLEX_DIRECTION, (uint)layout.FlexDirection);
        Scalar(nameof(layout.FlexWrap), OT_STYLE_ENUM, OT_STYLE_ENUM_FLEX_WRAP, (uint)layout.FlexWrap);
        Scalar(nameof(layout.AlignItems), OT_STYLE_ENUM, OT_STYLE_ENUM_ALIGN_ITEMS, (uint)layout.AlignItems);
        Scalar(nameof(layout.AlignSelf), OT_STYLE_ENUM, OT_STYLE_ENUM_ALIGN_SELF, (uint)layout.AlignSelf);
        Scalar(nameof(layout.AlignContent), OT_STYLE_ENUM, OT_STYLE_ENUM_ALIGN_CONTENT, (uint)layout.AlignContent);
        Scalar(nameof(layout.JustifyContent), OT_STYLE_ENUM, OT_STYLE_ENUM_JUSTIFY_CONTENT, (uint)layout.JustifyContent);
        Scalar(nameof(layout.Position), OT_STYLE_ENUM, OT_STYLE_ENUM_POSITION_TYPE, (uint)layout.Position);
        Scalar(nameof(layout.Overflow), OT_STYLE_ENUM, OT_STYLE_ENUM_OVERFLOW, (uint)layout.Overflow);
        Edges(nameof(layout.Inset), OT_STYLE_VALUE_POSITION, layout.Inset);
        Value(nameof(layout.MarginHorizontal), OT_STYLE_VALUE_MARGIN, layout.MarginHorizontal, OT_EDGE_HORIZONTAL);
        Value(nameof(layout.MarginVertical), OT_STYLE_VALUE_MARGIN, layout.MarginVertical, OT_EDGE_VERTICAL);
        Edges(nameof(layout.Margin), OT_STYLE_VALUE_MARGIN, layout.Margin);
        if (!omitPadding)
        {
            Value(nameof(layout.PaddingHorizontal), OT_STYLE_VALUE_PADDING, layout.PaddingHorizontal, OT_EDGE_HORIZONTAL);
            Value(nameof(layout.PaddingVertical), OT_STYLE_VALUE_PADDING, layout.PaddingVertical, OT_EDGE_VERTICAL);
            Edges(nameof(layout.Padding), OT_STYLE_VALUE_PADDING, layout.Padding);
        }
        Value(nameof(layout.Gap), OT_STYLE_VALUE_GAP, layout.Gap, OT_GUTTER_ALL);
        Value(nameof(layout.RowGap), OT_STYLE_VALUE_GAP, layout.RowGap, OT_GUTTER_ROW);
        Value(nameof(layout.ColumnGap), OT_STYLE_VALUE_GAP, layout.ColumnGap, OT_GUTTER_COLUMN);
        return records.ToArray();
    }
}
