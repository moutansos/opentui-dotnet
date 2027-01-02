using System.Net.Sockets;
using Microsoft.DevTunnels.Ssh;
using Microsoft.DevTunnels.Ssh.IO;
using Microsoft.DevTunnels.Ssh.Messages;
using SshBuffer = Microsoft.DevTunnels.Ssh.Buffer;

namespace Bbt.OpenTui.Ssh;

internal sealed class SshTransport(Socket socket) : NetworkStream(socket, ownsSocket: true)
{
    private TaskCompletionSource? flushing;
    private PacketCancellation? packetCancellation;

    private sealed record PacketCancellation(CancellationToken Admission, CancellationToken Deadline);

    internal async Task WriteTicketAsync(SshChannel channel, SshSendWindow window, Func<uint, Task> openWindow,
        SshBuffer bytes, CancellationToken deadline, CancellationToken channelClosed)
    {
        using var admitted = CancellationTokenSource.CreateLinkedTokenSource(deadline, channelClosed);
        CancellationToken token = admitted.Token;
        Volatile.Write(ref packetCancellation, new(token, deadline));
        try
        {
            for (int sent = 0; sent < bytes.Count;)
            {
                int count = await window.ReserveAsync(bytes.Count - sent, openWindow, token).ConfigureAwait(false);
                await channel.SendAsync(bytes.Slice(sent, count), token).ConfigureAwait(false);
                sent += count;
            }
            await FlushQueuedAsync(channel.Session.RequestAsync, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }
        finally { Volatile.Write(ref packetCancellation, null); }
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
        base.WriteAsync(buffer, PacketDeadline(cancellationToken));

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        base.WriteAsync(buffer, offset, count, PacketDeadline(cancellationToken));

    private CancellationToken PacketDeadline(CancellationToken token)
    {
        // Channel close cancels send-window/queue waits. Once a packet starts writing,
        // interrupting it would corrupt the SSH stream before we can acknowledge the close.
        PacketCancellation? active = Volatile.Read(ref packetCancellation);
        return active is not null && active.Admission == token ? active.Deadline : token;
    }

    internal async Task FlushQueuedAsync(Func<SessionRequestMessage, CancellationToken, Task> send, CancellationToken token)
    {
        var marker = new FlushMarker(this);
        await send(marker, token).ConfigureAwait(false);
        await marker.Flushed.Task.WaitAsync(token).ConfigureAwait(false);
    }

    public override async Task FlushAsync(CancellationToken cancellationToken)
    {
        await base.FlushAsync(cancellationToken).ConfigureAwait(false);
        Interlocked.Exchange(ref flushing, null)?.TrySetResult();
    }

    private void Arm(TaskCompletionSource marker)
    {
        if (Interlocked.CompareExchange(ref flushing, marker, null) is not null)
            throw new IOException("The preceding SSH marker did not flush.");
    }

    // In 3.12.42 the global request follows channel data in the same rekey FIFO. OnWrite
    // runs under the protocol send lock, and the stream flush follows BOTH packet and tag writes.
    // No peer reply is requested; a queued marker has not entered the serializer at all.
    private sealed class FlushMarker : SessionRequestMessage
    {
        private readonly SshTransport transport;
        internal readonly TaskCompletionSource Flushed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal FlushMarker(SshTransport transport)
        {
            this.transport = transport;
            RequestType = "keepalive@openssh.com";
        }

        protected override void OnWrite(ref SshDataWriter writer)
        {
            base.OnWrite(ref writer);
            transport.Arm(Flushed);
        }
    }
}
