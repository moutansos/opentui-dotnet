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
        .DisableHtml()
        .UsePipeTables()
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
    internal Entry[] Parse() => Markdown.Parse(Source, Pipeline).Where(IsVisible).Select(block => new Entry(
        block, Describe(block), Descendants(block).Select(part => new SyntaxPart(part.GetType(),
            part.Span.Start - block.Span.Start, (part is Block child ? SourceEnd(child) : part.Span.End) - block.Span.Start,
            (part as LinkInline)?.Url)).ToArray())).ToArray();

    private static IEnumerable<MarkdownObject> Descendants(Block block) => block is LeafBlock { Inline: { } inline }
        ? inline.Descendants() : block.Descendants();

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
        if (block is not Table table)
        {
            int last = Math.Min(block.Span.End, Source.Length - 1);
            // A list can acquire a separator LF in its span once a following block starts.
            // That separator does not change the list or the source reported to its hook.
            if (block is ContainerBlock)
                while (last >= block.Span.Start && Source[last] == '\n') last--;
            return last;
        }
        // Empty GFM rows can have no span in Markdig. A pipe table still consumes
        // one physical line per row plus the delimiter line, including a lone pipe.
        int end = table.Span.Start;
        for (int row = 0; row <= table.Count; row++)
        {
            end = Source.IndexOf('\n', end);
            if (end < 0) return Source.Length - 1;
            end++;
        }
        return end - 2;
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
