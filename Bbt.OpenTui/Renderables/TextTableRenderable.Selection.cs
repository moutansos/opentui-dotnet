using Bbt.OpenTui.Text;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Renderables;

public sealed partial class TextTableRenderable
{
    private readonly HashSet<Cell> projectedCells = [];
    private long projectedRevision;
    internal bool GestureDocumentChanged => projectedRevision != contentRevision;

    public override bool ShouldStartSelection(CellPoint position) => Read(() =>
        SelectableCore && Context.SelectionGeometryPresented && HitCell(Absolute(position)) is not null);

    public override bool HasSelection => Read(() => projectedCells.Any(cell => cell.Text.NativeView.HasSelection));

    /// <summary>Copies native ranges in row/column order, with offsets relative to each cell's document.</summary>
    public IReadOnlyList<TextTableCellSelection> GetCellSelections() => Read<IReadOnlyList<TextTableCellSelection>>(() =>
    {
        List<TextTableCellSelection> ranges = [];
        foreach (Cell cell in OrderedProjection())
            if (CellRange(cell) is { } range) ranges.Add(range);
        return ranges.AsReadOnly();
    });

    /// <summary>The first selected cell's native range, or null.</summary>
    public TextTableCellSelection? GetSelection() => Read(() => OrderedProjection().Select(CellRange).FirstOrDefault(range => range.HasValue));

    /// <summary>Copies nonempty selected cells joined by tabs, and selected rows joined by LF.</summary>
    public override string GetSelectedText() => Read(() => string.Join('\n', OrderedProjection().GroupBy(cell => cell.Row)
        .Select(row => string.Join('\t', row.Select(cell => cell.Text.NativeView.GetSelectedText()).Where(text => text.Length != 0)))
        .Where(text => text.Length != 0)));

    private IOrderedEnumerable<Cell> OrderedProjection() => projectedCells.OrderBy(cell => cell.Row).ThenBy(cell => cell.Column);
    private static TextTableCellSelection? CellRange(Cell cell) => cell.Text.NativeView.Selection is { } range
        ? new(cell.Row, cell.Column, range.Start, range.End) : null;

    private CellPoint Absolute(CellPoint local)
    {
        CellRect origin = PaintBoxCore.Cells;
        return new(checked(origin.X + local.X), checked(origin.Y + local.Y));
    }

    private Cell? HitCell(CellPoint point)
    {
        var (target, part) = Context.GetPointerHit(point);
        if (!ReferenceEquals(target, this)) return null;
        return part as Cell ?? part?.StructuralParent as Cell;
    }

    internal void ApplyTableSelection(LocalSelection? selection)
    {
        // Publish the projection revision even on a collapsed press. A replacement invalidates
        // the coordinator's gesture before old views are released, including reentrant edits.
        HashSet<Cell> retained = [];
        if (selection is { } local && grid is { } current)
        {
            if ((local.Anchor.Edge == SelectionEdge.Cell || local.Focus.Edge == SelectionEdge.Cell) &&
                !Context.SelectionGeometryPresented) return;
            Project(current, local, retained);
        }
        projectedRevision = contentRevision;
        foreach (Cell cell in projectedCells.ToArray())
        {
            if (retained.Contains(cell)) continue;
            if (cell.Text.HasNativeNode && !cell.Text.IsDisposed && cell.Text.NativeView.IsLive)
                cell.Text.NativeView.SelectForScene(TextAbi.Selection(OT_SELECT_VIEWPORT_RESET));
            projectedCells.Remove(cell);
        }
    }

    private void Project(Grid current, LocalSelection selection, HashSet<Cell> retained)
    {
        if (selection.Anchor.Edge != SelectionEdge.Cell && selection.Focus.Edge != SelectionEdge.Cell)
        {
            if (selection.Anchor.Edge != selection.Focus.Edge)
                foreach (Row row in current.Rows)
                    foreach (Cell cell in row.Cells) SelectFull(cell, retained);
            return;
        }

        CellPoint anchor = Endpoint(current, selection.Anchor);
        CellPoint focus = Endpoint(current, selection.Focus);
        Cell? anchorCell = selection.Anchor.Edge == SelectionEdge.Cell ? HitCell(anchor) : null;
        Cell? focusCell = selection.Focus.Edge == SelectionEdge.Cell ? HitCell(focus) : null;
        if (anchorCell is not null && ReferenceEquals(anchorCell, focusCell))
        {
            SelectLocal(anchorCell, anchor, focus, selection.Behavior, retained);
            return;
        }
        if (anchor == focus) return;

        int? anchorColumn = anchorCell?.Column ?? ColumnAt(current, anchor.X);
        int? focusColumn = focusCell?.Column ?? ColumnAt(current, focus.X);
        bool columnLocked = anchorColumn is not null && anchorColumn == focusColumn;
        int first = FindRow(current, Math.Min(anchor.Y, focus.Y));
        int last = FindRow(current, Math.Max(anchor.Y, focus.Y));
        for (int index = first; index <= last; index++)
        {
            foreach (Cell cell in current.Rows[index].Cells)
            {
                if (columnLocked && cell.Column != anchorColumn) continue;
                if (ReferenceEquals(cell, anchorCell)) SelectFull(cell, retained);
                else SelectLocal(cell, anchor, focus, SelectionBehavior.Cell, retained);
            }
        }
    }

    private CellPoint Endpoint(Grid current, SelectionPoint point)
    {
        if (point.Edge == SelectionEdge.Cell) return Absolute(point.Position);
        bool start = point.Edge == SelectionEdge.Start;
        Row row = start ? current.Rows[0] : current.Rows[^1];
        CellRect edge = (start ? row.Cells[0] : row.Cells[^1]).ObservePaintBox().Cells;
        return start ? new(checked(edge.X - 1), checked(edge.Y - 1)) :
            new(checked(edge.X + edge.Width), checked(edge.Y + edge.Height));
    }

    // These queries project a table gesture onto the native grid; a start and each actual
    // cell endpoint above are authorized by the presented native hit list.
    private static int? ColumnAt(Grid current, int x)
    {
        foreach (Cell cell in current.Rows[0].Cells)
        {
            CellRect bounds = cell.ObservePaintBox().Cells;
            if (x >= bounds.X && x < (long)bounds.X + bounds.Width) return cell.Column;
        }
        return null;
    }

    private static int FindRow(Grid current, int y)
    {
        for (int index = 0; index < current.Rows.Length - 1; index++)
        {
            CellRect bounds = current.Rows[index].Box.ObservePaintBox().Cells;
            if (y < (long)bounds.Y + bounds.Height) return index;
        }
        return current.Rows.Length - 1;
    }

    private void SelectFull(Cell cell, HashSet<Cell> retained)
    {
        if (cell.Length == 0) return;
        var options = TextAbi.Selection(OT_SELECT_DOCUMENT_SET, selectionBackground, selectionForeground);
        options.end = cell.Length;
        cell.Text.NativeView.SelectForScene(options);
        retained.Add(cell);
        projectedCells.Add(cell);
    }

    private void SelectLocal(Cell cell, CellPoint anchor, CellPoint focus, SelectionBehavior behavior, HashSet<Cell> retained)
    {
        if (cell.Length == 0) return;
        CellRect origin = cell.Text.ObservePaintBox().Cells;
        cell.Text.NativeView.SelectForScene(TextAbi.LocalSelection(false,
            checked(anchor.X - origin.X), checked(anchor.Y - origin.Y),
            checked(focus.X - origin.X), checked(focus.Y - origin.Y), selectionBackground, selectionForeground, behavior));
        retained.Add(cell);
        projectedCells.Add(cell);
    }
}
