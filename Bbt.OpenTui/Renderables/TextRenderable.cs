using System.Text;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Renderables;

/// <summary>Plain, styled and nested inline text measured and painted as one native text flow.</summary>
public sealed class TextRenderable : Renderable
{
    private readonly TextNode root;
    private sealed record Options(Color Foreground, Color Background, TextAttributes Attributes = 0,
        WrapMode Wrap = WrapMode.Word, bool Truncate = false, Rune? TabIndicator = null, Color? TabColor = null);
    private Options options = new(Color.White, Color.Transparent);

    public TextRenderable(RenderContext context, string? id = null) : base(context, id, OT_SCENE_TEXT)
    {
        root = new(context, "", default, this);
    }

    /// <summary>One authoritative inline tree; these nodes are not layout children.</summary>
    public TextNode TextNode => Read(() => root);
    protected override bool CanHaveChildren => false;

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
            RequestRender();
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
            RequestRender();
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
    public WrapMode WrapMode { get => Read(() => options.Wrap); set => Mutate(() => SetOptions(options with { Wrap = value })); }
    public bool Truncate { get => Read(() => options.Truncate); set => Mutate(() => SetOptions(options with { Truncate = value })); }
    public Rune? TabIndicator { get => Read(() => options.TabIndicator); set => Mutate(() => SetOptions(options with { TabIndicator = value })); }
    public Color TabIndicatorColor { get => Read(() => options.TabColor ?? Color.White); set => Mutate(() => SetOptions(options with { TabColor = value })); }

    internal void InvalidateInlineText()
    {
        SetNativeContent(root.Gather(default));
        RequestRender();
    }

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
        native.tab_indicator = (uint)(value.TabIndicator?.Value ?? 0);
        if (value.TabColor is { } tab) { native.tab_color_set = 1; OptimizedBuffer.Pack(native.tab_color, tab); }
        OptimizedBuffer.Pack(native.foreground, value.Foreground);
        OptimizedBuffer.Pack(native.background, value.Background);
        NativeOwnerState owner = Context.ResourceContext.Native.State;
        ot_handle node = NodeHandle(owner);
        Context.Session.SceneProperties.Flush();
        owner.Check(Native.ot_scene_set_text_options(owner.Pointer, &node, &native), "ot_scene_set_text_options", node);
        options = value;
        RequestRender();
    }

    private unsafe void SetNativeContent(StyledChunk[] chunks)
    {
        NativeOwnerState owner = Context.ResourceContext.Native.State;
        ot_handle node = NodeHandle(owner);
        Context.Session.SceneProperties.Flush();
        if (chunks.All(chunk => chunk.Style == default))
        {
            byte[] plain = TextCoordinates.Utf8.GetBytes(string.Concat(chunks.Select(chunk => chunk.Text)));
            fixed (byte* p = plain)
                owner.Check(Native.ot_scene_set_text(owner.Pointer, &node, p, (uint)plain.Length), "ot_scene_set_text", node);
            return;
        }

        using MemoryStream bytes = new(), urls = new();
        List<ot_styled_text_chunk> records = new(chunks.Length);
        foreach (StyledChunk chunk in chunks)
        {
            if (chunk.Text.Length == 0) continue;
            byte[] part = TextCoordinates.Utf8.GetBytes(chunk.Text);
            bytes.Write(part);
            var record = ot_styled_text_chunk.Init();
            record.byte_count = (uint)part.Length;
            record.attributes = (uint)chunk.Style.Attributes;
            if (chunk.Style.Foreground is { } fg) { record.flags |= OT_SCENE_TEXT_FOREGROUND; OptimizedBuffer.Pack(record.foreground, fg); }
            if (chunk.Style.Background is { } bg) { record.flags |= OT_SCENE_TEXT_BACKGROUND; OptimizedBuffer.Pack(record.background, bg); }
            if (chunk.Style.Link is { Length: > 0 } link && Encoding.UTF8.GetByteCount(link) <= 512)
            {
                byte[] url = TextCoordinates.Utf8.GetBytes(link);
                record.flags |= OT_SCENE_TEXT_LINK;
                record.link_offset = checked((uint)urls.Length);
                record.link_byte_count = (uint)url.Length;
                urls.Write(url);
            }
            records.Add(record);
        }
        fixed (byte* p = bytes.GetBuffer(), links = urls.GetBuffer())
        fixed (ot_styled_text_chunk* list = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(records))
            owner.Check(Native.ot_scene_set_styled_text(owner.Pointer, &node, p, checked((uint)bytes.Length), list,
                (uint)records.Count, links, checked((uint)urls.Length)), "ot_scene_set_styled_text", node);
    }

    protected override void DisposeResources() => root.DisposeOwned();
}
