using System.Runtime.InteropServices;

namespace Bbt.OpenTui.Text;

/// <summary>Zero-based logical row, native display column and flattened display-column offset.
/// The offset counts display columns, not UTF-16 units or UTF-8 bytes. Layout matches native
/// <c>ExternalLogicalCursor</c>: three <c>u32</c> fields.</summary>
[StructLayout(LayoutKind.Sequential)]
public record struct LogicalCursor
{
    public uint Row;
    public uint Column;
    public uint Offset;

    public LogicalCursor(uint row, uint column, uint offset)
    {
        Row = row;
        Column = column;
        Offset = offset;
    }
}

/// <summary>A cursor with both coordinate spaces. Visual row and column are relative to the current
/// viewport (row 0 is the first visible line); logical row and column are document-absolute.
/// <see cref="Offset"/> is a flattened native display-column offset. Layout matches native
/// <c>ExternalVisualCursor</c>: five <c>u32</c> fields.</summary>
[StructLayout(LayoutKind.Sequential)]
public record struct VisualCursor
{
    public uint VisualRow;
    public uint VisualColumn;
    public uint LogicalRow;
    public uint LogicalColumn;
    public uint Offset;

    public VisualCursor(uint visualRow, uint visualColumn, uint logicalRow, uint logicalColumn, uint offset)
    {
        VisualRow = visualRow;
        VisualColumn = visualColumn;
        LogicalRow = logicalRow;
        LogicalColumn = logicalColumn;
        Offset = offset;
    }
}
