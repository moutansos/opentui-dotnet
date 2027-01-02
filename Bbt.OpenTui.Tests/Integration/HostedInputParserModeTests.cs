using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class HostedInputParserModeTests
{
    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    [DataRow(TerminalInputParserMode.Shadow)]
    public async Task Da1EndsSlowStartupBeforeTheNextSequenceInTheSameRead(TerminalInputParserMode mode)
    {
        await using HostedRuntimeDriver driver = new(terminal: true, input: new() { ParserMode = mode });
        List<KeyEventArgs> keys = [];
        driver.Host.KeyDown += (_, key) => keys.Add(key);
        await driver.StartAsync();
        string wire = Encoding.UTF8.GetString(driver.Host.Context.Session.TakeMemoryOutput());
        Assert.AreEqual(1, Count(wire, "\x1b[c"));
        Assert.IsGreaterThan(wire.LastIndexOf("\x1b[6n", StringComparison.Ordinal), wire.IndexOf("\x1b[c", StringComparison.Ordinal));

        await driver.InputAsync("\x1b[");
        await driver.AdvanceAsync(TimeSpan.FromSeconds(1));
        await driver.InputAsync("?1004;");
        await driver.AdvanceAsync(TimeSpan.FromSeconds(1));
        await driver.InputAsync("1$y\x1bP");
        await driver.AdvanceAsync(TimeSpan.FromSeconds(1));
        await driver.InputAsync(">|xterm(390)\x1b\\");
        Assert.IsEmpty(keys);
        await driver.DispatchAsync(() => Assert.IsTrue(driver.Host.Capabilities.FocusTracking && driver.Host.Capabilities.FromXtVersion));

        // End startup even though no CPR arrived. Then decode legacy F3, then admit Kitty
        // and interpret the remaining sequences with the new protocol in this very read.
        await driver.InputAsync("\x1b[?62;22c\x1b[1;2R\x1b[?0u\x1b[1095::99;2;1063u\x1b[57358uAz");
        CollectionAssert.AreEqual(new[] { "f3", "ч", "capslock", "a", "z" }, keys.Select(k => k.Key).ToArray(), string.Join(",", keys.Select(k => k.Key)));
        Assert.AreEqual(1095, keys[1].KeyCode);
        Assert.AreEqual(99, keys[1].BaseLayoutCode);
        Assert.AreEqual("Ч", keys[1].Text);
        Assert.IsNull(keys[1].Code);
        Assert.AreEqual("[57358u", keys[2].Code);
        Assert.AreEqual("[R", keys[0].Code);
        Assert.AreEqual("A", keys[3].Text);
        Assert.AreEqual("z", keys[4].Text);
        Assert.IsFalse((await driver.StateAsync()).NextTimer >= TimeSpan.FromSeconds(1), "DA1 disposed the startup backstop");
        if (mode == TerminalInputParserMode.Shadow) Assert.IsEmpty(driver.Host.DrainInputParserDifferences().Differences);
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    [DataRow(TerminalInputParserMode.Shadow)]
    public async Task DelayedStartupContinuationsDoNotConsumeFreshTyping(TerminalInputParserMode mode)
    {
        await using HostedRuntimeDriver driver = new(terminal: true, input: new() { ParserMode = mode });
        List<string> keys = [];
        driver.Host.KeyDown += (_, key) => keys.Add(key.Key);
        await driver.StartAsync();

        foreach (string prefix in new[] { "\x1b[?1004;", "\x1b[", "\x1bP", "\x1bP>", "\x1b]1", "\x1b[1;" })
        {
            await driver.InputAsync(prefix);
            await driver.AdvanceAsync(TimeSpan.FromMilliseconds(650));
            await driver.InputAsync("x");
            await driver.InputAsync("y");
        }
        CollectionAssert.AreEqual(Enumerable.Repeat(new[] { "x", "y" }, 6).SelectMany(x => x).ToArray(), keys);

        await driver.DispatchAsync(() =>
        {
            driver.Host.InjectInput("\x1b[?1004;"u8.ToArray());
            driver.Clock.Advance(TimeSpan.FromMilliseconds(100)); // Timer wakeup is queued behind this owner turn.
            driver.Host.InjectInput("x"u8.ToArray());
        });
        Assert.AreEqual(13, keys.Count);
        Assert.AreEqual("x", keys[^1]);

        // The next prefix can still complete long after the ordinary Escape deadline, and
        // the DA1 following it must release the cursor expectation before F3 in this read.
        await driver.InputAsync("\x1b[?1004;1$");
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(650));
        await driver.InputAsync("y\x1b[?62c\x1b[1;2R");
        Assert.AreEqual(14, keys.Count);
        Assert.AreEqual("f3", keys[^1]);
        Assert.IsTrue(await driver.ReadAsync(() => driver.Host.Capabilities.FocusTracking));
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    [DataRow(TerminalInputParserMode.Shadow)]
    public async Task LegacyOptionAndKittyUnicodeCompatibilityIsObservable(TerminalInputParserMode mode)
    {
        await using HostedRuntimeDriver driver = new(terminal: true, input: new() { ParserMode = mode });
        List<KeyEventArgs> keys = [];
        List<KeyEventArgs> releases = [];
        driver.Host.KeyDown += (_, key) => keys.Add(key);
        driver.Host.KeyUp += (_, key) => releases.Add(key);
        await driver.StartAsync();
        await driver.InputAsync("\x1b[?62c\x1b[?0u\x1b");
        await driver.InputAsync("B\x1b");
        await driver.InputAsync("F\x1b\n\x1b\r\x1b[66600;2u\x1b[66600;66u\x1b[66600:33;66u" +
            "\x1b[66600;6u\x1b[66600;6;66600u\x1b[66600;2:3;66600u" +
            "\x1b[97::55296u\x1b[97::1114112u\x1b[97::99ux");

        bool native = mode == TerminalInputParserMode.Native;
        CollectionAssert.AreEqual(new[] { native ? "left" : "b", native ? "right" : "f", "linefeed", "enter",
            "𐐨", "𐐨", "𐐨", "𐐨", "𐐨", "a", "a", "a", "x" }, keys.Select(key => key.Key).ToArray());
        CollectionAssert.AreEqual(new[] { native ? null : "B", native ? null : "F", null, null,
            "𐐀", "𐐨", "!", null, "𐐨", "a", "a", "a", "x" }, keys.Select(key => key.Text).ToArray());
        Assert.AreEqual(native ? KeyModifiers.Alt : KeyModifiers.Alt | KeyModifiers.Shift, keys[0].Modifiers);
        Assert.AreEqual(keys[0].Modifiers, keys[1].Modifiers);
        Assert.AreEqual(KeyModifiers.Alt, keys[2].Modifiers);
        Assert.AreEqual("\x1b\n", keys[2].RawSequence);
        Assert.AreEqual(KeyModifiers.Alt, keys[3].Modifiers);
        Assert.AreEqual(KeyModifiers.Control | KeyModifiers.Shift, keys[7].Modifiers);
        Assert.AreEqual(keys[7].Modifiers, keys[8].Modifiers);
        Assert.IsNull(releases.Single().Text, "A release must not insert associated text.");
        CollectionAssert.AreEqual(new int?[] { null, null, 99 }, keys.Skip(9).Take(3).Select(key => key.BaseLayoutCode).ToArray());
        Assert.IsTrue(keys.Skip(9).Take(3).All(key => key.KeyCode == 97));

        if (mode == TerminalInputParserMode.Shadow)
        {
            InputParserDifferences diff = driver.Host.DrainInputParserDifferences();
            Assert.AreEqual(2, diff.Differences.Count);
            StringAssert.StartsWith(diff.Differences[0].Managed!, "key:b:Press:Legacy:Shift, Alt:");
            StringAssert.StartsWith(diff.Differences[0].Native!, "key:left:Press:Legacy:Alt:");
            StringAssert.StartsWith(diff.Differences[1].Managed!, "key:f:Press:Legacy:Shift, Alt:");
            StringAssert.StartsWith(diff.Differences[1].Native!, "key:right:Press:Legacy:Alt:");
        }
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    [DataRow(TerminalInputParserMode.Shadow)]
    public async Task PixelAndExtendedMouseReportsUsePresentedCellHits(TerminalInputParserMode mode)
    {
        await using HostedRuntimeDriver driver = new(20, 4, input: new() { ParserMode = mode, SgrPixelCellSize = new(10, 20) });
        BoxRenderable target = new(driver.Host.Context)
        {
            Layout = new() { Position = PositionType.Absolute, Inset = new() { Left = 2, Top = 1 }, Width = 1, Height = 1 },
        };
        driver.Host.Root.Add(target);
        List<(PointerEventArgs Event, CellPoint Local)> routed = [];
        target.PointerDown += (_, e) => routed.Add((e, e.LocalPosition));
        target.PointerUp += (_, e) => routed.Add((e, e.LocalPosition));
        List<MouseEventArgs> reports = [];
        driver.Host.Mouse += (_, e) => reports.Add(e);
        await driver.StartAsync();
        await driver.InputAsync("\x1b[<128;21;");
        await driver.InputAsync("21M\x1b[<128;30;40m\x1b[<131;90001;20M\x1b[M #\"");

        CollectionAssert.AreEqual(new[] { MouseButton.Button8, MouseButton.Button8, MouseButton.Button11, MouseButton.Left }, reports.Select(m => m.Button).ToArray());
        Assert.AreEqual(new MousePixelPosition(20, 20), reports[0].Pixels);
        Assert.AreEqual(new MousePixelPosition(29, 39), reports[1].Pixels);
        Assert.AreEqual(new MousePixelPosition(90000, 19), reports[2].Pixels);
        Assert.AreEqual(9000, reports[2].X); // Raw SGR coordinates need not fit the ABI's u16 lanes.
        Assert.AreEqual(InputProtocol.X10Mouse, reports[3].Protocol);
        Assert.IsNull(reports[3].Pixels);
        Assert.AreEqual(3, routed.Count);
        Assert.IsTrue(routed.All(e => e.Event.Position == new CellPoint(2, 1) && e.Local == new CellPoint(0, 0)));
        Assert.AreEqual(InputProtocol.SgrPixelMouse, routed[0].Event.Terminal!.Protocol);
        Assert.AreSame(target, routed[0].Event.Target);
        Assert.IsNull(driver.Host.Context.Captured);
        await driver.DispatchAsync(() => driver.Host.UseMouse = false);
        await driver.InputAsync("\x1b[<0;21;21M");
        await driver.DispatchAsync(() => driver.Host.UseMouse = true);
        await driver.InputAsync("\x1b[<32;21;21M");
        Assert.AreEqual(MouseEventKind.Move, reports[^1].Kind);
        Assert.IsNull(driver.Host.Context.Captured);
    }

    [TestMethod]
    public async Task ShadowComparesOrderedEventsWithoutADuplicateApplicationOrControlLane()
    {
        await using HostedRuntimeDriver driver = new(terminal: true, input: new() { ParserMode = TerminalInputParserMode.Shadow });
        List<string> keys = [];
        List<bool> focus = [];
        driver.Host.KeyDown += (_, key) => keys.Add(key.Key);
        driver.Host.TerminalFocusChanged += (_, e) => focus.Add(e.IsFocused);
        List<TerminalCapabilities> capabilities = [];
        driver.Host.CapabilitiesChanged += (_, value) => capabilities.Add(value);
        await driver.StartAsync();
        _ = driver.Host.Context.Session.TakeMemoryOutput();
        await driver.InputAsync("\x1b[?62c\x1b[?0u");
        Assert.AreEqual(1, Count(Encoding.UTF8.GetString(driver.Host.Context.Session.TakeMemoryOutput()), "\x1b[>5u"), "Single Kitty push");
        await driver.InputAsync("\x1b[O\x1b[I" + new string('x', 129));
        Assert.AreEqual(129, keys.Count);
        CollectionAssert.AreEqual(new[] { false, true }, focus);
        Assert.AreEqual(capabilities.Distinct().Count(), capabilities.Count, "Shadow mode must not publish a duplicate capability snapshot.");
        Assert.IsTrue(capabilities.Count > 0 && capabilities[^1].KittyKeyboard);
        string wire = Encoding.UTF8.GetString(driver.Host.Context.Session.TakeMemoryOutput());
        Assert.AreEqual(1, Count(wire, "\x1b[>5u"), "Only the single focus restore reasserts Kitty");
        Assert.AreEqual(1, Count(wire, "\x1b[?1006h"), "Only a single focus restore");
        Assert.IsEmpty(driver.Host.DrainInputParserDifferences().Differences);

        // Native reports lone Escape at 20 ms, managed at 25 ms; a late match is not a difference.
        await driver.InputAsync("\x1b");
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(20));
        Assert.AreEqual(129, keys.Count);
        Assert.IsEmpty(driver.Host.DrainInputParserDifferences().Differences);
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(5));
        Assert.AreEqual("escape", keys[^1]);
        Assert.IsEmpty(driver.Host.DrainInputParserDifferences().Differences);

        await driver.InputAsync("\x1b[99~y\x1b[98~z");
        CollectionAssert.AreEqual(new[] { "unknown", "y", "unknown", "z" }, keys.TakeLast(4).ToArray());
        InputParserDifferences differences = driver.Host.DrainInputParserDifferences();
        Assert.AreEqual(2, differences.Differences.Count);
        Assert.IsTrue(differences.Differences.All(d => d.Managed!.StartsWith("key:unknown:") && d.Native!.StartsWith("reply:Other:")));
        Assert.AreNotEqual(differences.Differences[0], differences.Differences[1]);
        Assert.AreEqual(0L, differences.Dropped);

        int before = keys.Count;
        await driver.InputAsync(string.Concat(Enumerable.Repeat("\x1b[99~y", 100)));
        differences = driver.Host.DrainInputParserDifferences();
        Assert.AreEqual(64, differences.Differences.Count);
        Assert.AreEqual(36L, differences.Dropped);
        Assert.AreEqual(200, keys.Count - before);
        Assert.IsEmpty(driver.Host.DrainInputParserDifferences().Differences);
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    [DataRow(TerminalInputParserMode.Shadow)]
    public async Task EofDoesNotTypeAReplyRecoveredAfterALoneEscape(TerminalInputParserMode mode)
    {
        await using HostedRuntimeDriver driver = new(terminal: true, input: new() { ParserMode = mode });
        List<string> keys = [];
        driver.Host.KeyDown += (_, key) => keys.Add(key.Key);
        await driver.StartAsync();
        await driver.InputAsync("\x1b");
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(100));
        CollectionAssert.AreEqual(new[] { "escape" }, keys);
        await driver.InputAsync("[?1004;");
        await driver.EndInputAsync();
        CollectionAssert.AreEqual(new[] { "escape" }, keys);
        Assert.IsEmpty(driver.Host.DrainInputParserDifferences().Differences);
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    [DataRow(TerminalInputParserMode.Shadow)]
    public async Task TypingAnIntroducerAfterALoneEscapeIsNotConsumedAsAReply(TerminalInputParserMode mode)
    {
        await using HostedRuntimeDriver driver = new(terminal: true, input: new() { ParserMode = mode });
        List<string> text = [];
        driver.Host.KeyDown += (_, key) => text.Add(key.Text ?? key.Key);
        await driver.StartAsync();
        foreach (string introducer in new[] { "[", "]", "P" })
        {
            text.Clear();
            await driver.InputAsync("\x1b");
            await driver.AdvanceAsync(TimeSpan.FromMilliseconds(100));
            await driver.InputAsync(introducer);
            await driver.InputAsync("x");
            CollectionAssert.AreEqual(new[] { "escape", introducer, "x" }, text);
        }
        Assert.IsEmpty(driver.Host.DrainInputParserDifferences().Differences);
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    [DataRow(TerminalInputParserMode.Shadow)]
    public async Task SuspendAndResumeClearPartialParserUnitsAndStaleTimers(TerminalInputParserMode mode)
    {
        await using HostedRuntimeDriver driver = new(terminal: true, input: new() { ParserMode = mode });
        List<KeyEventArgs> keys = [];
        driver.Host.KeyDown += (_, key) => keys.Add(key);
        driver.Host.Paste += (_, _) => Assert.Fail("Suspended paste survived reset");
        await driver.StartAsync();
        await driver.InputAsync("\x1b[200~partial\x1b[20");
        await driver.SettleTerminalTransitionAsync(driver.Host.SuspendAsync());
        Assert.IsFalse(driver.InputRaw);
        await driver.AdvanceAsync(TimeSpan.FromSeconds(6));
        await driver.SettleTerminalTransitionAsync(driver.Host.ResumeAsync());
        Assert.IsTrue(driver.InputRaw);
        await driver.InputAsync("xy");
        CollectionAssert.AreEqual(new[] { "x", "y" }, keys.Select(k => k.Key).ToArray());
        Assert.IsEmpty(driver.Host.DrainInputParserDifferences().Differences);
    }

    [TestMethod]
    public async Task NativeAssociatedTextLimitFaultsButShadowDoesNotChangeManagedDelivery()
    {
        const string sequence = "\x1b[97;1;97:98:99:100:101:102:103:104:105u";
        foreach (TerminalInputParserMode mode in new[] { TerminalInputParserMode.Native, TerminalInputParserMode.Shadow })
        {
            await using HostedRuntimeDriver driver = new(terminal: true, input: new() { ParserMode = mode });
            List<string?> text = [];
            driver.Host.KeyDown += (_, key) => text.Add(key.Text);
            await driver.StartAsync();
            await driver.InputAsync("\x1b[?0u");
            if (mode == TerminalInputParserMode.Native)
            {
                IOException error = await Assert.ThrowsExactlyAsync<IOException>(() => driver.InputAsync(sequence + "x"));
                StringAssert.Contains(error.Message, "Associated key text");
                Assert.IsEmpty(text);
                Assert.IsTrue(driver.InputDisposed);
            }
            else
            {
                await driver.InputAsync(sequence + "x");
                CollectionAssert.AreEqual(new[] { "abcdefghi", "x" }, text.ToArray());
                StringAssert.Contains(driver.Host.DrainInputParserDifferences().Differences.Last().Native!, "parser-fault:Associated key text");
            }
        }
    }

    [TestMethod]
    public async Task BorrowedSessionResetsAFailedShadowBeforeNativeRehosting()
    {
        using RenderContext scene = new(new NativeSession(12, 2));
        using Renderer renderer = new(scene.Session);
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(10));
        await using (CliRenderer shadow = new(renderer, scene, new() { Input = new() { ParserMode = TerminalInputParserMode.Shadow, MaxSequenceBytes = 8192 } }))
        {
            List<string> seen = [];
            shadow.KeyDown += (_, key) => seen.Add(key.Key);
            Task run = shadow.RunAsync(limit.Token);
            await shadow.InvokeAsync(() => shadow.InjectInput(Encoding.ASCII.GetBytes("\x1b[" + new string('1', 300))));
            Assert.IsEmpty(seen);
            StringAssert.Contains(shadow.DrainInputParserDifferences().Differences.Single().Native!, "parser-fault:");
            shadow.Stop();
            await run;
        }
        await using (CliRenderer native = new(renderer, scene, new() { Input = new() { ParserMode = TerminalInputParserMode.Native } }))
        {
            List<string> seen = [];
            native.KeyDown += (_, key) => seen.Add(key.Key);
            Task run = native.RunAsync(limit.Token);
            await native.InvokeAsync(() => native.InjectInput("x"u8.ToArray()));
            CollectionAssert.AreEqual(new[] { "x" }, seen);
            native.Stop();
            await run;
        }
    }

    [TestMethod]
    public async Task EarlyNativeTimerRearmsWithoutAdvancingBorrowedSessionClock()
    {
        ManualTimeProvider clock = new();
        using RenderContext scene = new(new NativeSession(12, 2, timeProvider: clock));
        using Renderer renderer = new(scene.Session);
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(10));
        CliRendererOptions options = new() { TimeProvider = clock, Input = new() { ParserMode = TerminalInputParserMode.Native } };
        TimeSpan halfMillisecond = TimeSpan.FromTicks(5_000);
        await using (CliRenderer first = new(renderer, scene, options))
        {
            List<string> keys = [];
            first.KeyDown += (_, key) => keys.Add(key.Key);
            Task run = first.RunAsync(limit.Token);
            await first.InvokeAsync(() => first.InjectInput("\x1b"u8.ToArray()));
            Assert.AreEqual(TimeSpan.FromMilliseconds(20), clock.UntilNextTimer);
            await first.InvokeAsync(() =>
            {
                clock.Advance(TimeSpan.FromMilliseconds(20) - halfMillisecond);
                clock.FireOneShotEarly();
            });
            await first.InvokeAsync(() =>
            {
                Assert.IsEmpty(keys, "19.5 ms must not expire the 20 ms native Escape deadline.");
                Assert.AreEqual(1, clock.PendingTimers);
                Assert.AreEqual(TimeSpan.FromMilliseconds(1), clock.UntilNextTimer, "The timer's sub-ms remainder must round up, not spin.");
            });
            first.Stop();
            await run;
        }
        Assert.AreEqual(TimeSpan.FromMilliseconds(19.5).Ticks, clock.GetTimestamp());
        Assert.AreEqual(0, clock.PendingTimers);
        await using (CliRenderer second = new(renderer, scene, options))
        {
            List<string> keys = [];
            second.KeyDown += (_, key) => keys.Add(key.Key);
            Task run = second.RunAsync(limit.Token);
            // Same Session, same clock, no advance: a synthetic 20 ms feed in the previous
            // host would survive native reset and reject this input at 19.5 ms.
            await second.InvokeAsync(() => second.InjectInput("x\x1b"u8.ToArray()));
            CollectionAssert.AreEqual(new[] { "x" }, keys);
            await second.InvokeAsync(() => clock.Advance(TimeSpan.FromMilliseconds(20)));
            await second.InvokeAsync(() => CollectionAssert.AreEqual(new[] { "x", "escape" }, keys));
            second.Stop();
            await run;
        }
    }

    [TestMethod]
    public async Task EarlyNativeTimerDoesNotReplaceRealEof()
    {
        await using HostedRuntimeDriver driver = new(input: new() { ParserMode = TerminalInputParserMode.Native });
        List<string> keys = [];
        driver.Host.KeyDown += (_, key) => keys.Add(key.Key);
        await driver.StartAsync();
        await driver.InputAsync("\x1b");
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(19.5));
        await driver.DispatchAsync(driver.Clock.FireOneShotEarly);
        Assert.IsEmpty(keys);
        await driver.EndInputAsync();
        CollectionAssert.AreEqual(new[] { "escape" }, keys);
        Assert.AreEqual(TimeSpan.FromMilliseconds(19.5).Ticks, driver.Clock.GetTimestamp());
        Assert.AreEqual(0, driver.Clock.PendingTimers);
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Shadow)]
    public async Task EarlyManagedTimerPreservesTheOriginalEscapeDeadline(TerminalInputParserMode mode)
    {
        TimeSpan beforeDue = TimeSpan.FromMilliseconds(25);
        TimeSpan halfMillisecond = TimeSpan.FromTicks(5_000);
        await using HostedRuntimeDriver driver = new(terminal: true,
            input: new() { ParserMode = mode, EscapeTimeout = beforeDue + halfMillisecond });
        List<string> keys = [];
        driver.Host.KeyDown += (_, key) => keys.Add($"{key.Key}:{key.Modifiers}");
        await driver.StartAsync();

        async Task<TimeSpan?> WakeEarlyAsync()
        {
            await driver.InputAsync("\x1b[1;");
            await driver.AdvanceAsync(beforeDue);
            // Select the native-independent Managed one-shot, not the 5 s backstop.
            // The native shadow has already reached its own 20 ms deadline.
            await driver.DispatchAsync(() => driver.Clock.FireOneShotEarly(TimeSpan.FromMilliseconds(1)));
            return (await driver.StateAsync()).NextTimer;
        }

        TimeSpan? firstRearm = await WakeEarlyAsync();
        await driver.InputAsync("2A");
        CollectionAssert.AreEqual(new[] { "up:Shift" }, keys, "At 25 ms this is still a complete Shift+Up.");
        Assert.AreEqual(TimeSpan.FromMilliseconds(1), firstRearm);
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(1));
        Assert.AreEqual(1, keys.Count, "A stale rearm must not duplicate delivery.");

        Assert.AreEqual(TimeSpan.FromMilliseconds(1), await WakeEarlyAsync());
        await driver.AdvanceAsync(halfMillisecond);
        // Arrive at the original deadline, before the rounded-up rearm fires. A final 'A'
        // cannot finish a held cursor report: only 'A' is fresh typing, not Shift+Up again.
        await driver.InputAsync("2A");
        CollectionAssert.AreEqual(new[] { "up:Shift", "a:Shift" }, keys);
    }

    [TestMethod]
    public async Task ShadowEofStopDoesNotReportSpeculativeSuffix()
    {
        await using HostedRuntimeDriver driver = new(input: new() { ParserMode = TerminalInputParserMode.Shadow });
        List<string> keys = [];
        driver.Host.KeyDown += (_, key) => { keys.Add(key.Key); driver.Host.Stop(); };
        await driver.StartAsync();
        await driver.InputAsync("\x1b[1;");
        Assert.IsEmpty(keys);
        await driver.EndInputAsync();
        CollectionAssert.AreEqual(new[] { "escape" }, keys);
        Assert.IsEmpty(driver.Host.DrainInputParserDifferences().Differences);
        Assert.AreEqual(0, driver.Clock.PendingTimers);
    }

    private static int Count(string input, string target) => input.Split(target, StringSplitOptions.None).Length - 1;
}
