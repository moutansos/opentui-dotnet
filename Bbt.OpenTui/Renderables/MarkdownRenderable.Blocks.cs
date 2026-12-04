using System.Globalization;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Bbt.OpenTui.Renderables;

public sealed partial class MarkdownRenderable
{
    private sealed class Projection(MarkdownRenderable owner, MarkdownParser parser, MarkdownOptions options, bool hyperlinks)
    {
        private static readonly LayoutOptions BlockLayout = new() { AlignSelf = Align.Stretch, FlexShrink = 0 };
        private readonly IReadOnlyDictionary<string, SyntaxStyleDefinition>? definitions =
            options.SyntaxStyle is { IsLive: true } theme ? theme.CopyDefinitions() : null;
        private RenderContext Context => owner.Context;
        private SyntaxStyle? Theme => options.SyntaxStyle is { IsLive: true } theme ? theme : null;
        private Color Foreground => options.Foreground ?? Color.White;
        private Color Background => options.Background ?? Color.Transparent;

        internal (Renderable Part, bool Custom, Renderable? ReservedDefault) Create(Block block, MarkdownNode node,
            bool topLevel = false, TextStyle inherited = default)
        {
            var renderNode = topLevel ? options.RenderNode : null;
            MarkdownNodeRenderer? renderCode = node.Language is { } language ? options.CodeBlockRenderers?.GetValueOrDefault(language) : null;
            if (renderNode is null && renderCode is null) return (CreateDefault(block, node, inherited), false, null);

            Renderable? fallback = null, accepted = null;
            bool buildingFallback = false;
            Renderable DefaultRender()
            {
                owner.CheckMutable();
                if (buildingFallback) throw new InvalidOperationException("The default Markdown block is already being created.");
                if (fallback is { } existing) return existing;
                buildingFallback = true;
                try
                {
                    fallback = CreateDefault(block, node, inherited);
                    Context.ReserveCompositePart(fallback, canWrap: true);
                    return fallback;
                }
                finally { buildingFallback = false; }
            }

            Renderable? Invoke(MarkdownNodeRenderer? hook)
            {
                if (hook is null) return null;
                MarkdownRenderNodeContext scope = new(Context, options, DefaultRender);
                try { return hook(node, scope); }
                finally { scope.Close(); }
            }

            try
            {
                var custom = Invoke(renderNode) ?? Invoke(renderCode);
                var candidate = custom ?? DefaultRender();
                if (!ReferenceEquals(candidate.Context, Context) || candidate.IsDisposed || candidate.HasPartOwner ||
                    candidate.StructuralParent is not null || candidate.ContainsStructuralNode(owner) || ReferenceEquals(candidate, Context.Root))
                    throw new InvalidOperationException("A Markdown renderer must return a live, detached, unowned node in the same scene.");
                Context.CheckReservedCompositeParts(candidate, fallback);
                accepted = candidate;
                owner.CheckMutable();
                if (fallback is not null && !accepted.ContainsStructuralNode(fallback))
                {
                    fallback.DisposeFromContext();
                    fallback = null;
                }
                if (fallback is not null && !ReferenceEquals(accepted, fallback)) owner.OwnWrappedPart(fallback, accepted);
                return (accepted, custom is not null && !ReferenceEquals(custom, fallback), fallback);
            }
            catch (Exception primary)
            {
                List<Exception> failures = [primary];
                if (accepted is not null) RenderContext.TryCleanup(accepted.DisposeFromContext, failures);
                if (fallback is not null) RenderContext.TryCleanup(fallback.DisposeFromContext, failures);
                RenderContext.ThrowCleanup(failures);
                throw;
            }
        }

        private Renderable CreateDefault(Block block, MarkdownNode node, TextStyle inherited) => block switch
        {
            CodeBlock => Build(new CodeRenderable(Context) { HideView = true }, code =>
            {
                code.Layout = BlockLayout;
                code.Foreground = Foreground;
                code.Background = Background;
                code.Streaming = options.Streaming;
                code.Filetype = node.Language;
                code.Conceal = options.ConcealCode;
                code.SyntaxStyle = Theme;
                code.Highlighter = options.Highlighter;
                code.Content = DisplayText(node.Text ?? "");
            }),
            Table table => CreateTable(table, inherited),
            ListBlock list => CreateList(list, inherited),
            QuoteBlock quote => Build(new BoxRenderable(Context), box =>
            {
                box.Layout = BlockLayout with { Padding = new() { Left = 1 } };
                box.Border = BorderSides.Left;
                box.BorderColor = Style("conceal").Foreground ?? Style("default").Foreground ?? Foreground;
                AddBlocks(box, quote, Style("markup.quote", inherited));
            }),
            ThematicBreakBlock => Build(new BoxRenderable(Context), rule =>
            {
                rule.Layout = BlockLayout with { Height = 1 };
                rule.Border = BorderSides.Top;
                rule.BorderColor = RuleColor;
            }),
            HtmlBlock html => CreateText(new StyledText(new StyledChunk(DisplayText(html.Lines.ToString()), inherited.Inherit(Style("default"))))),
            LeafBlock leaf => CreateText(InlineContent(leaf, inherited)),
            _ => CreateText(new StyledText(new StyledChunk(DisplayText(node.Source), inherited))),
        };

