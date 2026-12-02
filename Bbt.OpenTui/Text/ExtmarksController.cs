using Bbt.OpenTui.Interop;

namespace Bbt.OpenTui.Text;

/// <summary>A half-open range in global editor display offsets (one position per logical newline).
/// Virtual marks can participate in caret movement and at-caret deletion; they do not insert text.</summary>
public readonly record struct ExtmarkOptions(uint Start, uint End, bool Virtual = false,
    TextHighlightStyle? Style = null, byte Priority = 0, uint TypeId = 0, object? Data = null, object? Metadata = null);

/// <summary>A copied mark. Data and metadata are retained by reference.</summary>
public readonly record struct Extmark(uint Id, uint Start, uint End, bool Virtual, TextHighlightStyle? Style,
    byte Priority, uint TypeId, object? Data, object? Metadata)
{
    internal bool Contains(uint offset) => Start <= offset && offset < End;
}

/// <summary>Experimental document-owned editor annotations, shared by all its views.</summary>
public sealed class ExtmarksController
{
    private readonly EditBuffer document;
    private readonly Dictionary<string, uint> types = new(StringComparer.Ordinal);
    private readonly List<string> typeNames = [];
    private readonly Stack<Extmark[]> undo = new(), redo = new();
    // Replace the array on every write so history and public observations cannot alias writable state.
    private Extmark[] marks = [];
    private bool atHistoryRoot;
    private Extmark[]? clearedHistoryRoot;
    private uint nextId = 1;
    internal ushort? HighlightReference { get; private set; }

    internal ExtmarksController(EditBuffer document) => this.document = document;

    public uint RegisterType(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return document.Use(NativeOperation.Mutation, (_, _) =>
        {
            if (types.TryGetValue(name, out uint id)) return id;
            id = (uint)typeNames.Count + 1;
            typeNames.Add(name);
            types.Add(name, id);
            return id;
        });
    }

    public uint? GetTypeId(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return document.Use(NativeOperation.MeasurementRead, (_, _) => types.TryGetValue(name, out uint id) ? (uint?)id : null);
    }

    public string? GetTypeName(uint id) => document.Use(NativeOperation.MeasurementRead, (_, _) =>
        id != 0 && id <= (uint)typeNames.Count ? typeNames[(int)id - 1] : null);

    public uint Create(ExtmarkOptions options) => document.Use(NativeOperation.Mutation, (_, _) =>
    {
        if (options.End < options.Start || options.End > document.DocumentLength)
            throw new ArgumentOutOfRangeException(nameof(options), "The extmark must be a half-open range within the document.");
        if (options.TypeId > (uint)typeNames.Count)
            throw new ArgumentException("Register the extmark type on this document first.", nameof(options));
        options.Style?.RequireBound(document.AttachedSyntaxStyle);
        uint id = checked(nextId++);
        Extmark mark = new(id, options.Start, options.End, options.Virtual, options.Style, options.Priority,
            options.TypeId, options.Data, options.Metadata);
        ReplaceMarks([.. marks, mark], repaint: mark.Style is not null);
        return id;
    });

    public bool Delete(uint id) => document.Use(NativeOperation.Mutation, (_, _) =>
    {
        int index = Array.FindIndex(marks, mark => mark.Id == id);
        if (index < 0) return false;
        ReplaceMarks([.. marks.AsSpan(0, index), .. marks.AsSpan(index + 1)], repaint: marks[index].Style is not null);
        return true;
    });

    public void Clear() => document.Use(NativeOperation.Mutation, (_, _) => { ReplaceMarks([], repaint: true); return 0; });

    public Extmark? Get(uint id) => document.Use(NativeOperation.MeasurementRead, (_, _) =>
    {
        foreach (Extmark mark in marks) if (mark.Id == id) return (Extmark?)mark;
        return null;
    });

    public IReadOnlyList<Extmark> GetAll() => document.Use(NativeOperation.MeasurementRead, (_, _) => Array.AsReadOnly(marks));
    public IReadOnlyList<Extmark> GetVirtual() => Find(mark => mark.Virtual);
    public IReadOnlyList<Extmark> GetAtOffset(uint offset) => Find(mark => mark.Contains(offset));
    public IReadOnlyList<Extmark> GetAllForTypeId(uint id) => Find(mark => mark.TypeId == id);

