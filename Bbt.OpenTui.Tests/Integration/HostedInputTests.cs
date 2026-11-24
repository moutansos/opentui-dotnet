using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Runtime;
using Bbt.OpenTui.Tests.Harness;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class HostedInputTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [TestMethod]
    public async Task RawAndNormalizedInjectionDriveTheSameProductionTree()
    {
        await using HostedRuntimeDriver driver = new();
        TextRenderable text = new(driver.Host.Context) { Content = "" };
        driver.Host.Root.Add(text);
        driver.Host.KeyDown += (_, key) =>
        {
            Assert.IsTrue(driver.Host.CheckAccess());
            if (key.Text is not null) text.Content += key.Text;
        };
        driver.Host.Paste += (_, paste) => text.Content += paste.Text;
        await driver.StartAsync();
        byte[] bytes = Encoding.UTF8.GetBytes("界\x1b[200~😀\x1b[201~");
        foreach (byte value in bytes) await driver.InputAsync(new byte[] { value });
        await driver.InputAsync(new KeyEventArgs("a", text: "A"));
        await driver.InputAsync(new PasteEventArgs("!"u8.ToArray()));
        await driver.AdvanceAsync();
        await driver.DispatchAsync(() => Assert.AreEqual("界😀A!", driver.Host.CaptureFrame().GetText(0, 0, 6)));
    }

    [TestMethod]
    public async Task EscapeTimerUsesManualClockAndIgnoresStaleQueuedTimeouts()
    {
        await using HostedRuntimeDriver driver = new();
        List<string> keys = [];
        driver.Host.KeyDown += (_, key) => keys.Add(key.Key);
        await driver.StartAsync();
        await driver.InputAsync(new byte[] { 27 });
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(24));
        Assert.AreEqual(0, keys.Count);
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(1));
        CollectionAssert.AreEqual(new[] { "escape" }, keys);
        keys.Clear();
        await driver.DispatchAsync(() =>
        {
            driver.Host.InjectInput(new byte[] { 27 });
            driver.Clock.Advance(TimeSpan.FromMilliseconds(25)); // Queues a timeout behind this callback.
            driver.Host.InjectInput("[A"u8.ToArray());
        });
        await driver.DispatchAsync(() => { });
        CollectionAssert.AreEqual(new[] { "up" }, keys);
        Assert.AreEqual(0, driver.Clock.PendingTimers);
    }

    [TestMethod]
    public async Task ListenerSnapshotsAndIndependentFlagsApplyToKeysReleasesAndPaste()
    {
        await using HostedRuntimeDriver driver = new();
        List<string> calls = [];
        EventHandler<KeyEventArgs> later = (_, _) => calls.Add("later");
        driver.Host.KeyDown += (_, key) =>
        {
            calls.Add("first");
            key.PreventDefault();
            driver.Host.KeyDown += later;
        };
        driver.Host.KeyDown += (_, key) => { Assert.IsTrue(key.DefaultPrevented); calls.Add("second"); key.StopPropagation(); };
        driver.Host.KeyDown += (_, _) => Assert.Fail("Propagation stopped");
        driver.Host.KeyUp += (_, key) => { calls.Add("release"); Assert.AreEqual(KeyEventKind.Release, key.Kind); };
        driver.Host.Paste += (_, paste) => { calls.Add("paste1"); paste.PreventDefault(); };
        driver.Host.Paste += (_, paste) => { calls.Add("paste2"); Assert.IsTrue(paste.DefaultPrevented); };
        await driver.StartAsync();
        KeyEventArgs retained = new("a");
        await driver.InputAsync(retained);
        Assert.IsFalse(retained.DefaultPrevented); // Injection copies data, not a previous dispatch's flags.
        await driver.InputAsync(new KeyEventArgs("a", kind: KeyEventKind.Release));
        await driver.InputAsync(new PasteEventArgs("text"u8.ToArray()));
        CollectionAssert.AreEqual(new[] { "first", "second", "release", "paste1", "paste2" }, calls);
    }

    [TestMethod]
    public async Task EofFlushesQueuedBytesBeforeStoppingEvenDuringStartup()
    {
        foreach (byte[] bytes in new[] { "a\x1b"u8.ToArray(), "\x1b[200~界\x1b[20"u8.ToArray(), new byte[] { 0xe7, 0x95 } })
        {
            EofInput input = new(bytes);
            await using CliRenderer host = CliRenderer.CreateTerminal(SessionOutput.MemoryOutput(), () => input, true, null, width: 20, height: 3);
            List<InputEventArgs> events = [];
            host.KeyDown += (_, key) => events.Add(key);
            host.Paste += (_, paste) => events.Add(paste);
            await host.RunAsync().WaitAsync(Timeout);
            Assert.IsTrue(input.Disposed);
            if (bytes[0] == 'a') CollectionAssert.AreEqual(new[] { "a", "escape" }, events.Cast<KeyEventArgs>().Select(key => key.Key).ToArray());
            else if (bytes[0] == 27)
            {
                PasteEventArgs paste = (PasteEventArgs)events.Single();
                Assert.AreEqual("界\x1b[20", paste.Text);
                Assert.IsFalse(paste.IsComplete);
            }
            else Assert.AreEqual("�", ((KeyEventArgs)events.Single()).Text);
        }
    }

    [TestMethod]
    public async Task CancellationDiscardsPartialPasteAndCancelsEscapeTimer()
    {
        await using HostedRuntimeDriver driver = new();
        driver.Host.KeyDown += (_, _) => Assert.Fail("Canceled partial key");
        driver.Host.Paste += (_, _) => Assert.Fail("Canceled partial paste");
        await driver.StartAsync();
        await driver.InputAsync(new byte[] { 27 });
        Assert.AreEqual(1, driver.Clock.PendingTimers);
        await driver.InputAsync("[200~partial"u8.ToArray());
        await driver.StopAsync();
        Assert.AreEqual(0, driver.Clock.PendingTimers);
        driver.Clock.Advance(TimeSpan.FromHours(1));
    }

    [TestMethod]
    public async Task RuntimeEventFailureFaultsRunAfterReaderAndBackendCleanup()
    {
        HoldingInput input = new();
        await using CliRenderer host = CliRenderer.CreateTerminal(SessionOutput.MemoryOutput(), () => input, true, null, width: 20, height: 3);
        Renderer backend = host.Backend;
        host.KeyDown += (_, _) => throw new IOException("input handler failure");
        Task run = host.RunAsync();
        await host.InvokeAsync(() => { }).WaitAsync(Timeout);
        input.Send!("x"u8.ToArray());
        await Assert.ThrowsExactlyAsync<IOException>(() => run.WaitAsync(Timeout));
        Assert.IsTrue(input.Finished && input.Disposed);
        Assert.ThrowsExactly<ObjectDisposedException>(() => backend.CaptureFrame());
    }

    [TestMethod]
    public async Task StopOrCancellationDuringFirstKeyDiscardsRemainingBatchBeforeOverflow()
    {
        foreach (bool cancel in new[] { false, true })
        foreach (string tail in new[] { "\x1b[" + new string('1', 300), "\x1b[200~" + new string('x', 300) })
        {
            HoldingInput input = new();
            using CancellationTokenSource cancellation = new();
            await using CliRenderer host = CliRenderer.CreateTerminal(SessionOutput.MemoryOutput(), () => input, true,
                new() { Input = new() { MaxPasteBytes = 8 } }, width: 20, height: 3);
            int events = 0;
            host.KeyDown += (_, key) =>
            {
                events++;
                Assert.AreEqual("c", key.Key);
                if (cancel) cancellation.Cancel(); else host.Stop();
            };
            host.Paste += (_, _) => Assert.Fail("Paste after Stop must not be consumed");
            Task run = host.RunAsync(cancellation.Token);
            await host.InvokeAsync(() => { }).WaitAsync(Timeout);
            input.Send!(Encoding.UTF8.GetBytes("\x03" + tail));
            await run.WaitAsync(Timeout);
            Assert.AreEqual(1, events);
            Assert.IsTrue(input.Finished && input.Disposed);
        }
    }

    private sealed class EofInput(byte[] bytes) : IHostInput
    {
        internal bool Disposed;
        public Task RunAsync(Action<ReadOnlyMemory<byte>> input, Action<TerminalSize> resize, CancellationToken token)
        {
            input(bytes);
            return Task.CompletedTask;
        }
        public void Dispose() => Disposed = true;
    }

    private sealed class HoldingInput : IHostInput
    {
        internal Action<ReadOnlyMemory<byte>>? Send;
        internal bool Finished, Disposed;
        public async Task RunAsync(Action<ReadOnlyMemory<byte>> input, Action<TerminalSize> resize, CancellationToken token)
        {
            Send = input;
            try { await Task.Delay(System.Threading.Timeout.Infinite, token); }
            finally { Finished = true; }
        }
        public void Dispose() => Disposed = true;
    }
}
