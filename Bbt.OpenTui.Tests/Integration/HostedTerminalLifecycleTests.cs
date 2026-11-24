using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class HostedTerminalLifecycleTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [TestMethod]
    public async Task SuspensionWaitsForDeliveryAndQuiescesInputAndFrames()
    {
        List<byte> delivered = [];
        TaskCompletionSource blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool writable = true;
        await using HostedRuntimeDriver driver = new(terminal: true, output: SessionOutput.ToWriter(bytes =>
        {
            if (!writable) { blocked.TrySetResult(); return 0; }
            delivered.AddRange(bytes.ToArray());
            return bytes.Length;
        }));
        CliRenderer host = driver.Host;
        NativeSession session = host.Context.Session;
        Assert.ThrowsExactly<InvalidOperationException>(() => session.Write("before lease"u8));
        Assert.ThrowsExactly<InvalidOperationException>(() => session.SetupTerminal());
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => host.SuspendAsync());
        List<string> keys = [];
        host.KeyDown += (_, key) => keys.Add(key.Key);
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            writable = false;
            delivered.Clear();
        });
        using CancellationTokenSource waiter = new();
        Task cancelledWaiter = host.SuspendAsync(waiter.Token);
        await blocked.Task.WaitAsync(Timeout);
        Task suspension = host.SuspendAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => host.ResumeAsync());
        waiter.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => cancelledWaiter);
        Assert.IsFalse(suspension.IsCompleted);
        Assert.IsTrue(driver.InputRaw);
        Assert.AreEqual(TerminalState.Suspending, session.TerminalState);
        long elapsed = driver.Clock.GetTimestamp();
        await driver.DispatchAsync(() => { writable = true; session.NotifyWritable(); });
        await driver.SettleTerminalTransitionAsync(suspension);
        Assert.AreEqual(TimeSpan.FromMilliseconds(20), driver.Clock.GetElapsedTime(elapsed));
        Assert.IsFalse(driver.InputRaw);
        Assert.IsFalse(driver.InputDisposed);
        await host.SuspendAsync();
        Assert.AreEqual(1, Count(Encoding.UTF8.GetString(delivered.ToArray()), "\x1b[?1049l"));
        Assert.ThrowsExactly<InvalidOperationException>(() => session.Write("while suspended"u8));
        int frames = driver.Attempts.Count;
        await driver.DispatchAsync(() => { host.Start(); host.RequestRender(); host.UseMouse = false; });
        await driver.InputAsync("old");
        await driver.AdvanceAsync(TimeSpan.FromSeconds(1));
        Assert.AreEqual(0, keys.Count);
        Assert.AreEqual(frames, driver.Attempts.Count);
        await host.ResumeAsync().WaitAsync(Timeout);
        await host.ResumeAsync().WaitAsync(Timeout);
        Assert.IsTrue(driver.InputRaw);
        Assert.AreEqual(TerminalState.Active, session.TerminalState);
        await driver.InputAsync("x");
        CollectionAssert.AreEqual(new[] { "x" }, keys);
        await driver.StopAsync();
        Assert.AreEqual(TerminalState.Restored, session.TerminalState);
        Assert.IsTrue(driver.InputDisposed);
    }

    [TestMethod]
    public async Task StopRevokesUnsentSetupAndDoesNotReleaseAcceptedStreamFlush()
    {
        await using HostedRuntimeDriver unpumped = new(terminal: true);
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();
        await unpumped.RunWithCancellationAsync(cancelled.Token).WaitAsync(Timeout);
        Assert.IsFalse(unpumped.InputRaw);
        Assert.AreEqual(TerminalState.Uninitialized, unpumped.Host.Context.Session.TerminalState);
        CollectionAssert.AreEqual(Array.Empty<byte>(), unpumped.Host.Context.Session.GetMemoryOutput());
        Assert.ThrowsExactly<InvalidOperationException>(() => unpumped.Host.Context.Session.Write("stale"u8));

        using PendingFlush stream = new();
        await using HostedRuntimeDriver driver = new(terminal: true, output: SessionOutput.ToStream(stream));
        Task run = driver.RunAsync();
        try
        {
            await stream.Entered.Task.WaitAsync(Timeout);
            Assert.IsTrue(driver.InputRaw);
            driver.Host.Context.Session.CancelTransport();
            await driver.Host.Context.ResourceContext.InvokeAsync(() => { });
            Assert.IsFalse(run.IsCompleted);
            Assert.IsFalse(driver.InputDisposed);
        }
        finally { stream.Release.TrySetResult(); }
        await driver.JoinAsync();
        Assert.IsTrue(driver.InputDisposed);
        Assert.AreEqual(TerminalState.Cancelled, driver.Host.Context.Session.TerminalState);
        Assert.AreEqual(1, stream.FlushCount, "No old suffix or restoration may be delivered after revocation");
    }

    [TestMethod]
    public async Task OwnerCallbackCanQueueSuspendAndStopWinsWithoutReacquiringInput()
    {
        await using HostedRuntimeDriver driver = new(terminal: true);
        await driver.StartAsync();
        Task? suspend = null;
        await driver.DispatchAsync(() =>
        {
            suspend = driver.Host.SuspendAsync();
            Assert.IsFalse(suspend.IsCompleted);
            Assert.ThrowsExactly<InvalidOperationException>(() => driver.Host.DisposeAsync());
            driver.Host.Stop();
        });
        await Assert.ThrowsAsync<OperationCanceledException>(() => suspend!);
        await driver.JoinAsync();
        Assert.IsTrue(driver.InputDisposed);
        Assert.AreEqual(TerminalState.Restored, driver.Host.Context.Session.TerminalState);
        await driver.Host.DisposeAsync();
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => driver.Host.ResumeAsync());
    }

    [TestMethod]
    public async Task ResumeFencesMouseCorrectionAndCancellationDoesNotReleaseTheFence()
    {
        List<byte> output = [];
        bool block = false;
        TaskCompletionSource blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using HostedRuntimeDriver driver = new(terminal: true, output: SessionOutput.ToWriter(bytes =>
        {
            if (block && bytes.IndexOf("\x1b[?1000l"u8) >= 0) { blocked.TrySetResult(); return 0; }
            output.AddRange(bytes.ToArray());
            return bytes.Length;
        }));
        await driver.StartAsync();
        await driver.SettleTerminalTransitionAsync(driver.Host.SuspendAsync());
        await driver.DispatchAsync(() => { block = true; output.Clear(); driver.Host.UseMouse = false; });
        using CancellationTokenSource cancel = new();
        Task cancelled = driver.Host.ResumeAsync(cancel.Token);
        NativeSession session = driver.Host.Context.Session;
        try
        {
            await blocked.Task.WaitAsync(Timeout);
            Task resume = driver.Host.ResumeAsync();
            await driver.DispatchAsync(() => { });
            Assert.AreEqual(TerminalState.Active, session.TerminalState);
            Assert.IsFalse(resume.IsCompleted);
            cancel.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => session.CloseAsync(Timeout).AsTask());
            Assert.ThrowsExactly<InvalidOperationException>(session.DropOutput);
            Assert.ThrowsExactly<InvalidOperationException>(() => session.PumpProcessExit());
            Assert.ThrowsExactly<InvalidOperationException>(driver.Host.Context.Dispose);
            await driver.DispatchAsync(() => { block = false; session.NotifyWritable(); });
            await resume.WaitAsync(Timeout);
            string wire = Encoding.ASCII.GetString(output.ToArray());
            Assert.IsTrue(wire.Contains("\x1b[?1000h", StringComparison.Ordinal));
            Assert.IsTrue(wire.Contains("\x1b[?1000l", StringComparison.Ordinal));
        }
        finally { if (!session.IsDestroyed) { block = false; session.NotifyWritable(); } }
    }

    [TestMethod]
    public async Task SuspendEndsCaptureAndHoverUntilFreshPointerInput()
    {
        await using HostedRuntimeDriver driver = new(terminal: true);
        CliRenderer host = driver.Host;
        BoxRenderable box = new(host.Context) { Layout = new() { Width = 8, Height = 2 } };
        host.Root.Add(box);
        List<PointerEventKind> routed = [];
        box.PointerOver += (_, e) => routed.Add(e.Kind);
        box.PointerOut += (_, e) => routed.Add(e.Kind);
        box.PointerDragEnd += (_, e) => { Assert.IsNull(host.Context.Captured); routed.Add(e.Kind); };
        box.PointerUp += (_, e) => routed.Add(e.Kind);
        box.PointerDrop += (_, e) => routed.Add(e.Kind);
        await driver.StartAsync();
        await driver.InputAsync("\x1b[<0;1;1M\x1b[<32;2;1M");
        Assert.AreSame(box, await driver.ReadAsync(() => host.Context.Captured));
        await driver.SettleTerminalTransitionAsync(host.SuspendAsync());
        Assert.IsNull(await driver.ReadAsync(() => host.Context.Captured));
        CollectionAssert.AreEqual(new[] { PointerEventKind.Over, PointerEventKind.DragEnd, PointerEventKind.Out }, routed);
        await host.ResumeAsync().WaitAsync(Timeout);
        await driver.AdvanceAsync();
        Assert.HasCount(3, routed, "A new presentation must not re-hit the stale pointer coordinates");
        await driver.InputAsync("\x1b[<35;2;1M");
        Assert.AreEqual(PointerEventKind.Over, routed[^1]);
    }

    [TestMethod]
    public async Task RevocationFromFrameCallbackAbandonsAttemptWithoutFaultingRun()
    {
        await using HostedRuntimeDriver driver = new(terminal: true);
        driver.Host.AddFrameCallback(_ => driver.Host.Context.Session.CancelTransport());
        await driver.RunAsync().WaitAsync(Timeout);
        Assert.IsEmpty(driver.Attempts);
        Assert.IsTrue(driver.InputDisposed);
        Assert.AreEqual(TerminalState.Cancelled, driver.Host.Context.Session.TerminalState);
    }

    [TestMethod]
    public async Task RevocationDoesNotSwallowAnApplicationHandlerFailure()
    {
        await using HostedRuntimeDriver driver = new(terminal: true);
        InvalidOperationException marker = new("application handler");
        driver.Host.KeyDown += (_, _) => { driver.Host.Context.Session.CancelTransport(); throw marker; };
        await driver.StartAsync();
        Exception error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => driver.InputAsync("ab"));
        Assert.AreSame(marker, error);
        Assert.IsTrue(driver.InputDisposed);
    }

    [TestMethod]
    public async Task CancelledBeforeSetupOwnedTerminalStillRejectsBorrowersWithOwnerParked()
    {
        await using HostedRuntimeDriver driver = new(terminal: true);
        RenderContext scene = driver.Host.Context;
        using Renderer renderer = new(scene.Session);
        await using CliRenderer other = new(renderer, scene), third = new(renderer, scene);
        Assert.ThrowsExactly<InvalidOperationException>(() => other.RunAsync());
        Assert.ThrowsExactly<InvalidOperationException>(() => scene.Session.ClaimHostTerminal(new object()));
        using CancellationTokenSource cancel = new();
        cancel.Cancel();
        await driver.RunWithCancellationAsync(cancel.Token).WaitAsync(Timeout);
        Assert.AreEqual(TerminalState.Uninitialized, scene.Session.TerminalState);
        TaskCompletionSource parked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim unpark = new();
        Task owner = scene.ResourceContext.InvokeAsync(() =>
        {
            parked.SetResult();
            Assert.IsTrue(unpark.Wait(Timeout));
        });
        Task dispose;
        try
        {
            await parked.Task.WaitAsync(Timeout);
            Assert.ThrowsExactly<InvalidOperationException>(() => other.RunAsync());
            dispose = driver.Host.DisposeAsync().AsTask();
            Assert.AreSame(dispose, driver.Host.DisposeAsync().AsTask());
            Assert.ThrowsExactly<InvalidOperationException>(() => third.RunAsync());
        }
        finally { unpark.Set(); }
        await owner.WaitAsync(Timeout);
        await dispose.WaitAsync(Timeout);
        Assert.IsTrue(scene.Session.IsDestroyed);
    }

    [TestMethod]
    public void SessionAdmissionOnlyReleasesTheMatchingRunAndNeverCallerClose()
    {
        using NativeSession session = new(8, 2);
        object first = new(), successor = new(), third = new();
        Assert.IsTrue(session.TryAcquireHost(first));
        session.ReleaseHost(third);
        Assert.IsFalse(session.TryAcquireHost(successor));
        session.ReleaseHost(first);
        Assert.IsTrue(session.TryAcquireHost(successor));
        session.ReleaseHost(first);
        session.ReleaseHost(first);
        Assert.IsFalse(session.TryAcquireHost(third));
        Assert.ThrowsExactly<InvalidOperationException>(session.AdmitCallerClose);
        session.ReleaseHost(successor);
        session.AdmitCallerClose();
        session.ReleaseHost(successor);
        Assert.IsFalse(session.TryAcquireHost(third));
    }

    [TestMethod]
    public async Task ResumeFencesModeChangesMadeByTheResizeCallback()
    {
        bool blockResume = false, blockDisable = false, blockEnable = false;
        bool disableDelivered = false;
        TaskCompletionSource resumeBlocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource disableBlocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource enableBlocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource enableDelivered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using HostedRuntimeDriver driver = new(terminal: true, output: SessionOutput.ToWriter(bytes =>
        {
            if (blockResume) { resumeBlocked.TrySetResult(); return 0; }
            if (bytes.IndexOf("\x1b[?1000l"u8) >= 0)
            {
                if (blockDisable) { disableBlocked.TrySetResult(); return 0; }
                if (disableBlocked.Task.IsCompleted) disableDelivered = true;
            }
            if (disableDelivered && bytes.IndexOf("\x1b[?1000h"u8) >= 0)
            {
                if (blockEnable) { enableBlocked.TrySetResult(); return 0; }
                enableDelivered.TrySetResult();
            }
            return bytes.Length;
        }));
        NativeSession session = driver.Host.Context.Session;
        await driver.StartAsync();
        await driver.SettleTerminalTransitionAsync(driver.Host.SuspendAsync());
        List<TerminalSize> resizes = [];
        List<string> keys = [];
        driver.Host.Resized += (_, size) =>
        {
            resizes.Add(size);
            if (size == new TerminalSize(22, 4))
            {
                driver.Host.Resize(24, 5);
                driver.Host.UseMouse = false;
            }
            else driver.Host.UseMouse = true;
        };
        driver.Host.KeyDown += (_, key) => keys.Add(key.Key);
        try
        {
            await driver.DispatchAsync(() => blockResume = blockDisable = blockEnable = true);
            Task resume = driver.Host.ResumeAsync();
            await resumeBlocked.Task.WaitAsync(Timeout);
            await driver.ResizeAsync(22, 4);
            Assert.IsEmpty(resizes);
            await driver.DispatchAsync(() => { blockResume = false; session.NotifyWritable(); });
            await disableBlocked.Task.WaitAsync(Timeout);
            await driver.InputAsync("x");
            Assert.IsFalse(resume.IsCompleted);
            Assert.IsEmpty(keys);
            CollectionAssert.AreEqual(new[] { new TerminalSize(22, 4) }, resizes);
            await driver.DispatchAsync(() => { blockDisable = false; session.NotifyWritable(); });
            await enableBlocked.Task.WaitAsync(Timeout);
            await driver.InputAsync("x");
            Assert.IsFalse(resume.IsCompleted);
            Assert.IsEmpty(keys);
            TerminalSize[] expected = [new(22, 4), new(24, 5)];
            CollectionAssert.AreEqual(expected, resizes);
            await driver.DispatchAsync(() => { blockEnable = false; session.NotifyWritable(); });
            await resume.WaitAsync(Timeout);
            Assert.IsTrue(enableDelivered.Task.IsCompletedSuccessfully);
            await driver.InputAsync("y");
            CollectionAssert.AreEqual(new[] { "y" }, keys);
            CollectionAssert.AreEqual(expected, resizes);
        }
        finally { if (!session.IsDestroyed) { blockResume = blockDisable = blockEnable = false; session.NotifyWritable(); } }
    }

    private static int Count(string value, string marker) => value.Split(marker).Length - 1;

    private sealed class PendingFlush : MemoryStream
    {
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int FlushCount;
        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref FlushCount);
            Entered.TrySetResult();
            return Release.Task;
        }
    }
}