    private IReadOnlyList<Extmark> Find(Predicate<Extmark> predicate) => document.Use(NativeOperation.MeasurementRead, (_, _) =>
        Array.AsReadOnly(Array.FindAll(marks, predicate)));

    private void ReplaceMarks(Extmark[] next, bool repaint)
    {
        if (repaint)
        {
            try { ProjectHighlights(next); }
            catch (Exception primary)
            {
                try { ProjectHighlights(marks); }
                catch (Exception restore) { throw new AggregateException(primary, restore); }
                throw;
            }
        }
        marks = next;
    }

    internal Extmark? VirtualDeletion(uint offset, bool backward)
    {
        foreach (Extmark mark in marks)
            if (mark.Virtual && mark.Start != mark.End && offset == (backward ? mark.End : mark.Start)) return mark;
        return null;
    }

    internal bool HasVirtual => Array.Exists(marks, mark => mark.Virtual && mark.Start != mark.End);

    internal uint MoveOutsideVirtual(uint from, uint target, bool nearest = false)
    {
        if (target == from) return target;
        bool advancing = target > from;
        foreach (Extmark mark in marks)
        {
            if (!mark.Virtual || !mark.Contains(target)) continue;
            if (!nearest && (advancing ? from > mark.Start : from < mark.End))
                continue;
            if (nearest ? target - mark.Start >= mark.End - target : advancing)
                return ExitVirtual(mark, forward: true);

            uint previous = ExitVirtual(mark, forward: false);
            return nearest && advancing && previous <= from ? ExitVirtual(mark, forward: true) : previous;
        }
        return target;
    }

    private uint ExitVirtual(Extmark mark, bool forward)
    {
        while (true)
        {
            uint target = forward ? mark.End : document.PreviousCharacterBoundaryAt(mark.Start);
            if (!forward && target >= mark.Start) return target; // No preceding stop at the origin.
            if (FindVirtual(target) is not { } overlap) return target;
            mark = overlap;
        }
    }

    private Extmark? FindVirtual(uint offset)
    {
        foreach (Extmark mark in marks) if (mark.Virtual && mark.Contains(offset)) return mark;
        return null;
    }

    internal Action<T, bool> TrackSplice<T>(uint start, uint? deletionEnd = null)
    {
        uint before = document.DocumentLength;
        return (_, changed) =>
        {
            if (!changed) return;
            SaveUndo();
            Shift(start, before, document.DocumentLength, deletionEnd);
            RefreshHighlights();
        };
    }

    internal Action<uint, bool> TrackSelectionReplacement((uint Start, uint End)? selection, bool inserting)
    {
        uint before = document.DocumentLength;
        uint start = document.CursorPosition.Offset;
        uint deletionEnd = start;
        uint intermediate = before;
        if (selection is { } range && range.End <= before)
        {
            start = range.Start;
            deletionEnd = range.End;
            if (inserting && marks.Length != 0)
            {
                // Native publishes both history steps in one atomic call, without a readable
                // intermediate root. Measure its surviving pieces together (joins can change width).
                intermediate = document.MeasureText(document.GetTextRange(0, start) + document.GetTextRange(range.End, before));
            }
        }

        return (steps, _) =>
        {
            if (steps == 0) return;
            uint after = document.DocumentLength;
            if ((steps & 1) != 0)
            {
                SaveUndo();
                uint deletedLength = steps == 1 ? after : intermediate;
                Shift(start, before, deletedLength, deletionEnd);
                before = deletedLength;
            }
            if ((steps & 2) != 0)
            {
                SaveUndo();
                Shift(start, before, after);
            }
            RefreshHighlights();
        };
    }

    internal void ReplaceDocument(bool undoable)
    {
        if (undoable) SaveUndo();
        else ClearHistory();
        marks = [];
        RefreshHighlights();
    }