        private Color RuleColor => Style("conceal").Foreground ?? options.Foreground ?? Color.Rgb(136, 136, 136);

        private TextRenderable CreateText(StyledText content) => Build(new TextRenderable(Context), text =>
        {
            text.Layout = BlockLayout;
            text.Foreground = Foreground;
            text.Background = Background;
            text.StyledContent = content;
        });

        private TextTableRenderable CreateTable(Table table, TextStyle inherited) => Build(new TextTableRenderable(Context), widget =>
        {
            var settings = options.TableOptions;
            bool columns = settings.Style == MarkdownTableStyle.Columns;
            bool borders = settings.Borders ?? !columns;
            widget.Layout = BlockLayout;
            widget.ColumnWidthMode = settings.WidthMode ?? (columns ? TextTableColumnWidthMode.Content : TextTableColumnWidthMode.Full);
            widget.ColumnFitter = settings.ColumnFitter;
            widget.WrapMode = settings.WrapMode;
            widget.CellPaddingX = settings.CellPaddingX ?? settings.CellPadding;
            widget.CellPaddingY = settings.CellPaddingY ?? settings.CellPadding;
            widget.Border = borders;
            widget.OuterBorder = settings.OuterBorder ?? borders;
            widget.ColumnGap = columns && !borders ? 2 : 0;
            widget.BorderStyle = settings.BorderStyle;
            widget.BorderColor = settings.BorderColor ?? Style("conceal").Foreground ?? Color.Rgb(136, 136, 136);
            widget.Selectable = settings.Selectable;
            widget.Foreground = Foreground;
            widget.Background = Background;
            widget.Content = TableRows(table, inherited);
        });

        private IReadOnlyList<StyledText?[]> TableRows(Table table, TextStyle inherited)
        {
            List<StyledText?[]> rows = [];
            foreach (var row in table.OfType<TableRow>())
            {
                var cells = new StyledText?[table.ColumnDefinitions.Count];
                var style = row.IsHeader ? Style("markup.heading", inherited, TextAttributes.Bold) : inherited;
                int column = 0;
                if (!parser.IsEmptyTableRow(row))
                {
                    foreach (var cell in row.OfType<TableCell>())
                    {
                        if (column == cells.Length) break;
                        if (cell.FirstOrDefault() is LeafBlock leaf) cells[column] = InlineContent(leaf, style);
                        column++;
                    }
                }
                rows.Add(cells);
            }
            return rows;
        }

        private BoxRenderable CreateList(ListBlock list, TextStyle inherited) => Build(new BoxRenderable(Context), box =>
        {
            box.Layout = BlockLayout;
            var items = list.OfType<ListItemBlock>().ToArray();
            long start = long.TryParse(list.OrderedStart, CultureInfo.InvariantCulture, out long first) ? first : 1;
            int width = list.IsOrdered ? ListNumber(start + items.Length - 1).Length : 1;
            for (int index = 0; index < items.Length; index++)
            {
                var item = items[index];
                string marker = list.IsOrdered ? ListNumber(start + index) : "-";
                var row = Build(new BoxRenderable(Context), row =>
                {
                    row.Layout = BlockLayout with
                    {
                        FlexDirection = FlexDirection.Row,
                        AlignItems = Align.FlexStart,
                        Margin = new() { Top = index > 0 && parser.HasBlankLine(items[index - 1], item) ? 1 : 0 },
                    };
                    var label = CreateText(new StyledText(new StyledChunk(marker.PadLeft(width) + " ", Style("markup.list", inherited))));
                    AddOwned(row, label);
                    // Configure before transferring the label to the document.
                    owner.UpdateOwnedPart(label, () =>
                    {
                        label.Layout = BlockLayout with { Width = width + 1, AlignSelf = Align.FlexStart };
                        label.Selectable = false;
                    });
                    var body = Build(new BoxRenderable(Context), body =>
                    {
                        body.Layout = BlockLayout with { FlexGrow = 1, FlexShrink = 1, MinWidth = 0 };
                        AddBlocks(body, item, inherited);
                    });
                    AddOwned(row, body);
                });
                AddOwned(box, row);
            }
        });

