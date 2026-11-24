using System.Text;
using Bbt.OpenTui.Input;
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
