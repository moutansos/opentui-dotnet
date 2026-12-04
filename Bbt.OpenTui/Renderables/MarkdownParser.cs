using Bbt.OpenTui.Text;
using Markdig;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Bbt.OpenTui.Renderables;

internal sealed class MarkdownParser(string source)
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePreciseSourceLocation()
        .UsePipeTables(new() { UseGfmRules = true })
        .UseAutoLinks()
        .UseTaskLists()
        .UseEmphasisExtras(EmphasisExtraOptions.Strikethrough)
        .Build();

    internal readonly record struct SyntaxPart(Type Kind, int Start, int End, string? Url);

    internal sealed record Entry(Block Block, MarkdownNode Node, SyntaxPart[] Syntax)
    {
        internal int Start => Block.Span.Start;
        internal bool HasLinks => Syntax.Any(part => part.Kind == typeof(LinkInline));
        internal bool HasCode => Block is CodeBlock || Syntax.Any(part => part.Kind == typeof(FencedCodeBlock) || part.Kind == typeof(CodeBlock));
        internal bool HasTable => Block is Table || Syntax.Any(part => part.Kind == typeof(Table));
        internal bool SameBlock(Entry other) => Node == other.Node && Syntax.AsSpan().SequenceEqual(other.Syntax);
    }

    internal string Source { get; } = source.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    // References have document-wide scope, and a final source line can retroactively
    // change its enclosing block. Always parse with full grammar context; reconcile
    // the accepted blocks separately so this never requires recreating stable nodes.
    internal Entry[] Parse() => ParseDocument().Where(IsVisible).Select(block => new Entry(
        block, Describe(block), Descendants(block).Select(part => new SyntaxPart(part.GetType(),
            part.Span.Start - block.Span.Start, (part is Block child ? SourceEnd(child) : part.Span.End) - block.Span.Start,
            (part as LinkInline)?.Url)).ToArray())).ToArray();

    private static IEnumerable<MarkdownObject> Descendants(Block block) => block is LeafBlock { Inline: { } inline }
        ? inline.Descendants() : block.Descendants();

    private MarkdownDocument ParseDocument()
    {
        var document = Markdown.Parse(Source, Pipeline);
        List<int> emptyRows = [];
        foreach (var parent in document.Descendants<ContainerBlock>().Prepend(document))
        {
            for (int i = 1; i < parent.Count; i++)
            {
                if (parent[i - 1] is Table table && parent[i] is ParagraphBlock paragraph &&
                    paragraph.Line == table.Line + table.Count + 1 && IsLonePipeLine(paragraph.Span.Start))
                    CollectLonePipeLines(paragraph, emptyRows);
            }
        }

        if (emptyRows.Count == 0) return document;
        // Marked keeps a lone `|` as an empty row, whereas Markdig's GFM scanner
        // ends the table. Only normalize rows in the adjacent continuation of an
        // already recognized table. A one-cell placeholder keeps all source offsets.
        string normalized = string.Create(Source.Length, (Source, emptyRows), static (text, state) =>
        {
            state.Source.AsSpan().CopyTo(text);
            foreach (int index in state.emptyRows) text[index] = 'x';
        });
        return Markdown.Parse(normalized, Pipeline);
    }

    private void CollectLonePipeLines(ParagraphBlock continuation, List<int> rows)
    {
        int start = continuation.Span.Start;
        while (start <= continuation.Span.End)
        {
            int first = start;
            while (first < Source.Length && Source[first] is ' ' or '\t' or '>') first++;
            if (IsLonePipeLine(first)) rows.Add(first);
            int end = Source.IndexOf('\n', start);
            if (end < 0) break;
            start = end + 1;
        }
    }

    private bool IsLonePipeLine(int start)
    {
        if ((uint)start >= (uint)Source.Length || Source[start] != '|') return false;
        int next = start + 1;
        while (next < Source.Length && Source[next] is ' ' or '\t') next++;
        return next == Source.Length || Source[next] == '\n';
    }

    internal bool IsEmptyTableRow(TableRow row) => !row.IsHeader && IsLonePipeLine(row.Span.Start);

    internal static bool IsVisible(Block block) => block is not (LinkReferenceDefinitionGroup or LinkReferenceDefinition);

    internal MarkdownNode Describe(Block block)
    {
        string raw = Slice(new(block.Span.Start, SourceEnd(block)));
        return block switch
        {
            HeadingBlock heading => new(MarkdownNodeKind.Heading, raw, Level: heading.Level),
            ListBlock => new(MarkdownNodeKind.List, raw),
            QuoteBlock => new(MarkdownNodeKind.Quote, raw),
            ThematicBreakBlock => new(MarkdownNodeKind.Rule, raw),
            FencedCodeBlock fenced => new(MarkdownNodeKind.Code, raw, Text: fenced.Lines.ToString(),
                Language: CodeFileTypes.FromInfoString(fenced.Info ?? "")),
            CodeBlock code => new(MarkdownNodeKind.Code, raw, Text: code.Lines.ToString()),
            Table => new(MarkdownNodeKind.Table, raw),
            _ => new(MarkdownNodeKind.Paragraph, raw),
        };
    }

    internal string Slice(SourceSpan span) => Source[Math.Clamp(span.Start, 0, Source.Length)..
        Math.Clamp(span.End + 1, Math.Clamp(span.Start, 0, Source.Length), Source.Length)];

    private int SourceEnd(Block block)
    {
        int last = Math.Min(block.Span.End, Source.Length - 1);
        // Containers and indented code can acquire a separator LF when a following
        // block starts. It does not change the content or the source given to a hook.
        if (block is ContainerBlock or (CodeBlock and not FencedCodeBlock))
            while (last >= block.Span.Start && Source[last] == '\n') last--;
        return last;
    }

    internal bool HasBlankLine(Block previous, Block current, bool insideQuote = false)
    {
        int start = Math.Min(SourceEnd(previous), Source.Length - 1);
        // Some container spans include one of the line breaks that separates siblings.
        while (start >= 0 && char.IsWhiteSpace(Source[start])) start--;
        int newlines = 0;
        for (int i = start + 1; i < Math.Min(current.Span.Start, Source.Length); i++)
        {
            if (Source[i] == '\n' && ++newlines == 2) return true;
            if (!char.IsWhiteSpace(Source[i]) && !(insideQuote && Source[i] == '>')) newlines = 0;
        }
        return false;
    }
}
