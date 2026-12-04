using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Renderables;

public enum MarkdownNodeKind : byte { Heading, Paragraph, List, Quote, Rule, Code, Table }
public enum MarkdownTableStyle : byte { Grid, Columns }

/// <summary>A top-level Markdown block, detached from the parser and the native scene.</summary>
/// <remarks>Source uses LF line endings. Text and Language describe code blocks; Level describes headings.</remarks>
public sealed record MarkdownNode(MarkdownNodeKind Kind, string Source, int Level = 0, string? Text = null, string? Language = null);

/// <summary>Return a detached, same-scene renderable to transfer ownership, or null to use the default.</summary>
public delegate Renderable? MarkdownNodeRenderer(MarkdownNode node, MarkdownRenderNodeContext context);

public sealed class MarkdownRenderNodeContext
{
    private Func<Renderable>? renderDefault;

    internal MarkdownRenderNodeContext(RenderContext context, MarkdownOptions options, Func<Renderable> renderDefault) =>
        (Context, Options, this.renderDefault) = (context, options, renderDefault);

    public RenderContext Context { get; }
    public MarkdownOptions Options { get; }

    /// <summary>Build the default once during the callback. If unused, Markdown disposes it.</summary>
    public Renderable DefaultRender() => (renderDefault ?? throw new InvalidOperationException("The Markdown renderer callback has ended."))();

    internal void Close() => renderDefault = null;
}

public sealed record MarkdownTableOptions
{
    public MarkdownTableStyle Style { get; init; }
    public TextTableColumnWidthMode? WidthMode { get; init; }
    public TextTableColumnFitter ColumnFitter { get; init; }
    public WrapMode WrapMode { get; init; } = WrapMode.Word;
    public int CellPadding { get; init; }
    public int? CellPaddingX { get; init; }
    public int? CellPaddingY { get; init; }
    public bool? Borders { get; init; }
    public bool? OuterBorder { get; init; }
    public BorderStyle BorderStyle { get; init; }
    public Color? BorderColor { get; init; }
    public bool Selectable { get; init; } = true;
}

public sealed record MarkdownOptions
{
    public SyntaxStyle? SyntaxStyle { get; init; }
    public ICodeHighlighter? Highlighter { get; init; }
    public Color? Foreground { get; init; }
    public Color? Background { get; init; }
    public bool Conceal { get; init; } = true;
    public bool ConcealCode { get; init; }
    public bool Streaming { get; init; }
    public MarkdownTableOptions TableOptions { get; init; } = new();
    public MarkdownNodeRenderer? RenderNode { get; init; }
    public IReadOnlyDictionary<string, MarkdownNodeRenderer>? CodeBlockRenderers { get; init; }
}
