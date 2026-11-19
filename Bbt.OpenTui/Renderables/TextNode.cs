using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Renderables;

/// <summary>Context-bound inline content, not a Yoga/layout/input node. Attached children are owned;
/// Remove/Clear only detach. Dispose detached nodes explicitly. Text precedes child content.</summary>
public sealed class TextNode : IDisposable
{
    private readonly RenderContext context;
    private readonly List<TextNode> children = [];
    private TextNode? parent;
    private readonly TextRenderable? owner;
    private string text = "";
    private TextStyle style;
    private StyledChunk[]? cached;
    private TextStyle cachedInherited;
    private volatile bool disposed;

    public TextNode(RenderContext context, string text = "", TextStyle style = default)
        : this(context, text, style, null) { }

    internal TextNode(RenderContext context, string text, TextStyle style, TextRenderable? owner)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Mutate(() => { });
        ArgumentNullException.ThrowIfNull(text);
        _ = TextCoordinates.Utf8.GetByteCount(text);
        this.context = context;
        this.text = text;
        this.style = style;
        this.owner = owner;
    }

    public bool IsDisposed => disposed || context.IsDisposed;
    public bool IsDirty => context.Read(() => { Check(); return cached is null; });
    public TextNode? Parent => context.Read(() => { Check(); return parent; });
    public IReadOnlyList<TextNode> Children => context.Read(() => { Check(); return Array.AsReadOnly(children.ToArray()); });

    public string Text
    {
        get => context.Read(() => { Check(); return text; });
        set => context.Mutate(() =>
        {
            CheckMutable();
            ArgumentNullException.ThrowIfNull(value);
            if (text == value) return;
            _ = TextCoordinates.Utf8.GetByteCount(value);
            text = value;
            Invalidate();
        });
    }

    public TextStyle Style
    {
        get => context.Read(() => { Check(); return style; });
        set => context.Mutate(() => { CheckMutable(); if (style == value) return; style = value; Invalidate(); });
    }

    public int Add(TextNode child, int? index = null) => context.Mutate(() =>
    {
        CheckMutable();
        ArgumentNullException.ThrowIfNull(child);
        if (child.context != context) throw new InvalidOperationException("Inline nodes require the same render context.");
        child.Check();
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
    });

    public TextNode Add(string text, TextStyle style = default) => context.Mutate(() =>
    {
        CheckMutable();
        TextNode child = new(context, text, style);
        Add(child);
        return child;
    });

    public int InsertBefore(TextNode child, TextNode? anchor = null) => context.Mutate(() =>
    {
        CheckMutable();
        if (anchor is null) return Add(child);
        int index = children.IndexOf(anchor);
        if (index < 0) throw new ArgumentException("Anchor must be a direct inline child.", nameof(anchor));
        return Add(child, index);
    });

    public bool Remove(TextNode child) => context.Mutate(() =>
    {
        CheckMutable();
        ArgumentNullException.ThrowIfNull(child);
        if (!children.Remove(child)) return false;
        child.parent = null;
        Invalidate();
        return true;
    });

    public void Clear() => context.Mutate(() =>
    {
        CheckMutable();
        if (children.Count == 0 && text.Length == 0) return;
        foreach (TextNode child in children) child.parent = null;
        children.Clear();
        text = "";
        Invalidate();
    });

    internal void Replace(string content, IReadOnlyList<StyledChunk> chunks, Action<StyledChunk[]> publish)
    {
        TextNode[] replacements = chunks.Select(chunk => new TextNode(context, chunk.Text, chunk.Style)).ToArray();
        children.EnsureCapacity(replacements.Length);
        TextStyle inherited = style;
        StyledChunk[] snapshot = content.Length != 0 ? [new(content, inherited)] : replacements
            .SelectMany(child => child.Gather(inherited)).ToArray();
        publish(snapshot);
        foreach (TextNode child in children) child.parent = null;
        children.Clear();
        foreach (TextNode child in replacements) { child.parent = this; children.Add(child); }
        text = content;
        cached = null;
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
        StyledChunk[] result = chunks.ToArray();
        if (!context.ResourceContext.Native.State.InMeasurementCallback)
        {
            cachedInherited = inherited;
            cached = result;
        }
        return result;
    }

    private void Check()
    {
        context.VerifyAccess();
        ObjectDisposedException.ThrowIf(disposed || context.IsDisposed, this);
    }

    private void CheckMutable() { Check(); context.CheckMutable(); }

    public void Dispose()
    {
        if (IsDisposed) return;
        context.Mutate(() =>
        {
            if (disposed) return;
            CheckMutable();
            if (owner is not null) throw new InvalidOperationException("The text renderable owns its inline root.");
            parent?.Remove(this);
            DisposeOwned();
        });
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
