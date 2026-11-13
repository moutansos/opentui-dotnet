using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Renderables;

/// <summary>Context-bound inline content, not a Yoga/layout/input node. Attached children are owned;
/// Remove/Clear only detach. Dispose detached nodes explicitly. Text precedes child content.</summary>
public sealed class TextNode : IDisposable
{
    private readonly RenderContext context;
    private readonly List<TextNode> children = [];
    private readonly IReadOnlyList<TextNode> childrenView;
    private TextNode? parent;
    private readonly TextRenderable? owner;
    private string text = "";
    private TextStyle style;
    private StyledChunk[]? cached;
    private TextStyle cachedInherited;
    private bool disposed;

    public TextNode(RenderContext context, string text = "", TextStyle style = default)
        : this(context, text, style, null) { }

    internal TextNode(RenderContext context, string text, TextStyle style, TextRenderable? owner)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.CheckMutable();
        ArgumentNullException.ThrowIfNull(text);
        _ = TextCoordinates.Utf8.GetByteCount(text);
        this.context = context;
        this.text = text;
        this.style = style;
        this.owner = owner;
        childrenView = children.AsReadOnly();
    }

    public bool IsDisposed => disposed;
    public bool IsDirty { get { Check(); return cached is null; } }
    public TextNode? Parent { get { Check(); return parent; } }
    public IReadOnlyList<TextNode> Children { get { Check(); return childrenView; } }

    public string Text
    {
        get { Check(); return text; }
        set
        {
            CheckMutable();
            ArgumentNullException.ThrowIfNull(value);
            if (text == value) return;
            _ = TextCoordinates.Utf8.GetByteCount(value);
            text = value;
            Invalidate();
        }
    }

    public TextStyle Style
    {
        get { Check(); return style; }
        set { CheckMutable(); if (style == value) return; style = value; Invalidate(); }
    }

    public int Add(TextNode child, int? index = null)
    {
        CheckMutable();
        ArgumentNullException.ThrowIfNull(child);
        child.Check();
        if (child.context != context) throw new InvalidOperationException("Inline nodes require the same render context.");
        if (child.owner is not null) throw new InvalidOperationException("A text flow root cannot be reparented.");
        for (TextNode? ancestor = this; ancestor is not null; ancestor = ancestor.parent)
            if (ancestor == child) throw new InvalidOperationException("Inline content cannot contain cycles.");
        int target = index ?? children.Count;
        if (target < 0 || target > children.Count) throw new ArgumentOutOfRangeException(nameof(index));
        TextNode? anchor = target < children.Count ? children[target] : null;
        if (anchor == child) return target;
        child.parent?.Remove(child);
        int inserted = anchor is null ? children.Count : children.IndexOf(anchor);
        children.Insert(inserted, child);
        child.parent = this;
        Invalidate();
        return inserted;
    }

    public TextNode Add(string text, TextStyle style = default)
    {
        CheckMutable();
        TextNode child = new(context, text, style);
        Add(child);
        return child;
    }

    public int InsertBefore(TextNode child, TextNode? anchor = null)
    {
        CheckMutable();
        if (anchor is null) return Add(child);
        int index = children.IndexOf(anchor);
        if (index < 0) throw new ArgumentException("Anchor must be a direct inline child.", nameof(anchor));
        return Add(child, index);
    }

    public bool Remove(TextNode child)
    {
        CheckMutable();
        ArgumentNullException.ThrowIfNull(child);
        if (!children.Remove(child)) return false;
        child.parent = null;
        Invalidate();
        return true;
    }

    public void Clear()
    {
        CheckMutable();
        if (children.Count == 0 && text.Length == 0) return;
        foreach (TextNode child in children) child.parent = null;
        children.Clear();
        text = "";
        Invalidate();
    }

    internal void Invalidate()
    {
        cached = null;
        if (parent is not null) parent.Invalidate();
        else owner?.InvalidateInlineText();
    }

    internal StyledChunk[] Gather(TextStyle inherited)
    {
        if (cached is not null && cachedInherited == inherited) return cached;
        TextStyle current = style.Inherit(inherited);
        List<StyledChunk> chunks = [];
        if (text.Length > 0) chunks.Add(new(text, current));
        foreach (TextNode child in children) chunks.AddRange(child.Gather(current));
        cachedInherited = inherited;
        return cached = chunks.ToArray();
    }

    private void Check()
    {
        context.VerifyAccess();
        ObjectDisposedException.ThrowIf(disposed || context.IsDisposed, this);
    }

    private void CheckMutable() { Check(); context.CheckMutable(); }

    public void Dispose()
    {
        if (disposed) return;
        CheckMutable();
        if (owner is not null) throw new InvalidOperationException("The text renderable owns its inline root.");
        parent?.Remove(this);
        DisposeOwned();
    }

    internal void DisposeOwned()
    {
        foreach (TextNode child in children) child.DisposeOwned();
        children.Clear();
        parent = null;
        cached = null;
        disposed = true;
    }
}
