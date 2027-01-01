using System.Diagnostics;
using Microsoft.DevTunnels.Ssh;
using Microsoft.DevTunnels.Ssh.Messages;
using Microsoft.DevTunnels.Ssh.Services;

namespace Bbt.OpenTui.Ssh;

internal sealed class ApplicationSshSession : SshServerSession
{
    private readonly OutboundMessages outbound;
    private readonly CancellationToken startup;
    private readonly TimeSpan exchangeTimeout;
    private CancellationTokenSource? exchangeDeadline;
    internal SshTerminalChannel? Terminal { get; set; }

    internal ApplicationSshSession(SshSessionConfiguration configuration, TraceSource trace, CancellationToken startup, TimeSpan exchangeTimeout)
        : base(configuration, trace)
    {
        this.startup = startup;
        this.exchangeTimeout = exchangeTimeout;
        outbound = new(this);
    }

    protected override Task HandleMessageAsync(SshMessage message, CancellationToken cancellation)
    {
        // Reject before ConnectionService constructs a channel. Its rejected-channel Dispose
        // in 3.12.42 would send a spurious CHANNEL_CLOSE after this OPEN_FAILURE.
        if (message is ChannelOpenMessage open && (Terminal is not null || startup.IsCancellationRequested ||
            Principal is not SshAuthentication.Principal || open.ChannelType != SshChannel.SessionChannelType || open.MaxPacketSize == 0))
        {
            return outbound.SendAsync(new ChannelOpenFailureMessage
            {
                RecipientChannel = open.SenderChannel, ReasonCode = SshChannelOpenFailureReason.AdministrativelyProhibited,
            }, cancellation);
        }

        // Before authentication the library ends the connection, which bounds the work an unknown peer can cause.
        if (message.MessageType == PeerKeyExchange.InitMessageType && Principal is SshAuthentication.Principal)
            return JoinKeyExchangeAsync(message, cancellation);
        if (message.MessageType == PeerKeyExchange.NewKeysMessageType) EndExchangeDeadline();
        if (message is ChannelWindowAdjustMessage adjustment && Terminal?.TryQueueWindow(adjustment) == true) return Task.CompletedTask;

        // The library still retires its channel normally. The connection lifetime sends the
        // reciprocal close, sharing the same path as local closure so it sends exactly one.
        if (message is ChannelCloseMessage close && Terminal is { } terminal)
            terminal.ObservePeerClose(close.RecipientChannel);
        return base.HandleMessageAsync(message, cancellation);
    }

    private async Task JoinKeyExchangeAsync(SshMessage peerInit, CancellationToken cancellation)
    {
        // The library queues every reply without a limit until the peer finishes the exchange.
        if (exchangeDeadline is null)
        {
            CancellationTokenSource deadline = new();
            deadline.Token.Register(() => _ = CloseAsync(SshDisconnectReason.KeyExchangeFailed, "Key exchange timed out."));
            deadline.CancelAfter(exchangeTimeout);
            exchangeDeadline = deadline;
        }
        await PeerKeyExchange.StartAsync(this, cancellation).ConfigureAwait(false);
        await base.HandleMessageAsync(peerInit, cancellation).ConfigureAwait(false);
    }

    private void EndExchangeDeadline() => Interlocked.Exchange(ref exchangeDeadline, null)?.Dispose();

    protected override void Dispose(bool disposing)
    {
        if (disposing) EndExchangeDeadline();
        base.Dispose(disposing);
    }

    internal Task OpenChannelWindowAsync(uint channelId, uint bytes) =>
        base.HandleMessageAsync(new ChannelWindowAdjustMessage { RecipientChannel = channelId, BytesToAdd = bytes }, CancellationToken.None);

    internal Task SendChannelCloseAsync(uint recipient, CancellationToken token) =>
        outbound.SendAsync(new ChannelCloseMessage { RecipientChannel = recipient }, token);

    private sealed class OutboundMessages(SshSession session) : SshService(session)
    {
        internal Task SendAsync(SshMessage message, CancellationToken token) => SendMessageAsync(message, token);
    }
}
