using System.Collections.ObjectModel;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Renderables;

/// <summary>A Markdown document composed of native text, code, table and box renderables.</summary>
public sealed partial class MarkdownRenderable : Renderable
{
    private sealed record AcceptedBlock(MarkdownParser.Entry Entry, Renderable Renderable, int Margin);

    private string content = "";
    private MarkdownOptions options = new();
    private MarkdownParser parser = new("");
    private MarkdownParser.Entry[] parsed = [];
    private AcceptedBlock[] blocks = [];
    private bool updating, hyperlinks;

    public MarkdownRenderable(RenderContext context, string? id = null) : base(context, id,
        Interop.NativeConstants.OT_SCENE_BOX, initialLayout: DocumentLayout(new())) { }

    protected override bool CanHaveChildren => false;

    public override bool Remove(Renderable child) => Mutate<bool>(() =>
        throw new InvalidOperationException("Markdown owns its block children."));

    public override LayoutOptions Layout
    {
        get => base.Layout;
        set => Mutate(() =>
        {
            CheckUpdate();
            ArgumentNullException.ThrowIfNull(value);
            ReplaceLayout(DocumentLayout(value));
        });
    }

    private static LayoutOptions DocumentLayout(LayoutOptions layout) => layout with
    {
        FlexDirection = FlexDirection.Column,
        FlexWrap = FlexWrap.NoWrap,
        AlignItems = Align.Stretch,
        FlexShrink = layout.FlexShrink ?? 0,
    };

    public string Content
    {
        get => Read(() => content);
        set => Mutate(() =>
        {
            CheckUpdate();
            ArgumentNullException.ThrowIfNull(value);
            if (content == value) return;
            _ = TextCoordinates.Utf8.GetByteCount(value);
            Update(value, options);
        });
    }

    /// <summary>Applies options together on the owner. Any language map is copied at assignment.</summary>
    public MarkdownOptions Options
    {
        get => Read(() => options);
        set => Mutate(() =>
        {
            CheckUpdate();
            ArgumentNullException.ThrowIfNull(value);
            if (!ReferenceEquals(value, options)) Update(content, value, snapshotOptions: true);
        });
    }

    public bool Streaming
    {
        get => Read(() => options.Streaming);
        set => Mutate(() =>
        {
            CheckUpdate();
            if (value != options.Streaming) Update(content, options with { Streaming = value });
        });
    }

    /// <summary>Refresh a borrowed theme after changing its styles in place.</summary>
    public void RefreshStyles() => Mutate(() => { CheckUpdate(); Update(content, options, force: true); });

    private void CheckUpdate()
    {
        if (updating) throw new InvalidOperationException("Cannot change Markdown while its blocks are being updated.");
    }

    public override void Dispose()
    {
        if (IsDisposed) return;
        Context.Mutate(() => { CheckUpdate(); base.Dispose(); });
    }

    protected override void DisposeResources()
    {
        blocks = [];
        parsed = [];
        parser = new("");
        content = "";
        options = new();
    }

    private MarkdownOptions SnapshotOptions(MarkdownOptions value)
    {
        CodeRenderable.ValidateSyntaxStyle(Context, value.SyntaxStyle);
        CodeRenderable.ValidateHighlighter(Context, value.Highlighter);
        value.Foreground?.ValidatePacked(nameof(value));
        value.Background?.ValidatePacked(nameof(value));
        var table = value.TableOptions;
        ArgumentNullException.ThrowIfNull(table);
        if (!Enum.IsDefined(table.Style) || !Enum.IsDefined(table.ColumnFitter) || !Enum.IsDefined(table.WrapMode) ||
            !Enum.IsDefined(table.BorderStyle) || (table.WidthMode is { } width && !Enum.IsDefined(width)))
            throw new ArgumentOutOfRangeException(nameof(value), "Invalid Markdown table option.");
        table.BorderColor?.ValidatePacked(nameof(value));
        if (value.CodeBlockRenderers is not { } supplied || ReferenceEquals(supplied, options.CodeBlockRenderers)) return value;
        Dictionary<string, MarkdownNodeRenderer> copied = new(StringComparer.Ordinal);
        foreach (var (key, renderer) in supplied)
        {
            ArgumentNullException.ThrowIfNull(renderer);
            string language = CodeFileTypes.FromInfoString(key) ?? throw new ArgumentException("A code renderer needs a language.", nameof(value));
            copied.Add(language, renderer);
        }
        return value with { CodeBlockRenderers = new ReadOnlyDictionary<string, MarkdownNodeRenderer>(copied) };
    }

    private void Update(string source, MarkdownOptions next, bool snapshotOptions = false, bool force = false)
    {
        updating = true;
        try
        {
            if (snapshotOptions) next = SnapshotOptions(next);
            CheckMutable();
            var nextParser = source == content ? parser : new MarkdownParser(source);
            var entries = source == content ? parsed : nextParser.Parse();
            Context.Session.UpdateCompositeTree(() => Reconcile(source, nextParser, entries, next, Context.Session.Capabilities.Hyperlinks, force));
        }
        finally { updating = false; }
    }

    protected override void OnLifecyclePass()
    {
        if (!updating && hyperlinks != Context.Session.Capabilities.Hyperlinks) Update(content, options);
    }

