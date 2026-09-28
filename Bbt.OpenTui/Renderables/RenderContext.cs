using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Renderables;

/// <summary>Owns one Yoga tree and all renderables created in it, including detached nodes. Does not own renderers.</summary>
public sealed class RenderContext : IDisposable
{
    private readonly HashSet<Renderable> nodes = new(ReferenceEqualityComparer.Instance);
    private bool disposed, painting;
    private long revision = 1;
    private long paintedRevision;
    private Func<bool>? checkAccess;
    private readonly List<LiveRegistration> live = [];

    internal event Action? Invalidated;
    internal bool HasLiveUpdates => live.Any(registration => registration.IsActive);

    /// <summary>Requests continuous hosted frames until the returned lease is disposed. Release on the UI thread while hosted.</summary>
    public IDisposable RequestLive() => RegisterLive(null, null);

    internal IDisposable RegisterLive(Renderable? owner, Action<TimeSpan>? callback, object? lifetime = null)
    {
        CheckMutable();
        LiveRegistration registration = new(this, owner, callback, lifetime ?? owner);
        live.Add(registration);
        Invalidated?.Invoke();
        return registration;
    }

    internal void InvokeFrameCallbacks(TimeSpan elapsed, Func<bool> interrupted)
    {
        foreach (LiveRegistration registration in live.ToArray())
        {
            if (interrupted()) break;
            if (registration.IsActive) registration.Callback?.Invoke(elapsed);
        }
    }

    internal void ReleaseLive(object lifetime)
    {
        foreach (LiveRegistration registration in live.Where(item => ReferenceEquals(item.Lifetime, lifetime)).ToArray()) registration.Dispose();
    }

    private sealed class LiveRegistration(RenderContext context, Renderable? owner, Action<TimeSpan>? callback, object? lifetime) : IDisposable
    {
        private bool released;
        internal Action<TimeSpan>? Callback { get; } = callback;
        internal Renderable? Owner { get; } = owner;
        internal object? Lifetime { get; } = lifetime;
        internal bool IsActive => !released && (Owner is null || Owner.IsLiveEligible);

        public void Dispose()
        {
            if (released) return;
            context.VerifyAccess();
            released = true;
            context.live.Remove(this);
            context.Invalidated?.Invoke();
        }
    }

    internal LayoutTree LayoutTree { get; } = new();
    public Renderable Root { get; }
    public bool IsDirty { get { VerifyAccess(); return revision != paintedRevision; } }

    internal void AcquireExecution(Func<bool> access)
    {
        lock (nodes)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (checkAccess is not null) throw new InvalidOperationException("The context already belongs to a running host.");
            checkAccess = access;
        }
    }

    internal void ReleaseExecution()
    {
        lock (nodes) checkAccess = null;
    }

    internal void VerifyAccess()
    {
        Func<bool>? access = Volatile.Read(ref checkAccess);
        if (access is not null && !access())
            throw new InvalidOperationException("Use CliRenderer.Post or InvokeAsync to access a running tree.");
    }

    public RenderContext()
    {
        try
        {
            Root = new(this, "root");
            Root.AttachRoot();
        }
        catch
        {
            LayoutTree.Dispose();
            throw;
        }
    }

    internal void CheckMutable()
    {
        VerifyAccess();
        ObjectDisposedException.ThrowIf(disposed, this);
        if (painting) throw new InvalidOperationException("Tree and style mutations are not allowed during a render pass.");
    }

    internal void Register(Renderable renderable)
    {
        nodes.Add(renderable);
        RequestRender();
    }

    internal void Unregister(Renderable renderable)
    {
        ReleaseLive(renderable);
        nodes.Remove(renderable);
        RequestRender();
    }

    public void RequestRender()
    {
        VerifyAccess();
        ObjectDisposedException.ThrowIf(disposed, this);
        revision++;
        Invalidated?.Invoke();
    }

    /// <summary>Calculates layout and paints synchronously. The caller owns clearing and committing the supplied buffer.</summary>
    public void Paint(OptimizedBuffer buffer)
    {
        CheckMutable();
        ArgumentNullException.ThrowIfNull(buffer);
        ObjectDisposedException.ThrowIf(Root.IsDisposed, Root);

        try
        {
            Root.SizeRoot(buffer.Width, buffer.Height);
            LayoutTree.Calculate(buffer.Width, buffer.Height);
            Root.UpdateBounds(0, 0);
            long current = revision;
            painting = true;
            Root.Paint(buffer);
            paintedRevision = current;
        }
        catch
        {
            RequestRender();
            throw;
        }
        finally
        {
            painting = false;
        }
    }

    /// <summary>Clears, lays out, paints and commits one frame, using the renderer's current dimensions.</summary>
    public FrameStatus Render(Renderer renderer, Color? background = null, bool force = false)
        => Render(renderer, background, force, static (backend, forced) => backend.RenderOnce(forced));

    // Inject only the commit outcome for backpressure tests; layout and painting still use production native wrappers.
    internal FrameStatus Render(Renderer renderer, Color? background, bool force, Func<Renderer, bool, FrameStatus> commit)
    {
        CheckMutable();
        ArgumentNullException.ThrowIfNull(renderer);

        using (OptimizedBuffer buffer = renderer.NextBuffer)
        {
            buffer.Clear(background ?? Color.Transparent);
            Paint(buffer);
        }

        try
        {
            FrameStatus status = commit(renderer, force);
            if (status == FrameStatus.Skipped) RequestRender();
            return status;
        }
        catch
        {
            RequestRender();
            throw;
        }
    }

    public void Dispose()
    {
        if (disposed) return;

        CheckMutable();
        foreach (Renderable node in nodes.ToArray()) node.Dispose();
        foreach (LiveRegistration registration in live.ToArray()) registration.Dispose();
        LayoutTree.Dispose();
        disposed = true;
    }
}
