using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Renderables;

/// <summary>Plain, styled and nested inline text measured and painted as one native text flow.</summary>
public sealed class TextRenderable : TextBufferRenderable
{
    private readonly TextNode root;
    private bool textDirty = true;

    public TextRenderable(RenderContext context, string? id = null) : base(context, id)
    {
        root = new(context, "", default, this);
        RegisterLifecycle();
    }

    /// <summary>One authoritative inline tree; these nodes are not layout children.</summary>
    public TextNode TextNode { get { Check(); return root; } }

    /// <summary>Concatenated plain content. Assignment replaces inline content (detaching old nodes).</summary>
    public string Content
    {
        get { Check(); return StyledContent.ToString(); }
        set
        {
            CheckMutable();
            ArgumentNullException.ThrowIfNull(value);
            // Validate before replacing the existing tree.
            _ = TextCoordinates.Utf8.GetByteCount(value);
            if (root.Children.Count == 0 && root.Text == value) return;
            root.Clear();
            root.Text = value;
        }
    }

    /// <summary>Resolved immutable snapshot. Assignment replaces inline content with typed chunks.</summary>
    public StyledText StyledContent
    {
        get { Check(); return new(root.Gather(new(Foreground, Background, Attributes))); }
        set
        {
            CheckMutable();
            ArgumentNullException.ThrowIfNull(value);
            root.Clear();
            foreach (StyledChunk chunk in value.Chunks) root.Add(chunk.Text, chunk.Style);
        }
    }

    public int Add(TextNode child, int? index = null) { CheckMutable(); return root.Add(child, index); }
    public TextNode Add(string text, TextStyle style = default) { CheckMutable(); return root.Add(text, style); }
    public int InsertBefore(TextNode child, TextNode? anchor = null) { CheckMutable(); return root.InsertBefore(child, anchor); }
    public bool Remove(TextNode child) { CheckMutable(); return root.Remove(child); }
    public void Clear() { CheckMutable(); root.Clear(); }

    internal void InvalidateInlineText()
    {
        textDirty = true;
        InvalidateText();
    }

    protected override void OnStyleChanged() => root?.Invalidate();
    protected override void OnTextMetricsChanged() => InvalidateInlineText();
    protected override void OnLifecyclePass() => EnsureText();

    protected override void EnsureText()
    {
        if (!textDirty) return;
        TextBuffer.SetStyledText(StyledContent);
        textDirty = false;
    }

    protected override void DisposeResources()
    {
        root?.DisposeOwned();
        base.DisposeResources();
    }
}