    internal void ClearDocument()
    {
        // Clear changes the native document without an undo point. After undo/redo,
        // another undo puts the last history root (not the cleared document) on redo.
        if (atHistoryRoot) clearedHistoryRoot ??= marks;
        marks = [];
        RefreshHighlights();
    }

    internal void ClearHistory()
    {
        undo.Clear();
        redo.Clear();
        atHistoryRoot = false;
        clearedHistoryRoot = null;
    }

    internal void History(bool forward)
    {
        Stack<Extmark[]> source = forward ? redo : undo;
        Stack<Extmark[]> destination = forward ? undo : redo;
        destination.Push(clearedHistoryRoot ?? marks);
        marks = source.TryPop(out Extmark[]? previous) ? previous : [];
        atHistoryRoot = true;
        clearedHistoryRoot = null;
        RefreshHighlights();
    }

    internal void TabWidthChanged()
    {
        // The ABI does not expose the remapping of arbitrary offsets in each historical root.
        ClearHistory();
        uint end = document.DocumentLength;
        marks = Array.ConvertAll(marks, mark => mark with { Start = Math.Min(mark.Start, end), End = Math.Min(mark.End, end) });
        RefreshHighlights();
    }

    private void SaveUndo()
    {
        undo.Push(marks);
        redo.Clear();
        atHistoryRoot = false;
        clearedHistoryRoot = null;
    }

    private void Shift(uint start, uint before, uint after, uint? deletionEnd = null)
    {
        if (marks.Length == 0) return;
        if (deletionEnd is { } end && end > start)
        {
            ShiftDeletion(start, end, before, after);
            return;
        }
        if (before == after) return;
        if (after > before)
        {
            uint width = after - before;
            marks = Array.ConvertAll(marks, mark => mark.Start >= start
                ? mark with { Start = mark.Start + width, End = mark.End + width }
                : mark.End > start ? mark with { End = mark.End + width } : mark);
            return;
        }

        // When insertion itself joins clusters, only the measured change in width is known.
        start = Math.Min(start, after);
        ShiftDeletion(start, start + (before - after), before, after);
    }

    private void ShiftDeletion(uint start, uint end, uint before, uint after)
    {
        // Retire marks using the old interval. The surviving suffix moves by the
        // measured delta, which can differ from the interval width at a grapheme join.
        long delta = (long)after - before;
        uint ShiftSuffix(uint offset) => (uint)Math.Clamp(offset + delta, 0, after);
        uint junction = Math.Min(start, ShiftSuffix(end));
        uint Move(uint offset) => offset < end ? Math.Min(offset, junction) : ShiftSuffix(offset);
        List<Extmark> shifted = new(marks.Length);
        foreach (Extmark mark in marks)
        {
            if (mark.Start >= start && mark.End <= end && mark.End > start && mark.Start < end) continue;
            shifted.Add(mark with { Start = Move(mark.Start), End = Move(mark.End) });
        }
        marks = shifted.ToArray();
    }

    internal void RefreshHighlights() => ProjectHighlights(marks);

    private void ProjectHighlights(Extmark[] next)
    {
        if (HighlightReference is null && !Array.Exists(next, mark => mark.Style is not null)) return;
        SyntaxStyle? attached = document.AttachedSyntaxStyle;

        ushort reference = HighlightReference ??= document.ReserveExtmarkHighlightReference();
        document.RemoveExtmarkHighlights(reference);
        try
        {
            foreach (Extmark mark in next)
            {
                if (mark.Style is not { } style || style.Owner != attached || mark.Start == mark.End) continue;
                if (!document.TryOffsetToPosition(mark.Start, out var start) || !document.TryOffsetToPosition(mark.End, out var end)) continue;
                document.AddExtmarkHighlight(mark.Start - start.Row, mark.End - end.Row, style, mark.Priority, reference);
            }
        }
        catch (Exception primary)
        {
            try { document.RemoveExtmarkHighlights(reference); }
            catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
        finally { document.ExtmarkPaintChanged?.Invoke(); }
    }

    internal void Retire()
    {
        marks = [];
        ClearHistory();
        types.Clear();
        typeNames.Clear();
    }
}
