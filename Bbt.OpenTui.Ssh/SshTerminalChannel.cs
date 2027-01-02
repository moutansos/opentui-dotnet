using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Channels;
using Bbt.OpenTui.Runtime;
using Microsoft.DevTunnels.Ssh;
using Microsoft.DevTunnels.Ssh.Events;
using Microsoft.DevTunnels.Ssh.IO;
using Microsoft.DevTunnels.Ssh.Messages;
using SshBuffer = Microsoft.DevTunnels.Ssh.Buffer;

namespace Bbt.OpenTui.Ssh;

internal sealed class SshTerminalChannel : Stream, IHostInput
{
    private const string DefaultTerminal = "xterm-256color";
    private const uint InputWindow = SshChannel.DefaultMaxWindowSize;
    private readonly object inputGate = new();
    private sealed class ResizeRequest(TerminalSize size) { internal TerminalSize Size = size; }
    private readonly record struct InputPacket(byte[]? Data, ResizeRequest? Resize);

    private readonly Channel<InputPacket> input = Channel.CreateBounded<InputPacket>(256);
    private readonly ApplicationSshSession session;
    private readonly SshChannel channel;
    private readonly SshTransport transport;
    private readonly SshSendWindow sendWindow;
    private readonly TimeSpan outputTimeout;
    private readonly CancellationToken disconnected;
    private readonly Action loseConnection;
    private readonly Action inputActivity;
    private readonly Dictionary<string, string> environment = new(StringComparer.Ordinal);
    private TerminalSize size = new(80, 24);
    private TerminalSize shellSize;
    private ResizeRequest? tailResize;
    private TerminalSize? interruptedResize;
    private bool shellRequested, eof;
    private volatile bool peerClosed;
    private uint pendingBytes;

    internal SshTerminalChannel(ApplicationSshSession session, SshChannel channel, SshTransport transport,
        TimeSpan outputTimeout, CancellationToken disconnected,
        Action loseConnection, Action inputActivity, Action<SshTerminalChannel> start)
    {
        this.session = session;
        this.channel = channel;
        this.transport = transport;
        sendWindow = new(channel.OpenMessage.MaxWindowSize);
        this.outputTimeout = outputTimeout;
        this.disconnected = disconnected;
        this.loseConnection = loseConnection;
        this.inputActivity = inputActivity;
        channel.Closed += (_, _) => loseConnection();
        channel.DataReceived += Receive;
        channel.Request += (_, args) => HandleRequest(args, start);
    }

    internal (TerminalSize Size, string Terminal, bool HasPty, IReadOnlyDictionary<string, string> Environment) GetTerminal()
    {
        lock (inputGate) return (shellSize, environment.GetValueOrDefault("TERM", DefaultTerminal), HasPty, new Dictionary<string, string>(environment));
    }

    private bool HasPty { get; set; }

    private void HandleRequest(SshRequestEventArgs<ChannelRequestMessage> args, Action<SshTerminalChannel> start)
    {
        bool overflow = false;
        lock (inputGate)
        {
            if (disconnected.IsCancellationRequested) return;
            switch (args.RequestType)
            {
                case "pty-req" when !shellRequested && !HasPty:
                    var pty = args.Request.ConvertTo<TerminalRequestMessage>();
                    size = Normalize(pty.Columns, pty.Rows, size);
                    HasPty = true;
                    if (pty.Term is { Length: > 0 } term && IsTerminalHint(term)) environment["TERM"] = term;
                    args.IsAuthorized = true;
                    break;
                case "env" when !shellRequested:
                    var env = args.Request.ConvertTo<EnvironmentRequest>();
                    if (env.Name is "COLORTERM" or "TERM_PROGRAM" or "TERM_PROGRAM_VERSION" && IsTerminalHint(env.Value))
                    {
                        environment[env.Name] = env.Value;
                        args.IsAuthorized = true;
                    }
                    break;
                case "window-change" when !eof:
                    var change = args.Request.ConvertTo<WindowChange>();
                    TerminalSize requested = Normalize(change.Columns, change.Rows, size);
                    if (requested != size)
                    {
                        size = requested;
                        if (shellRequested)
                        {
                            if (tailResize is { } adjacent) adjacent.Size = requested;
                            else
                            {
                                var resize = new ResizeRequest(requested);
                                overflow = !input.Writer.TryWrite(new(null, resize));
                                if (!overflow) tailResize = resize;
                            }
                        }
                    }
                    args.IsAuthorized = true;
                    break;
                case "shell" when !shellRequested && !eof:
                    shellSize = size;
                    shellRequested = true;
                    args.IsAuthorized = true;
                    args.ResponseContinuation = _ => { start(this); return Task.CompletedTask; };
                    break;
            }
        }
        if (overflow) loseConnection();
    }

    private void Receive(object? sender, SshBuffer data)
    {
        lock (inputGate)
        {
            if (eof || disconnected.IsCancellationRequested) return;
            if (data.Count == 0)
            {
                eof = true;
                input.Writer.TryComplete();
                return;
            }
            if (shellRequested && pendingBytes + data.Count <= InputWindow && input.Writer.TryWrite(new(data.Copy().Array, null)))
            {
                tailResize = null;
                pendingBytes += (uint)data.Count;
                inputActivity();
                return;
            }
        }
        // Closing the connection also interrupts a writer blocked on the peer's receive window.
        loseConnection();
    }