        private static string ListNumber(long value) => value.ToString(CultureInfo.InvariantCulture) + ".";

        private void AddBlocks(BoxRenderable parent, ContainerBlock container, TextStyle inherited)
        {
            Block? previous = null;
            foreach (Block child in container.Where(MarkdownParser.IsVisible))
            {
                var (renderable, custom, reservedDefault) = Create(child, parser.Describe(child), inherited: inherited);
                AddOwned(parent, renderable, custom, reservedDefault);
                if (!custom && previous is not null && child is not ListBlock &&
                    parser.HasBlankLine(previous, child, insideQuote: IsInsideQuote(container)))
                    owner.UpdateOwnedPart(renderable, () => ApplyMargin(renderable, 1));
                previous = child;
            }
        }

        private static bool IsInsideQuote(Block block)
        {
            for (Block? ancestor = block; ancestor is not null; ancestor = ancestor.Parent)
                if (ancestor is QuoteBlock) return true;
            return false;
        }

        private void AddOwned(Renderable parent, Renderable part, bool custom = false, Renderable? reservedDefault = null)
        {
            try
            {
                owner.AddDetachedCompositeChild(parent, part, reservedDefault);
                owner.OwnPart(part, placementOnly: custom, reservedDefault: reservedDefault);
            }
            catch (Exception primary)
            {
                List<Exception> failures = [primary];
                RenderContext.TryCleanup(part.DisposeFromContext, failures);
                RenderContext.ThrowCleanup(failures);
            }
        }

        private T Build<T>(T part, Action<T> configure) where T : Renderable
        {
            // A nested code hook can obtain a partially assembled box via an
            // earlier child's Parent. Keep that box private until setup finishes.
            Context.ReserveCompositePart(part);
            try { configure(part); return part; }
            catch (Exception primary)
            {
                List<Exception> failures = [primary];
                RenderContext.TryCleanup(part.DisposeFromContext, failures);
                RenderContext.ThrowCleanup(failures);
                throw;
            }
            finally { Context.ReleaseCompositePart(part); }
        }

        private TextStyle Style(string group, TextStyle inherited = default, TextAttributes attributes = TextAttributes.None)
        {
            var semantic = inherited with { Attributes = inherited.Attributes | attributes };
            if (definitions is null) return semantic;
            // Prefer progressively less specific heading/label styles.
            string scope = group;
            while (true)
            {
                if (definitions.TryGetValue(scope, out var definition))
                    return definition.ApplyTo(semantic) with { Link = semantic.Link };
                int dot = scope.LastIndexOf('.');
                if (dot < 0) return semantic;
                scope = scope[..dot];
            }
        }

        private StyledText InlineContent(LeafBlock leaf, TextStyle inherited)
        {
            var style = inherited.Inherit(Style("default"));
            List<StyledChunk> chunks = [];
            if (leaf is HeadingBlock heading)
            {
                style = Style($"markup.heading.{heading.Level}", style, TextAttributes.Bold);
                if (!options.Conceal && !heading.IsSetext) Add(chunks, new string('#', heading.Level) + " ", style);
            }

            if (leaf.Inline is { } inline) WriteInlines(inline, chunks, style);
            else if (leaf is not HeadingBlock) Add(chunks, parser.Slice(leaf.Span), style);

            if (!options.Conceal && leaf is HeadingBlock { IsSetext: true } setext)
            {
                string source = parser.Slice(setext.Span);
                int underline = source.LastIndexOf('\n');
                if (underline >= 0) Add(chunks, source[underline..], style);
            }
            return new StyledText(chunks);
        }

        private void WriteInlines(ContainerInline container, List<StyledChunk> chunks, TextStyle style)
        {
            foreach (Inline child in container) WriteInline(child, chunks, style);
        }

