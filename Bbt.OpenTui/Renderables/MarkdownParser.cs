using Bbt.OpenTui.Text;
using Markdig;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Extensions.Tables;
using Markdig.Parsers;
using Markdig.Renderers;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Bbt.OpenTui.Renderables;

internal sealed class MarkdownParser(string source)
{
    private static readonly MarkdownPipeline Pipeline = CreatePipeline();

    private static MarkdownPipeline CreatePipeline()
    {
        var builder = new MarkdownPipelineBuilder().UsePreciseSourceLocation();
        builder.Extensions.Add(new GfmTables());
        return builder.UseAutoLinks().UseTaskLists().UseEmphasisExtras(EmphasisExtraOptions.Strikethrough).Build();
    }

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
    internal Entry[] Parse() => Markdown.Parse(Source, Pipeline).Where(IsVisible).Select(block => new Entry(
        block, Describe(block), Descendants(block).Select(part => new SyntaxPart(part.GetType(),
            part.Span.Start - block.Span.Start, (part is Block child ? SourceEnd(child) : part.Span.End) - block.Span.Start,
            (part as LinkInline)?.Url)).ToArray())).ToArray();

    private static IEnumerable<MarkdownObject> Descendants(Block block) => block is LeafBlock { Inline: { } inline }
        ? inline.Descendants() : block.Descendants();

    private sealed class GfmTables : IMarkdownExtension
    {
        public void Setup(MarkdownPipelineBuilder pipeline)
        {
            var parsers = pipeline.BlockParsers;
            var paragraph = parsers.OfType<ParagraphBlockParser>().Single();
            int insertion = parsers.IndexOf(paragraph);
            new PipeTableExtension(new() { UseGfmRules = true }).Setup(pipeline);
            // Pinned Markdig registers the GFM table opener and then the row parser,
            // immediately before the paragraph fallback. Keep their precedence.
            if (parsers.IndexOf(paragraph) != insertion + 2)
                throw new InvalidOperationException("Unexpected Markdig GFM table parser order.");
            parsers[insertion + 1] = new LonePipeRowParser(parsers[insertion + 1]);
        }

        public void Setup(MarkdownPipeline pipeline, IMarkdownRenderer renderer) { }
    }

    private sealed class LonePipeRowParser(BlockParser rows) : BlockParser
    {
        private static readonly object PlaceholderText = new();

        public override BlockState TryOpen(BlockProcessor processor)
        {
            var line = processor.Line;
            if (!IsLonePipe(line.AsSpan())) return rows.TryOpen(processor);

            // Marked consumes this as an empty row. Give only the GFM row parser a
            // one-cell placeholder of the same length; it still checks whether this
            // line belongs to the open table. Every other parser sees the original.
            if (processor.Document.GetData(PlaceholderText) is not ValueTuple<string, string> text ||
                !ReferenceEquals(text.Item1, line.Text))
            {
                text = (line.Text, line.Text.Replace('|', 'x'));
                processor.Document.SetData(PlaceholderText, text);
            }
            processor.Line = new(text.Item2, line.Start, line.End, line.NewLine);
            try { return rows.TryOpen(processor); }
            finally { processor.Line = line; }
        }
    }

    private static bool IsLonePipe(ReadOnlySpan<char> line)
    {
        if (line.IsEmpty || line[0] != '|') return false;
        foreach (char c in line[1..])
            if (c is not (' ' or '\t' or '\v' or '\f')) return false;
        return true;
    }

    internal bool IsEmptyTableRow(TableRow row) => !row.IsHeader &&
        IsLonePipe(Source.AsSpan(row.Span.Start, row.Span.End - row.Span.Start + 1));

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
