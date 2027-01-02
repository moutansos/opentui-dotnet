using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Rendering;
using Microsoft.DevTunnels.Ssh;
using Microsoft.DevTunnels.Ssh.Algorithms;
using Microsoft.Extensions.Logging;

namespace Bbt.OpenTui.Ssh;

/// <summary>Serves one application channel per authenticated SSH connection.</summary>
public sealed class SshApplicationServer : IAsyncDisposable
{
    private static readonly TraceSource ProtocolTrace = new("Bbt.OpenTui.Ssh.Protocol", SourceLevels.Off);
    private readonly SshServerOptions options;
    private readonly Action<SshApplicationSession> mount;
    private readonly TcpListener listener;
    private readonly SshAuthentication authentication;
    private readonly CancellationTokenSource stopping = new();
    private readonly CancellationToken stopToken;
    private readonly IPEndPoint localEndPoint;
    private readonly object stopGate = new();

    private SshApplicationServer(SshServerOptions options, Action<SshApplicationSession> mount, TcpListener listener,
        IKeyPair hostKey, SshAuthentication authentication)
    {
        this.options = options;
        this.mount = mount;
        this.listener = listener;
        this.authentication = authentication;
        localEndPoint = (IPEndPoint)listener.LocalEndpoint;
        byte[] publicKey = hostKey.GetPublicKeyBytes().ToArray();
        HostPublicKey = $"{hostKey.KeyAlgorithmName} {Convert.ToBase64String(publicKey)}";
        HostKeyFingerprint = SshAuthentication.Fingerprint(publicKey);
        stopToken = stopping.Token;
        if (options.StartupBanner)
            Log(LogLevel.Information, null, "OpenTUI SSH listening on {EndPoint}; host key {Fingerprint}", localEndPoint, HostKeyFingerprint);
        Completion = AcceptAsync();
    }

