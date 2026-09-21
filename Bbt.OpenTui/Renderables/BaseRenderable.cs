namespace Bbt.OpenTui.Renderables;

/// <summary>Identity, ordered tree operations, and deterministic subtree ownership.</summary>
public abstract class BaseRenderable : IDisposable
{
    private static long nextNumber;

    protected BaseRenderable(string? id = null)
    {
        Num = Interlocked.Increment(ref nextNumber);
        Id = id ?? $"renderable-{Num}";
        ArgumentException.ThrowIfNullOrEmpty(Id);
    }

    public long Num { get; }
    public string Id { get; }
    public abstract BaseRenderable? Parent { get; }
    public abstract IReadOnlyList<Renderable> Children { get; }
    public abstract bool IsDisposed { get; }
    public abstract bool IsDirty { get; }
    public abstract int Add(Renderable child, int? index = null);
    public abstract int InsertBefore(Renderable child, Renderable? anchor = null);
    public abstract bool Remove(Renderable child);
    /// <summary>Looks up a direct child in layout order, excluding this node.</summary>
    public abstract Renderable? GetRenderable(string id);
    /// <summary>Depth-first lookup in layout order, excluding this node.</summary>
    public abstract Renderable? FindDescendantById(string id);
    public abstract void RequestRender();
    public abstract void Dispose();
}
