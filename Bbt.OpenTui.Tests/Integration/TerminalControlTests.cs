using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Sandbox;
using Bbt.OpenTui.Tests.Harness;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class TerminalControlTests
{
    private const string CapabilityReplies = "\x1b]99;i=opentui-notifications:p=?;p=title\a\x1b]7501;?:states=idle,working\x1b\\";
    private static readonly ProgramStatus Working = new(ProgramState.Working)
    { Id = "test/child-1", App = "sandbox", Title = "hé", Message = "work", Progress = 0 };
    private const string WorkingPacket = "\x1b]7501;state=working:id=test/child-1:progress=0:app=sandbox:title=aMOp:msg=d29yaw==\x1b\\";

    [TestMethod]
    public Task ExplicitMemoryFramesRemainByteEquivalentAndKeepLegacyCursor() => UninitializedTerminalControlsCheck.RunMemoryAsync();

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task BorrowedUninitializedSinkFramesAreUnaffectedByTerminalControls(bool copiedOutput)
    {
        byte[] baseline = await RenderWithBorrowedSink(useControls: false);
        byte[] actual = await RenderWithBorrowedSink(useControls: true);
        CollectionAssert.AreEqual(baseline, actual);

        async Task<byte[]> RenderWithBorrowedSink(bool useControls)
        {
            using MemoryStream transcript = new();
            SessionOutput output = copiedOutput ? SessionOutput.ToStream(transcript) : SessionOutput.ToWriter(bytes =>
            {
                transcript.Write(bytes);
                return bytes.Length;
            });
            using RenderContext scene = new(new NativeSession(20, 4, output));
            NativeSession session = scene.Session;
            using Renderer legacy = new(session);
            legacy.SetCursor(2, 1, true);
            TextRenderable label = new(scene) { Content = "before" };
            scene.Root.Add(label);
            await using HostedRuntimeDriver driver = new(borrowedScene: scene);
            await driver.StartAsync();
            await WaitForOutputAsync();
            Assert.AreEqual(TerminalState.Uninitialized, session.TerminalState);
            int before = checked((int)transcript.Length);
            int attempts = await driver.ReadAsync(() => driver.Attempts.Count);

            if (useControls)
            {
                await driver.DispatchAsync(() =>
                {
                    CliRenderer host = driver.Host;
                    TerminalCursorState original = host.GetCursorState();
                    host.SetCursorPosition(7, 3);
                    host.SetCursorStyle(CursorShape.Line, blinking: true);
                    host.SetCursorColor(Color.Rgb(0x12, 0xab, 0x34));
                    host.SetMousePointer(MousePointerShape.Crosshair);
                    Assert.AreEqual(original, host.GetCursorState());
                    host.SetTerminalTitle("no terminal");
                    host.ResetTerminalBackground();
                    Assert.IsFalse(host.TriggerNotification("no terminal"));
                    Assert.IsFalse(host.SetProgramStatus(Working));
                    var legacyError = Assert.ThrowsExactly<NativeException>(() => session.SetTitle("legacy title"));
                    Assert.AreEqual(NativeConstants.OT_INVALID_PHASE, legacyError.Error.Status);
                });
            }

            await driver.AdvanceAsync();
            await WaitForOutputAsync();
            Assert.AreEqual(attempts, await driver.ReadAsync(() => driver.Attempts.Count));
            Assert.AreEqual(before, (int)transcript.Length);
            await driver.DispatchAsync(() => label.Content = "updated");
            await driver.AdvanceAsync();
            await WaitForOutputAsync();
            Assert.AreEqual("updated", (await driver.CaptureAsync()).GetText(0, 0, 7));
            await driver.StopAsync();
            return transcript.ToArray()[before..];

            Task WaitForOutputAsync() => session.WaitForOutputIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [TestMethod]
    public async Task MemoryControlsProduceNoOutputAndLeaveNativeCursorIntentUnchanged()
    {
        await using HostedRuntimeDriver driver = new();
        CliRenderer host = driver.Host;
        NativeSession session = host.Context.Session;
        Assert.AreEqual(new TerminalCursorState(1, 1, false, CursorShape.Default, false, Color.White), session.GetCursorState());
        Assert.ThrowsExactly<InvalidOperationException>(() => host.SetCursorStyle(CursorShape.Line));
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            _ = session.TakeMemoryOutput();
            host.SetTerminalTitle("ignored");
            host.ResetTerminalBackground();
            Assert.IsFalse(host.TriggerNotification("ignored"));
            Assert.IsFalse(host.SetProgramStatus(Working));

            host.SetCursorPosition(int.MinValue, ushort.MaxValue + 1, visible: false);
            host.SetCursorStyle(CursorShape.Underline, blinking: true);
            host.SetCursorColor(Color.FromIndex(42, Color.Rgb(12, 34, 56, 78)));
            host.SetMousePointer(MousePointerShape.ZoomOut);
            Assert.AreEqual(new TerminalCursorState(1, 1, false, CursorShape.Default, false, Color.White), host.GetCursorState());
        });
        Assert.AreEqual(0, await driver.RunUntilIdleAsync(), "Memory controls did not initiate a frame.");
        Assert.AreEqual(0, session.TakeMemoryOutput().Length);
        await driver.StopAsync();
        Assert.AreEqual(0, session.TakeMemoryOutput().Length, "An uninitialized terminal has nothing to restore.");
    }

    [TestMethod]
    public async Task FocusedEditorKeepsNativeCaretAndPointerOwnership()
    {
        await using HostedRuntimeDriver driver = new(terminal: true, input: new() { CapabilityTimeout = TimeSpan.Zero });
        CliRenderer host = driver.Host;
        NativeSession session = host.Context.Session;
        using TextareaRenderable editor = new(host.Context) { Layout = new() { Width = 12, Height = 2 } };
        host.Root.Add(editor);
        editor.Focus();
        await driver.StartAsync();
        var caret = new TerminalCursorState(1, 1, true, CursorShape.Block, true, Color.White);
        Assert.AreEqual(caret, await driver.ReadAsync(host.GetCursorState));
        const string textPointer = "\x1b]22;text\x1b\\", crosshair = "\x1b]22;crosshair\x1b\\";
        StringAssert.Contains(Encoding.UTF8.GetString(session.TakeMemoryOutput()), textPointer);
        await driver.DispatchAsync(() =>
        {
            host.SetCursorStyle(CursorShape.Line);
            host.SetCursorColor(Color.Rgb(12, 34, 56));
            host.SetMousePointer(MousePointerShape.Crosshair);
            Assert.AreEqual(CursorShape.Line, host.GetCursorState().Shape, "Controls update native intent before paint.");
        });
        await driver.AdvanceAsync();
        Assert.AreEqual(caret, await driver.ReadAsync(host.GetCursorState));
        Assert.IsFalse(Encoding.UTF8.GetString(session.TakeMemoryOutput()).Contains(crosshair, StringComparison.Ordinal),
            "The focused editor replaces the explicit pointer before it reaches the encoder.");
        await driver.DispatchAsync(editor.Blur);
        await driver.AdvanceAsync();
        Assert.IsFalse((await driver.ReadAsync(host.GetCursorState)).Visible);
        Assert.IsFalse(Encoding.UTF8.GetString(session.TakeMemoryOutput()).Contains("\x1b]22;", StringComparison.Ordinal),
            "Blur leaves the previously painted text pointer in place.");
        await driver.DispatchAsync(() =>
        {
            host.SetCursorPosition(5, 2);
            host.SetCursorStyle(CursorShape.Underline);
            host.SetMousePointer(MousePointerShape.Crosshair);
        });
        await driver.AdvanceAsync();
        Assert.AreEqual(new TerminalCursorState(5, 2, true, CursorShape.Underline, false, Color.White), await driver.ReadAsync(host.GetCursorState));
        StringAssert.Contains(Encoding.UTF8.GetString(session.TakeMemoryOutput()), crosshair);
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    [DataRow(TerminalInputParserMode.Shadow)]
    public async Task OnlyPositiveNativeCapabilitiesEnableReports(TerminalInputParserMode mode)
    {
        await using HostedRuntimeDriver driver = new(terminal: true, input: new() { ParserMode = mode }, options: new()
        {
            Environment = new Dictionary<string, string> { ["TERM"] = "xterm-256color" },
        });
        CliRenderer host = driver.Host;
        NativeSession session = host.Context.Session;
        List<TerminalCapabilities> changes = [];
        host.CapabilitiesChanged += (_, caps) => changes.Add(caps);
        host.KeyDown += (_, key) => Assert.Fail($"Capability reply leaked as key {key.Key}");
        await driver.StartAsync();
        // A status report is not a capability reply, and TERM alone is not evidence of either feature.
        await driver.InputAsync("\x1b]7501;state=idle\a\x1b[?1;2c");
        await driver.RunUntilIdleAsync();
        _ = session.TakeMemoryOutput();
        await driver.DispatchAsync(() =>
        {
            Assert.IsFalse(host.Capabilities.ProgramStatus);
            Assert.IsFalse(host.Capabilities.Notifications);
            Assert.IsFalse(host.SetProgramStatus(Working));
            Assert.IsFalse(host.TriggerNotification("not sent", "test"));
        });
        Assert.AreEqual(0, session.TakeMemoryOutput().Length);

        // Both replies arrive late, fragmented after the DA1 startup sentinel.
        foreach (byte value in Encoding.ASCII.GetBytes(CapabilityReplies)) await driver.InputAsync(new[] { value });
        await driver.RunUntilIdleAsync();
        Assert.IsTrue(changes.Exists(caps => caps.Notifications && caps.ProgramStatus));
        _ = session.TakeMemoryOutput();
        await driver.DispatchAsync(() =>
        {
            Assert.IsFalse(host.TriggerNotification(new string('é', 2048), "x"));
            Assert.IsFalse(host.TriggerNotification("\ud800"));
            Assert.IsTrue(host.TriggerNotification("body; text", "Title"));
            Assert.IsTrue(host.SetProgramStatus(Working));
        });
        string wire = Encoding.UTF8.GetString(session.TakeMemoryOutput());
        Assert.AreEqual("\x1b]99;i=opentui-1:p=title:e=1:d=0;VGl0bGU=\x1b\\" +
            "\x1b]99;i=opentui-1:p=body:e=1:d=1;Ym9keTsgdGV4dA==\x1b\\" + WorkingPacket, wire);

        await driver.SettleTerminalTransitionAsync(host.SuspendAsync());
        _ = session.TakeMemoryOutput();
        await driver.DispatchAsync(() =>
        {
            Assert.IsFalse(host.TriggerNotification("suspended"));
            Assert.IsFalse(host.SetProgramStatus(Working));
            Assert.ThrowsExactly<NativeException>(() => host.SetTerminalTitle("suspended"));
            Assert.ThrowsExactly<NativeException>(host.ResetTerminalBackground);
        });
        Assert.AreEqual(0, session.TakeMemoryOutput().Length);
        await driver.SettleTerminalTransitionAsync(host.ResumeAsync());
        Assert.IsTrue(await driver.ReadAsync(() => host.SetProgramStatus(new(ProgramState.Clear) { Id = "test/child-1" })));
        StringAssert.Contains(Encoding.UTF8.GetString(session.TakeMemoryOutput()), "\x1b]7501;state=clear:id=test/child-1\x1b\\");
        await driver.DispatchAsync(() =>
        {
            Assert.IsTrue(host.SetProgramStatus(new(ProgramState.Clear)));
            Assert.IsTrue(host.SetProgramStatus(new(ProgramState.Clear) { Id = "" }));
        });
        const string unscopedClear = "\x1b]7501;state=clear\x1b\\";
        Assert.AreEqual(unscopedClear + unscopedClear, Encoding.UTF8.GetString(session.TakeMemoryOutput()));
    }

    [TestMethod]
    public async Task BooleanAdmissionAndOrderFollowActualOutputCapacity()
    {
        bool writable = true;
        List<byte> output = [];
        await using HostedRuntimeDriver driver = new(terminal: true, output: SessionOutput.ToWriter(bytes =>
        {
            if (!writable) return 0;
            output.AddRange(bytes.ToArray());
            return bytes.Length;
        }), sessionOptions: new() { MaxBytes = 24_576 });
        CliRenderer host = driver.Host;
        NativeSession session = host.Context.Session;
        await driver.StartAsync();
        await driver.InputAsync(CapabilityReplies + "\x1b[?1;2c");
        await driver.RunUntilIdleAsync();
        try
        {
            byte[] full = new byte[checked((int)session.WriteLimit)];
            await driver.DispatchAsync(() =>
            {
                writable = false;
                output.Clear();
                session.Write(full);
                Assert.IsFalse(host.SetProgramStatus(Working));
                Assert.IsFalse(host.TriggerNotification("not sent", "test"));
            });
            Assert.AreEqual(0, output.Count);
            await driver.DispatchAsync(() => { writable = true; session.NotifyWritable(); });
            CollectionAssert.AreEqual(full, output.ToArray(), "Rejected commands did not queue a retry.");

            await driver.DispatchAsync(() =>
            {
                output.Clear();
                session.Write("before"u8);
                Assert.IsTrue(host.SetProgramStatus(Working));
                Assert.IsTrue(host.TriggerNotification("ok"));
                session.Write("after"u8);
            });
            Assert.AreEqual("before" + WorkingPacket + "\x1b]99;i=opentui-1:p=body:e=1:d=1;b2s=\x1b\\after",
                Encoding.UTF8.GetString(output.ToArray()));
        }
        finally { if (!session.IsDestroyed) await driver.DispatchAsync(() => { writable = true; session.NotifyWritable(); }); }
    }

    [TestMethod]
    public async Task CursorPositionUsesFooterCellsAndSuspendRestoresTerminalControls()
    {
        await using HostedRuntimeDriver driver = new(width: 20, height: 8, terminal: true, options: new()
        {
            ScreenMode = ScreenMode.SplitFooter, ExternalOutputMode = ExternalOutputMode.Passthrough, FooterHeight = 2,
        });
        CliRenderer host = driver.Host;
        NativeSession session = host.Context.Session;
        await driver.StartAsync();
        await driver.InputAsync("\x1b[?1;2c");
        await driver.RunUntilIdleAsync();
        _ = session.TakeMemoryOutput();
        await driver.DispatchAsync(() =>
        {
            host.SetTerminalTitle("footer-title");
            host.SetMousePointer(MousePointerShape.Grab);
            host.SetCursorStyle(CursorShape.Line, blinking: true);
            host.SetCursorPosition(3, 2);
        });
        await driver.RunUntilIdleAsync();
        string wire = Encoding.UTF8.GetString(session.TakeMemoryOutput());
        StringAssert.Contains(wire, "\x1b[5 q\x1b[8;3H\x1b[?25h\x1b]22;grab\x1b\\");
        Assert.AreEqual(new TerminalCursorState(3, 2, true, CursorShape.Line, true, Color.White), await driver.ReadAsync(host.GetCursorState));

        await driver.SettleTerminalTransitionAsync(host.SuspendAsync());
        string restoration = Encoding.UTF8.GetString(session.TakeMemoryOutput());
        StringAssert.Contains(restoration, "\x1b]22;\x1b\\");
        StringAssert.Contains(restoration, "\x1b]0;\a\x1b]12;default\a\x1b]112\a\x1b[0 q\x1b[?25h");
        Assert.IsFalse(restoration.Contains("\x1b]111\a", StringComparison.Ordinal));

        await driver.DispatchAsync(() =>
        {
            host.SetMousePointer(MousePointerShape.ZoomIn);
            host.SetCursorPosition(5, 2);
            Assert.AreEqual(new TerminalCursorState(5, 2, true, CursorShape.Line, true, Color.White), host.GetCursorState());
        });
        Assert.AreEqual(0, session.TakeMemoryOutput().Length, "Suspended cursor and pointer changes only update intent.");
        await driver.SettleTerminalTransitionAsync(host.ResumeAsync());
        await driver.RunUntilIdleAsync();
        Assert.IsFalse((await driver.ReadAsync(host.GetCursorState)).Visible);
        string resumed = Encoding.UTF8.GetString(session.TakeMemoryOutput());
        Assert.IsFalse(resumed.Contains("footer-title", StringComparison.Ordinal));
        Assert.IsFalse(resumed.Contains("\x1b]22;grab", StringComparison.Ordinal));
        StringAssert.Contains(resumed, "\x1b]22;zoom-in\x1b\\");
    }

    [TestMethod]
    public async Task ValidationPrecedesTerminalAdmissionAndChecksUtf8Bounds()
    {
        await using NativeSession memory = new(10, 4);
        using Renderer renderer = new(memory);
        var legacyTitleError = Assert.ThrowsExactly<NativeException>(() => memory.SetTitle("uninitialized"));
        Assert.AreEqual(NativeConstants.OT_INVALID_PHASE, legacyTitleError.Error.Status);
        var legacyCursorError = Assert.ThrowsExactly<NativeException>(() => renderer.SetCursor(65537, 1, true));
        Assert.AreEqual(NativeConstants.OT_INVALID_ARGUMENT, legacyCursorError.Error.Status);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => renderer.SetCursorPosition(65537, 1));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => renderer.SetCursorPosition(1, 65537));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => renderer.SetCursorStyle((CursorShape)256));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => renderer.SetMousePointer((MousePointerShape)(-1)));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => renderer.SetCursorColor(new(0, 768, 0, 0)));
        Assert.ThrowsExactly<ArgumentException>(() => renderer.SetTerminalTitle("esc\x1b"));
        Assert.ThrowsExactly<ArgumentException>(() => renderer.SetTerminalTitle("control\u009f"));
        Assert.ThrowsExactly<ArgumentException>(() => renderer.SetTerminalTitle("\ud800"));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => renderer.SetTerminalTitle(new string('é', 2046)));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => renderer.SetProgramStatus(Working with { State = (ProgramState)0 }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => renderer.SetProgramStatus(Working with { Kind = ProgramStatusKind.Auth }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => renderer.SetProgramStatus(Working with { State = ProgramState.Blocked, Kind = (ProgramStatusKind)0 }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => renderer.SetProgramStatus(Working with { Progress = -1 }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => renderer.SetProgramStatus(Working with { Progress = 101 }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => renderer.SetProgramStatus(Working with { State = ProgramState.Done }));
        Assert.ThrowsExactly<ArgumentException>(() => renderer.SetProgramStatus(new(ProgramState.Clear) { App = "test" }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => renderer.SetProgramStatus(Working with { Id = "a//b" }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => renderer.SetProgramStatus(Working with { Id = "a/b/c/d/e/f/g/h/i" }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => renderer.SetProgramStatus(Working with { Id = new string('a', 33) }));
        Assert.ThrowsExactly<ArgumentException>(() => renderer.SetProgramStatus(Working with { App = "é" }));
        Assert.ThrowsExactly<ArgumentException>(() => renderer.SetProgramStatus(Working with { Message = "tab\t" }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => renderer.SetProgramStatus(Working with { Title = new string('é', 97) }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => renderer.SetProgramStatus(Working with { Message = new string('é', 1025) }));
        Assert.AreEqual(new CursorState(1, 1, false), renderer.Cursor);
        Assert.AreEqual(0, memory.TakeMemoryOutput().Length);
        await memory.DisposeAsync();
        Assert.ThrowsExactly<ObjectDisposedException>(() => renderer.SetCursorPosition(1, 1));
        Assert.ThrowsExactly<ObjectDisposedException>(() => renderer.SetMousePointer(MousePointerShape.Text));

        await using HostedRuntimeDriver driver = new(terminal: true);
        await driver.StartAsync();
        await driver.InputAsync(CapabilityReplies + "\x1b[?1;2c");
        await driver.RunUntilIdleAsync();
        NativeSession session = driver.Host.Context.Session;
        _ = session.TakeMemoryOutput();
        await driver.DispatchAsync(() =>
        {
            session.SetCursorPosition(int.MinValue, ushort.MaxValue + 1, visible: false);
            Assert.AreEqual(new TerminalCursorState(1, 65536, false, CursorShape.Default, false, Color.White), session.GetCursorState());
            session.SetTitle(new string('é', 2045) + "x"); // 4091 bytes exactly
            string part = new('a', 31);
            Assert.IsTrue(session.SetProgramStatus(new(ProgramState.Blocked)
            {
                Id = $"{part}/{part}/{part}/{part}a", App = new string('A', 32), Title = new string('é', 96),
                Message = new string('é', 1024), Kind = ProgramStatusKind.Question, Progress = 100,
            }));
        });
        string wire = Encoding.UTF8.GetString(session.TakeMemoryOutput());
        StringAssert.Contains(wire, "\x1b]0;" + new string('é', 2045) + "x\a");
        StringAssert.Contains(wire, ":kind=question:progress=100:app=" + new string('A', 32));
    }
}
