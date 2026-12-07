using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Renderables;

/// <summary>A custom node with an owned readable offscreen surface. Draw into it during native
/// preparation, in local cells. Native composes that surface as this node's body, not its subtree.
/// BeforeRender and AfterRender still receive write-only frame recordings.</summary>
public class BufferedRenderable : Renderable
{
    private readonly bool respectAlpha;
    private readonly int maxSurfaceDimension;
    private OptimizedBuffer? surface;
    private bool bound;
    private bool needsDrawing;

    public BufferedRenderable(RenderContext context, string? id = null, bool respectAlpha = true)
        : this(context, id, respectAlpha, int.MaxValue) { }

    internal BufferedRenderable(RenderContext context, string? id, bool respectAlpha, int maxSurfaceDimension,
        LayoutOptions? layout = null, bool focusable = false, Action<Renderable, NativeRegistration>? initialize = null,
        Action<Renderable>? abortInitialization = null)
        : base(context, id, OT_SCENE_CUSTOM, OT_SCENE_HOOK_UPDATE | OT_SCENE_HOOK_RESIZE, initialize, abortInitialization,
            layout, initiallyFocusable: focusable)
    {
        this.respectAlpha = respectAlpha;
        this.maxSurfaceDimension = maxSurfaceDimension;
    }

    /// <summary>The node-owned surface, or null until it first has a positive layout size.
    /// Borrow it for synchronous drawing/capture on the owner; do not resize or dispose it yourself.</summary>
    public OptimizedBuffer? Surface => Read(() => surface);

    /// <summary>Paint local cells and optionally read them back. Runs on the owner in preparation,
    /// and may run again if a later native round changes the size. Pixels persist across same-size frames.</summary>
    protected virtual void DrawSurface(OptimizedBuffer buffer) { }

    private protected virtual void DrawSurface(OptimizedBuffer buffer, Func<bool> interrupted) => DrawSurface(buffer);

    internal void PrepareSurface(CellRect bounds, bool sizeChangedOnly, Func<bool> interrupted)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            if (bound) Bind(null); // Do not compose old cells at a zero-area node.
            return;
        }
        int width = Math.Min(bounds.Width, maxSurfaceDimension), height = Math.Min(bounds.Height, maxSurfaceDimension);
        if (surface is null || !surface.IsLive)
            CreateSurface(width, height);
        else if (surface.Width != width || surface.Height != height)
        {
            surface.Resize(width, height);
            needsDrawing = true;
        }
        if (!bound) { Bind(surface); needsDrawing = true; }
        if (!sizeChangedOnly || needsDrawing)
        {
            needsDrawing = true;
            DrawSurface(surface!, interrupted);
            needsDrawing = false;
        }
    }

    private protected void CreateSurface(int width, int height)
    {
        var created = new OptimizedBuffer(Context.ResourceContext, width, height, respectAlpha, Context.Session.WidthMethod, isNodeSurface: true);
        try { Bind(created); }
        catch (Exception primary)
        {
            try { created.Dispose(); }
            catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
        surface = created;
        needsDrawing = true;
    }

    private unsafe void Bind(OptimizedBuffer? buffer)
    {
        var owner = Context.ResourceContext.Native.State;
        ot_handle node = NodeHandle(owner), source = buffer?.BorrowHandle(owner) ?? default;
        owner.Check(Native.ot_scene_set_surface(owner.Pointer, &node, buffer is null ? null : &source), "ot_scene_set_surface", node);
        bound = buffer is not null;
        GC.KeepAlive(buffer);
    }

    // Node destruction releases the native surface binding first. Guaranteed even when a
    // subclass's independent DisposeResources override fails or forgets to call base.
    internal void ReleaseSurface()
    {
        surface?.Dispose();
        surface = null;
        bound = false;
    }

    internal OptimizedBuffer? RetiringSurface => surface; // Read only on the owner, independent of the binding's native refcount.

    internal void RetireSurfaceFromRecording()
    {
        // An off-owner Dispose may have claimed this wrapper without yet destroying its
        // native handle. Retire that handle now; the queued release becomes a no-op.
        surface?.RetireFromRecording(coalesceBufferRelease: true);
        surface = null;
        bound = false;
    }
}

/// <summary>A buffered node with an immediately available surface and requested initial size.</summary>
public class FrameBufferRenderable : BufferedRenderable
{
    public FrameBufferRenderable(RenderContext context, int width, int height, string? id = null, bool respectAlpha = false)
        : base(Validate(context, width, height), id, respectAlpha)
    {
        try { Mutate(() => { Layout = Layout with { Width = width, Height = height }; CreateSurface(width, height); }); }
        catch (Exception primary)
        {
            try { Dispose(); }
            catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
    }

    private static RenderContext Validate(RenderContext context, int width, int height)
    {
        OptimizedBuffer.Dimensions(width, height);
        return context;
    }

    /// <summary>Borrow the node-owned surface. After drawing between frames, call RequestRender.</summary>
    public OptimizedBuffer FrameBuffer => Surface!;
}
