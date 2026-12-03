using System.Collections.Immutable;
using System.Globalization;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Renderables;

// Operates on copied source, captures and definitions only. The native view handles all cell layout.
internal static class CodeChunkProjection
{
    private readonly record struct Span(int Start, int End, int SkippedEnd, int Order, int Specificity, SyntaxStyleDefinition? Style,
        string? Replacement, bool ContainsInjection, bool SuppressedInInjection);
    private readonly record struct Boundary(int Offset, int Index, bool Start);

    internal static (StyledText Text, ImmutableArray<CodeSourceRange> Ranges) Create(string content,
        ImmutableArray<CodeHighlight> highlights, IReadOnlyDictionary<string, SyntaxStyleDefinition>? definitions,
        string? baseHighlight, bool conceal, bool includeRanges, CancellationToken cancellationToken, bool preserveLineBreaks = false)
    {
        SyntaxStyleDefinition? FindStyle(string name) => definitions is null ? null : SyntaxStyle.FindDefinition(definitions, name);
        TextStyle fallback = FindStyle("default")?.ApplyTo(default) ?? default;
        var baseStyle = baseHighlight is null ? null : FindStyle(baseHighlight);
        var spans = new List<Span>(highlights.Length);
        int[] elements = highlights.IsEmpty ? [] : StringInfo.ParseCombiningCharacters(content);
        for (int order = 0; order < highlights.Length; order++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var capture = highlights[order];
            if (capture.Start < 0 || capture.End > content.Length || capture.Start > capture.End || string.IsNullOrEmpty(capture.Group))
                throw new ArgumentException("A capture must have a group and an ordered UTF-16 range within the source.", nameof(highlights));
            if (capture.Start == capture.End) continue;

            // Keep whole source text elements in an upload even when a parser captured only
            // a combining mark, CR, or one scalar in a multi-scalar grapheme.
            int start = Snap(capture.Start, end: false);
            int end = Snap(capture.End, end: true);
            string? replacement = conceal ? GetReplacement(capture) : null;
            if (preserveLineBreaks && replacement is not null)
                replacement = replacement.Replace("\r", "").Replace("\n", "");
            int skippedEnd = conceal ? Snap(SkipFollowing(content, capture, end), end: true) : end;
            spans.Add(new(start, end, skippedEnd, order, capture.Group.Count(c => c == '.'),
                FindStyle(capture.Group), replacement, capture.ContainsInjection,
                capture.Group == "markup.raw.block" && capture.InjectionLanguage is null));
        }

        var boundaries = new List<Boundary>(spans.Count * 2);
        for (int index = 0; index < spans.Count; index++)
        {
            boundaries.Add(new(spans[index].Start, index, true));
            boundaries.Add(new(spans[index].End, index, false));
        }
        boundaries.Sort(static (left, right) => left.Offset.CompareTo(right.Offset));

        List<StyledChunk> chunks = [];
        var ranges = includeRanges ? ImmutableArray.CreateBuilder<CodeSourceRange>() : null;
        var active = new SortedSet<int>(Comparer<int>.Create((left, right) =>
        {
            int specificity = spans[left].Specificity.CompareTo(spans[right].Specificity);
            if (specificity != 0) return specificity;
            int order = spans[left].Order.CompareTo(spans[right].Order);
            return order != 0 ? order : left.CompareTo(right);
        }));
        int offset = 0, boundary = 0, skipUntil = 0, lastConceal = -1, replacementChunk = -1;
        while (boundary < boundaries.Count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int end = boundaries[boundary].Offset;
            EmitUntil(end);
            // All ends and starts at the same offset are applied before emitting anything.
            do
            {
                var change = boundaries[boundary++];
                if (change.Start) active.Add(change.Index);
                else
                {
                    active.Remove(change.Index);
                    skipUntil = Math.Max(skipUntil, spans[change.Index].SkippedEnd);
                }
            } while (boundary < boundaries.Count && boundaries[boundary].Offset == end);
        }
        EmitUntil(content.Length);
        return (new StyledText(chunks), ranges?.ToImmutable() ?? []);

        int Snap(int index, bool end)
        {
            int found = Array.BinarySearch(elements, index);
            if (found >= 0 || index == content.Length) return index;
            int next = ~found;
            if (!end) return elements[next - 1];
            return next < elements.Length ? elements[next] : content.Length;
        }

        void EmitUntil(int end)
        {
            // A skipped suffix emits nothing. Let the next non-skipped interval decide
            // whether the previous replacement continues.
            if (offset < skipUntil)
            {
                int skipped = Math.Min(end, skipUntil);
                PreserveBreaks(skipped);
                offset = skipped;
            }
            if (offset < end) Emit(end);
            offset = end;
        }

        void Emit(int end)
        {
            int concealIndex = -1;
            bool insideInjection = false;
            foreach (int index in active)
            {
                Span span = spans[index];
                insideInjection |= span.ContainsInjection;
                if (span.Replacement is not null && (concealIndex < 0 || StartsBefore(span, spans[concealIndex])))
                    concealIndex = index;
            }
            if (concealIndex >= 0)
            {
                string replacement = spans[concealIndex].Replacement!;
                if (replacement.Length != 0)
                {
                    if (lastConceal != concealIndex)
                    {
                        replacementChunk = chunks.Count;
                        Add(replacement, fallback, end);
                    }
                    else if (ranges is not null) ranges[replacementChunk] = ranges[replacementChunk] with { End = end };
                }
                PreserveBreaks(end);
                lastConceal = concealIndex;
                return;
            }

            lastConceal = -1;
            TextStyle style = baseStyle?.ApplyTo(default) ?? default;
            bool matched = baseStyle.HasValue;
            foreach (int index in active)
            {
                Span span = spans[index];
                if (insideInjection && span.SuppressedInInjection || span.Style is not { } definition) continue;
                style = definition.ApplyTo(style);
                matched = true;
            }
            Add(content[offset..end], matched ? style : fallback, end);
        }

        void Add(string text, TextStyle style, int end)
        {
            chunks.Add(new(text, style));
            ranges?.Add(new(offset, end));
        }

        void PreserveBreaks(int end)
        {
            // Diff documents already use LF and keep one logical source row per patch row.
            if (!preserveLineBreaks) return;
            int breaks = content.AsSpan(offset, end - offset).Count('\n');
            if (breaks > 0) Add(new string('\n', breaks), default, end);
        }
    }

    private static bool StartsBefore(Span left, Span right) => left.Start < right.Start || left.Start == right.Start && left.Order < right.Order;

    private static string? GetReplacement(CodeHighlight capture) => capture.Conceal ?? (capture.Group switch
    {
        "conceal.with.space" => " ",
        "conceal" => "",
        _ when capture.Group.StartsWith("conceal.", StringComparison.Ordinal) => "",
        _ => null,
    });

    private static int SkipFollowing(string content, CodeHighlight capture, int end)
    {
        if (end >= content.Length) return end;
        if (capture.ConcealLines is not null)
        {
            if (content[end] == '\n') return end + 1;
            if (content[end] == '\r') return end + (end + 1 < content.Length && content[end + 1] == '\n' ? 2 : 1);
        }
        bool removesHeadingMarker = capture is { Conceal: "", Group: "conceal", InjectionLanguage: null };
        return content[end] == ' ' && (capture.Conceal == " " || removesHeadingMarker) ? end + 1 : end;
    }
}
