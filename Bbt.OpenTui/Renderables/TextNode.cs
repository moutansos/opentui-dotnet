using Bbt.OpenTui.Rendering;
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
    /// <summary>Whether a detached tree needs its chunks gathered. Attached edits upload synchronously.</summary>
    public bool IsDirty => context.Read(() => { Check(); return FindRoot().owner is null && cached is null; });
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
            string previous = text;
            ApplyEdit(() => text = value, () => text = previous);
        });
    }

    public TextStyle Style
    {
        get => context.Read(() => { Check(); return style; });
        set => context.Mutate(() =>
        {
            CheckMutable();
            if (style == value) return;
            TextStyle previous = style;
            ApplyEdit(() => style = value, () => style = previous);
        });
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
        TextNode? previousParent = child.parent;
        int previousIndex = previousParent?.children.IndexOf(child) ?? -1;
        int inserted = target - (ReferenceEquals(previousParent, this) && previousIndex < target ? 1 : 0);
        if (ReferenceEquals(previousParent, this) && previousIndex == inserted) return inserted;
        if (!ReferenceEquals(previousParent, this)) children.EnsureCapacity(children.Count + 1);
        ApplyEdit(() =>
        {
            previousParent?.children.RemoveAt(previousIndex);
            children.Insert(inserted, child);
            child.parent = this;
        }, () =>
        {
            children.RemoveAt(inserted);
            previousParent?.children.Insert(previousIndex, child);
            child.parent = previousParent;
        }, previousParent);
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
        return RemoveCore(child, invalidateFrame: true);
    });

    public void Clear() => context.Mutate(() =>
    {
        CheckMutable();
        if (children.Count == 0 && text.Length == 0) return;
        TextNode[] previous = children.ToArray();
        string previousText = text;
        ApplyEdit(() =>
        {
            foreach (TextNode child in children) child.parent = null;
            children.Clear();
            text = "";
        }, () =>
        {
            foreach (TextNode child in previous) { child.parent = this; children.Add(child); }
            text = previousText;
        });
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

    private bool RemoveCore(TextNode child, bool invalidateFrame)
    {
        int index = children.IndexOf(child);
        if (index < 0) return false;
        ApplyEdit(() => { children.RemoveAt(index); child.parent = null; },
            () => { children.Insert(index, child); child.parent = this; }, invalidateFrame: invalidateFrame);
        return true;
    }

    private void ApplyEdit(Action apply, Action undo, TextNode? previousParent = null, bool invalidateFrame = true)
    {
        TextNode destination = FindRoot();
        TextNode? source = previousParent?.FindRoot();
        if (ReferenceEquals(source, destination)) source = null;
        destination.owner?.CheckOwnedPartMutation();
        source?.owner?.CheckOwnedPartMutation();
        bool hasNativeFlow = destination.owner is not null || source?.owner is not null;
        bool destinationMappingChanged = false, sourceMappingChanged = false;
        if (hasNativeFlow)
        {
            // Inspect both candidates without touching caches or notifying. Restore the original
            // topology before flushing or entering native; these local list edits cannot allocate.
            StyledChunk[] beforeDestination = destination.owner is not null ? destination.Gather(default) : [];
            StyledChunk[] beforeSource = source?.owner is not null ? source.Gather(default) : [];
            SceneTextUpload? oldDestination = source?.owner is not null ? destination.owner?.PrepareContent(beforeDestination) : null;
            SceneTextUpload? newDestination, newSource;
            apply();
            try
            {
                newDestination = PrepareUpload(destination, beforeDestination, out destinationMappingChanged);
                newSource = PrepareUpload(source, beforeSource, out sourceMappingChanged);
            }
            finally { undo(); }

            var properties = context.Session.SceneProperties;
            var worker = context.ResourceContext.Native.State;
            properties.Flush();
            // Destination first: rejection must never remove the child from the source flow.
            newDestination?.Apply(worker);
            try { newSource?.Apply(worker); }
            catch (Exception primary)
            {
                if (oldDestination is not null)
                {
                    try { oldDestination.Apply(worker); }
                    catch (Exception cleanup)
                    {
                        properties.RestoreInlineOnNextBoundary(oldDestination);
                        destination.owner?.MarkDocumentMappingChanged();
                        throw new AggregateException(primary, cleanup);
                    }
                }
                throw;
            }
        }

        apply();
        InvalidatePath();
        previousParent?.InvalidatePath();
        if (destinationMappingChanged) destination.owner!.MarkDocumentMappingChanged();
        if (sourceMappingChanged) source!.owner!.MarkDocumentMappingChanged();
        if (hasNativeFlow && invalidateFrame) context.Invalidate();
    }

    private TextNode FindRoot() => parent is null ? this : parent.FindRoot();

    private static SceneTextUpload? PrepareUpload(TextNode? root, StyledChunk[] before, out bool changed)
    {
        changed = false;
        if (root?.owner is not { } flow) return null;
        StyledChunk[] after = root.Gather(default, useCache: false);
        changed = !TextRenderable.SameDocumentShape(before, after);
        return flow.PrepareContent(after);
    }

    private void InvalidatePath()
    {
        for (TextNode? node = this; node is not null; node = node.parent) node.cached = null;
    }

    internal StyledChunk[] Gather(TextStyle inherited, bool useCache = true)
    {
        if (useCache && cached is not null && cachedInherited == inherited) return cached;
        TextStyle current = style.Inherit(inherited);
        List<StyledChunk> chunks = [];
        if (text.Length > 0) chunks.Add(new(text, current));
        foreach (TextNode child in children) chunks.AddRange(child.Gather(current, useCache));
        StyledChunk[] result = chunks.ToArray();
        if (useCache && !context.ResourceContext.Native.State.InMeasurementCallback)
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
            bool wasInNativeFlow = FindRoot().owner is not null;
            parent?.RemoveCore(this, invalidateFrame: false);
            DisposeOwned();
            if (wasInNativeFlow) context.Invalidate();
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
