using Bbt.OpenTui.Input;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class HostedProtocolTests
{
    [TestMethod]
    public async Task CapabilityRepliesNegotiateKittyKeyboardThroughNativeDetection()
    {
        await using HostedRuntimeDriver driver = new(terminal: true,
            input: new() { KittyKeyboard = KittyKeyboardFlags.Disambiguate | KittyKeyboardFlags.EventTypes });
        List<string> log = [];
        List<TerminalCapabilities> changes = [];
        driver.Host.KeyDown += (_, key) => log.Add($"down:{key.Key}:{key.Modifiers}:{key.Kind}:{key.Protocol}");
        driver.Host.KeyUp += (_, key) => log.Add($"up:{key.Key}:{key.Protocol}");
        driver.Host.CapabilitiesChanged += (_, capabilities) =>
        {
            Assert.IsTrue(driver.Host.CheckAccess());
            changes.Add(capabilities);
        };
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(KittyKeyboardFlags.None, driver.Host.NegotiatedKittyKeyboard);
            Assert.IsFalse(driver.Host.Capabilities.KittyKeyboard);
        });

        // Before negotiation, enhanced reports are not trusted: modifyOtherKeys only, no releases.
        await driver.InputAsync("\x1b[97;5u\x1b[97;5:3u"u8.ToArray());
        CollectionAssert.AreEqual(new[] { "down:a:Control:Press:ModifyOtherKeys", "down:unknown:None:Press:Legacy" }, log);
        log.Clear();

        byte[] replies = "\x1b[?1004;1$y\x1b[?2004;2$y\x1bP>|kitty(0.40.1)\x1b\\\x1b[?0u"u8.ToArray();
        foreach (byte value in replies) await driver.InputAsync(new[] { value });
        Assert.AreEqual(0, log.Count, "Capability replies must not become keys");
        Assert.IsNotEmpty(changes);
        TerminalCapabilities negotiated = changes[^1];
        Assert.IsTrue(negotiated.KittyKeyboard && negotiated.FocusTracking && negotiated.BracketedPaste && negotiated.FromXtVersion);
        Assert.AreEqual("kitty", negotiated.Name);
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(KittyKeyboardFlags.Disambiguate | KittyKeyboardFlags.EventTypes, driver.Host.NegotiatedKittyKeyboard);
            Assert.AreEqual(negotiated, driver.Host.Capabilities);
        });

        await driver.InputAsync("\x1b[97;5u\x1b[97;5:2u\x1b[97;5:3u\x1b[27u"u8.ToArray());
        CollectionAssert.AreEqual(new[]
        {
            "down:a:Control:Press:KittyKeyboard", "down:a:Control:Repeat:KittyKeyboard", "up:a:KittyKeyboard", "down:escape:None:Press:KittyKeyboard",
        }, log);
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    [DataRow(TerminalInputParserMode.Shadow)]
    public async Task StartupCursorReportsAreConsumedUntilAnsweredOrTimedOut(TerminalInputParserMode mode)
    {
        TerminalInputOptions options = new() { ParserMode = mode };
        await using HostedRuntimeDriver driver = new(terminal: true, input: options);
        List<string> keys = [];
        driver.Host.KeyDown += (_, key) => keys.Add($"{key.Key}:{key.Modifiers}");
        await driver.StartAsync();
        await driver.InputAsync("\x1b[5;1R\x1b[1;2R"u8.ToArray());
        Assert.AreEqual(0, keys.Count);
        await driver.InputAsync("\x1b[?1004;");
        // One owner turn makes the backstop and Escape due. The backstop was armed first,
        // so its queued callback must settle the prefix before the Escape callback can run.
        await driver.AdvanceAsync(options.CapabilityTimeout);
        Assert.IsEmpty(keys);
        Assert.AreEqual(0, driver.Clock.PendingTimers);
        await driver.InputAsync("xy");
        await driver.InputAsync("\x1b[1;2R"u8.ToArray());
        CollectionAssert.AreEqual(new[] { "x:None", "y:None", "f3:Shift" }, keys);
        Assert.IsEmpty(driver.Host.DrainInputParserDifferences().Differences);

        // A memory host never sent queries, so the same bytes are always a key.
        await using HostedRuntimeDriver memory = new(input: options);
        List<string> memoryKeys = [];
        memory.Host.KeyDown += (_, key) => memoryKeys.Add(key.Key);
        await memory.StartAsync();
        await memory.InputAsync("\x1b[1;2R"u8.ToArray());
        CollectionAssert.AreEqual(new[] { "f3" }, memoryKeys);
        Assert.AreEqual(0, memory.Clock.PendingTimers);
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    [DataRow(TerminalInputParserMode.Shadow)]
    public async Task StartupBackstopDoesNotExpireAJustReceivedPrefix(TerminalInputParserMode mode)
    {
        TerminalInputOptions options = new() { ParserMode = mode };
        await using HostedRuntimeDriver driver = new(terminal: true, input: options);
        List<string> keys = [];
        driver.Host.KeyDown += (_, key) => keys.Add(key.Key);
        await driver.StartAsync();
        TimeSpan remaining = TimeSpan.FromMilliseconds(5);
        await driver.AdvanceAsync(options.CapabilityTimeout - remaining);
        // Only five milliseconds old at the backstop, still before either Escape deadline.
        await driver.InputAsync("\x1b[?1004;");
        await driver.AdvanceAsync(remaining);
        await driver.InputAsync("1$yxy");
        CollectionAssert.AreEqual(new[] { "x", "y" }, keys);
        Assert.IsTrue(await driver.ReadAsync(() => driver.Host.Capabilities.FocusTracking));
        Assert.IsEmpty(driver.Host.DrainInputParserDifferences().Differences);
    }

    [TestMethod]
    public async Task MouseAndTerminalFocusReachHostListenersAndMouseCanBeDisabled()
    {
        await using HostedRuntimeDriver driver = new(terminal: true);
        List<string> log = [];
        driver.Host.Mouse += (_, mouse) => log.Add($"{mouse.Kind}:{mouse.Button}:{mouse.X},{mouse.Y}:{mouse.Scroll}");
        driver.Host.TerminalFocusChanged += (_, focus) => log.Add($"focus:{focus.IsFocused}");
        driver.Host.KeyDown += (_, key) => log.Add($"key:{key.Key}");
        Assert.IsTrue(driver.Host.UseMouse);
        await driver.StartAsync();
        await driver.DispatchAsync(() => Assert.IsNull(driver.Host.TerminalFocused));
        byte[] bytes = "\x1b[I\x1b[I\x1b[<0;2;3M\x1b[<32;3;3M\x1b[<0;3;3m\x1b[O\x1b[<65;1;1Mx\x1b[I"u8.ToArray();
        foreach (byte value in bytes) await driver.InputAsync(new[] { value });
        CollectionAssert.AreEqual(new[]
        {
            "focus:True", "Down:Left:1,2:None", "Drag:Left:2,2:None", "Up:Left:2,2:None", "focus:False", "Scroll:None:0,0:Down", "key:x", "focus:True",
        }, log);
        await driver.DispatchAsync(() => Assert.IsTrue(driver.Host.TerminalFocused));

        log.Clear();
        await driver.DispatchAsync(() => driver.Host.UseMouse = false);
        await driver.InputAsync("\x1b[<0;1;1My"u8.ToArray());
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 0, 0, MouseButton.Left));
        CollectionAssert.AreEqual(new[] { "key:y" }, log);
        await driver.DispatchAsync(() => driver.Host.UseMouse = true);
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Scroll, 4, 1, scroll: ScrollDirection.Up));
        CollectionAssert.AreEqual(new[] { "key:y", "Scroll:None:4,1:Up" }, log);
    }

    [TestMethod]
    public async Task MouseSettingIsConfigurableBeforeRunAndUiThreadOnlyWhileRunning()
    {
        await using HostedRuntimeDriver driver = new(input: new() { UseMouse = false });
        Assert.IsFalse(driver.Host.UseMouse);
        driver.Host.UseMouse = true;
        await driver.StartAsync();
        Assert.ThrowsExactly<InvalidOperationException>(() => driver.Host.UseMouse = false);
        Assert.ThrowsExactly<InvalidOperationException>(() => _ = driver.Host.NegotiatedKittyKeyboard);
        List<MouseEventArgs> events = [];
        driver.Host.Mouse += (_, mouse) => events.Add(mouse);
        await driver.InputAsync("\x1b[<2;1;1M"u8.ToArray());
        Assert.AreEqual(MouseButton.Right, events.Single().Button);
    }

    [TestMethod]
    public async Task StartupRepliesSplitBySlowDeliveryAreNotTyping()
    {
        await using HostedRuntimeDriver driver = new(terminal: true);
        List<string> keys = [];
        driver.Host.KeyDown += (_, key) => keys.Add(key.Key);
        await driver.StartAsync();
        await driver.InputAsync("\x1b[?1004;"u8.ToArray());
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(100));
        await driver.InputAsync("1$y\x1bP>|kit"u8.ToArray());
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(100));
        await driver.InputAsync("ty(0.40.1)\x1b\\"u8.ToArray());
        Assert.AreEqual(0, keys.Count, string.Join(",", keys));
        await driver.DispatchAsync(() => Assert.IsTrue(driver.Host.Capabilities.FocusTracking && driver.Host.Capabilities.FromXtVersion));

        // Once the startup window closes, an interrupted sequence resolves at the Escape timeout as before.
        await driver.AdvanceAsync(new TerminalInputOptions().CapabilityTimeout);
        await driver.InputAsync("\x1b[?"u8.ToArray());
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(25));
        CollectionAssert.AreEqual(new[] { "escape", "[", "?" }, keys);
    }

    [TestMethod]
    public async Task LateRepliesAreAppliedOnceAndInvalidRepliesDoNotDropFollowingInput()
    {
        await using HostedRuntimeDriver driver = new(terminal: true);
        List<TerminalCapabilities> changes = [];
        List<string> keys = [];
        driver.Host.CapabilitiesChanged += (_, caps) => changes.Add(caps);
        driver.Host.KeyDown += (_, key) => keys.Add(key.Key);
        await driver.StartAsync();
        await driver.AdvanceAsync(new TerminalInputOptions().CapabilityTimeout);
        changes.Clear();
        const string reply = "\x1bP>|kitty(0.40.1)\x1b\\";
        await driver.InputAsync("\x1b[?9999;1$y\x1bPunknown\x1b\\" + reply + reply + "x");
        CollectionAssert.AreEqual(new[] { "x" }, keys);
        Assert.AreEqual("kitty", changes.Single().Name);
        await driver.InputAsync("\x1b[?0u");
        await driver.DispatchAsync(() => driver.Host.SetKittyKeyboardFlags(KittyKeyboardFlags.Disambiguate | KittyKeyboardFlags.EventTypes));
        Assert.AreEqual(3u, changes[^1].KittyKeyboardFlags);
        StringAssert.Contains(System.Text.Encoding.UTF8.GetString(driver.Host.Context.Session.GetMemoryOutput()), "\x1b[>3u");
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    [DataRow(TerminalInputParserMode.Shadow)]
    public async Task LateReplyAndFocusRestoreRetryInOrderOnlyAfterOutputProgress(TerminalInputParserMode mode)
    {
        bool writable = true;
        int attempts = 0;
        List<byte> output = [];
        await using HostedRuntimeDriver driver = new(terminal: true, input: new() { ParserMode = mode },
            output: SessionOutput.ToWriter(bytes =>
            {
                attempts++;
                if (!writable) return 0;
                output.AddRange(bytes.ToArray());
                return bytes.Length;
            }), sessionOptions: new() { MaxBytes = 8192 });
        NativeSession session = driver.Host.Context.Session;
        List<string> keys = [];
        driver.Host.KeyDown += (_, key) => keys.Add(key.Key);
        await driver.StartAsync();
        await driver.AdvanceAsync(TimeSpan.FromSeconds(6));
        await driver.DispatchAsync(() =>
        {
            writable = false;
            output.Clear();
            session.Write(new byte[checked((int)session.WriteLimit)]);
        });
        try
        {
            int blockedAttempts = attempts;
            await driver.InputAsync("\x1b[?0u\x1b[O\x1b[Ix");
            Assert.AreEqual(KittyKeyboardFlags.None, await driver.ReadAsync(() => driver.Host.NegotiatedKittyKeyboard));
            CollectionAssert.AreEqual(new[] { "x" }, keys);
            Assert.AreEqual(blockedAttempts, attempts, "No polling or timer retries without writable progress");
            await driver.DispatchAsync(() => { writable = true; session.NotifyWritable(); });
            Assert.AreEqual((KittyKeyboardFlags)5, await driver.ReadAsync(() => driver.Host.NegotiatedKittyKeyboard));
            string wire = System.Text.Encoding.ASCII.GetString(output.ToArray());
            int kitty = wire.IndexOf("\x1b[>5u", StringComparison.Ordinal);
            int restore = wire.IndexOf("\x1b[?1006h", StringComparison.Ordinal);
            Assert.IsTrue(kitty >= 0 && restore > kitty, "Retry retained reply before focus restoration");
        }
        finally { if (!session.IsDestroyed) { writable = true; session.NotifyWritable(); } }
    }

    [TestMethod]
    public async Task ReentrantKittyChangeSuppressesSupersededCapabilityNotification()
    {
        await using HostedRuntimeDriver driver = new(terminal: true);
        await driver.StartAsync();
        List<string> order = [];
        driver.Host.CapabilitiesChanged += (_, caps) =>
        {
            order.Add($"first:{caps.KittyKeyboardFlags}");
            if (caps.KittyKeyboardFlags == 5)
                driver.Host.SetKittyKeyboardFlags(KittyKeyboardFlags.Disambiguate | KittyKeyboardFlags.EventTypes);
        };
        driver.Host.CapabilitiesChanged += (_, caps) =>
        {
            Assert.AreEqual(caps, driver.Host.Capabilities);
            order.Add($"second:{caps.KittyKeyboardFlags}");
        };
        await driver.InputAsync("\x1b[?0u");
        CollectionAssert.AreEqual(new[] { "first:5", "first:3", "second:3" }, order);
    }

    [TestMethod]
    public async Task ReentrantCapabilityListenerFailureStopsWithOriginalError()
    {
        await using HostedRuntimeDriver driver = new(terminal: true);
        await driver.StartAsync();
        InvalidOperationException marker = new("capability handler");
        driver.Host.CapabilitiesChanged += (_, _) =>
        {
            driver.Host.SetKittyKeyboardFlags(KittyKeyboardFlags.Disambiguate);
            throw marker;
        };
        driver.Host.CapabilitiesChanged += (_, _) => Assert.Fail("Delivered a superseded or post-failure notification");
        Assert.AreSame(marker, await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => driver.InputAsync("\x1b[?0u")));
        Assert.IsTrue(driver.InputDisposed);
    }

    [TestMethod]
    public async Task SynchronizedOutputUsesNativePolicyAndForwardedEnvironment()
    {
        foreach (var policy in Enum.GetValues<SynchronizedOutputPolicy>())
        {
            var environment = new Dictionary<string, string> { ["COLORTERM"] = "truecolor", ["OPENTUI_FORCE_EXPLICIT_WIDTH"] = "0" };
            await using HostedRuntimeDriver driver = new(terminal: true, options: new()
            {
                SynchronizedOutput = policy, Remote = true, Environment = environment,
            });
            environment.Clear(); // Attach must have copied the environment already.
            var session = driver.Host.Context.Session;
            var text = new TextRenderable(driver.Host.Context) { Content = "first" };
            driver.Host.Root.Add(text);
            await driver.StartAsync();
            Assert.IsTrue((await driver.ReadAsync(() => driver.Host.Capabilities)).Remote);
            Assert.IsTrue((await driver.ReadAsync(() => driver.Host.Capabilities)).Rgb);
            string setup = System.Text.Encoding.UTF8.GetString(session.TakeMemoryOutput());
            Assert.AreEqual(1, setup.Split("\x1b[6n").Length - 1, "Pinned width override skips both width probes");
            Assert.AreEqual(policy != SynchronizedOutputPolicy.Never, setup.Contains("\x1b[?2026h", StringComparison.Ordinal));

            await driver.InputAsync("\x1b[?2026;0$y\x1b[?1;2c"); // Remote endpoint reports no synchronization support.
            await driver.DispatchAsync(() => text.Content = "next");
            await driver.AdvanceAsync();
            string frame = System.Text.Encoding.UTF8.GetString(session.TakeMemoryOutput());
            StringAssert.Contains(frame, "next");
            Assert.AreEqual(policy == SynchronizedOutputPolicy.Always, frame.Contains("\x1b[?2026h", StringComparison.Ordinal));
        }
    }

    [TestMethod]
    public async Task BorrowedTerminalRendererIsNotReprobedAndStopReleasesTimers()
    {
        ManualTimeProvider clock = new();
        using RenderContext scene = new(20, 3);
        await scene.Session.SetupTerminalAsync(kittyKeyboardFlags: (uint)KittyKeyboardFlags.Disambiguate);
        using Renderer renderer = new(scene.Session);
        await using (HostedRuntimeDriver owned = new(terminal: true))
        {
            await owned.StartAsync();
            Assert.AreEqual(3, owned.Clock.PendingTimers); // Capability window and theme/pixel probes.
            await owned.StopAsync();
            await owned.WaitForTimerDisposalsAsync();
            Assert.AreEqual(0, owned.Clock.PendingTimers);
        }

        await using CliRenderer host = new(renderer, scene, new() { TimeProvider = clock, Input = new() { KittyKeyboard = KittyKeyboardFlags.EventTypes } });
        _ = scene.Session.TakeMemoryOutput();
        List<string> keys = [];
        host.KeyDown += (_, key) => keys.Add($"{key.Key}:{key.Modifiers}");
        Task run = host.RunAsync();
        await host.InvokeAsync(() => host.InjectInput("\x1b[1;2R"u8.ToArray()));
        CollectionAssert.AreEqual(new[] { "f3:Shift" }, keys);
        Assert.AreEqual((uint)KittyKeyboardFlags.Disambiguate, renderer.Capabilities.KittyKeyboardFlags);
        host.Stop();
        await run;
        Assert.AreEqual(0, clock.PendingTimers);
        Assert.IsFalse(System.Text.Encoding.UTF8.GetString(scene.Session.TakeMemoryOutput()).Contains("\x1b[14t"));
    }

    [TestMethod]
    public void MouseEventPayloadValidatesScrollDirectionAndCoordinates()
    {
        Assert.ThrowsExactly<ArgumentException>(() => new MouseEventArgs(MouseEventKind.Scroll, 0, 0));
        Assert.ThrowsExactly<ArgumentException>(() => new MouseEventArgs(MouseEventKind.Down, 0, 0, scroll: ScrollDirection.Up));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new MouseEventArgs(MouseEventKind.Move, -1, 0));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new CliRenderer(2, 2, new() { Input = new() { CapabilityTimeout = TimeSpan.FromMinutes(2) } }));
    }
}
