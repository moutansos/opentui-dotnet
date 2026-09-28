using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Renderables;

/// <summary>Absolute terminal-cell coordinates, distinct from Yoga points and text indices.</summary>
public readonly record struct CellRect(int X, int Y, int Width, int Height);

/// <summary>A persistent layout node. Dispose recursively; Remove only detaches. Use on one application thread.</summary>
public class Renderable : BaseRenderable
{
    private readonly List<Renderable> children = [];
    private readonly IReadOnlyList<Renderable> childrenView;
    private Renderable? parent;
    private bool disposed;
    private bool visible = true;
    private int zIndex;
    private float opacity = 1;
    private LayoutOptions layout = new();
    private Action<Renderable, OptimizedBuffer>? beforeRender, afterRender;
    private CellRect bounds;

    protected LayoutNode LayoutNode { get; }
    public RenderContext Context { get; }

    public Renderable(RenderContext context, string? id = null) : base(id)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.CheckMutable();

        Context = context;
        childrenView = children.AsReadOnly();
        LayoutNode = context.LayoutTree.CreateNode();

        try
        {
            LayoutNode.Apply(layout);
            context.Register(this);
        }
        catch
        {
            LayoutNode.Dispose();
            throw;
        }
    }

    public override Renderable? Parent { get { Context.VerifyAccess(); return parent; } }
    public override IReadOnlyList<Renderable> Children { get { Context.VerifyAccess(); return childrenView; } }
    public override bool IsDisposed => disposed;
    /// <summary>Whether the owning context has changes pending since its last successful paint.</summary>
    public override bool IsDirty => Context.IsDirty;
    public CellRect Bounds { get { Context.VerifyAccess(); return bounds; } private set => bounds = value; }

    internal bool IsLiveEligible => !disposed && visible && (this == Context.Root || parent?.IsLiveEligible == true);

    /// <summary>Requests continuous frames while attached and effectively visible. The lease resumes on reattachment/showing.</summary>
    public IDisposable RequestLive()
    {
        CheckMutable();
        return Context.RegisterLive(this, null);
    }

    /// <summary>Runs before layout on each hosted frame while attached and effectively visible; also requests live frames.
    /// Dispose the registration on the UI thread to remove it. Node disposal releases it automatically.</summary>
    public IDisposable AddFrameCallback(Action<TimeSpan> callback)
    {
        CheckMutable();
        ArgumentNullException.ThrowIfNull(callback);
        return Context.RegisterLive(this, callback);
    }

    public LayoutOptions Layout
    {
        get { Check(); return layout; }
        set
        {
            CheckMutable();
            ArgumentNullException.ThrowIfNull(value);
            LayoutNode.Apply(value);
            layout = value;
            RequestRender();
        }
    }

    public bool Visible
    {
        get { Check(); return visible; }
        set
        {
            CheckMutable();
            if (visible == value) return;
            LayoutNode.SetVisible(value);
            Set(ref visible, value);
        }
    }

    public int ZIndex { get { Check(); return zIndex; } set => Set(ref zIndex, value); }

    public float Opacity
    {
        get { Check(); return opacity; }
        set
        {
            CheckMutable();
            if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
            Set(ref opacity, Math.Clamp(value, 0, 1));
        }
    }

    /// <summary>Frame-scoped hook before this node's drawing. Do not retain the buffer or mutate the tree.</summary>
    public event Action<Renderable, OptimizedBuffer> BeforeRender
    {
        add
        {
            CheckMutable();
            beforeRender += value;
            RequestRender();
        }
        remove
        {
            CheckMutable();
            beforeRender -= value;
            RequestRender();
        }
    }

    /// <summary>Frame-scoped hook after this node's drawing, before its children.</summary>
    public event Action<Renderable, OptimizedBuffer> AfterRender
    {
        add
        {
            CheckMutable();
            afterRender += value;
            RequestRender();
        }
        remove
        {
            CheckMutable();
            afterRender -= value;
            RequestRender();
        }
    }

    protected void Check()
    {
        Context.VerifyAccess();
        ObjectDisposedException.ThrowIf(disposed, this);
    }

    protected void CheckMutable()
    {
        Check();
        Context.CheckMutable();
    }

    protected void Set<T>(ref T field, T value)
    {
        CheckMutable();
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        RequestRender();
    }

    public override void RequestRender()
    {
        Check();
        Context.RequestRender();
    }

    protected virtual bool CanHaveChildren => true;

    public override int Add(Renderable child, int? index = null)
    {
        CheckMutable();
        ArgumentNullException.ThrowIfNull(child);
        child.Check();
        if (!CanHaveChildren) throw new InvalidOperationException("This renderable is a leaf.");
        if (child.Context != Context) throw new InvalidOperationException("Reparenting requires the same render context.");
        if (child == Context.Root) throw new InvalidOperationException("The context root cannot be reparented.");
        for (Renderable? ancestor = this; ancestor is not null; ancestor = ancestor.parent)
            if (ancestor == child) throw new InvalidOperationException("A renderable tree cannot contain cycles.");

        int target = index ?? children.Count;
        if (target < 0 || target > children.Count) throw new ArgumentOutOfRangeException(nameof(index));

        Renderable? anchor = target < children.Count ? children[target] : null;
        if (child == anchor) return target;

        child.parent?.Remove(child);
        int inserted = anchor is null ? children.Count : ChildIndex(anchor);
        LayoutNode.InsertChild(child.LayoutNode, inserted);
        children.Insert(inserted, child);
        child.parent = this;
        RequestRender();

        return inserted;
    }

    public override int InsertBefore(Renderable child, Renderable? anchor = null)
    {
        CheckMutable();
        if (anchor is null) return Add(child);

        int index = ChildIndex(anchor);
        if (index < 0) throw new ArgumentException("Anchor must be a direct child.", nameof(anchor));

        return Add(child, index);
    }

    public override bool Remove(Renderable child)
    {
        CheckMutable();
        ArgumentNullException.ThrowIfNull(child);

        int index = ChildIndex(child);
        if (index < 0) return false;

        LayoutNode.RemoveChild(child.LayoutNode);
        children.RemoveAt(index);
        child.parent = null;
        child.ClearBounds();
        RequestRender();

        return true;
    }

    private int ChildIndex(Renderable child) => children.FindIndex(candidate => ReferenceEquals(candidate, child));

    public override Renderable? GetRenderable(string id)
    {
        Check();
        ArgumentNullException.ThrowIfNull(id);

        return children.Find(child => child.Id == id);
    }

    public override Renderable? FindDescendantById(string id)
    {
        Check();
        ArgumentNullException.ThrowIfNull(id);

        foreach (Renderable child in children)
        {
            if (child.Id == id) return child;
            if (child.FindDescendantById(id) is { } found) return found;
        }

        return null;
    }

    private void ClearBounds()
    {
        Bounds = default;
        foreach (Renderable child in children) child.ClearBounds();
    }

    internal void UpdateBounds(int x, int y)
    {
        if (!visible)
        {
            ClearBounds();
            return;
        }

        LayoutRect rect = LayoutNode.Layout;
        Bounds = new(
            checked(x + (int)MathF.Round(rect.Left)),
            checked(y + (int)MathF.Round(rect.Top)),
            Math.Max(0, (int)MathF.Round(rect.Width)),
            Math.Max(0, (int)MathF.Round(rect.Height)));

        foreach (Renderable child in children) child.UpdateBounds(Bounds.X, Bounds.Y);
    }

    internal void SizeRoot(int width, int height)
    {
        LayoutNode.SetWidth(width);
        LayoutNode.SetHeight(height);
    }

    internal void AttachRoot() => Context.LayoutTree.Root.InsertChild(LayoutNode, 0);

    internal void Paint(OptimizedBuffer buffer)
    {
        if (!visible || opacity == 0) return;

        bool clip = Layout.Overflow != Overflow.Visible;
        if (clip && (Bounds.Width == 0 || Bounds.Height == 0)) return;

        buffer.PushOpacity(opacity);

        try
        {
            if (clip) buffer.PushClip(Bounds.X, Bounds.Y, Bounds.Width, Bounds.Height);

            try
            {
                beforeRender?.Invoke(this, buffer);
                if (Bounds.Width > 0 && Bounds.Height > 0) RenderSelf(buffer);
                afterRender?.Invoke(this, buffer);
                // Stable paint ordering never changes Yoga's layout order.
                foreach (Renderable child in children.OrderBy(child => child.ZIndex)) child.Paint(buffer);
            }
            finally
            {
                if (clip) buffer.PopClip();
            }
        }
        finally
        {
            buffer.PopOpacity();
        }
    }

    protected virtual void RenderSelf(OptimizedBuffer buffer) { }

    protected virtual void DisposeResources() { }

    public override void Dispose()
    {
        if (disposed) return;

        CheckMutable();
        parent?.Remove(this);
        foreach (Renderable child in children.ToArray()) child.Dispose();
        DisposeResources();
        LayoutNode.Dispose();
        Bounds = default;
        beforeRender = afterRender = null;
        disposed = true;
        Context.Unregister(this);
    }
}