    private void Reconcile(string source, MarkdownParser nextParser, MarkdownParser.Entry[] entries, MarkdownOptions next,
        bool supportsLinks, bool force)
    {
        var previous = blocks;
        var result = new AcceptedBlock[entries.Length];
        var oldIndices = new int[entries.Length];
        List<Renderable> created = [];
        List<(Renderable Part, LayoutOptions Layout)> margins = [];
        bool previousLinkRefresh = parsed.Any(entry => entry.HasLinks);
        bool needsLinkRefresh = entries.Any(entry => entry.HasLinks);
        bool changedLinkRefresh = false;
        bool sameAppearance = !force && next with
        {
            Streaming = options.Streaming,
            ConcealCode = options.ConcealCode,
            CodeBlockRenderers = options.CodeBlockRenderers,
            Highlighter = options.Highlighter,
            TableOptions = options.TableOptions,
        } == options;
        bool sameCodeOptions = next.Streaming == options.Streaming && next.ConcealCode == options.ConcealCode &&
            ReferenceEquals(next.CodeBlockRenderers, options.CodeBlockRenderers) && ReferenceEquals(next.Highlighter, options.Highlighter);
        bool sameTableOptions = next.TableOptions == options.TableOptions;
        var projection = new Projection(this, nextParser, next, supportsLinks);
        Action<List<Exception>> settle;

        try
        {
            int oldIndex = 0;
            for (int i = 0; i < entries.Length; i++)
            {
                var entry = entries[i];
                while (oldIndex < previous.Length && previous[oldIndex].Entry.Start < entry.Start) oldIndex++;
                int margin = i == 0 || !NeedsMargin(entries[i - 1], entry) ? 0 : 1;
                var existing = oldIndex < previous.Length ? previous[oldIndex] : null;
                bool usesOptionsHook = next.RenderNode is not null || (next.CodeBlockRenderers is not null && entry.HasCode);
                if (sameAppearance && (sameCodeOptions || (!usesOptionsHook && !entry.HasCode)) &&
                    (sameTableOptions || (!usesOptionsHook && !entry.HasTable)) && (hyperlinks == supportsLinks || !entry.HasLinks) &&
                    existing is not null && existing.Entry.Start == entry.Start && entry.SameBlock(existing.Entry))
                {
                    oldIndices[i] = oldIndex++;
                    result[i] = new(entry, existing.Renderable, margin);
                    if (existing.Margin != margin && !existing.Renderable.HasPlacementOnlyOwner)
                        margins.Add((existing.Renderable, existing.Renderable.Layout));
                    continue;
                }

                var (part, custom, reservedDefault) = projection.Create(entry.Block, entry.Node, topLevel: true);
                created.Add(part);
                if (!custom) ApplyMargin(part, margin);
                OwnPart(part, placementOnly: custom, reservedDefault: reservedDefault);
                oldIndices[i] = -1;
                result[i] = new(entry, part, margin);
            }

            CheckMutable();
            for (int i = 0; i < result.Length; i++)
                if (oldIndices[i] is >= 0 and var index && previous[index].Margin != result[i].Margin &&
                    !result[i].Renderable.HasPlacementOnlyOwner)
                    UpdateOwnedPart(result[i].Renderable, () => ApplyMargin(result[i].Renderable, result[i].Margin));

            // Accept style changes and hooks before staging replacement placement.
            Context.Session.SceneProperties.Flush();
            changedLinkRefresh = previousLinkRefresh != needsLinkRefresh;
            if (changedLinkRefresh) SetLinkRefresh(needsLinkRefresh);
            settle = ReplaceCompositeChildren(result.Select(block => block.Renderable).ToArray(), oldIndices);
        }
        catch (Exception primary)
        {
            List<Exception> failures = [primary];
            foreach (var part in created) RenderContext.TryCleanup(part.DisposeFromContext, failures);
            foreach (var (part, layout) in margins)
                if (!part.IsDisposed) RenderContext.TryCleanup(() => UpdateOwnedPart(part, () => part.Layout = layout), failures);
            if (changedLinkRefresh && !IsDisposed) RenderContext.TryCleanup(() => SetLinkRefresh(previousLinkRefresh), failures);
            RenderContext.ThrowCleanup(failures);
            throw;
        }

        (content, parser, parsed, options, hyperlinks, blocks) = (source, nextParser, entries, next, supportsLinks, result);
        List<Exception> cleanup = [];
        settle(cleanup);
        RenderContext.ThrowCleanup(cleanup);

        bool NeedsMargin(MarkdownParser.Entry left, MarkdownParser.Entry right) =>
            left.Node.Kind != MarkdownNodeKind.Paragraph || right.Node.Kind != MarkdownNodeKind.Paragraph ||
            nextParser.HasBlankLine(left.Block, right.Block);
    }

    private void SetLinkRefresh(bool enabled)
    {
        if (enabled) RegisterLifecycle();
        else UnregisterLifecycle();
    }

    private static void ApplyMargin(Renderable part, int margin) =>
        part.Layout = part.Layout with { Margin = part.Layout.Margin with { Top = margin } };
}
