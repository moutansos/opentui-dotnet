using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Renderables;

public enum TextTableColumnWidthMode : byte { Content, Full }
public enum TextTableColumnFitter : byte { Proportional, Balanced }

/// <summary>A half-open native display-column range within a zero-based table cell.</summary>
public readonly record struct TextTableCellSelection(int Row, int Column, uint Start, uint End);

/// <summary>A grid of styled text measured, placed and drawn by the native scene.</summary>
public sealed partial class TextTableRenderable : Renderable
{
    // Yoga point styles are floats. Keep individual whole-cell sizes exactly representable.
    private const int MaxPointSize = 1 << 24;
    private static readonly StyledText EmptyCell = new();
    private static readonly LayoutOptions CellTextLayout = new() { FlexShrink = 0, FlexGrow = 1, Overflow = Overflow.Hidden };
    private static readonly LayoutOptions CellRowLayout = new()
    {
        Position = PositionType.Absolute,
        Inset = new(0),
        FlexDirection = FlexDirection.Row,
    };

    private class Part(TextTableRenderable table, LayoutOptions layout) : Renderable(table.Context, null,
        Interop.NativeConstants.OT_SCENE_BOX, initialLayout: layout)
    {
        protected TextTableRenderable Table { get; } = table;
        internal override Renderable PointerIdentity => Table;
        internal override bool SharesSelectionIdentity => true;
    }

    private sealed class CellText(TextTableRenderable table) : TextBufferRenderable(table.Context)
    {
        internal override Renderable PointerIdentity => table;
        internal override bool SharesSelectionIdentity => true;
        private protected override bool SelectableByDefault => false;
        internal TextBufferView NativeView => TextView;
        internal TextBufferView CreateSelectionView() => TextBuffer.CreateView();
        internal void Load(StyledText content) => TextBuffer.SetStyledText(content);
        internal void SetStyle(Color foreground, Color background, TextAttributes attributes) =>
            TextBuffer.SetStyle(foreground, background, attributes);
    }

    private sealed class Cell(TextTableRenderable table, int row, int column) : Part(table, new() { FlexShrink = 0 })
    {
        const uint MinimumLineCount = 1;
        internal int Row { get; } = row;
        internal int Column { get; } = column;
        internal CellText Text { get; private set; } = null!;
        internal TextMeasurement Intrinsic { get; private set; }
        internal uint Length { get; private set; }

        internal void Initialize(StyledText content, WrapMode wrap)
        {
            CellText text = new(Table);
            try
            {
                text.Layout = CellTextLayout;
                text.WrapMode = wrap;
                text.SetStyle(Table.foreground, Table.background, Table.attributes);
                text.Load(content);
                Intrinsic = text.MeasureText();
                Length = checked(text.TextLength + Math.Max(MinimumLineCount, text.LineCount) - 1);
                Add(text);
                Text = text;
            }
            catch (Exception primary)
            {
                List<Exception> failures = [primary];
                RenderContext.TryCleanup(text.DisposeFromContext, failures);
                RenderContext.ThrowCleanup(failures);
            }
        }
    }

    private sealed record Row(Part Box, Part Sizer, Part Body, Cell[] Cells);

    private readonly record struct Spacing(int X, int Y, int Gap, bool Border, bool? Outer)
    {
        internal bool HasOuter => Outer ?? Border;
        internal int OuterPadding => HasOuter ? 1 : 0;
        internal int BetweenColumns => Border ? 1 : Gap;
    }

    private sealed class Grid(TextTableRenderable table, int rows, int columns, WrapMode wrap) : Part(table, table.GridLayout())
    {
        internal Row[] Rows { get; } = new Row[rows];
        internal int[] IntrinsicWidths { get; } = new int[columns];
        internal WrapMode Wrap { get; } = wrap;
        internal int? AppliedBudget { get; set; }
        internal bool RowMeasurementNeedsRevalidation { get; set; }
    }

    private IReadOnlyList<IReadOnlyList<StyledText?>?> content = [];
    private Grid? grid;
    private long contentRevision;
    private WrapMode wrapMode = WrapMode.Word;
    private TextTableColumnWidthMode columnWidthMode = TextTableColumnWidthMode.Full;
    private TextTableColumnFitter columnFitter;
    private Spacing spacing = new(0, 0, 0, true, null);
    private bool showBorders = true;
    private BorderStyle borderStyle;
    private Color borderColor = Color.White, borderBackground = Color.Transparent, backgroundColor = Color.Transparent;
    private Color foreground = Color.White, background = Color.Transparent;
    private TextAttributes attributes;
    private Color? selectionBackground, selectionForeground;