    /// <summary>Binds the listener. The mount callback runs on the new renderer's owner before input starts.</summary>
    public static SshApplicationServer Listen(SshServerOptions options, Action<SshApplicationSession> mount)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(mount);
        options.Validate();
        SshAuthentication authentication = new(options);
        using IKeyPair key = SshAuthentication.ImportHostKey(options.HostKeyPem);
        TcpListener listener = new(options.EndPoint);
        try
        {
            listener.Start();
            return new(options, mount, listener, key, authentication);
        }
        catch
        {
            listener.Stop();
            throw;
        }
    }

    public IPEndPoint LocalEndPoint => new(localEndPoint.Address, localEndPoint.Port);
    public string HostPublicKey { get; }
    public string HostKeyFingerprint { get; }
    public Task Completion { get; }

    /// <summary>Stops accepting connections, then joins all renderer and transport teardown.</summary>
    public Task StopAsync()
    {
        SignalStop();
        return Completion;
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    private void SignalStop()
    {
        lock (stopGate)
            if (!stopToken.IsCancellationRequested) stopping.Cancel();
    }

    private async Task AcceptAsync()
    {
        using SemaphoreSlim slots = new(options.MaxConnections, options.MaxConnections);
        HashSet<Task> connections = [];
        try
        {
            while (true)
            {
                TcpClient client = await listener.AcceptTcpClientAsync(stopToken).ConfigureAwait(false);
                connections.RemoveWhere(static task => task.IsCompleted);
                if (stopToken.IsCancellationRequested || !slots.Wait(0)) client.Dispose();
                else connections.Add(ServeAsync(client, slots));
            }
        }
        catch (OperationCanceledException) when (stopToken.IsCancellationRequested) { }
        finally
        {
            SignalStop();
            listener.Stop();
            await Task.WhenAll(connections).ConfigureAwait(false);
            lock (stopGate) stopping.Dispose();
        }
    }

    private async Task ServeAsync(TcpClient client, SemaphoreSlim slots)
    {
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IPEndPoint? remote = null;
        try
        {
            using (client)
            {
                remote = (IPEndPoint)client.Client.RemoteEndPoint!;
                client.NoDelay = true;
                await RunConnectionAsync(client, remote, completion.Task).ConfigureAwait(false);
            }
        }
        catch (Exception error) { Log(LogLevel.Warning, error, "SSH connection {RemoteEndPoint} failed", remote); }
        finally
        {
            slots.Release();
            completion.TrySetResult();
        }
    }

    private async Task RunConnectionAsync(TcpClient client, IPEndPoint remote, Task completion)
    {
        using ConnectionLifetime lifetime = new(options.IdleTimeout);
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(stopToken, lifetime.Lost);
        startup.CancelAfter(options.StartupTimeout);
        // Do not concurrently sign handshakes with a shared mutable crypto object.
        using IKeyPair connectionKey = SshAuthentication.ImportHostKey(options.HostKeyPem);
        using SshTransport transport = new(client.Client);
        using ApplicationSshSession ssh = new(authentication.Configuration, ProtocolTrace, startup.Token, options.OutputTimeout)
        {
            Credentials = new(connectionKey),
        };
        TaskCompletionSource<SshTerminalChannel> shell = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ssh.Closed += (_, args) =>
        {
            lifetime.Disconnect();
            if (args.Reason is SshDisconnectReason.ProtocolError or SshDisconnectReason.KeyExchangeFailed or SshDisconnectReason.MacError)
                Log(LogLevel.Warning, null, "SSH connection {RemoteEndPoint} closed: {Reason}", remote, args.Reason);
        };
        ssh.Authenticating += (_, args) =>
        {
            try { args.AuthenticationTask = Task.FromResult(lifetime.Authenticate(() => authentication.Authenticate(args), startup.Token)); }
            catch (Exception) { Log(LogLevel.Warning, null, "SSH authentication policy failed for {RemoteEndPoint}", remote); }
        };
        ssh.ClientAuthenticated += (_, _) => _ = lifetime.SealAuthentication();

        ssh.ChannelOpening += (_, args) =>
        {
            // ApplicationSshSession validated the open before the library constructed this channel.
            ssh.Terminal = new SshTerminalChannel(ssh, args.Channel, transport, options.OutputTimeout, lifetime.Lost, lifetime.Disconnect,
                lifetime.InputActivity, terminal => shell.TrySetResult(terminal));
        };

        uint? exitStatus = null;
        try
        {
            await ssh.ConnectAsync(transport, startup.Token).ConfigureAwait(false);
            SshTerminalChannel terminal = await shell.Task.WaitAsync(startup.Token).ConfigureAwait(false);
            startup.CancelAfter(Timeout.InfiniteTimeSpan);
            if (startup.IsCancellationRequested) return;
            var identity = ((SshAuthentication.Principal)ssh.Principal!).ApplicationIdentity;
            exitStatus = await RunApplicationAsync(terminal, lifetime, identity, remote, completion).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (startup.IsCancellationRequested) { }
        catch (SshConnectionException error) when (error.DisconnectReason == SshDisconnectReason.ConnectionLost || lifetime.Lost.IsCancellationRequested) { }
        finally
        {
            Task authenticating = lifetime.SealAuthentication();
            try
            {
                if (ssh.Terminal is { } terminal) await terminal.CloseChannelAsync(exitStatus).ConfigureAwait(false);
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or SshConnectionException or ObjectDisposedException)
            {
                Log(LogLevel.Debug, error, "SSH channel could not finish closing for {RemoteEndPoint}", remote);
            }
            finally
            {
                try { transport.Dispose(); }
                finally { await authenticating.ConfigureAwait(false); }
                if (exitStatus.HasValue) Log(LogLevel.Information, null, "SSH application closed for {RemoteEndPoint}", remote);
            }
        }
    }

    private async Task<uint> RunApplicationAsync(SshTerminalChannel terminal, ConnectionLifetime lifetime, SshIdentity identity,
        IPEndPoint remote, Task completion)
    {
        using var sessionTimeout = new CancellationTokenSource(options.SessionLifetime ?? Timeout.InfiniteTimeSpan);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(stopToken, lifetime.Idle, sessionTimeout.Token);
        lifetime.InputActivity();
        try
        {
            var terminalInfo = terminal.GetTerminal();
            Log(LogLevel.Information, null, "SSH application opened from {RemoteEndPoint}", remote);
            await using CliRenderer renderer = CliRenderer.CreateTerminal(SessionOutput.ToStream(terminal), () => terminal, alternateScreen: true,
                options: new()
                {
                    Remote = true, Environment = terminalInfo.Environment, DebugOverlayEnabled = false,
                    Input = new() { ParserMode = TerminalInputParserMode.Native },
                },
                width: terminalInfo.Size.Width, height: terminalInfo.Size.Height);
            Task run = renderer.RunHostedAsync(() => mount(new(renderer, identity, remote, terminalInfo.Terminal, terminalInfo.HasPty, completion)), stop.Token);
            using var disconnect = lifetime.Lost.UnsafeRegister(static value => ((CliRenderer)value!).NotifyTransportLost(), renderer);
            await run.ConfigureAwait(false);
            return 0;
        }
        catch (Exception error)
        {
            Log(lifetime.Lost.IsCancellationRequested ? LogLevel.Debug : LogLevel.Warning, error,
                "SSH application ended with an error for {RemoteEndPoint}", remote);
            return 1;
        }
    }

    private void Log(LogLevel level, Exception? error, string message, params object?[] args)
    {
        try { options.Logger?.Log(level, error, message, args); }
        catch (Exception) { /* Observers must not prevent transport teardown. */ }
    }

    private sealed class ConnectionLifetime(TimeSpan? idleTimeout) : IDisposable
    {
        private readonly object gate = new();
        private readonly CancellationTokenSource lost = new(), idle = new();
        private TaskCompletionSource? authenticating;
        private bool authenticationSealed;
        private bool disposed;
        internal CancellationToken Lost => lost.Token;
        internal CancellationToken Idle => idle.Token;

        internal ClaimsPrincipal? Authenticate(Func<ClaimsPrincipal?> policy, CancellationToken startupToken)
        {
            TaskCompletionSource attempt;
            lock (gate)
            {
                if (authenticationSealed || startupToken.IsCancellationRequested) return null;
                authenticating = attempt = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            try
            {
                ClaimsPrincipal? principal = policy();
                return startupToken.IsCancellationRequested ? null : principal;
            }
            finally { attempt.TrySetResult(); }
        }

        internal Task SealAuthentication()
        {
            lock (gate)
            {
                authenticationSealed = true;
                return authenticating?.Task ?? Task.CompletedTask;
            }
        }

        internal void Disconnect()
        {
            lock (gate)
                if (!disposed) lost.Cancel();
        }

        internal void InputActivity()
        {
            lock (gate)
                if (!disposed && idleTimeout is { } timeout) idle.CancelAfter(timeout);
        }

        public void Dispose()
        {
            lock (gate)
            {
                disposed = true;
                lost.Dispose();
                idle.Dispose();
            }
        }
    }
}
