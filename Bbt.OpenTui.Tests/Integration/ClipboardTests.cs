using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class ClipboardTests
{
    private const string MsReply = "\x1bP1+r4d73=78\x1b\\";
    private const string WritePacket = "\x1b]52;c;aMOpIOS4lA==\x1b\\"; // hé 且
    private const string ClearPacket = "\x1b]52;p;\x1b\\";

    [TestMethod]
    public async Task ZeroHostTimeoutSkipsServiceAndOperationSlots()
    {
        await using ResourceContext owner = new(new ResourceContextOptions
        {
            Clipboard = new() { TimeoutMilliseconds = 0, MaxConcurrentOperations = 1 },
        });
        ClipboardService clipboard = owner.Clipboard;
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();
        var (first, second, write, clear) = owner.Native.Invoke(NativeOperation.Mutation, _ =>
            (clipboard.ReadAsync(["text/plain"]), clipboard.ReadAsync(["text/plain"]),
                clipboard.WriteTextAsync("text", ClipboardDestination.HostOnly), clipboard.ClearAsync(ClipboardDestination.HostOnly)));

        Assert.AreEqual(ClipboardHostStatus.TimedOut, (await first).Status);
        Assert.AreEqual(ClipboardHostStatus.TimedOut, (await second).Status, "The first read must not occupy the only slot.");
        Assert.AreEqual(ClipboardHostStatus.TimedOut, (await write).Host.Status);
        Assert.AreEqual(ClipboardHostStatus.TimedOut, (await clear).Host.Status);
        Assert.AreEqual(ClipboardHostStatus.Cancelled, (await clipboard.ReadAsync(["text/plain"], cancellationToken: cancelled.Token)).Status);
        Assert.ThrowsExactly<ArgumentException>(() => clipboard.ReadAsync(["not-a-mime-essence"]));
        Assert.IsFalse(owner.Native.Invoke(NativeOperation.Read, state => state.Clipboard.IsCreated));
        await owner.DisposeAsync();
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(async () => await clipboard.ReadAsync(["text/plain"]));
    }

    [TestMethod]
    public async Task ValidationAndUninitializedOutputAreInert()
    {
        await using ResourceContext owner = new(new ResourceContextOptions { Clipboard = new() { MaxWriteBytes = 4 } });
        await using NativeSession session = new(owner, 12, 3);
        ClipboardService clipboard = session.Clipboard;
        Assert.ThrowsExactly<ArgumentException>(() => clipboard.WriteTextAsync("", ClipboardDestination.All));
        Assert.ThrowsExactly<ArgumentException>(() => clipboard.WriteTextAsync("a\0", ClipboardDestination.All));
        Assert.ThrowsExactly<ArgumentException>(() => clipboard.WriteTextAsync("\ud800", ClipboardDestination.All));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => clipboard.WriteTextAsync("é界", ClipboardDestination.All));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => clipboard.ClearAsync((ClipboardDestination)999));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => clipboard.ClearAsync(ClipboardDestination.All, (ClipboardSelection)999));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => clipboard.ReadAsync([]));
        Assert.ThrowsExactly<ArgumentException>(() => clipboard.ReadAsync(["text/plain;charset=utf-8"]));
        Assert.ThrowsExactly<ArgumentException>(() => clipboard.ReadAsync(["text/plain/more"]));
        Assert.AreEqual(ClipboardTerminalStatus.Inactive, (await clipboard.WriteTextAsync("é", ClipboardDestination.TerminalOnly)).Terminal.Status);
        Assert.AreEqual(ClipboardTerminalStatus.Inactive, (await clipboard.ClearAsync(ClipboardDestination.TerminalOnly)).Terminal.Status);
        Assert.AreEqual(ClipboardTerminalStatus.Unsupported, (await owner.Clipboard.ClearAsync(ClipboardDestination.TerminalOnly)).Terminal.Status);
        using CancellationTokenSource cancel = new();
        cancel.Cancel();
        Assert.AreEqual(ClipboardHostStatus.Cancelled, (await owner.Clipboard.ReadAsync(["text/plain"], cancellationToken: cancel.Token)).Status);
        Assert.AreEqual(default, await clipboard.ClearAsync(ClipboardDestination.All, cancellationToken: cancel.Token));
        Assert.IsFalse(owner.Native.Invoke(NativeOperation.Read, state => state.Clipboard.IsCreated));
        Assert.AreEqual(0, session.TakeMemoryOutput().Length);
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    [DataRow(TerminalInputParserMode.Shadow)]
    public async Task PositiveCapabilityAndActivePhaseGateExactPackets(TerminalInputParserMode mode)
    {
        await using HostedRuntimeDriver driver = new(terminal: true, input: new() { ParserMode = mode });
        CliRenderer host = driver.Host;
        NativeSession session = host.Context.Session;
        host.KeyDown += (_, key) => Assert.Fail($"Capability reply leaked as key {key.Key}");
        await driver.StartAsync();
        await driver.InputAsync("\x1bP0+r4d73\x1b\\\x1b[?1;2c");
        await driver.RunUntilIdleAsync();
        _ = session.TakeMemoryOutput();
        Assert.AreEqual(0u, (await driver.ReadAsync(() => host.Capabilities)).Osc52Support);
        Assert.AreEqual(ClipboardTerminalStatus.Unsupported, (await host.Clipboard.ClearAsync(ClipboardDestination.TerminalOnly)).Terminal.Status);
        Assert.AreEqual(ClipboardTerminalStatus.Unsupported, (await host.Clipboard.WriteTextAsync("ignored", ClipboardDestination.TerminalOnly)).Terminal.Status);
        Assert.AreEqual(0, session.TakeMemoryOutput().Length);

        foreach (byte fragment in Encoding.ASCII.GetBytes(MsReply)) await driver.InputAsync(new[] { fragment });
        await driver.RunUntilIdleAsync();
        Assert.AreEqual(1u, (await driver.ReadAsync(() => host.Capabilities)).Osc52Support);
        _ = session.TakeMemoryOutput();
        await driver.DispatchAsync(() => session.Write("before"u8));
        Assert.AreEqual(ClipboardTerminalStatus.Accepted, (await host.Clipboard.WriteTextAsync("hé 且", ClipboardDestination.TerminalOnly)).Terminal.Status);
        Assert.AreEqual(ClipboardTerminalStatus.Accepted, (await host.Clipboard.ClearAsync(ClipboardDestination.TerminalOnly, ClipboardSelection.Primary)).Terminal.Status);
        await driver.DispatchAsync(() => session.Write("after"u8));
        Assert.AreEqual("before" + WritePacket + ClearPacket + "after", Encoding.UTF8.GetString(session.TakeMemoryOutput()));

        await driver.SettleTerminalTransitionAsync(host.SuspendAsync());
        _ = session.TakeMemoryOutput();
        Assert.AreEqual(ClipboardTerminalStatus.Inactive, (await host.Clipboard.ClearAsync(ClipboardDestination.TerminalOnly)).Terminal.Status);
        Assert.AreEqual(0, session.TakeMemoryOutput().Length);
        await driver.SettleTerminalTransitionAsync(host.ResumeAsync());
        await driver.RunUntilIdleAsync();
        await driver.StopAsync();
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(async () => await host.Clipboard.ClearAsync(ClipboardDestination.TerminalOnly));
    }

    [TestMethod]
    public async Task FullOrdinaryQueueRejectsWithoutRetryOrUsingRestorationCapacity()
    {
        bool writable = true;
        List<byte> wire = [];
        await using HostedRuntimeDriver driver = new(terminal: true, output: SessionOutput.ToWriter(bytes =>
        {
            if (!writable) return 0;
            wire.AddRange(bytes.ToArray());
            return bytes.Length;
        }), sessionOptions: new() { MaxBytes = 24_576 });
        NativeSession session = driver.Host.Context.Session;
        await driver.StartAsync();
        await driver.InputAsync(MsReply + "\x1b[?1;2c");
        await driver.RunUntilIdleAsync();
        byte[] full = new byte[checked((int)session.WriteLimit)];
        try
        {
            await driver.DispatchAsync(() =>
            {
                writable = false;
                wire.Clear();
                session.Write(full);
            });
            Assert.AreEqual(ClipboardTerminalStatus.Rejected, (await session.Clipboard.ClearAsync(ClipboardDestination.TerminalOnly)).Terminal.Status);
            Assert.AreEqual(ClipboardTerminalStatus.Rejected, (await session.Clipboard.WriteTextAsync("too late", ClipboardDestination.TerminalOnly)).Terminal.Status);
        }
        finally { await driver.DispatchAsync(() => { writable = true; session.NotifyWritable(); }); }
        CollectionAssert.AreEqual(full, wire.ToArray());
    }
}
