using Bbt.OpenTui.Text;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Renderables;

public sealed partial class TextTableRenderable
{
    private sealed record CellAnchor(Cell Cell, CellPoint Point, TextBufferView View)
    {
        internal (int Width, int Height) Viewport { get; set; }
    }

    private readonly HashSet<Cell> projectedCells = [];
    private CellAnchor? cellAnchor;
    private long projectedRevision;
    internal bool GestureDocumentChanged => projectedRevision != contentRevision;

    public override bool ShouldStartSelection(CellPoint position) => Read(() =>
        SelectableCore && Context.SelectionGeometryPresented && HitCell(Absolute(position)) is not null);

    public override bool HasSelection => Read(() => LiveProjection().Any(cell => cell.Text.NativeView.HasSelection));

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

    // A replacement or child-first disposal can precede the coordinator's reconciliation
    // (for example, while another participant's callback is still running).
    private IEnumerable<Cell> LiveProjection() => GestureDocumentChanged || !IsPointerEligible || !HasNativeNode ? [] :
        projectedCells.Where(cell => cell.Text.HasNativeNode && !cell.Text.IsDisposed && cell.Text.NativeView.IsLive);

    private IOrderedEnumerable<Cell> OrderedProjection() => LiveProjection().OrderBy(cell => cell.Row).ThenBy(cell => cell.Column);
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
        if (selection is null)
        {
            List<Exception> failures = [];
            foreach (Cell cell in projectedCells) RenderContext.TryCleanup(() => ResetCellSelection(cell), failures);
            RenderContext.TryCleanup(ForgetTableProjection, failures);
            projectedRevision = contentRevision;
            RenderContext.ThrowCleanup(failures);
            return;
        }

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
            ResetCellSelection(cell);
            projectedCells.Remove(cell);
        }
    }

    private static void ResetCellSelection(Cell cell)
    {
        if (cell.Text.HasNativeNode && !cell.Text.IsDisposed && cell.Text.NativeView.IsLive)
            cell.Text.NativeView.SelectForScene(TextAbi.Selection(OT_SELECT_VIEWPORT_RESET));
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

        CellPoint focus = Endpoint(current, selection.Focus);
        CellAnchor? owned = selection.Anchor.Edge == SelectionEdge.Cell ?
            cellAnchor ??= CaptureAnchor(Absolute(selection.Anchor.Position), current.Wrap) : null;
        Cell? anchorCell = owned?.Cell;
        Cell? focusCell = selection.Focus.Edge == SelectionEdge.Cell ? HitCell(focus) : null;
        if (owned is not null && ReferenceEquals(owned.Cell, focusCell))
        {
            SelectWithinAnchor(owned, focus, selection.Behavior, retained);
            return;
        }
        CellPoint anchor = owned is null ? Endpoint(current, selection.Anchor) : ProjectAnchorPoint(owned);
        if (anchor == focus) return;

        int? anchorColumn = anchorCell?.Column ?? ColumnAt(current, anchor.X);
        int? focusColumn = focusCell?.Column ?? ColumnAt(current, focus.X);
        bool columnLocked = anchorColumn is not null && anchorColumn == focusColumn;
        int anchorRow = anchorCell?.Row ?? FindRow(current, anchor.Y);
        int focusRow = focusCell?.Row ?? FindRow(current, focus.Y);
        int first = Math.Min(anchorRow, focusRow);
        int last = Math.Max(anchorRow, focusRow);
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

    private CellAnchor? CaptureAnchor(CellPoint hit, WrapMode wrap)
    {
        if (HitCell(hit) is not { } cell) return null;
        CellRect text = cell.Text.ObservePaintBox().Cells;
        var local = new CellPoint(checked(hit.X - text.X), checked(hit.Y - text.Y));
        TextBufferView view = cell.Text.CreateSelectionView();
        try
        {
            view.SetWrapMode(wrap);
            view.SetViewportSize(text.Width, text.Height);
            view.SetLocalSelection(local.X, local.Y, local.X, local.Y);
            return new(cell, local, view) { Viewport = (text.Width, text.Height) };
        }
        catch (Exception primary)
        {
            List<Exception> failures = [primary];
            RenderContext.TryCleanup(view.Dispose, failures);
            RenderContext.ThrowCleanup(failures);
            throw;
        }
    }

    private void SelectWithinAnchor(CellAnchor anchor, CellPoint focus, SelectionBehavior behavior, HashSet<Cell> retained)
    {
        CellRect origin = anchor.Cell.Text.ObservePaintBox().Cells;
        if (anchor.Viewport != (origin.Width, origin.Height))
        {
            anchor.View.SetViewportSize(origin.Width, origin.Height);
            anchor.Viewport = (origin.Width, origin.Height);
        }
        // The painted view may have selected the entire cell since the press. Keep the
        // native directed anchor in a private view of the same document across those writes.
        anchor.View.UpdateLocalSelection(anchor.Point.X, anchor.Point.Y,
            checked(focus.X - origin.X), checked(focus.Y - origin.Y), behavior: behavior);
        if (anchor.View.Selection is { } range) SelectRange(anchor.Cell, range.Start, range.End, retained);
    }

    private static CellPoint ProjectAnchorPoint(CellAnchor anchor)
    {
        CellRect text = anchor.Cell.Text.ObservePaintBox().Cells;
        CellRect cell = anchor.Cell.ObservePaintBox().Cells;
        // Use this cell's native placement even when its original pointer hit is now clipped.
        // Reflow can shorten the row, so keep the old cell-local point inside the retained cell.
        return new((int)Math.Clamp((long)text.X + anchor.Point.X, cell.X, (long)cell.X + Math.Max(0, cell.Width - 1)),
            (int)Math.Clamp((long)text.Y + anchor.Point.Y, cell.Y, (long)cell.Y + Math.Max(0, cell.Height - 1)));
    }

    private void ReleaseCellAnchor()
    {
        CellAnchor? previous = cellAnchor;
        cellAnchor = null;
        previous?.View.Dispose();
    }

    private void ForgetTableProjection()
    {
        projectedCells.Clear();
        ReleaseCellAnchor();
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

    // These queries project table edges and non-cell drag positions onto native placements.
    // The initial anchor and each cell focus above are authorized by presented native hits.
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
        SelectRange(cell, 0, cell.Length, retained);
    }

    private void SelectRange(Cell cell, uint start, uint end, HashSet<Cell> retained)
    {
        var options = TextAbi.Selection(OT_SELECT_DOCUMENT_SET, selectionBackground, selectionForeground);
        options.start = start;
        options.end = end;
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
