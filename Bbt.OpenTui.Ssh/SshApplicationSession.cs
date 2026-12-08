using System.Net;

namespace Bbt.OpenTui.Ssh;

public sealed class SshApplicationSession
{
    internal SshApplicationSession(CliRenderer renderer, SshIdentity identity, IPEndPoint remoteEndPoint,
        string terminal, bool hasPty, Task completion)
    {
        Renderer = renderer;
        Identity = identity;
        RemoteEndPoint = remoteEndPoint;
        Terminal = terminal;
        HasPty = hasPty;
        Stopping = renderer.Context.HostStopping;
        Completion = completion;
    }

    public CliRenderer Renderer { get; }
    public SshIdentity Identity { get; }
    public IPEndPoint RemoteEndPoint { get; }
    public string Terminal { get; }
    public bool HasPty { get; }
    public CancellationToken Stopping { get; }
    /// <summary>Completes after renderer disposal and channel teardown. Await outside the owner thread.</summary>
    public Task Completion { get; }

    /// <summary>Runs on the renderer owner before the native Context is disposed.</summary>
    public event Action Closing
    {
        add => Renderer.OwnerRunEnded += value;
        remove => Renderer.OwnerRunEnded -= value;
    }

    /// <summary>Ends this application session and attempts terminal restoration.</summary>
    public void End() => Renderer.Stop();
}
