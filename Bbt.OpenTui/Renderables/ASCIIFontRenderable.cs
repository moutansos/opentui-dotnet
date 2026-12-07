using System.Globalization;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Renderables;

/// <summary>A selectable, single-run bitmap label. Native Yoga sizes the node and native paint composes its surface.</summary>
public sealed class ASCIIFontRenderable : BufferedRenderable
{
    private SourceRun source;
    private IReadOnlyList<Color> colors = Array.AsReadOnly(new[] { Color.White });
    private Color backgroundColor = Color.Transparent;
    private Color? selectionBackground, selectionForeground;
    private long projectedRevision;
    private (int Start, int End)? selectedUnits;

    /// <summary>Creates a label with the supplied face.</summary>
    public ASCIIFontRenderable(RenderContext context, ASCIIFontFace font, string? id = null) : base(context, id)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(font);
            source = new("", font);
            Layout = Layout with { FlexShrink = 0, AlignSelf = Align.FlexStart };
            SetMeasureProvider(Measure);
        }
        catch (Exception primary)
        {
            try { Dispose(); }
            catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
    }

    protected override bool CanHaveChildren => false;
    private protected override bool SelectableByDefault => true;

    /// <summary>The original source text, retained verbatim for copy.</summary>
    public string Text { get => Read(() => source.Text); set => Mutate(() => UpdateSource(value, source.Face)); }

    /// <summary>The face used for ink and intrinsic size.</summary>
    public ASCIIFontFace Font { get => Read(() => source.Face); set => Mutate(() => UpdateSource(source.Text, value)); }

    /// <summary>An owned palette in band order. A missing band uses the first color; an empty palette resets to white.</summary>
    public IReadOnlyList<Color> Colors
    {
        get => Read(() => colors);
        set => Mutate(() =>
        {
            ArgumentNullException.ThrowIfNull(value);
            Color[] copy = value.Count == 0 ? [Color.White] : [.. value];
            foreach (Color color in copy) color.ValidatePacked(nameof(value));
            Set(ref colors, Array.AsReadOnly(copy));
        });
    }

    public Color BackgroundColor
    {
        get => Read(() => backgroundColor);
        set => Mutate(() => { value.ValidatePacked(nameof(value)); Set(ref backgroundColor, value); });
    }

    /// <summary>Optional paint for the selected bitmap columns, including gaps.</summary>
    public Color? SelectionBackground
    {
        get => Read(() => selectionBackground);
        set => Mutate(() => { value?.ValidatePacked(nameof(value)); Set(ref selectionBackground, value); });
    }

    /// <summary>Optional override of all ink bands in the selected source range.</summary>
    public Color? SelectionForeground
    {
        get => Read(() => selectionForeground);
        set => Mutate(() => { value?.ValidatePacked(nameof(value)); Set(ref selectionForeground, value); });
    }

    /// <summary>The selected half-open UTF-16 offsets into <see cref="Text"/>, snapped to whole text elements.</summary>
    public (int Start, int End)? Selection => Read<(int, int)?>(() =>
        ActiveUnits is { } part ? (source.Offset(part.Start), source.Offset(part.End)) : null);

    public override bool HasSelection => Read(() => ActiveUnits.HasValue);

    public override string GetSelectedText() => Read(() => ActiveUnits is { } part ? source.Text[source.Offset(part.Start)..source.Offset(part.End)] : "");

    public override bool ShouldStartSelection(CellPoint position) => Read(() =>
    {
        CellRect paint = PaintBoxCore.Cells;
        return SelectableCore && position.X >= 0 && position.X < Math.Min(paint.Width, source.Width) &&
            position.Y >= 0 && position.Y < Math.Min(paint.Height, source.Face.Height);
    });

    public override void OnSelectionChanged(LocalSelection? selection) => Mutate(() =>
    {
        if (selection is { } point && (point.Anchor.Edge == SelectionEdge.Cell || point.Focus.Edge == SelectionEdge.Cell) &&
            !Context.SelectionGeometryPresented) return;
        ApplyFontSelection(selection);
    });

    // The coordinator has already admitted its local cells against presented hits. Changing
    // their structural start/end edges needs only the same source map, even during preparation.
    internal void ApplyFontSelection(LocalSelection? selection)
    {
        projectedRevision = SelectionSourceRevision;
        var next = selection is { } local && SelectableCore && IsPointerEligible ? source.Project(local) : null;
        Set(ref selectedUnits, next);
    }

    internal long SelectionSourceRevision { get; private set; }
    internal bool GestureDocumentChanged => SelectionSourceRevision != projectedRevision;

    private (int Start, int End)? ActiveUnits => GestureDocumentChanged || !SelectableCore || !IsPointerEligible ? null : selectedUnits;

    private void UpdateSource(string text, ASCIIFontFace face)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(face);
        if (source.Text == text && source.Face == face) return;
        SourceRun next = new(text, face);
        bool sizeChanged = next.Width != source.Width || next.Face.Height != source.Face.Height;
        source = next;
        SelectionSourceRevision++;
        selectedUnits = null;
        if (IsPointerEligible && SelectableCore) Context.MarkSelectionGeometryChanged();
        if (sizeChanged) InvalidateIntrinsicSize();
        else RequestRender();
        Context.Selection.Reconcile();
    }

    private LayoutSize Measure(float width, MeasureMode widthMode, float height, MeasureMode heightMode) =>
        new(Constrain(Math.Max(1, source.Width), width, widthMode), Constrain(source.Face.Height, height, heightMode));

    private static float Constrain(int size, float available, MeasureMode mode) => mode switch
    {
        MeasureMode.Exactly => available,
        MeasureMode.AtMost => Math.Min(size, available),
        _ => size,
    };

    protected override void DrawSurface(OptimizedBuffer buffer)
    {
        buffer.Clear(backgroundColor);
        ASCIIFont.Highlight? highlight = null;
        if (ActiveUnits is { } part)
        {
            if (selectionBackground is { } paper)
            {
                int start = Math.Min(buffer.Width, source.Column(part.Start));
                int end = Math.Min(buffer.Width, source.Column(part.End));
                buffer.FillRect(start, 0, end - start, Math.Min(buffer.Height, source.Face.Height), paper);
            }
            highlight = new(source.Offset(part.Start), source.Offset(part.End), selectionForeground,
                selectionBackground.HasValue ? Color.Transparent : null);
        }
        ASCIIFont.DrawBuffer(buffer, source.Face, source.Text, 0, 0, colors, backgroundColor, highlight);
    }

    // The pin advances by UTF-16 code unit. Keep matching columns while merging those
    // units into extended graphemes so a selection cannot split original text elements.
    private sealed class SourceRun
    {
        // Pinned text-buffer-view.zig default_word_boundaries (slash is not a boundary).
        private const string WordBoundaries = " \t'\"│`|:;,()[]{}<>$";
        private readonly int[] offsets, columns;
        internal string Text { get; }
        internal ASCIIFontFace Face { get; }
        internal int Width { get; }

        internal SourceRun(string text, ASCIIFontFace face)
        {
            Text = text;
            Face = face;
            offsets = StringInfo.ParseCombiningCharacters(text);
            columns = new int[offsets.Length];
            int width = 0;
            for (int i = 0; i < offsets.Length; i++)
            {
                columns[i] = width;
                for (int j = offsets[i]; j < Offset(i + 1); j++)
                    width = checked(width + face.Advance(text[j], j + 1 < text.Length));
            }
            Width = width;
        }

        internal int Offset(int index) => index == offsets.Length ? Text.Length : offsets[index];
        internal int Column(int index) => index == columns.Length ? Width : columns[index];

        internal (int Start, int End)? Project(LocalSelection local)
        {
            if (offsets.Length == 0 || (local.Behavior == SelectionBehavior.Cell && local.Anchor == local.Focus)) return null;
            int anchorIndex = UnitAt(local.Anchor), focusIndex = UnitAt(local.Focus);
            var anchor = RangeAt(local.Anchor.Edge, anchorIndex, focusIndex, local.Behavior);
            var focus = RangeAt(local.Focus.Edge, focusIndex, anchorIndex, local.Behavior);
            if (anchor is null && focus is null) return null;
            var first = anchor ?? focus!.Value;
            var second = focus ?? first;
            int start = Math.Min(first.Start, second.Start);
            int end = Math.Max(first.End, second.End);
            return end > start ? (start, end) : null;
        }

        private int UnitAt(SelectionPoint point)
        {
            if (point.Edge == SelectionEdge.Start || point.Position.Y < 0) return 0;
            if (point.Edge == SelectionEdge.End || point.Position.Y >= Face.Height || point.Position.X >= Width)
                return offsets.Length;
            int index = Array.BinarySearch(columns, Math.Max(0, point.Position.X));
            return index < 0 ? ~index - 1 : index;
        }

        private (int Start, int End)? RangeAt(SelectionEdge edge, int index, int other, SelectionBehavior behavior)
        {
            if (edge != SelectionEdge.Cell) return (index, index);
            return behavior switch
            {
                SelectionBehavior.Word => WordBetween(index, other),
                SelectionBehavior.Line => LineAt(index),
                _ => (index, Math.Min(index + 1, offsets.Length)),
            };
        }

        private bool IsBreak(int index) => Text[offsets[index]] is '\r' or '\n';

        private (int Start, int End)? WordBetween(int index, int other)
        {
            int step = index < other ? 1 : -1;
            while (true)
            {
                if (index < offsets.Length && !IsBreak(index)) return WordAt(index);
                if (index == other) return null;
                index += step;
            }
        }

        private (int Start, int End) WordAt(int index)
        {
            bool boundary = WordBoundaries.Contains(Text[offsets[index]]);
            int start = index, end = index + 1;
            while (start > 0 && SameWord(start - 1)) start--;
            while (end < offsets.Length && SameWord(end)) end++;
            return (start, end);

            bool SameWord(int unit) => !IsBreak(unit) && WordBoundaries.Contains(Text[offsets[unit]]) == boundary;
        }

        private (int Start, int End)? LineAt(int index)
        {
            int start = index, end = index;
            while (start > 0 && !IsBreak(start - 1)) start--;
            while (end < offsets.Length && !IsBreak(end)) end++;
            int first = start, last = end;
            while (first < end && Text[offsets[first]] is ' ' or '\t') first++;
            while (last > first && Text[offsets[last - 1]] is ' ' or '\t') last--;
            if (first == end) return start < end ? (start, end) : null;
            return (first, last);
        }
    }
}
