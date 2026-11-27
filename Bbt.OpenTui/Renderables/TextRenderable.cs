using System.Text;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Renderables;

/// <summary>Plain, styled and nested inline text measured and painted as one native text flow.</summary>
public sealed class TextRenderable : TextFlowRenderable
{
    private readonly TextNode root;
    private sealed record Options(Color Foreground, Color Background, TextAttributes Attributes = 0,
        WrapMode Wrap = WrapMode.Word, bool Truncate = false, Rune? TabIndicator = null, Color? TabColor = null,
        TextAlign Align = TextAlign.Left, double ScrollX = 0, double ScrollY = 0);
    private Options options = new(Color.White, Color.Transparent);

    public TextRenderable(RenderContext context, string? id = null) : base(context, id, OT_SCENE_TEXT)
    {
        root = new(context, "", default, this);
    }

    /// <summary>One authoritative inline tree; these nodes are not layout children.</summary>
    public TextNode TextNode => Read(() => root);
    private protected override TextBufferView? BoundView => null;
    private protected override (double X, double Y) ReadScroll() => (options.ScrollX, options.ScrollY);
    private protected override void ApplyScroll(double x, double y, int viewportWidth, int viewportHeight) =>
        SetOptions(options with { ScrollX = x, ScrollY = y });

    /// <summary>Concatenated plain content. Assignment replaces inline content (detaching old nodes).</summary>
    public string Content
    {
        get => StyledContent.ToString();
        set => Mutate(() =>
        {
            ArgumentNullException.ThrowIfNull(value);
            // Validate before replacing the existing tree.
            _ = TextCoordinates.Utf8.GetByteCount(value);
            if (root.Children.Count == 0 && root.Text == value) return;
            root.Replace(value, [], SetNativeContent);
            Context.Invalidate();
        });
    }

    /// <summary>Resolved immutable snapshot. Assignment replaces inline content with typed chunks.</summary>
    public StyledText StyledContent
    {
        get => Read(() => new StyledText(root.Gather(new(options.Foreground, options.Background, options.Attributes))));
        set => Mutate(() =>
        {
            ArgumentNullException.ThrowIfNull(value);
            root.Replace("", value.Chunks, SetNativeContent);
            Context.Invalidate();
        });
    }

    public int Add(TextNode child, int? index = null) => Mutate(() => root.Add(child, index));
    public TextNode Add(string text, TextStyle style = default) => Mutate(() => root.Add(text, style));
    public int InsertBefore(TextNode child, TextNode? anchor = null) => Mutate(() => root.InsertBefore(child, anchor));
    public bool Remove(TextNode child) => Mutate(() => root.Remove(child));
    public void Clear() => Content = "";

    public Color Foreground { get => Read(() => options.Foreground); set => Mutate(() => SetOptions(options with { Foreground = value })); }
    public Color Background { get => Read(() => options.Background); set => Mutate(() => SetOptions(options with { Background = value })); }
    public TextAttributes Attributes { get => Read(() => options.Attributes); set => Mutate(() => SetOptions(options with { Attributes = value })); }
    public override WrapMode WrapMode { get => Read(() => options.Wrap); set => Mutate(() => SetOptions(options with
        { Wrap = value, ScrollX = value == WrapMode.None ? options.ScrollX : 0 })); }
    public override TextAlign TextAlign { get => Read(() => options.Align); set => Mutate(() => SetOptions(options with { Align = value })); }
    public override bool Truncate { get => Read(() => options.Truncate); set => Mutate(() => SetOptions(options with
        { Truncate = value, ScrollX = value ? 0 : options.ScrollX })); }
    public Rune? TabIndicator { get => Read(() => options.TabIndicator); set => Mutate(() => SetOptions(options with { TabIndicator = value is { Value: 0 } ? null : value })); }
    public Color TabIndicatorColor { get => Read(() => options.TabColor ?? Color.White); set => SetTabIndicatorColor(value); }
    public void SetTabIndicatorColor(Color? color) => Mutate(() => SetOptions(options with { TabColor = color }));

    private unsafe void SetOptions(Options value)
    {
        if (value == options) return;
        ot_scene_text_options native = ot_scene_text_options.Init();
        native.wrap_mode = value.Wrap switch
        {
            WrapMode.None => OT_SCENE_WRAP_NONE, WrapMode.Character => OT_SCENE_WRAP_CHAR, WrapMode.Word => OT_SCENE_WRAP_WORD,
            _ => throw new ArgumentOutOfRangeException(nameof(WrapMode))
        };
        native.attributes = (uint)value.Attributes;
        native.truncate = value.Truncate ? 1u : 0u;
        if (!Enum.IsDefined(value.Align)) throw new ArgumentOutOfRangeException(nameof(TextAlign));
        native.text_align = (uint)value.Align;
        native.scroll_x = value.ScrollX;
        native.scroll_y = value.ScrollY;
        native.tab_indicator = (uint)(value.TabIndicator?.Value ?? 0);
        if (value.TabColor is { } tab) { native.tab_color_set = 1; OptimizedBuffer.Pack(native.tab_color, tab); }
        OptimizedBuffer.Pack(native.foreground, value.Foreground);
        OptimizedBuffer.Pack(native.background, value.Background);
        NativeOwnerState owner = Context.ResourceContext.Native.State;
        ot_handle node = NodeHandle(owner);
        Context.Session.SceneProperties.Flush();
        owner.Check(Native.ot_scene_set_text_options(owner.Pointer, &node, &native), "ot_scene_set_text_options", node);
        if (value.Wrap != options.Wrap || value.Truncate != options.Truncate || value.Align != options.Align)
            Context.MarkSelectionGeometryChanged();
        options = value;
        Context.Invalidate();
    }

    private void SetNativeContent(StyledChunk[] chunks)
    {
        bool mappingChanged = !SameDocumentShape(root.Gather(default), chunks);
        SceneTextUpload upload = PrepareContent(chunks);
        Context.Session.SceneProperties.Flush();
        upload.Apply(Context.ResourceContext.Native.State);
        if (mappingChanged) MarkDocumentMappingChanged();
    }

    // Inline styling alone preserves the display-offset mapping. Chunk boundaries also
    // matter: a styled upload can segment a grapheme that a plain upload treats as one.
    internal static bool SameDocumentShape(StyledChunk[] first, StyledChunk[] second)
    {
        if (first.Length != second.Length) return false;
        if (first.Length > 1 && first.All(chunk => chunk.Style == default) != second.All(chunk => chunk.Style == default)) return false;
        for (int i = 0; i < first.Length; i++)
            if (first[i].Text != second[i].Text) return false;
        return true;
    }

    internal unsafe SceneTextUpload PrepareContent(StyledChunk[] chunks)
    {
        ot_handle node = NodeHandle(Context.ResourceContext.Native.State);
        if (chunks.All(chunk => chunk.Style == default))
            return new(node, TextCoordinates.Utf8.GetBytes(string.Concat(chunks.Select(chunk => chunk.Text))));

        var (bytes, records, urls) = TextAbi.EncodeStyled(chunks, allowLinks: true);
        return new(node, bytes, records, urls);
    }

    internal void CopySelectionDocument(TextBuffer document)
    {
        StyledChunk[] chunks = root.Gather(default);
        if (chunks.All(chunk => chunk.Style == default)) document.Text = string.Concat(chunks.Select(chunk => chunk.Text));
        else document.SetStyledText(new(chunks));
    }

    protected override void DisposeResources() => root.DisposeOwned();
}