        private void WriteInline(Inline inline, List<StyledChunk> chunks, TextStyle style)
        {
            switch (inline)
            {
                case LiteralInline literal:
                    if (!options.Conceal && literal.IsFirstCharacterEscaped) Add(chunks, "\\", style);
                    Add(chunks, literal.Content.ToString(), style);
                    break;
                case HtmlEntityInline entity:
                    Add(chunks, options.Conceal ? entity.Transcoded.ToString() : entity.Original.ToString(), style);
                    break;
                case HtmlInline html:
                    Add(chunks, html.Tag, style);
                    break;
                case LineBreakInline:
                    Add(chunks, "\n", style);
                    break;
                case CodeInline code:
                    var codeStyle = Style("markup.raw", style);
                    string ticks = options.Conceal ? "" : new string(code.Delimiter, code.DelimiterCount);
                    Add(chunks, ticks + code.Content + ticks, codeStyle);
                    break;
                case EmphasisInline emphasis:
                    var (group, attribute) = emphasis.DelimiterChar == '~' ? ("markup.strikethrough", TextAttributes.Strikethrough) :
                        emphasis.DelimiterCount == 2 ? ("markup.strong", TextAttributes.Bold) : ("markup.italic", TextAttributes.Italic);
                    var emphasized = Style(group, style, attribute);
                    string delimiter = new(emphasis.DelimiterChar, emphasis.DelimiterCount);
                    if (!options.Conceal) Add(chunks, delimiter, emphasized);
                    WriteInlines(emphasis, chunks, emphasized);
                    if (!options.Conceal) Add(chunks, delimiter, emphasized);
                    break;
                case LinkInline link:
                    WriteLink(link, chunks, style);
                    break;
                case AutolinkInline auto:
                    var linked = LinkStyle(auto.IsEmail ? "mailto:" + auto.Url : auto.Url, style);
                    Add(chunks, options.Conceal ? auto.Url : $"<{auto.Url}>", linked);
                    break;
                case TaskList task:
                    Add(chunks, task.Checked ? "[x]" : "[ ]", Style("markup.list", style));
                    break;
                case DelimiterInline delimiterInline:
                    Add(chunks, delimiterInline.ToLiteral(), style);
                    WriteInlines(delimiterInline, chunks, style);
                    break;
                case ContainerInline container:
                    WriteInlines(container, chunks, style);
                    break;
                default:
                    Add(chunks, parser.Slice(inline.Span), style);
                    break;
            }
        }

        private void WriteLink(LinkInline link, List<StyledChunk> chunks, TextStyle style)
        {
            string url = link.Url ?? "";
            var linked = link.IsImage && IsInsideLink(link)
                ? Style("markup.link.label", style, TextAttributes.Underline)
                : LinkStyle(url, style);
            string raw = parser.Slice(link.Span);
            if (!options.Conceal && (raw.StartsWith('[') || raw.StartsWith("![", StringComparison.Ordinal)))
            {
                // Keep the source punctuation/title/reference suffix when the marker is visible.
                if (link.FirstChild is { } first && link.LastChild is { } last)
                {
                    Add(chunks, parser.Slice(new(link.Span.Start, first.Span.Start - 1)), linked);
                    WriteInlines(link, chunks, linked);
                    Add(chunks, parser.Slice(new(last.Span.End + 1, link.Span.End)), linked);
                }
                else Add(chunks, raw, linked);
                return;
            }

            int firstChunk = chunks.Count;
            WriteInlines(link, chunks, linked);
            if (link.IsImage && firstChunk == chunks.Count) Add(chunks, "image", linked);
            if ((!hyperlinks || linked.Link is null) && url.Length != 0 && !link.IsImage && raw.StartsWith('[') &&
                !string.Equals(url, string.Concat(chunks.Skip(firstChunk).Select(chunk => chunk.Text)), StringComparison.Ordinal))
                Add(chunks, $" ({url})", Style("markup.link.url", linked));
        }

        private static bool IsInsideLink(Inline inline)
        {
            for (var parent = inline.Parent; parent is not null; parent = parent.Parent)
                if (parent is LinkInline { IsImage: false }) return true;
            return false;
        }

        private TextStyle LinkStyle(string url, TextStyle inherited)
        {
            bool allowed = !url.Any(char.IsControl) && TextCoordinates.Utf8.GetByteCount(url) <= 512 &&
                Uri.TryCreate(url, UriKind.Absolute, out var target) && target.Scheme is "http" or "https" or "mailto";
            return Style("markup.link.label", inherited, TextAttributes.Underline) with { Link = allowed ? url : null };
        }

        private static void Add(List<StyledChunk> chunks, string text, TextStyle style)
        {
            if (text.Length != 0) chunks.Add(new(DisplayText(text), style));
        }

        private static string DisplayText(string value) => value.Any(IsUnsafeControl)
            ? string.Create(value.Length, value, static (span, text) =>
            {
                for (int i = 0; i < text.Length; i++) span[i] = IsUnsafeControl(text[i]) ? '\uFFFD' : text[i];
            }) : value;

        private static bool IsUnsafeControl(char character) => char.IsControl(character) && character is not ('\t' or '\n');
    }
}
