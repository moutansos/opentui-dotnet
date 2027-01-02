using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Ssh;
using Microsoft.DevTunnels.Ssh;
using Microsoft.DevTunnels.Ssh.Algorithms;
using Microsoft.DevTunnels.Ssh.IO;
using Microsoft.DevTunnels.Ssh.Messages;
using SshBuffer = Microsoft.DevTunnels.Ssh.Buffer;
using SshEcdsa = Microsoft.DevTunnels.Ssh.Algorithms.ECDsa;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class SshApplicationServerTests
{
    private static readonly TimeSpan TestDeadline = TimeSpan.FromSeconds(15);

    [TestMethod]
    public async Task VerifiedLoopbackSessionsRenderAndResizeInIsolationAndRestoreOnEofAndShutdown()
    {
        using var deadline = new CancellationTokenSource(TestDeadline);
        CancellationToken token = deadline.Token;
        using var host = System.Security.Cryptography.ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var clientKey = SshEcdsa.KeyPair.Generate("ecdsa-sha2-nistp256");
        string keyFingerprint = Fingerprint(clientKey.GetPublicKeyBytes().ToArray());
        var opened = Channel.CreateUnbounded<Application>();
        await using var server = SshApplicationServer.Listen(Options(host) with
        {
            AuthorizePublicKey = key => key.Username == "second" && key.Fingerprint == keyFingerprint,
        }, session => opened.Writer.TryWrite(new Application(session)));

        using var password = new Client(host);
        using var publicKey = new Client(host);
        await Task.WhenAll(password.AuthenticateAsync(server, new("first", "correct"), token),
            publicKey.AuthenticateAsync(server, new("second", clientKey), token));
        await password.OpenAsync(36, 5, token);
        Application first = await opened.Reader.ReadAsync(token);
        await publicKey.OpenAsync(42, 7, token);
        Application second = await opened.Reader.ReadAsync(token);
        Assert.AreEqual(new SshIdentity("first", SshAuthenticationMethod.Password), first.Session.Identity);
        Assert.AreEqual(new SshIdentity("second", SshAuthenticationMethod.PublicKey, keyFingerprint), second.Session.Identity);
        Assert.AreNotEqual(first.OwnerThread, second.OwnerThread);
        Assert.AreNotSame(first.Session.Renderer.Context, second.Session.Renderer.Context);
        Assert.IsTrue(first.Remote && second.Remote);
        Assert.IsTrue(first.Session.HasPty && second.Session.HasPty);
        Assert.AreEqual("xterm-256color", first.Session.Terminal);
        Assert.AreEqual(new TerminalSize(36, 5), first.InitialSize);

        await password.WaitForOutputAsync(text => text.Contains("first@36x5: ready", StringComparison.Ordinal), token);
        await publicKey.WaitForOutputAsync(text => text.Contains("second@42x7: ready", StringComparison.Ordinal), token);
        await password.ResizeAsync(53, 8, token);
        await password.WaitForOutputAsync(text => text.Contains("53x8", StringComparison.Ordinal), token);
        await password.SendAsync("界"u8.ToArray(), token);
        CellFrame resized = await first.WaitForFrameAsync(frame => frame.Width == 53 && frame.Height == 8 &&
            frame.ToPlainText().Contains("界", StringComparison.Ordinal), token);
        await password.WaitForOutputAsync(text => text.Contains("界", StringComparison.Ordinal), token);
        await publicKey.SendAsync("z"u8.ToArray(), token);
        CellFrame untouched = await second.WaitForFrameAsync(frame => frame.ToPlainText().Contains(": z", StringComparison.Ordinal), token);

        await using var headless = await TestRenderer.CreateAsync(new() { Width = 36, Height = 5, ParserMode = TerminalInputParserMode.Native });
        await headless.DispatchAsync(() => Mount(headless.Renderer, "first"));
        await headless.ResizeAsync(53, 8);
        await headless.SendInputAsync("界"u8.ToArray());
        FrameSnapshot expected = await headless.RenderOnceAsync();
        Assert.AreEqual(expected.ToPlainText(), resized.ToPlainText());
        Assert.AreEqual("second@42x7: z", untouched.GetText(0, 0, 14));
        Assert.IsFalse(password.Transcript.Contains("second", StringComparison.Ordinal));
        Assert.IsFalse(publicKey.Transcript.Contains("first", StringComparison.Ordinal));

        await password.SendAsync([], token); // SSH channel input EOF; keep receiving the restore sequence.
        await password.WaitForOutputAsync(text => text.Contains("\x1b[?1049l", StringComparison.Ordinal), token);
        await first.AssertTeardownAsync(token);
        Assert.AreEqual(0u, (await password.Closed.Task.WaitAsync(token)).ExitStatus);
        Assert.IsFalse(second.Session.Completion.IsCompleted);

        Task shutdown = server.StopAsync();
        await publicKey.WaitForOutputAsync(text => text.Contains("\x1b[?1049l", StringComparison.Ordinal), token);
        await shutdown.WaitAsync(token);
        await second.AssertTeardownAsync(token);
        Assert.AreEqual(0u, (await publicKey.Closed.Task.WaitAsync(token)).ExitStatus);
    }

    [TestMethod]
    [DataRow("socket")]
    [DataRow("channel")]
    [DataRow("shutdown")]
    public async Task DisconnectOrShutdownDuringPartialFrameDeliveryDestroysNativeContext(string close)
    {
        using var deadline = new CancellationTokenSource(TestDeadline);
        CancellationToken token = deadline.Token;
        using var host = System.Security.Cryptography.ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var opened = Channel.CreateUnbounded<Application>();
        await using var server = SshApplicationServer.Listen(Options(host) with
        {
            MaxConnections = 1,
            OutputTimeout = close == "shutdown" ? TimeSpan.FromSeconds(2) : TimeSpan.FromSeconds(5),
        },
            session => opened.Writer.TryWrite(new Application(session)));
        using var client = new Client(host, receiveWindow: 4096);
        await client.AuthenticateAsync(server, new("stalled", "correct"), token);
        await client.OpenAsync(36, 5, token);
        Application app = await opened.Reader.ReadAsync(token);
        await app.WaitForFrameAsync(frame => frame.GetText(0, 0, 7) == "stalled", token);
        Assert.IsTrue(client.BytesReceived < 4096);
        string large = string.Join('\n', Enumerable.Repeat(string.Concat(Enumerable.Repeat("abCD1234", 15)), 80));
        await app.Session.Renderer.InvokeAsync(() => app.Session.Renderer.Resized += (_, size) =>
        {
            if (size.Width == 120) app.Text.Content = large;
        }).WaitAsync(token);
        await client.ResizeAsync(120, 80, token);
        await client.WindowFull.Task.WaitAsync(token); // An actual window-limited SSH peer received the frame prefix.
        Assert.IsTrue(client.Transcript.Contains("abCD1234", StringComparison.Ordinal));
        await app.Session.Renderer.InvokeAsync(() =>
        {
            Assert.IsTrue(app.Session.Renderer.Context.Session.RendererState.FramePending);
            Assert.IsTrue(app.Session.Renderer.Context.Session.OutputWork.InFlight);
        }).WaitAsync(token);
        if (close == "shutdown")
        {
            await server.StopAsync().WaitAsync(token);
            await app.AssertTeardownAsync(token);
            Assert.AreEqual(1u, (await client.Closed.Task.WaitAsync(token)).ExitStatus);
        }
        else
        {
            using var prompt = CancellationTokenSource.CreateLinkedTokenSource(token);
            prompt.CancelAfter(TimeSpan.FromSeconds(3)); // Shorter than the five-second send deadline.
            if (close == "channel")
            {
                uint channelId = client.Terminal!.ChannelId;
                await client.Terminal.CloseAsync(prompt.Token);
                Assert.AreEqual(channelId, await client.Ssh.ReceivedCloses.Reader.ReadAsync(prompt.Token));
            }
            else client.DropSocket();
            await app.AssertTeardownAsync(prompt.Token);
        }
        Assert.IsFalse(client.Transcript.Contains("\x1b[?1049l", StringComparison.Ordinal));
        while (app.Presented.Reader.TryRead(out CellFrame? presented))
            Assert.AreNotEqual(120, presented.Width, "The incomplete frame was never published.");

        if (close == "socket")
        {
            using var replacement = new Client(host);
            await replacement.AuthenticateAsync(server, new("replacement", "correct"), token);
            await replacement.OpenAsync(26, 4, token);
            Application next = await opened.Reader.ReadAsync(token);
            await replacement.WaitForOutputAsync(text => text.Contains("replacement@26x4", StringComparison.Ordinal), token);
            next.Session.End();
            await next.AssertTeardownAsync(token);
        }
    }

    [TestMethod]
    public async Task AuthenticationAndRequestRestrictionsRejectBeforeMounting()
    {
        using var deadline = new CancellationTokenSource(TestDeadline);
        CancellationToken token = deadline.Token;
        using var host = System.Security.Cryptography.ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var wrongHost = System.Security.Cryptography.ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var listed = SshEcdsa.KeyPair.Generate("ecdsa-sha2-nistp256");
        using var unlisted = SshEcdsa.KeyPair.Generate("ecdsa-sha2-nistp256");
        string keyLine = $"{listed.KeyAlgorithmName} {Convert.ToBase64String(listed.GetPublicKeyBytes().ToArray())} test client";
        int mounts = 0;
        TaskCompletionSource<SshApplicationSession> mounted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = SshApplicationServer.Listen(Options(host) with
        {
            AuthorizedKeys = ["# comment", "", keyLine],
        }, session => { Interlocked.Increment(ref mounts); mounted.TrySetResult(session); });

        using (var client = new Client(wrongHost))
            Assert.IsFalse(await client.TryAuthenticateAsync(server, new("user", "correct"), token));
        using (var client = new Client(host))
            Assert.IsFalse(await client.TryAuthenticateAsync(server, new("user", "wrong"), token));
        using (var client = new Client(host))
            Assert.IsFalse(await client.TryAuthenticateAsync(server, new("user", unlisted), token));
        Assert.AreEqual(0, Volatile.Read(ref mounts));

        using var allowed = new Client(host);
        await allowed.AuthenticateAsync(server, new("user", listed), token);
        Assert.IsFalse(await allowed.Ssh.RequestAsync(new SessionRequestMessage { RequestType = "tcpip-forward", WantReply = true }, token));
        await Assert.ThrowsExactlyAsync<SshChannelException>(() => allowed.Ssh.OpenChannelAsync("direct-tcpip", token));
        await allowed.OpenAsync(80, 24, token, startShell: false);
        await Assert.ThrowsExactlyAsync<SshChannelException>(() => allowed.Ssh.OpenChannelAsync(token));
        foreach (string request in new[] { "exec", "subsystem", "auth-agent-req@openssh.com", "x11-req" })
            Assert.IsFalse(await allowed.Terminal!.RequestAsync(new ChannelRequestMessage { RequestType = request, WantReply = true }, token));
        Assert.AreEqual(0, Volatile.Read(ref mounts));
        await allowed.StartShellAsync(token);
        SshApplicationSession app = await mounted.Task.WaitAsync(token);
        Assert.AreEqual(Fingerprint(listed.GetPublicKeyBytes().ToArray()), app.Identity.PublicKeyFingerprint);
        Assert.IsFalse(await allowed.Terminal!.RequestAsync(new ShellRequestMessage { WantReply = true }, token));
        app.End();
        await app.Completion.WaitAsync(token);
        Assert.AreEqual(1, Volatile.Read(ref mounts));
    }

    [TestMethod]
    public async Task QueuedOutputMarkerCompletesOnlyAfterItsLocalTransportFlush()
    {
        using var deadline = new CancellationTokenSource(TestDeadline);
        CancellationToken token = deadline.Token;
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        using TcpClient peer = new();
        await peer.ConnectAsync((IPEndPoint)listener.LocalEndpoint, token);
        using Socket socket = await listener.AcceptSocketAsync(token);
        using SshTransport transport = new(socket);
        SessionRequestMessage? queued = null;
        Task delivery = transport.FlushQueuedAsync((message, _) =>
        {
            queued = message;
            return Task.CompletedTask; // This is the library's rekey enqueue endpoint.
        }, token);
        Assert.IsFalse(queued!.WantReply);
        await transport.FlushAsync(token); // A prior SSH packet is not this marker.
        Assert.IsFalse(delivery.IsCompleted);
        _ = queued.ToBuffer(); // The library dequeues the marker and serializes it under the send lock.
        Assert.IsFalse(delivery.IsCompleted);
        await transport.FlushAsync(token);
        await delivery.WaitAsync(token);

        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task abandoned = transport.FlushQueuedAsync((_, _) => Task.CompletedTask, canceled.Token);
        canceled.Cancel();
        try { await abandoned; Assert.Fail("A marker that never reached the socket must not complete."); }
        catch (OperationCanceledException) when (canceled.IsCancellationRequested) { }
    }

    [TestMethod]
    public async Task AdjacentResizesCoalesceWithoutCrossingInput()
    {
        using var deadline = new CancellationTokenSource(TestDeadline);
        CancellationToken token = deadline.Token;
        using var host = System.Security.Cryptography.ECDsa.Create(ECCurve.NamedCurves.nistP256);
        TaskCompletionSource held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var events = Channel.CreateUnbounded<string>();
        await using var server = SshApplicationServer.Listen(Options(host), session =>
        {
            CliRenderer renderer = session.Renderer;
            renderer.Root.Add(new TextRenderable(renderer.Context) { Content = "ready" });
            renderer.Resized += (_, size) => { if (size.Width != 40) events.Writer.TryWrite($"resize {size.Width}"); };
            renderer.KeyDown += (_, key) =>
            {
                if (key.Key == "s")
                {
                    held.TrySetResult();
                    release.Task.WaitAsync(token).GetAwaiter().GetResult();
                }
                else events.Writer.TryWrite($"{key.Key} at {renderer.Width}");
            };
        });
        using var client = new Client(host);
        await client.AuthenticateAsync(server, new("user", "correct"), token);
        await client.OpenAsync(40, 5, token);
        await client.WaitForOutputAsync(text => text.Contains("ready", StringComparison.Ordinal), token);
        await client.SendAsync("s"u8.ToArray(), token);
        await held.Task.WaitAsync(token);
        try
        {
            await client.ResizeAsync(50, 5, token);
            await client.SendAsync("x"u8.ToArray(), token);
            await client.ResizeAsync(60, 5, token);
            await client.ResizeAsync(70, 5, token);
        }
        finally { release.TrySetResult(); }

        Assert.AreEqual("resize 50", await events.Reader.ReadAsync(token));
        Assert.AreEqual("x at 50", await events.Reader.ReadAsync(token));
        Assert.AreEqual("resize 70", await events.Reader.ReadAsync(token));
    }

    [TestMethod]
    public async Task ResizeHandedOffBehindSuspendIsReplayedOnResume()
    {
        using var deadline = new CancellationTokenSource(TestDeadline);
        CancellationToken token = deadline.Token;
        using var host = System.Security.Cryptography.ECDsa.Create(ECCurve.NamedCurves.nistP256);
        TaskCompletionSource<Application> opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = SshApplicationServer.Listen(Options(host), session => opened.TrySetResult(new(session)));
        using var client = new Client(host);
        await client.AuthenticateAsync(server, new("user", "correct"), token);
        await client.OpenAsync(40, 5, token);
        Application app = await opened.Task.WaitAsync(token);
        await app.WaitForFrameAsync(frame => frame.Width == 40, token);
        CliRenderer renderer = app.Session.Renderer;
        var owner = renderer.Context.ResourceContext.Native.State;
        TaskCompletionSource held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        renderer.Post(() =>
        {
            held.TrySetResult();
            release.Task.WaitAsync(token).GetAwaiter().GetResult();
        });
        await held.Task.WaitAsync(token);
        Task suspending = renderer.SuspendAsync(token);
        int beforeResize = owner.PendingWorkCount;
        try
        {
            await client.ResizeAsync(73, 9, token);
            Assert.IsTrue(SpinWait.SpinUntil(() => owner.PendingWorkCount > beforeResize, TimeSpan.FromSeconds(2)),
                "The first reader must have handed off the resize behind the suspend turn.");
        }
        finally { release.TrySetResult(); }

        await suspending.WaitAsync(token);
        await renderer.ResumeAsync(token).WaitAsync(token);
        await app.WaitForFrameAsync(frame => frame.Width == 73 && frame.Height == 9, token);
    }

    [TestMethod]
    public async Task ResizeThatTriggersSuspendIsNotAppliedAgainOnResume()
    {
        using var deadline = new CancellationTokenSource(TestDeadline);
        CancellationToken token = deadline.Token;
        using var host = System.Security.Cryptography.ECDsa.Create(ECCurve.NamedCurves.nistP256);
        TaskCompletionSource<Application> opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<Task> suspending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        List<TerminalSize> accepted = [];
        await using var server = SshApplicationServer.Listen(Options(host), session =>
        {
            var renderer = session.Renderer;
            renderer.Resized += (_, size) =>
            {
                accepted.Add(size);
                if (size.Width == 73 && !suspending.Task.IsCompleted)
                    suspending.SetResult(renderer.SuspendAsync(token));
            };
            opened.TrySetResult(new(session));
        });
        using var client = new Client(host);
        await client.AuthenticateAsync(server, new("user", "correct"), token);
        await client.OpenAsync(40, 5, token);
        Application app = await opened.Task.WaitAsync(token);
        await app.WaitForFrameAsync(frame => frame.Width == 40, token);

        await client.ResizeAsync(73, 9, token);
        await (await suspending.Task.WaitAsync(token)).WaitAsync(token);
        await app.Session.Renderer.ResumeAsync(token).WaitAsync(token);
        await app.WaitForFrameAsync(frame => frame.Width == 73 && frame.Height == 9, token);
        await client.SendAsync("x"u8.ToArray(), token);
        await app.WaitForFrameAsync(frame => frame.ToPlainText().Contains(": x", StringComparison.Ordinal), token);
        await app.Session.Renderer.InvokeAsync(() => CollectionAssert.AreEqual(
            new[] { new TerminalSize(40, 5), new TerminalSize(73, 9) }, accepted)).WaitAsync(token);
    }

    [TestMethod]
    public async Task UnsupportedOpenLeavesApplicationAliveAndPeerCloseIsAcknowledgedOnce()
    {
        using var deadline = new CancellationTokenSource(TestDeadline);
        CancellationToken token = deadline.Token;
        using var host = System.Security.Cryptography.ECDsa.Create(ECCurve.NamedCurves.nistP256);
        TaskCompletionSource<Application> opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = SshApplicationServer.Listen(Options(host), session => opened.TrySetResult(new(session)));
        using var client = new Client(host);
        await client.AuthenticateAsync(server, new("user", "correct"), token);
        await client.OpenAsync(40, 5, token);
        Application app = await opened.Task.WaitAsync(token);
        await client.WaitForOutputAsync(text => text.Contains("user@40x5: ready", StringComparison.Ordinal), token);
        await Assert.ThrowsExactlyAsync<SshChannelException>(() => client.Ssh.OpenChannelAsync("direct-tcpip", token));
        await Assert.ThrowsExactlyAsync<SshChannelException>(() => client.Ssh.OpenChannelAsync(token));
        await client.SendAsync("x"u8.ToArray(), token);
        await app.WaitForFrameAsync(frame => frame.ToPlainText().Contains(": x", StringComparison.Ordinal), token);
        Assert.IsFalse(client.Ssh.ReceivedCloses.Reader.TryRead(out _), "OPEN_FAILURE must not be followed by CHANNEL_CLOSE.");

        uint channelId = client.Terminal!.ChannelId;
        await client.Terminal.CloseAsync(token);
        Assert.AreEqual(channelId, await client.Ssh.ReceivedCloses.Reader.ReadAsync(token));
        await app.AssertTeardownAsync(token);
        await client.ConnectionClosed.Task.WaitAsync(token);
        Assert.IsFalse(client.Ssh.ReceivedCloses.Reader.TryRead(out _));
    }

    [TestMethod]
    public async Task StartupTimeoutAndServerStopJoinAnAlreadyRunningPasswordPolicy()
    {
        using var deadline = new CancellationTokenSource(TestDeadline);
        CancellationToken token = deadline.Token;
        using var host = System.Security.Cryptography.ECDsa.Create(ECCurve.NamedCurves.nistP256);
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int attempts = 0, mounts = 0;
        await using var server = SshApplicationServer.Listen(Options(host) with
        {
            MaxConnections = 1,
            StartupTimeout = TimeSpan.FromSeconds(2),
            AuthenticatePassword = (_, _) =>
            {
                Interlocked.Increment(ref attempts);
                entered.TrySetResult();
                release.Task.WaitAsync(token).GetAwaiter().GetResult();
                return true;
            },
        }, _ => Interlocked.Increment(ref mounts));
        using var client = new Client(host);
        Task<bool> authentication = client.TryAuthenticateAsync(server, new("user", "correct"), token);
        try
        {
            await entered.Task.WaitAsync(token);
            try { Assert.IsFalse(await authentication.WaitAsync(token)); }
            catch (SshConnectionException) { /* The server closes the timed-out transport. */ }

            using TcpClient replacement = new();
            await replacement.ConnectAsync(server.LocalEndPoint, token);
            Assert.AreEqual(0, await replacement.GetStream().ReadAsync(new byte[1], token),
                "The slot must remain occupied until the admitted policy returns.");
            Task stopped = server.StopAsync();
            Assert.IsFalse(stopped.IsCompleted);
            release.TrySetResult();
            await stopped.WaitAsync(token);
            Assert.AreEqual(1, Volatile.Read(ref attempts));
            Assert.AreEqual(0, Volatile.Read(ref mounts));
        }
        finally { release.TrySetResult(); }
    }

    [TestMethod]
    public async Task SendWindowAppliesQueuedCreditOnlyWhenTheSenderReserves()
    {
        using var deadline = new CancellationTokenSource(TestDeadline);
        CancellationToken token = deadline.Token;
        List<uint> applied = [];
        Task Apply(uint bytes) { applied.Add(bytes); return Task.CompletedTask; }
        SshSendWindow window = new(10);

        Assert.AreEqual(6, await window.ReserveAsync(6, Apply, token));
        window.Add(5);
        window.Add(7);
        Assert.IsEmpty(applied, "The receive loop must not touch the library's window.");
        Assert.AreEqual(16, await window.ReserveAsync(100, Apply, token));
        CollectionAssert.AreEqual(new[] { 12u }, applied);

        Task<int> waiting = window.ReserveAsync(100, Apply, token);
        Assert.IsFalse(waiting.IsCompleted);
        window.Add(3);
        Assert.AreEqual(3, await waiting.WaitAsync(token));

        window.Add(uint.MaxValue);
        window.Add(uint.MaxValue);
        Assert.AreEqual(1, await window.ReserveAsync(1, Apply, token));
        CollectionAssert.AreEqual(new[] { 12u, 3u, uint.MaxValue }, applied);

        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task<int> abandoned = new SshSendWindow(0).ReserveAsync(1, Apply, canceled.Token);
        canceled.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => abandoned);
    }

    [TestMethod]
    public async Task ConcurrentWindowUpdatesNeverLoseSendCredit()
    {
        const int window = 4096, grant = 8, streamed = 128 * 1024;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        CancellationToken token = deadline.Token;
        using var host = System.Security.Cryptography.ECDsa.Create(ECCurve.NamedCurves.nistP256);
        TaskCompletionSource<Application> opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = SshApplicationServer.Listen(Options(host), session => opened.TrySetResult(new(session)));
        using var client = new Client(host, receiveWindow: window);
        await client.AuthenticateAsync(server, new("user", "correct"), token);
        await client.OpenAsync(40, 5, token);
        Application app = await opened.Task.WaitAsync(token);
        await app.WaitForFrameAsync(frame => frame.Width == 40, token); // Raw writes need an active terminal.
        CliRenderer renderer = app.Session.Renderer;

        // Small grants keep the server's receive loop updating the window while it sends.
        int granted = 0;
        using var stopGranting = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task granting = Task.Run(async () =>
        {
            while (!stopGranting.IsCancellationRequested)
            {
                if (client.BytesReceived - granted < grant) { await Task.Yield(); continue; }
                await client.Ssh.GrantWindowAsync(client.Terminal!.RemoteChannelId, grant, token);
                granted += grant;
            }
        }, token);
        byte[] chunk = Enumerable.Repeat((byte)'w', 1024).ToArray();
        for (int written = 0; written < streamed; written += chunk.Length)
        {
            await client.WaitForBytesAsync(written - (64 * 1024), token);
            await renderer.InvokeAsync(() => renderer.Context.Session.Write(chunk)).WaitAsync(token);
        }
        await client.WaitForBytesAsync(streamed, token);
        stopGranting.Cancel();
        await granting.WaitAsync(token);

        // The server must now be able to send exactly the credit it still holds.
        for (int i = 0; i < 2 * window / chunk.Length; i++)
            await renderer.InvokeAsync(() => renderer.Context.Session.Write(chunk)).WaitAsync(token);
        await client.WaitForBytesAsync(window + granted, token);
        Assert.IsFalse(await client.Terminal!.RequestAsync(new ChannelRequestMessage { RequestType = "probe", WantReply = true }, token));
        Assert.AreEqual(window + granted, client.BytesReceived);
        client.DropSocket();
        await app.AssertTeardownAsync(token);
    }

    [TestMethod]
    public async Task PeerCanStartKeyExchangesBeforeTheServer()
    {
        using var deadline = new CancellationTokenSource(TestDeadline);
        CancellationToken token = deadline.Token;
        using var host = System.Security.Cryptography.ECDsa.Create(ECCurve.NamedCurves.nistP256);
        TaskCompletionSource<Application> opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = SshApplicationServer.Listen(Options(host), session => opened.TrySetResult(new(session)));
        using var client = new Client(host);
        await client.AuthenticateAsync(server, new("user", "correct"), token);
        await client.OpenAsync(40, 5, token);
        Application app = await opened.Task.WaitAsync(token);
        foreach (string key in new[] { "a", "b", "c" })
        {
            Task exchanged = client.Ssh.ExchangeKeysOnNextMessageAsync();
            await client.SendAsync(Encoding.ASCII.GetBytes(key), token);
            await app.WaitForFrameAsync(frame => frame.ToPlainText().Contains($": {key}", StringComparison.Ordinal), token);
            await exchanged.WaitAsync(token);
        }
        app.Session.End();
        await app.AssertTeardownAsync(token);
        Assert.AreEqual(0u, (await client.Closed.Task.WaitAsync(token)).ExitStatus);
    }

    [TestMethod]
    public async Task UnfinishedPeerKeyExchangeEndsTheSession()
    {
        using var deadline = new CancellationTokenSource(TestDeadline);
        CancellationToken token = deadline.Token;
        using var host = System.Security.Cryptography.ECDsa.Create(ECCurve.NamedCurves.nistP256);
        TaskCompletionSource<Application> opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = SshApplicationServer.Listen(Options(host) with { OutputTimeout = TimeSpan.FromSeconds(1) },
            session => opened.TrySetResult(new(session)));
        using var client = new Client(host);
        await client.AuthenticateAsync(server, new("user", "correct"), token);
        await client.OpenAsync(40, 5, token);
        Application app = await opened.Task.WaitAsync(token);
        await client.WaitForOutputAsync(text => text.Contains("ready", StringComparison.Ordinal), token);
        // Output caught behind the exchange would end the session through its own deadline.
        for (bool busy = true; busy; await Task.Delay(10, token))
            await app.Session.Renderer.InvokeAsync(() => { busy = app.Session.Renderer.Context.Session.OutputWork.InFlight; }).WaitAsync(token);
        TaskCompletionSource<SshDisconnectReason> disconnected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Ssh.Closed += (_, args) => disconnected.TrySetResult(args.Reason);
        client.Ssh.AbandonExchanges = true;
        _ = client.Ssh.ExchangeKeysOnNextMessageAsync();
        Assert.IsFalse(await client.Terminal!.RequestAsync(new ChannelRequestMessage { RequestType = "probe", WantReply = true }, token));
        Assert.AreEqual(SshDisconnectReason.KeyExchangeFailed, await disconnected.Task.WaitAsync(token));
        await app.AssertTeardownAsync(token);
    }

    [TestMethod]
    public async Task UnauthenticatedPeerCannotStartAnotherKeyExchange()
    {
        using var deadline = new CancellationTokenSource(TestDeadline);
        CancellationToken token = deadline.Token;
        using var host = System.Security.Cryptography.ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var server = SshApplicationServer.Listen(Options(host) with { StartupTimeout = TimeSpan.FromMinutes(1) }, _ => { });
        using var client = new Client(host);
        _ = client.Ssh.ExchangeKeysOnNextMessageAsync(afterAuthenticationStarts: true);
        try { Assert.IsFalse(await client.TryAuthenticateAsync(server, new("user", "wrong"), token)); }
        catch (SshConnectionException) { /* The server may disconnect before it answers the attempt. */ }
        await client.ConnectionClosed.Task.WaitAsync(token);
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Linux)]
    [SupportedOSPlatform("linux")]
    public async Task OpenSshWithSmallRekeyLimitStaysConnected()
    {
        const int screens = 60;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        CancellationToken token = deadline.Token;
        using var host = System.Security.Cryptography.ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var clientKey = System.Security.Cryptography.ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var publicKey = new SshEcdsa.KeyPair();
        publicKey.ImportParameters(clientKey.ExportParameters(false));
        DirectoryInfo work = Directory.CreateTempSubdirectory("opentui-ssh-");
        try
        {
            string identity = Path.Combine(work.FullName, "client"), knownHosts = Path.Combine(work.FullName, "known_hosts");
            await File.WriteAllTextAsync(identity, clientKey.ExportECPrivateKeyPem() + "\n", token);
            File.SetUnixFileMode(identity, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            await using var server = SshApplicationServer.Listen(Options(host) with
            {
                AuthorizedKeys = [$"{publicKey.KeyAlgorithmName} {Convert.ToBase64String(publicKey.GetPublicKeyBytes().ToArray())}"],
            }, session =>
            {
                CliRenderer renderer = session.Renderer;
                TextRenderable text = new(renderer.Context) { Content = "ready" };
                renderer.Root.Add(text);
                int screen = 0;
                renderer.KeyDown += (_, key) =>
                {
                    if (key.Key == "q") { session.End(); return; }
                    // Repaint every cell so each key costs a full screen of output.
                    screen++;
                    string row = new((char)('A' + (screen % 26)), renderer.Width);
                    text.Content = $"<{screen}>\n" + string.Join('\n', Enumerable.Repeat(row, renderer.Height - 1));
                };
            });
            await File.WriteAllTextAsync(knownHosts, $"[127.0.0.1]:{server.LocalEndPoint.Port} {server.HostPublicKey}\n", token);

            ProcessStartInfo start = new("ssh") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string argument in new[]
            {
                "-F", "/dev/null", "-tt", "-v", "-i", identity, "-p", $"{server.LocalEndPoint.Port}",
                "-o", "BatchMode=yes", "-o", "IdentitiesOnly=yes", "-o", "IdentityAgent=none", "-o", "StrictHostKeyChecking=yes",
                "-o", $"UserKnownHostsFile={knownHosts}", "-o", "GlobalKnownHostsFile=/dev/null", "-o", "RekeyLimit=16K", "demo@127.0.0.1",
            }) start.ArgumentList.Add(argument);
            using Process ssh = Process.Start(start)!;
            try
            {
                Task<string> log = ssh.StandardError.ReadToEndAsync(token);
                StringBuilder output = new();
                char[] buffer = new char[4096];
                async Task WaitForAsync(string text)
                {
                    while (!output.ToString().Contains(text, StringComparison.Ordinal))
                    {
                        int count = await ssh.StandardOutput.ReadAsync(buffer, token);
                        if (count == 0) Assert.Fail($"OpenSSH disconnected before '{text}'.\n{await log}");
                        output.Append(buffer, 0, count);
                    }
                    output.Clear();
                }

                await WaitForAsync("ready");
                for (int screen = 1; screen <= screens; screen++)
                {
                    await ssh.StandardInput.WriteAsync("x".AsMemory(), token);
                    await ssh.StandardInput.FlushAsync(token);
                    await WaitForAsync(new string((char)('A' + (screen % 26)), 40));
                }
                await ssh.StandardInput.WriteAsync("q".AsMemory(), token);
                await ssh.StandardInput.FlushAsync(token);
                await ssh.StandardOutput.ReadToEndAsync(token);
                await ssh.WaitForExitAsync(token);
                string diagnostics = await log;
                // The process exit code also depends on whether OpenSSH can still write its final
                // disconnect after the server closes TCP, so check the channel's exit status instead.
                Assert.Contains("rtype exit-status", diagnostics);
                int exchanges = diagnostics.Split("SSH2_MSG_NEWKEYS received").Length - 1;
                Assert.IsGreaterThan(3, exchanges, diagnostics);
            }
            finally
            {
                if (!ssh.HasExited) ssh.Kill();
            }
        }
        finally { work.Delete(recursive: true); }
    }

    private static SshServerOptions Options(System.Security.Cryptography.ECDsa host) => new()
    {
        EndPoint = new(IPAddress.Loopback, 0), HostKeyPem = host.ExportECPrivateKeyPem(),
        AuthenticatePassword = (_, password) => password == "correct",
    };

    private static TextRenderable Mount(CliRenderer renderer, string name)
    {
        string value = "ready";
        TextRenderable text = new(renderer.Context) { Content = $"{name}@{renderer.Width}x{renderer.Height}: {value}" };
        renderer.Root.Add(text);
        renderer.Resized += (_, size) => text.Content = $"{name}@{size.Width}x{size.Height}: {value}";
        renderer.KeyDown += (_, key) =>
        {
            if (key.Text is null) return;
            value = key.Text;
            text.Content = $"{name}@{renderer.Width}x{renderer.Height}: {value}";
        };
        return text;
    }

    private static string Fingerprint(byte[] key) => "SHA256:" + Convert.ToBase64String(SHA256.HashData(key)).TrimEnd('=');

    private sealed class Application
    {
        internal readonly SshApplicationSession Session;
        internal readonly TextRenderable Text;
        internal readonly int OwnerThread = Environment.CurrentManagedThreadId;
        internal readonly bool Remote;
        internal readonly TerminalSize InitialSize;
        internal readonly Channel<CellFrame> Presented = Channel.CreateUnbounded<CellFrame>();
        private readonly List<int> closingThreads = [];

        internal Application(SshApplicationSession session)
        {
            Session = session;
            Remote = session.Renderer.Capabilities.Remote;
            InitialSize = new(session.Renderer.Width, session.Renderer.Height);
            Text = Mount(session.Renderer, session.Identity.Username);
            session.Renderer.FrameRendered += (_, _) => Presented.Writer.TryWrite(session.Renderer.CaptureFrame());
            session.Closing += () => closingThreads.Add(Environment.CurrentManagedThreadId);
        }

        internal async Task<CellFrame> WaitForFrameAsync(Func<CellFrame, bool> condition, CancellationToken token)
        {
            while (true)
            {
                CellFrame frame = await Presented.Reader.ReadAsync(token);
                if (condition(frame)) return frame;
            }
        }

        internal async Task AssertTeardownAsync(CancellationToken token)
        {
            await Session.Completion.WaitAsync(token);
            Assert.IsTrue(Session.Stopping.IsCancellationRequested);
            CollectionAssert.AreEqual(new[] { OwnerThread }, closingThreads);
            Assert.IsTrue(Session.Renderer.Context.IsDisposed);
            Assert.IsTrue(Text.IsDisposed);
            Assert.IsTrue(Session.Renderer.Context.Session.IsDestroyed);
            var owner = Session.Renderer.Context.ResourceContext.Native.State;
            Assert.IsTrue(owner.IsNativeDestroyed);
            Assert.IsTrue(owner.ThreadExited.IsCompletedSuccessfully);
        }
    }

    private sealed class Client : IDisposable
    {
        private readonly TcpClient tcp = new() { NoDelay = true };
        private readonly uint receiveWindow;
        private readonly List<byte> received = [];
        private readonly Channel<bool> outputChanged = Channel.CreateBounded<bool>(1);
        internal ObservedClientSession Ssh { get; } = new();
        internal SshChannel? Terminal { get; private set; }
        internal TaskCompletionSource WindowFull { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ConnectionClosed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<Microsoft.DevTunnels.Ssh.Events.SshChannelClosedEventArgs> Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal string Transcript { get { lock (received) return Encoding.UTF8.GetString(received.ToArray()); } }
        internal int BytesReceived { get { lock (received) return received.Count; } }

        internal Client(System.Security.Cryptography.ECDsa expectedHost, uint receiveWindow = SshChannel.DefaultMaxWindowSize)
        {
            this.receiveWindow = receiveWindow;
            Ssh.Closed += (_, _) => ConnectionClosed.TrySetResult();
            ECParameters expected = expectedHost.ExportParameters(false);
            // Compare against the locally generated key, independently of what the listener reports.
            using var publicKey = new SshEcdsa.KeyPair();
            publicKey.ImportParameters(expected);
            byte[] expectedBytes = publicKey.GetPublicKeyBytes().ToArray();
            Ssh.Authenticating += (_, args) => args.AuthenticationTask = Task.FromResult<ClaimsPrincipal?>(
                args.PublicKey!.GetPublicKeyBytes().ToArray().AsSpan().SequenceEqual(expectedBytes) ? new ClaimsPrincipal() : null);
        }

        internal async Task<bool> TryAuthenticateAsync(SshApplicationServer server, SshClientCredentials credentials, CancellationToken token)
        {
            await tcp.ConnectAsync(server.LocalEndPoint, token);
            await Ssh.ConnectAsync(tcp.GetStream(), token);
            return await Ssh.AuthenticateAsync(credentials, token);
        }

        internal async Task AuthenticateAsync(SshApplicationServer server, SshClientCredentials credentials, CancellationToken token) =>
            Assert.IsTrue(await TryAuthenticateAsync(server, credentials, token));

        internal async Task OpenAsync(uint width, uint height, CancellationToken token, bool startShell = true)
        {
            Terminal = await Ssh.OpenChannelAsync(new ChannelOpenMessage
            {
                ChannelType = SshChannel.SessionChannelType,
                MaxWindowSize = receiveWindow,
                MaxPacketSize = Math.Min(SshChannel.DefaultMaxPacketSize, receiveWindow),
            }, initialRequest: null, cancellation: token);
            Terminal.DataReceived += (_, data) =>
            {
                if (data.Count == 0) return;
                lock (received)
                {
                    received.AddRange(data);
                    if (received.Count == receiveWindow) WindowFull.TrySetResult();
                }
                outputChanged.Writer.TryWrite(true);
                if (receiveWindow == SshChannel.DefaultMaxWindowSize) Terminal.AdjustWindow((uint)data.Count);
            };
            Terminal.Closed += (_, args) => Closed.TrySetResult(args);
            Assert.IsTrue(await Terminal.RequestAsync(new TerminalRequestMessage
            {
                WantReply = true, Term = "xterm-256color", Columns = width, Rows = height,
            }, token));
            if (startShell) await StartShellAsync(token);
        }

        internal async Task StartShellAsync(CancellationToken token) => Assert.IsTrue(await Terminal!.RequestAsync(new ShellRequestMessage { WantReply = true }, token));

        internal Task SendAsync(byte[] bytes, CancellationToken token) => Terminal!.SendAsync(SshBuffer.From(bytes), token);

        internal async Task ResizeAsync(uint width, uint height, CancellationToken token) =>
            Assert.IsTrue(await Terminal!.RequestAsync(new WindowChange(width, height), token));

        internal async Task WaitForOutputAsync(Func<string, bool> condition, CancellationToken token)
        {
            while (!condition(Transcript)) await outputChanged.Reader.ReadAsync(token);
        }

        internal async Task WaitForBytesAsync(int count, CancellationToken token)
        {
            while (BytesReceived < count) await outputChanged.Reader.ReadAsync(token);
        }

        internal void DropSocket() => tcp.Dispose();

        public void Dispose() { Ssh.Dispose(); tcp.Dispose(); }
    }

    private sealed class ObservedClientSession() : SshClientSession(SshSessionConfiguration.Default, new TraceSource("Loopback SSH client", SourceLevels.Off))
    {
        private TaskCompletionSource? keysExchanged;
        private volatile bool startExchange, waitForAuthentication;
        internal bool AbandonExchanges { get; set; }
        internal Channel<uint> ReceivedCloses { get; } = Channel.CreateUnbounded<uint>();

        internal Task ExchangeKeysOnNextMessageAsync(bool afterAuthenticationStarts = false)
        {
            waitForAuthentication = afterAuthenticationStarts;
            keysExchanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
            startExchange = true;
            return keysExchanged.Task;
        }

        internal Task GrantWindowAsync(uint recipient, uint bytes, CancellationToken token) =>
            new OutboundMessages(this).SendAsync(new ChannelWindowAdjustMessage { RecipientChannel = recipient, BytesToAdd = bytes }, token);

        protected override async Task HandleMessageAsync(SshMessage message, CancellationToken cancellation)
        {
            if (message is ChannelCloseMessage close) ReceivedCloses.Writer.TryWrite(close.RecipientChannel);
            if (AbandonExchanges && message.MessageType == PeerKeyExchange.InitMessageType) return;
            await base.HandleMessageAsync(message, cancellation);
            if (message.MessageType == PeerKeyExchange.NewKeysMessageType) keysExchanged?.TrySetResult();
            if (!startExchange || (waitForAuthentication && message is not (ServiceAcceptMessage or AuthenticationMessage))) return;
            startExchange = false;
            await PeerKeyExchange.StartAsync(this, cancellation);
        }

        private sealed class OutboundMessages(SshSession session) : Microsoft.DevTunnels.Ssh.Services.SshService(session)
        {
            internal Task SendAsync(SshMessage message, CancellationToken token) => SendMessageAsync(message, token);
        }
    }

    private sealed class WindowChange : ChannelRequestMessage
    {
        private readonly uint width, height;

        internal WindowChange(uint width, uint height)
        {
            this.width = width;
            this.height = height;
            RequestType = "window-change";
            WantReply = true;
        }

        protected override void OnWrite(ref SshDataWriter writer)
        {
            base.OnWrite(ref writer);
            writer.Write(width);
            writer.Write(height);
            writer.Write(0u);
            writer.Write(0u);
        }
    }
}