    public TextTableRenderable(RenderContext context, string? id = null) : base(context, recordSelf: true, id)
    {
        try
        {
            Mutate(() =>
            {
                ReplaceLayout(TableLayout(new()));
                RegisterLifecycle();
            });
        }
        catch (Exception primary)
        {
            List<Exception> failures = [primary];
            RenderContext.TryCleanup(Dispose, failures);
            RenderContext.ThrowCleanup(failures);
        }
    }

    protected override bool CanHaveChildren => false;
    private protected override bool SelectableByDefault => true;
    public override IReadOnlyList<Renderable> Children => [];
    public override Renderable? GetRenderable(string id) => Read<Renderable?>(() =>
    {
        ArgumentNullException.ThrowIfNull(id);
        return null;
    });

    public override LayoutOptions Layout
    {
        get => base.Layout;
        set => Mutate(() => { ArgumentNullException.ThrowIfNull(value); ReplaceLayout(TableLayout(value)); });
    }

    private static LayoutOptions TableLayout(LayoutOptions value) => value with
    {
        FlexDirection = FlexDirection.Column,
        FlexWrap = FlexWrap.NoWrap,
        AlignItems = Align.Stretch,
        JustifyContent = JustifyContent.FlexStart,
        FlexShrink = value.FlexShrink ?? 0,
        Overflow = Overflow.Hidden,
        Width = LimitPoints(value.Width),
        MinWidth = LimitPoints(value.MinWidth),
        MaxWidth = value.MaxWidth.Unit == LayoutUnit.Undefined ? MaxPointSize : LimitPoints(value.MaxWidth),
    };

    private static LayoutValue LimitPoints(LayoutValue value) => value.Unit == LayoutUnit.Point && value.Value > MaxPointSize
        ? LayoutValue.Points(MaxPointSize) : value;

    /// <summary>Rows of immutable styled cells. Null rows and cells are empty; ragged rows use the longest row's column count.</summary>
    public IReadOnlyList<IReadOnlyList<StyledText?>?> Content
    {
        get => Read(() => content);
        set => Mutate(() =>
        {
            ArgumentNullException.ThrowIfNull(value);
            long revision = contentRevision;
            var snapshot = Array.AsReadOnly(value.Select(row => row is null ? null : Array.AsReadOnly(row.ToArray())).ToArray());
            CheckMutable();
            if (revision != contentRevision) throw new InvalidOperationException("The table changed while reading its content.");
            Rebuild(snapshot, wrapMode);
        });
    }