    async Task IHostInput.RunAsync(Func<ReadOnlyMemory<byte>, Task> receive, Func<TerminalSize, Action?, Task> resize, CancellationToken token)
    {
        // Suspend cancels owner work and joins this reader before starting another one.
        // A resize whose handoff was interrupted stays ahead of later queued input on resume.
        await ReplayResizeAsync().ConfigureAwait(false);
        while (await input.Reader.WaitToReadAsync(token).ConfigureAwait(false))
        {
            InputPacket packet;
            lock (inputGate)
            {
                token.ThrowIfCancellationRequested();
                if (!input.Reader.TryRead(out packet)) continue;
                if (packet.Resize is { } request)
                {
                    if (ReferenceEquals(tailResize, request)) tailResize = null;
                    interruptedResize = request.Size;
                }
            }
            if (packet.Data is { } data)
            {
                try { await receive(data).WaitAsync(token).ConfigureAwait(false); }
                finally
                {
                    lock (inputGate) pendingBytes -= (uint)data.Length;
                    channel.AdjustWindow((uint)data.Length);
                }
            }
            else await ReplayResizeAsync().ConfigureAwait(false);
        }

        async Task ReplayResizeAsync()
        {
            TerminalSize? pending;
            lock (inputGate) pending = interruptedResize;
            if (pending is not { } requested) return;
            token.ThrowIfCancellationRequested();
            await resize(requested, () =>
            {
                lock (inputGate) interruptedResize = null;
            }).WaitAsync(token).ConfigureAwait(false);
        }
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        using var delivery = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        delivery.CancelAfter(outputTimeout);
        delivery.Token.ThrowIfCancellationRequested();
        if (buffer.IsEmpty) return;
        if (!MemoryMarshal.TryGetArray(buffer, out ArraySegment<byte> copiedTicket))
            copiedTicket = new(buffer.ToArray());
        try
        {
            await transport.WriteTicketAsync(channel, sendWindow, OpenChannelWindowAsync, SshBuffer.From(copiedTicket.Array!, copiedTicket.Offset, copiedTicket.Count),
                delivery.Token, disconnected).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!disconnected.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("SSH terminal output did not reach the socket before the delivery deadline.");
        }
    }

    private Task OpenChannelWindowAsync(uint bytes) => session.OpenChannelWindowAsync(channel.ChannelId, bytes);

    internal bool TryQueueWindow(ChannelWindowAdjustMessage adjustment)
    {
        if (adjustment.RecipientChannel != channel.ChannelId) return false;
        sendWindow.Add(adjustment.BytesToAdd);
        return true;
    }

    internal void ObservePeerClose(uint recipient)
    {
        if (recipient == channel.ChannelId) peerClosed = true;
    }

    internal async Task CloseChannelAsync(uint? exitStatus)
    {
        if (session.IsClosed || (!peerClosed && (exitStatus is null || disconnected.IsCancellationRequested))) return;
        using var deadline = new CancellationTokenSource(outputTimeout);
        if (!peerClosed && exitStatus is { } status)
        {
            try
            {
                await channel.RequestAsync(new ChannelSignalMessage { ExitStatus = status }, deadline.Token).ConfigureAwait(false);
                if (!peerClosed) await channel.SendAsync(SshBuffer.Empty, deadline.Token).ConfigureAwait(false);
            }
            catch (ObjectDisposedException) when (peerClosed) { }
        }
        await session.SendChannelCloseAsync(channel.RemoteChannelId, deadline.Token).ConfigureAwait(false);
        await transport.FlushQueuedAsync(session.RequestAsync, deadline.Token).ConfigureAwait(false);
    }

    private static TerminalSize Normalize(uint columns, uint rows, TerminalSize fallback) =>
        new(columns == 0 ? fallback.Width : (int)Math.Min(columns, 500), rows == 0 ? fallback.Height : (int)Math.Min(rows, 200));

    private static bool IsTerminalHint(string value) => !value.Contains('\0') && Encoding.UTF8.GetByteCount(value) <= 256;

    private sealed class WindowChange : ChannelRequestMessage
    {
        internal uint Columns { get; private set; }
        internal uint Rows { get; private set; }
        protected override void OnRead(ref SshDataReader reader)
        {
            base.OnRead(ref reader);
            Columns = reader.ReadUInt32();
            Rows = reader.ReadUInt32();
            _ = reader.ReadUInt32(); // Pixel dimensions aren't used by the cell renderer.
            _ = reader.ReadUInt32();
        }
    }

    private sealed class EnvironmentRequest : ChannelRequestMessage
    {
        internal string Name { get; private set; } = "";
        internal string Value { get; private set; } = "";
        protected override void OnRead(ref SshDataReader reader)
        {
            base.OnRead(ref reader);
            Name = reader.ReadString(Encoding.ASCII);
            Value = reader.ReadString(Encoding.UTF8);
        }
    }

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
