using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui;

/// <summary>A detached native scene sharing the host's resource owner. Its root is independent of the footer.</summary>
public sealed class ScrollbackSurface : IDisposable
{
    private readonly CliRenderer host;
    private bool disposed;

    internal ScrollbackSurface(CliRenderer host, RenderContext context, int height)
    { this.host = host; Context = context; Height = height; }

    public RenderContext Context { get; }
    public Renderable Root => Context.Root;
    public int Height { get; }

    /// <summary>Paints and queues an owned snapshot. Later edits or disposal do not change queued cells. Requires host UI access.</summary>
    public void Append(Color? background = null, bool startOnNewLine = true, bool trailingNewline = true)
    {
        host.VerifyAccess();
        ObjectDisposedException.ThrowIf(disposed || Context.IsDisposed, this);
        host.AppendScrollback(this, background ?? Color.DefaultBackground(), (startOnNewLine ? 1u : 0u) | (trailingNewline ? 2u : 0u));
    }

    /// <summary>Disposes the detached scene. During the run the host also releases forgotten surfaces at shutdown.</summary>
    public void Dispose()
    {
        if (disposed || Context.IsDisposed) return;
        Context.MutateCleanup(() =>
        {
            host.RetireScrollback(this);
            disposed = true;
        });
    }
}