    public WrapMode WrapMode
    {
        get => Read(() => wrapMode);
        set => Mutate(() =>
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (wrapMode != value) Rebuild(content, value);
        });
    }

    public TextTableColumnWidthMode ColumnWidthMode
    {
        get => Read(() => columnWidthMode);
        set => Mutate(() => SetSizing(ref columnWidthMode, value));
    }

    public TextTableColumnFitter ColumnFitter
    {
        get => Read(() => columnFitter);
        set => Mutate(() => SetSizing(ref columnFitter, value));
    }

    private void SetSizing<T>(ref T field, T value) where T : struct, Enum
    {
        if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        InvalidateSizing();
    }

    public int CellPadding
    {
        get => Read(() => spacing.X == spacing.Y ? spacing.X : 0);
        set => Mutate(() => SetSpacing(spacing with { X = Padding(value), Y = Padding(value) }));
    }

    public int CellPaddingX
    {
        get => Read(() => spacing.X);
        set => Mutate(() => SetSpacing(spacing with { X = Padding(value) }));
    }

    public int CellPaddingY
    {
        get => Read(() => spacing.Y);
        set => Mutate(() => SetSpacing(spacing with { Y = Padding(value) }));
    }

    private static int Padding(int value) => Math.Clamp(value, 0, (MaxPointSize - 1) / 2);

    public int ColumnGap
    {
        get => Read(() => spacing.Gap);
        set => Mutate(() => SetSpacing(spacing with { Gap = Math.Clamp(value, 0, MaxPointSize) }));
    }

    public bool Border
    {
        get => Read(() => spacing.Border);
        set => Mutate(() => SetSpacing(spacing with { Border = value }));
    }

    public bool OuterBorder
    {
        get => Read(() => spacing.HasOuter);
        set => Mutate(() =>
        {
            if (spacing.HasOuter != value) SetSpacing(spacing with { Outer = value });
        });
    }

    /// <summary>Make the outer border follow <see cref="Border"/> again.</summary>
    public void ResetOuterBorder() => Mutate(() => SetSpacing(spacing with { Outer = null }));

    private void SetSpacing(Spacing next)
    {
        if (spacing == next) return;
        if (grid is { } current) ValidateExtent(current, next);
        spacing = next;
        InvalidateSizing();
    }

    public bool ShowBorders { get => Read(() => showBorders); set => Mutate(() => Set(ref showBorders, value)); }
    public BorderStyle BorderStyle
    {
        get => Read(() => borderStyle);
        set => Mutate(() =>
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            Set(ref borderStyle, value);
        });
    }

    public Color BorderColor { get => Read(() => borderColor); set => Mutate(() => SetColor(ref borderColor, value)); }
    public Color BorderBackgroundColor { get => Read(() => borderBackground); set => Mutate(() => SetColor(ref borderBackground, value)); }
    public Color BackgroundColor { get => Read(() => backgroundColor); set => Mutate(() => SetColor(ref backgroundColor, value)); }

    private void SetColor(ref Color field, Color value)
    {
        value.ValidatePacked(nameof(value));
        Set(ref field, value);
    }

    public Color Foreground { get => Read(() => foreground); set => Mutate(() => SetCellStyle(value, background, attributes)); }
    public Color Background { get => Read(() => background); set => Mutate(() => SetCellStyle(foreground, value, attributes)); }
    public TextAttributes Attributes { get => Read(() => attributes); set => Mutate(() => SetCellStyle(foreground, background, value)); }

    private void SetCellStyle(Color fg, Color bg, TextAttributes attrs)
    {
        BufferDrawing.ValidateStyle(fg, bg, attrs);
        if ((foreground, background, attributes) == (fg, bg, attrs)) return;
        if (grid is { } current)
            foreach (Row row in current.Rows)
                foreach (Cell cell in row.Cells) cell.Text.SetStyle(fg, bg, attrs);
        (foreground, background, attributes) = (fg, bg, attrs);
        RequestRender();
    }

    public Color? SelectionForeground
    {
        get => Read(() => selectionForeground);
        set => Mutate(() => { value?.ValidatePacked(nameof(value)); selectionForeground = value; });
    }

    public Color? SelectionBackground
    {
        get => Read(() => selectionBackground);
        set => Mutate(() => { value?.ValidatePacked(nameof(value)); selectionBackground = value; });
    }

    private LayoutOptions GridLayout() => new()
    {
        // Avoid Yoga's zero-inner-width shortcut during an absolute auto-size pass.
        // The grid can overflow by its hard minimum; the public table clips it.
        FlexShrink = 0, MinWidth = spacing.OuterPadding * 2 + 1, MaxWidth = MaxPointSize,
        Padding = new(spacing.OuterPadding), RowGap = spacing.Border ? 1 : 0,
    };

    private void Rebuild(IReadOnlyList<IReadOnlyList<StyledText?>?> snapshot, WrapMode wrap)
    {
        int columns = snapshot.Select(row => row?.Count ?? 0).DefaultIfEmpty().Max();
        Grid? previous = grid, next = null;
        try
        {
            if (columns != 0)
            {
                uint limit = Context.ResourceContext.Native.State.RenderCellsMax;
                if (columns > limit || snapshot.Count > limit)
                    throw new ArgumentException("Table axes exceed the Context grid limit.", nameof(snapshot));
                next = new(this, snapshot.Count, columns, wrap);
                BuildRows(next, snapshot);
                next.GeometryChanged += (_, _) => { if (ReferenceEquals(grid, next)) ApplyFit(next); };
                OwnPart(next);
                AddStructuralChild(next);
            }
            // Neither the new nor old private placements can dispatch selection callbacks.
            // Detach the old tree before publishing: an observer may render synchronously.
            if (previous is not null) UpdateOwnedPart(previous, () => base.Remove(previous));
        }
        catch (Exception primary)
        {
            List<Exception> failures = [primary];
            if (next is not null) RenderContext.TryCleanup(next.DisposeFromContext, failures);
            RenderContext.ThrowCleanup(failures);
        }

        (grid, content, wrapMode) = (next, snapshot, wrap);
        contentRevision++;
        Context.MarkSelectionGeometryChanged();
        Context.Invalidate();
        List<Exception> cleanup = [];
        RenderContext.TryCleanup(ForgetTableProjection, cleanup);
        if (previous is not null) RenderContext.TryCleanup(previous.DisposeFromContext, cleanup);
        RenderContext.TryCleanup(Context.Selection.Reconcile, cleanup);
        RenderContext.ThrowCleanup(cleanup);
    }

    private void BuildRows(Grid target, IReadOnlyList<IReadOnlyList<StyledText?>?> snapshot)
    {
        for (int rowIndex = 0; rowIndex < snapshot.Count; rowIndex++)
        {
            Part box = AddPart(target, new Part(this, new() { FlexShrink = 0 }));
            Part sizer = AddPart(box, new Part(this, new() { FlexShrink = 0 }));
            Part body = AddPart(box, new Part(this, CellRowLayout));
            var cells = new Cell[target.IntrinsicWidths.Length];
            var source = snapshot[rowIndex];
            for (int column = 0; column < cells.Length; column++)
            {
                Cell cell = cells[column] = AddPart(body, new Cell(this, rowIndex, column));
                cell.Initialize(source is not null && column < source.Count ? source[column] ?? EmptyCell : EmptyCell, target.Wrap);
                if (cell.Intrinsic.MaximumWidth > MaxPointSize) throw new ArgumentException("Cell width exceeds the table point range.");
                target.IntrinsicWidths[column] = Math.Max(target.IntrinsicWidths[column], Math.Max(1, (int)cell.Intrinsic.MaximumWidth));
            }
            var row = target.Rows[rowIndex] = new(box, sizer, body, cells);
            sizer.SetMeasureProvider((width, mode, _, _) => MeasureRow(target, row, width, mode));
        }
        ValidateExtent(target, spacing);
        PlaceColumns(target, Fit(target, null));
    }

    private static void ValidateExtent(Grid target, Spacing style)
    {
        int columns = target.IntrinsicWidths.Length;
        long width = target.IntrinsicWidths.Sum(cols => (long)cols) + 2L * style.X * columns +
            (long)style.BetweenColumns * (columns - 1) + 2 * style.OuterPadding;
        long height = 2L * style.Y * target.Rows.Length + 2 * style.OuterPadding + (style.Border ? target.Rows.Length - 1 : 0);
        foreach (Row row in target.Rows)
        {
            // One visual line per occupied column (including logical breaks) bounds wrapped height.
            long maxLines = row.Cells.Max(cell => target.Wrap == WrapMode.None ? cell.Intrinsic.LineCount : cell.Length + 1L);
            height += Math.Max(1, maxLines);
        }
        if (width > MaxPointSize || height > MaxPointSize)
            throw new ArgumentException("The table and its spacing exceed Yoga's exact whole-cell point range.");
    }

    private static T AddPart<T>(Renderable parent, T child) where T : Renderable
    {
        try { parent.Add(child); return child; }
        catch (Exception primary)
        {
            List<Exception> failures = [primary];
            RenderContext.TryCleanup(child.DisposeFromContext, failures);
            RenderContext.ThrowCleanup(failures);
            throw;
        }
    }

    private void InvalidateSizing()
    {
        if (grid is { } current)
        {
            current.AppliedBudget = null;
            var layout = GridLayout();
            if (current.Layout != layout) UpdateOwnedPart(current, () => current.Layout = layout);
            foreach (Row row in current.Rows) row.Sizer.InvalidateIntrinsicSize();
            // A later preparation hook may change the fitter after this table's UPDATE.
            // Apply the new sizing policy even if the native sheet keeps the same size.
            if (current.IsEffectivelyVisibleCore) ApplyFit(current);
        }
        Context.MarkSelectionGeometryChanged();
        RequestRender();
    }

    private int[] Fit(Grid target, int? width)
    {
        int inset = spacing.X * 2;
        int[] intrinsic = target.IntrinsicWidths.Select(cols => cols + inset).ToArray();
        if (width is null) return intrinsic;
        return TextTableWidths.Fit(intrinsic, 1 + inset,
            Math.Max(1, width.Value - (long)spacing.BetweenColumns * (intrinsic.Length - 1)),
            columnWidthMode == TextTableColumnWidthMode.Full, target.Wrap != WrapMode.None, columnFitter);
    }

    private LayoutSize MeasureRow(Grid target, Row row, float width, MeasureMode mode)
    {
        int? budget = mode == MeasureMode.Undefined || !float.IsFinite(width) ? null : PointWidth(width);
        int[] widths = Fit(target, budget);
        long requiredWidth = widths.Sum(cols => (long)cols) + (long)spacing.BetweenColumns * (widths.Length - 1);
        // A fractional origin can make the rounded native extent differ by one cell.
        // Feedback corrects the wrapping height without driving Yoga's width negotiation.
        if (target.Wrap != WrapMode.None && budget is { } offered && target.AppliedBudget is { } accepted &&
            offered != accepted && Math.Abs(width - accepted) < 1)
        {
            if (Context.Session.PreparingScene) widths = Fit(target, accepted);
            // A measure-only solve can cache the provisional height even if the next
            // rounded width matches the existing columns. Remember to invalidate that cache.
            else target.RowMeasurementNeedsRevalidation = true;
        }
        uint lines = 1;
        for (int column = 0; column < widths.Length; column++)
        {
            Cell cell = row.Cells[column];
            int textWidth = widths[column] - spacing.X * 2;
            TextMeasurement measurement = target.Wrap != WrapMode.None && cell.Intrinsic.MaximumWidth > textWidth
                ? cell.Text.NativeView.Measure(textWidth, 0) : cell.Intrinsic;
            lines = Math.Max(lines, measurement.LineCount);
        }
        return new(budget is null ? Math.Min(requiredWidth, MaxPointSize) : Math.Min(requiredWidth, width),
            Math.Min(MaxPointSize, lines + 2L * spacing.Y));
    }

    private static int PointWidth(float width) => (int)MathF.Round(Math.Clamp(width, 0, MaxPointSize), MidpointRounding.AwayFromZero);

    protected override void OnLifecyclePass()
    {
        if (grid is { } current) ApplyFit(current);
    }

    private void ApplyFit(Grid target)
    {
        float width = target.ReadNativeLayout(LayoutObservation.Yoga, flush: false).width;
        if (!float.IsFinite(width)) return;
        int budget = Math.Max(0, PointWidth(width) - spacing.OuterPadding * 2);
        bool columnsChanged = target.AppliedBudget != budget;
        if (columnsChanged)
        {
            PlaceColumns(target, Fit(target, budget));
            target.AppliedBudget = budget;
        }
        bool revalidate = Context.Session.PreparingScene && target.RowMeasurementNeedsRevalidation;
        if (target.Wrap != WrapMode.None && (columnsChanged || revalidate))
            foreach (Row row in target.Rows) row.Sizer.InvalidateIntrinsicSize();
        if (revalidate) target.RowMeasurementNeedsRevalidation = false;
    }

    private void PlaceColumns(Grid target, int[] widths)
    {
        LayoutEdges padding = new() { Left = spacing.X, Right = spacing.X, Top = spacing.Y, Bottom = spacing.Y };
        var bodyLayout = CellRowLayout with { ColumnGap = spacing.BetweenColumns };
        foreach (Row row in target.Rows)
        {
            if (row.Body.Layout != bodyLayout) row.Body.Layout = bodyLayout;
            for (int column = 0; column < row.Cells.Length; column++)
            {
                Cell cell = row.Cells[column];
                var layout = new LayoutOptions() { FlexShrink = 0, Width = widths[column], Padding = padding };
                if (cell.Layout != layout) cell.Layout = layout;
            }
        }
    }

    protected override void RenderSelf(RecordingSurface surface)
    {
        CellRect bounds = surface.Bounds;
        if (bounds.Width == 0 || bounds.Height == 0) return;
        if (backgroundColor.Alpha > 0) surface.FillRect(bounds.X, bounds.Y, bounds.Width, bounds.Height, backgroundColor);
        if (!showBorders || grid is not { } current || !spacing.Border && !spacing.HasOuter) return;

        // Grid's border coordinates are taken from the native placements, not accumulated sizes.
        var first = current.Rows[0].Cells;
        int[] columns = new int[(spacing.Border ? first.Length : 1) + 1];
        int[] rows = new int[(spacing.Border ? current.Rows.Length : 1) + 1];
        for (int i = 0; i < columns.Length - 1; i++) columns[i] = checked(first[i].ObservePaintBox().Cells.X - 1);
        for (int i = 0; i < rows.Length - 1; i++) rows[i] = checked(current.Rows[i].Box.ObservePaintBox().Cells.Y - 1);
        CellRect lastCell = first[^1].ObservePaintBox().Cells;
        CellRect lastRow = current.Rows[^1].Box.ObservePaintBox().Cells;
        int inset = spacing.HasOuter ? 0 : 1;
        columns[^1] = checked(lastCell.X + lastCell.Width - inset);
        rows[^1] = checked(lastRow.Y + lastRow.Height - inset);
        surface.PushClip(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        surface.DrawGrid(columns, rows, borderColor, borderBackground, spacing.Border, spacing.HasOuter, borderStyle);
        surface.PopClip();
    }

    protected override void DisposeResources()
    {
        grid = null;
        content = [];
        ForgetTableProjection();
        base.DisposeResources();
    }
}
