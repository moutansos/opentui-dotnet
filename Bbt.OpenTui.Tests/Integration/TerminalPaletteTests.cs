using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class TerminalPaletteTests
{
    private const string PixelQuery = "\x1b[14t";
    private const string ThemeQuery = "\x1b]10;?\a\x1b]11;?\a";
    private const string Da1 = "\x1b[?1;2c";
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(5);

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    [DataRow(TerminalInputParserMode.Shadow)]
    public async Task LateCapabilitiesPrecedeBothRawHandlersAndOscSubscriptions(TerminalInputParserMode mode)
    {
        await using HostedRuntimeDriver driver = new(terminal: true, input: new() { ParserMode = mode });
        CliRenderer host = driver.Host;
        List<string> trace = [];
        List<ReadOnlyMemory<byte>> retained = [];
        List<KeyEventArgs> keys = [];
        List<MouseEventArgs> mouse = [];
        List<PasteEventArgs> paste = [];
        using var append = host.AddInputHandler(bytes => { trace.Add("append"); return false; });
        using var prepend = host.PrependInputHandler(bytes =>
        {
            Assert.IsTrue(host.CheckAccess());
            trace.Add("prepend"); retained.Add(bytes);
            return bytes.Span.SequenceEqual("z"u8);
        });
        using var subscription = host.SubscribeOsc(_ => trace.Add("osc"));
        host.KeyDown += (_, key) => keys.Add(key);
        host.Mouse += (_, input) => mouse.Add(input);
        host.Paste += (_, input) => paste.Add(input);

        await driver.StartAsync();
        await driver.InputAsync(Da1);
        await driver.AdvanceAsync(TimeSpan.FromSeconds(6));
        TerminalCapabilities before = await driver.ReadAsync(() => host.Capabilities);
        string[] lookalikes =
        [
            "\x1b]99;i=app:p=title;2031;2$y\a", "\x1b]99;i=opentui-notifications-other:p=?;p=title\a",
            "\x1b]99;i=opentui-notifications:p=title;p=?\x1b\\", "\x1b]7501;state=working\a", "\x1b]7501;?text\a",
            "\x1bP1+r544e=78\x1b\\", "\x1bP0+r544e\x1b\\", "\x1b[?u", "\x1b[?9999;2$y",
        ];
        foreach (string lookalike in lookalikes)
            foreach (byte value in Encoding.ASCII.GetBytes(lookalike)) await driver.InputAsync(new[] { value });
        CollectionAssert.AreEqual(lookalikes, retained.Select(bytes => Encoding.ASCII.GetString(bytes.Span)).ToArray());
        Assert.AreEqual(5, trace.Count(item => item == "osc"));
        Assert.AreEqual(before, await driver.ReadAsync(() => host.Capabilities));
        Assert.IsEmpty(keys);
        trace.Clear();
        retained.Clear();

        foreach (byte value in Encoding.ASCII.GetBytes("\x1b[?2031;2$y\x1bP>|fake-term 1.2\x1b\\\x1b[?0u\x1bP0+r4d73\x1b\\\x1bP1+r4D73=78\x1b\\\x1b]99;i=opentui-notifications:p=?;p=title\a\x1b]7501; ? :states=idle,working\x1b\\" + Da1))
            await driver.InputAsync(new[] { value });
        Assert.IsEmpty(trace, "No capability bytes escaped after DA1 or the startup timeout.");
        TerminalCapabilities caps = await driver.ReadAsync(() => host.Capabilities);
        Assert.IsTrue(caps.ColorSchemeUpdates && caps.Notifications && caps.ProgramStatus && caps.KittyKeyboard && caps.FromXtVersion && caps.Osc52);

        byte[] binary = [27, (byte)']', (byte)'5', (byte)'2', (byte)';', 0, 255, 27, (byte)'\\'];
        foreach (byte value in binary) await driver.InputAsync(new[] { value });
        CollectionAssert.AreEqual(new[] { "osc", "prepend", "append" }, trace);
        CollectionAssert.AreEqual(binary, retained.Single().ToArray());
        subscription.Dispose();
        append.Dispose();
        trace.Clear();
        await driver.InputAsync("z\x1b[97;1;30028:128512u\x1b[<0;2;2M\x1b[200~\x1b]11;#ffffff\a界\x1b[201~");
        await driver.InputAsync(new KeyEventArgs("x", text: "injected", rawBytes: "x"u8.ToArray()));
        CollectionAssert.AreEqual(new[] { "prepend", "prepend" }, trace);
        CollectionAssert.AreEqual(new[] { "界😀", "injected" }, keys.Select(key => key.Text).ToArray());
        Assert.AreEqual(1, mouse.Count);
        Assert.AreEqual("\x1b]11;#ffffff\a界", paste.Single().Text);
        Assert.IsNull(host.ThemeMode);
        CollectionAssert.AreEqual(binary, retained[0].ToArray(), "Later parser drains did not overwrite the owned raw bytes.");
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    [DataRow(TerminalInputParserMode.Shadow)]
    public async Task PaletteCoalescesSizesAndCachesOwnedResultsWithMissingColors(TerminalInputParserMode mode)
    {
        await using HostedRuntimeDriver driver = new(terminal: true, input: new() { ParserMode = mode });
        CliRenderer host = driver.Host;
        NativeSession session = host.Context.Session;
        List<string> osc = [];
        using var subscription = host.SubscribeOsc(bytes => osc.Add(Encoding.ASCII.GetString(bytes.Span)));
        host.KeyDown += (_, key) => Assert.Fail($"Unexpected key from an OSC: {key.Key}");
        await driver.StartAsync();
        await driver.InputAsync(Da1 + "\x1b[4;480;800t");
        _ = session.TakeMemoryOutput();
        Assert.AreEqual(PaletteDetectionStatus.Idle, host.PaletteDetectionStatus);
        using CancellationTokenSource cancel = new();
        Task<TerminalPalette> small = null!, large = null!, cancelled = null!;
        await driver.DispatchAsync(() =>
        {
            session.Write("before"u8);
            small = host.GetPaletteAsync(1);
            cancelled = host.GetPaletteAsync(2, cancel.Token);
        });
        await driver.DispatchAsync(() => large = host.GetPaletteAsync(4));
        Assert.AreEqual(PaletteDetectionStatus.Detecting, host.PaletteDetectionStatus);
        cancel.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await cancelled.WaitAsync(Bound));
        Assert.IsFalse(small.IsCompleted || large.IsCompleted);
        string output = Take(session);
        Assert.IsTrue(output.StartsWith("before\x1b]4;0;?\a", StringComparison.Ordinal));
        for (int i = 0; i < 4; i++) Assert.AreEqual(1, Count(output, $"\x1b]4;{i};?\a"));
        foreach (int code in new[] { 10, 11, 12, 13, 14, 15, 16, 17, 19 }) Assert.AreEqual(1, Count(output, $"\x1b]{code};?\a"));

        const string NumericBel = "\x1b]104\a", NumericSt = "\x1b]104\x1b\\";
        await driver.InputAsync(NumericBel);
        await driver.InputAsync("\x1b]");
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(45));
        await driver.InputAsync("104\x1b");
        await driver.InputAsync("\\");
        await driver.InputAsync("\x1b]4;0;rgb:1/80/");
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(45));
        await driver.InputAsync("ffff\x1b\\\x1b]4;2;#aa00fe\a\x1b]12;#abcd09\a\x1b]11;#101010\x1b\\\x1b]10;#ededed\a");
        const string OutOfRange = "\x1b]4;256;#ffffff\a", Malformed = "\x1b]4;1;rgb:10000/0/0\a", Unrequested = "\x1b]4;8;#ffffff\a";
        await driver.InputAsync(OutOfRange + Malformed + Unrequested);
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(299));
        Assert.IsFalse(large.IsCompleted);
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(1));
        TerminalPalette palette = await large.WaitAsync(Bound);
        CollectionAssert.AreEqual(new Color?[] { Color.Rgb(17, 128, 255), null, Color.Rgb(170, 0, 254), null }, palette.Palette.ToArray());
        Assert.AreEqual(Color.Rgb(0x10, 0x10, 0x10), palette.DefaultBackground);
        Assert.AreEqual(Color.Rgb(0xed, 0xed, 0xed), palette.DefaultForeground);
        Assert.AreEqual(Color.Rgb(0xab, 0xcd, 9), palette.CursorColor);
        Assert.AreEqual(PaletteDetectionStatus.Cached, host.PaletteDetectionStatus);
        Assert.AreEqual(palette.Palette[0], (await small.WaitAsync(Bound)).Palette.Single());
        Assert.AreSame(palette, await host.GetPaletteAsync(4).WaitAsync(Bound));
        Assert.AreEqual(2, (await host.GetPaletteAsync(2).WaitAsync(Bound)).Palette.Count);
        Assert.IsFalse(Take(session).Contains("\x1b]4;"));
        CollectionAssert.AreEqual(new[] { NumericBel, NumericSt, OutOfRange, Malformed, Unrequested }, osc);
        await driver.InputAsync("\x1b]4;2;#ffffff\a");
        Assert.AreEqual(6, osc.Count, "A valid but no longer solicited indexed reply is available to applications.");
        Assert.AreEqual(Color.Rgb(170, 0, 254), palette.Palette[2]);
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    [DataRow(TerminalInputParserMode.Shadow)]
    public async Task ThemeWaitAndResizeUseFreshReportsAndOwnerEvents(TerminalInputParserMode mode)
    {
        await using HostedRuntimeDriver driver = new(terminal: true, width: 40, height: 12, input: new() { ParserMode = mode });
        CliRenderer host = driver.Host;
        NativeSession session = host.Context.Session;
        List<ThemeMode> changes = [];
        List<string> unclaimed = [];
        using var raw = host.PrependInputHandler(bytes => { unclaimed.Add(Encoding.ASCII.GetString(bytes.Span)); return true; });
        host.ThemeModeChanged += (_, mode) =>
        {
            Assert.IsTrue(host.CheckAccess());
            Assert.AreEqual(mode, host.ThemeMode);
            changes.Add(mode);
        };
        Task<ThemeMode?> timed = host.WaitForThemeModeAsync(TimeSpan.FromMilliseconds(5));
        Task<ThemeMode?> first = host.WaitForThemeModeAsync(Timeout.InfiniteTimeSpan);
        await driver.StartAsync();
        string startup = Take(session);
        StringAssert.Contains(startup, ThemeQuery);
        Assert.AreEqual(1, Count(startup, PixelQuery));
        await driver.InputAsync(Da1 + "\x1b]10;#ffffff\a");
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(5));
        Assert.IsNull(await timed.WaitAsync(Bound));
        Assert.IsFalse(first.IsCompleted);
        await driver.InputAsync("\x1b]11;#808080\x1b\\\x1b]11;rgb:0/0/0\a");
        Assert.AreEqual(ThemeMode.Dark, await first.WaitAsync(Bound));
        CollectionAssert.AreEqual(new[] { ThemeMode.Dark }, changes);
        await driver.InputAsync("\x1b[?997;2n\x1b[?997;1n");
        Assert.AreEqual(1, Count(Take(session), ThemeQuery));
        Assert.AreEqual(ThemeMode.Dark, host.ThemeMode, "The notification is a refresh trigger, not a theme value.");
        await driver.InputAsync("\x1b]11;rgb:ffff/ffff/");
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(45));
        await driver.InputAsync("ffff\a");
        Assert.AreEqual(ThemeMode.Light, await host.WaitForThemeModeAsync(TimeSpan.Zero));
        CollectionAssert.AreEqual(new[] { ThemeMode.Dark, ThemeMode.Light }, changes);
        Assert.IsEmpty(unclaimed);

        await driver.ResizeAsync(45, 13);
        await driver.ResizeAsync(70, 20);
        Assert.IsNull(host.Resolution);
        Assert.AreEqual(0, Count(Take(session), PixelQuery), "Only one untagged report can be outstanding.");
        await driver.InputAsync("\x1b[4;480;800t"); // Old size: consume it privately and issue one query for the latest resize.
        Assert.IsNull(host.Resolution);
        Assert.AreEqual(1, Count(Take(session), PixelQuery));
        const string Invalid = "\x1b[4;8;2147483648t";
        await driver.InputAsync(Invalid + "\x1b[4;600;");
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(45));
        await driver.InputAsync("1400t");
        Assert.AreEqual(new PixelResolution(1400, 600), host.Resolution);
        CollectionAssert.AreEqual(new[] { Invalid }, unclaimed);
        await driver.ResizeAsync(70, 20);
        Assert.AreEqual(new PixelResolution(1400, 600), host.Resolution);
        Assert.AreEqual(0, Count(Take(session), PixelQuery));
        await driver.ResizeAsync(71, 21);
        Assert.IsNull(host.Resolution);
        Assert.AreEqual(1, Count(Take(session), PixelQuery));
        await driver.RunUntilIdleAsync();
        Assert.IsNull(host.Resolution);
        await driver.InputAsync("\x1b[4;620;1420t");
        Assert.AreEqual(new PixelResolution(1420, 620), host.Resolution, "A late reply still describes the current query.");
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    [DataRow(TerminalInputParserMode.Shadow)]
    public async Task IssuedQueriesKeepBarePrefixesWithStartupSentinelDisabled(TerminalInputParserMode mode)
    {
        await using HostedRuntimeDriver driver = new(terminal: true,
            input: new() { ParserMode = mode, CapabilityTimeout = TimeSpan.Zero });
        CliRenderer host = driver.Host;
        NativeSession session = host.Context.Session;
        List<string> raw = [], keys = [];
        using var handler = host.AddInputHandler(bytes => { raw.Add(Encoding.ASCII.GetString(bytes.Span)); return false; });
        host.KeyDown += (_, key) => keys.Add(key.Key);
        await driver.StartAsync();
        string startup = Take(session);
        StringAssert.Contains(startup, ThemeQuery);
        StringAssert.Contains(startup, PixelQuery);

        TimeSpan split = TimeSpan.FromMilliseconds(45);
        await driver.InputAsync("\x1b]11;rgb:ffff/ffff/");
        await driver.AdvanceAsync(split);
        await driver.InputAsync("ffff\a");
        Assert.AreEqual(ThemeMode.Light, host.ThemeMode);
        await driver.InputAsync("\x1b[");
        await driver.AdvanceAsync(split);
        await driver.InputAsync("4");
        await driver.AdvanceAsync(split);
        await driver.InputAsync(";480;800t");
        Assert.AreEqual(new PixelResolution(800, 480), host.Resolution);
        Assert.IsEmpty(raw);

        Task<TerminalPalette> palette = null!;
        await driver.DispatchAsync(() => palette = host.GetPaletteAsync(2));
        StringAssert.Contains(Take(session), "\x1b]4;0;?\a\x1b]4;1;?\a");
        await driver.InputAsync("\x1b]");
        await driver.AdvanceAsync(split);
        await driver.InputAsync("4;0;#123456\a");
        await driver.InputAsync("\x1b");
        await driver.AdvanceAsync(split);
        CollectionAssert.AreEqual(new[] { "escape" }, keys, "A lone Escape still expires at the ordinary key deadline.");
        await driver.InputAsync("]4;1;#654321\x1b\\x");
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(300));
        CollectionAssert.AreEqual(new Color?[] { Color.FromHex("#123456"), Color.FromHex("#654321") },
            (await palette.WaitAsync(Bound)).Palette.ToArray());
        CollectionAssert.AreEqual(new[] { "\x1b", "x" }, raw);
        CollectionAssert.AreEqual(new[] { "escape", "x" }, keys);
        Assert.IsEmpty(host.DrainInputParserDifferences().Differences);
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    [DataRow(TerminalInputParserMode.Shadow)]
    public async Task TerminalEofRetiresOnlyIncompleteOutstandingReplies(TerminalInputParserMode mode)
    {
        foreach (bool recovered in new[] { false, true })
        {
            await CheckEofAsync("]11;rgb:ff/", recovered);
            await CheckEofAsync("[4;48", recovered);
            await CheckEofAsync("]4;0;rgb:12/", recovered, paletteQuery: true);
            await CheckEofAsync("]4;0;#1234\x1b", recovered, paletteQuery: true);
        }
        await CheckEofAsync("]", recovered: true);
        await CheckEofAsync("[", recovered: true);
        await CheckEofAsync("]104\x1b", recovered: false);
        await CheckEofAsync("", recovered: false); // A genuine lone Escape still reaches the app at EOF.

        async Task CheckEofAsync(string tail, bool recovered, bool paletteQuery = false)
        {
            await using HostedRuntimeDriver driver = new(terminal: true,
                input: new() { ParserMode = mode, CapabilityTimeout = TimeSpan.Zero });
            CliRenderer host = driver.Host;
            List<string> raw = [], osc = [], keys = [];
            using var handler = host.AddInputHandler(bytes => { raw.Add(Encoding.UTF8.GetString(bytes.Span)); return false; });
            using var subscription = host.SubscribeOsc(bytes => osc.Add(Encoding.UTF8.GetString(bytes.Span)));
            host.KeyDown += (_, key) => keys.Add(key.Key);
            await driver.StartAsync();
            string setup = Take(host.Context.Session);
            StringAssert.Contains(setup, ThemeQuery);
            StringAssert.Contains(setup, PixelQuery);

            Task<TerminalPalette>? pending = null;
            if (paletteQuery)
            {
                using CancellationTokenSource cancellation = new();
                Task<TerminalPalette> cancelled = null!;
                await driver.DispatchAsync(() =>
                {
                    pending = host.GetPaletteAsync(1);
                    cancelled = host.GetPaletteAsync(1, cancellation.Token);
                });
                StringAssert.Contains(Take(host.Context.Session), "\x1b]4;0;?\a");
                cancellation.Cancel();
                await Assert.ThrowsAsync<OperationCanceledException>(async () => await cancelled.WaitAsync(Bound));
                Assert.AreEqual(PaletteDetectionStatus.Detecting, host.PaletteDetectionStatus);
                await driver.InputAsync("\x1b]11;#ffffff\a\x1b[4;480;800t");
                Assert.AreEqual(ThemeMode.Light, host.ThemeMode);
                Assert.AreEqual(new PixelResolution(800, 480), host.Resolution);
            }

            const string ApplicationOsc = "\x1b]104\a";
            await driver.InputAsync("x" + ApplicationOsc + "\x1b");
            if (recovered) await driver.AdvanceAsync(TimeSpan.FromMilliseconds(45));
            if (tail.Length != 0) await driver.InputAsync(tail);
            await driver.EndInputAsync();

            bool escape = recovered || tail.Length == 0;
            CollectionAssert.AreEqual(escape ? new[] { "x", ApplicationOsc, "\x1b" } : ["x", ApplicationOsc], raw,
                $"{mode}, recovered={recovered}, tail={tail}");
            CollectionAssert.AreEqual(new[] { ApplicationOsc }, osc);
            CollectionAssert.AreEqual(escape ? new[] { "x", "escape" } : ["x"], keys);
            Assert.IsNull(host.Resolution);
            Assert.AreEqual(paletteQuery ? ThemeMode.Light : (ThemeMode?)null, host.ThemeMode);
            Assert.AreEqual(PaletteDetectionStatus.Idle, host.PaletteDetectionStatus);
            if (pending is not null)
                await Assert.ThrowsAsync<OperationCanceledException>(async () => await pending.WaitAsync(Bound));
        }
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    [DataRow(TerminalInputParserMode.Shadow)]
    public async Task SplitOscTerminatorCompletesOnlyOnAnAdjacentBackslash(TerminalInputParserMode mode)
    {
        await using HostedRuntimeDriver driver = new(terminal: true,
            input: new() { ParserMode = mode, CapabilityTimeout = TimeSpan.Zero });
        CliRenderer host = driver.Host;
        List<string> raw = [], osc = [], keys = [];
        using var handler = host.AddInputHandler(bytes => { raw.Add(Encoding.ASCII.GetString(bytes.Span)); return false; });
        using var subscription = host.SubscribeOsc(bytes => osc.Add(Encoding.ASCII.GetString(bytes.Span)));
        host.KeyDown += (_, key) => keys.Add(key.Key);
        await driver.StartAsync();
        await driver.InputAsync("\x1b]11;#000000\a\x1b[4;480;800t");
        Task<TerminalPalette> pending = null!;
        await driver.DispatchAsync(() => pending = host.GetPaletteAsync(1));
        StringAssert.Contains(Take(host.Context.Session), "\x1b]4;0;?\a");

        TimeSpan split = TimeSpan.FromMilliseconds(45);
        await driver.InputAsync("\x1b]104\x1b\\");
        await driver.InputAsync("\x1b]104\x1b");
        await driver.AdvanceAsync(split);
        await driver.InputAsync("\\");
        await driver.InputAsync("\x1b]");
        await driver.AdvanceAsync(split);
        await driver.InputAsync("104\x1b");
        await driver.AdvanceAsync(split);
        await driver.InputAsync("\\x");
        const string Complete = "\x1b]104\x1b\\";
        CollectionAssert.AreEqual(new[] { Complete, Complete, Complete, "x" }, raw);
        CollectionAssert.AreEqual(new[] { Complete, Complete, Complete }, osc);
        CollectionAssert.AreEqual(new[] { "x" }, keys);
        Assert.IsEmpty(host.DrainInputParserDifferences().Differences);

        // A different byte after the candidate terminator must still be delivered by the key lane.
        await driver.InputAsync("\x1b]");
        await driver.InputAsync("104\x1b");
        await driver.AdvanceAsync(split);
        await driver.InputAsync("q");
        Assert.AreEqual("q", keys[^1]);
        Assert.AreEqual(3, osc.Count);
        await driver.InputAsync("\x1b]4;0;#123456\x1b\\");
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(300));
        Assert.AreEqual(Color.FromHex("#123456"), (await pending.WaitAsync(Bound)).Palette.Single());

        await driver.InputAsync("\x1b[?997;1n");
        StringAssert.Contains(Take(host.Context.Session), ThemeQuery);
        await driver.InputAsync("\x1b]");
        await driver.InputAsync("104\x1b");
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(250));
        await driver.InputAsync("\\");
        Assert.AreEqual("\\", keys[^1], "A backslash after the response window is normal key input.");
        Assert.AreEqual(3, osc.Count);

        await driver.InputAsync("\x1b\\\x1b[");
        await driver.EndInputAsync();
        CollectionAssert.AreEqual(new[] { "\\", "escape", "[" }, keys.TakeLast(3).ToArray());
        CollectionAssert.AreEqual(new[] { "\x1b\\", "\x1b", "[" }, raw.TakeLast(3).ToArray());
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed, false)]
    [DataRow(TerminalInputParserMode.Managed, true)]
    [DataRow(TerminalInputParserMode.Native, false)]
    [DataRow(TerminalInputParserMode.Native, true)]
    [DataRow(TerminalInputParserMode.Shadow, false)]
    [DataRow(TerminalInputParserMode.Shadow, true)]
    public async Task SplitOscTerminatorSurvivesUnrelatedQueryExpiry(TerminalInputParserMode mode, bool startupExpires)
    {
        await using HostedRuntimeDriver driver = new(terminal: true, input: new()
        {
            ParserMode = mode,
            CapabilityTimeout = startupExpires ? TimeSpan.FromMilliseconds(200) : TimeSpan.Zero,
        });
        CliRenderer host = driver.Host;
        List<string> raw = [], osc = [], keys = [];
        using var handler = host.AddInputHandler(bytes => { raw.Add(Encoding.ASCII.GetString(bytes.Span)); return false; });
        using var subscription = host.SubscribeOsc(bytes => osc.Add(Encoding.ASCII.GetString(bytes.Span)));
        host.KeyDown += (_, key) => keys.Add(key.Key);
        await driver.StartAsync();
        StringAssert.Contains(Take(host.Context.Session), PixelQuery);
        // Finish the startup color query in both cases; leave only the selected
        // overlapping query unanswered (DA1 at 200 ms or pixels at 250 ms).
        await driver.InputAsync("\x1b]11;#000000\a");
        if (startupExpires) await driver.InputAsync("\x1b[4;480;800t");
        Task<TerminalPalette> palette = null!;
        await driver.DispatchAsync(() => palette = host.GetPaletteAsync(1));
        StringAssert.Contains(Take(host.Context.Session), "\x1b]4;0;?\a");

        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(125));
        await driver.InputAsync("\x1b]");
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(45));
        await driver.InputAsync("104\x1b");
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(95));
        Assert.AreEqual(PaletteDetectionStatus.Detecting, host.PaletteDetectionStatus);
        Assert.IsEmpty(raw, "The unrelated timeout must not release the pending Escape.");
        await driver.InputAsync("\\x");
        const string Complete = "\x1b]104\x1b\\";
        CollectionAssert.AreEqual(new[] { Complete, "x" }, raw);
        CollectionAssert.AreEqual(new[] { Complete }, osc);
        CollectionAssert.AreEqual(new[] { "x" }, keys);
        Assert.IsEmpty(host.DrainInputParserDifferences().Differences);

        // Another candidate crosses the actual palette deadline at 300 ms, so
        // a late backslash cannot complete it or swallow the following key.
        await driver.InputAsync("\x1b]");
        await driver.InputAsync("104\x1b");
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(45));
        Assert.IsNull((await palette.WaitAsync(Bound)).Palette.Single());
        Assert.AreEqual(PaletteDetectionStatus.Cached, host.PaletteDetectionStatus);
        if (mode == TerminalInputParserMode.Native) Assert.AreEqual("escape", keys[^1]);
        await driver.InputAsync("\\y");
        CollectionAssert.AreEqual(new[] { Complete }, osc);
        CollectionAssert.AreEqual(new[] { "\\", "y" }, keys.TakeLast(2).ToArray());
        CollectionAssert.AreEqual(new[] { "\\", "y" }, raw.TakeLast(2).ToArray());
    }

    [TestMethod]
    public async Task CoalescedThemeNotificationStillSupersedesAnAlreadyAdmittedPalette()
    {
        const string Indexed = "\x1b]4;0;?\a";
        StringBuilder transcript = new();
        TaskCompletionSource replacement = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using HostedRuntimeDriver driver = new(terminal: true, output: SessionOutput.ToWriter(bytes =>
        {
            transcript.Append(Encoding.ASCII.GetString(bytes));
            if (Count(transcript.ToString(), Indexed) == 2) replacement.TrySetResult();
            return bytes.Length;
        }));
        CliRenderer host = driver.Host;
        await driver.StartAsync();
        await driver.InputAsync(Da1 + "\x1b]11;#000000\a");
        await driver.InputAsync("\x1b[?997;1n");
        Assert.AreEqual(2, Count(transcript.ToString(), ThemeQuery)); // Startup and one refresh.
        Task<TerminalPalette> waiting = null!;
        using CancellationTokenSource cancellation = new();
        Task<TerminalPalette> cancelled = null!;
        await driver.DispatchAsync(() =>
        {
            waiting = host.GetPaletteAsync(1);
            cancelled = host.GetPaletteAsync(1, cancellation.Token);
        });
        Assert.AreEqual(1, Count(transcript.ToString(), Indexed));
        int beforeSecond = transcript.Length;
        await driver.InputAsync("\x1b[?997;2n");
        Assert.AreEqual(beforeSecond, transcript.Length, "The second scheme notification did not send another theme query.");
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await cancelled.WaitAsync(Bound));
        await driver.InputAsync("\x1b]4;0;#123456\a\x1b]11;#000000\a");
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(300));
        await replacement.Task.WaitAsync(Bound);
        Assert.IsFalse(waiting.IsCompleted, "Callers of the superseded sweep are waiting for fresh data.");
        Assert.AreEqual(PaletteDetectionStatus.Detecting, host.PaletteDetectionStatus);
        await driver.InputAsync("\x1b]4;0;#654321\a\x1b]11;#ffffff\a");
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(300));
        TerminalPalette latest = await waiting.WaitAsync(Bound);
        Assert.AreEqual(Color.FromHex("#654321"), latest.Palette.Single());
        Assert.AreSame(latest, await host.GetPaletteAsync(1).WaitAsync(Bound));
        Assert.AreEqual(2, Count(transcript.ToString(), Indexed));
    }

    [TestMethod]
    public async Task PalettePublishesNativeAnsiFallbackAndInvalidatesForThemeChanges()
    {
        await using HostedRuntimeDriver driver = new(terminal: true, options: new()
        {
            Environment = new Dictionary<string, string> { ["TERM"] = "xterm-256color" },
        });
        CliRenderer host = driver.Host;
        NativeSession session = host.Context.Session;
        Color sample = Color.Rgb(0x12, 0x34, 0x56);
        using TextRenderable text = new(host.Context) { Content = "sample", Foreground = sample };
        host.Root.Add(text);
        await driver.StartAsync();
        bool windows = OperatingSystem.IsWindows();
        Assert.IsTrue(await driver.ReadAsync(() => host.Capabilities.Ansi256 && host.Capabilities.Rgb == windows));
        Assert.IsFalse(Take(session).Contains("\x1b[38;5;0m"));
        Task<TerminalPalette>? explicitQuery = null;
        if (windows) await driver.DispatchAsync(() => explicitQuery = host.GetPaletteAsync());
        await driver.InputAsync(Da1 + "\x1b]4;0;#123456\a\x1b]11;#000000\a");
        await driver.RunUntilIdleAsync();
        if (windows) Assert.IsFalse(Take(session).Contains("\x1b[38;5;0m"), "ConPTY keeps truecolor even after a palette reply.");
        else StringAssert.Contains(Take(session), "\x1b[38;5;0m");
        if (explicitQuery is not null) await explicitQuery.WaitAsync(Bound);
        TerminalPalette original = await host.GetPaletteAsync().WaitAsync(Bound);
        Assert.AreEqual(sample, original.Palette[0]);

        await driver.InputAsync("\x1b[?997;1n");
        if (windows) await driver.DispatchAsync(() => explicitQuery = host.GetPaletteAsync());
        Assert.AreEqual(PaletteDetectionStatus.Detecting, host.PaletteDetectionStatus);
        await driver.InputAsync("\x1b]11;#eeeeee\a\x1b]4;1;#123456\a");
        await driver.RunUntilIdleAsync();
        if (windows) Assert.IsFalse(Take(session).Contains("\x1b[38;5;1m"));
        else StringAssert.Contains(Take(session), "\x1b[38;5;1m");
        if (explicitQuery is not null) await explicitQuery.WaitAsync(Bound);
        TerminalPalette next = await host.GetPaletteAsync().WaitAsync(Bound);
        Assert.IsNull(next.Palette[0]);
        Assert.AreEqual(sample, next.Palette[1]);
        Assert.AreEqual(sample, original.Palette[0]);
    }

    [TestMethod]
    public async Task PaletteWaitSurvivesPressureAndCancelsAcrossSuspendOrStop()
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
        await driver.InputAsync(Da1);
        await driver.RunUntilIdleAsync();
        Task<TerminalPalette> pending = null!;
        byte[] prefix = new byte[(int)session.WriteLimit];
        await driver.DispatchAsync(() =>
        {
            output.Clear();
            writable = false;
            session.Write(prefix);
            pending = host.GetPaletteAsync(2);
        });
        try
        {
            await driver.AdvanceAsync(TimeSpan.FromSeconds(6));
            Assert.IsFalse(pending.IsCompleted, "The terminal has not yet received the query.");
            Assert.IsEmpty(output);
        }
        finally { await driver.DispatchAsync(() => { writable = true; session.NotifyWritable(); }); }
        CollectionAssert.AreEqual(prefix, output.Take(prefix.Length).ToArray());
        StringAssert.StartsWith(Encoding.ASCII.GetString(output.Skip(prefix.Length).ToArray()), "\x1b]4;0;?\a\x1b]4;1;?\a");
        await driver.SettleTerminalTransitionAsync(host.SuspendAsync());
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await pending.WaitAsync(Bound));
        Assert.IsNull(host.Resolution);
        Assert.AreEqual(PaletteDetectionStatus.Idle, host.PaletteDetectionStatus);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => host.GetPaletteAsync());
        await driver.SettleTerminalTransitionAsync(host.ResumeAsync());
        await driver.DispatchAsync(() => pending = host.GetPaletteAsync(4));
        Task<ThemeMode?> theme = host.WaitForThemeModeAsync(Timeout.InfiniteTimeSpan);
        await driver.StopAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await pending.WaitAsync(Bound));
        Assert.IsNull(await theme.WaitAsync(Bound));
        await driver.WaitForTimerDisposalsAsync();
    }

    [TestMethod]
    public async Task UninitializedAndInvalidRequestsDoNotSendQueries()
    {
        await using HostedRuntimeDriver driver = new();
        CliRenderer host = driver.Host;
        await driver.StartAsync();
        _ = Take(host.Context.Session);
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => host.GetPaletteAsync(0));
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => host.GetPaletteAsync(257));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => host.GetPaletteAsync());
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => host.WaitForThemeModeAsync(TimeSpan.FromSeconds(-2)));
        await driver.InputAsync("\x1b]11;#abcdef\a\x1b[4;1;2t");
        Assert.IsNull(host.ThemeMode);
        Assert.IsNull(host.Resolution);
        Assert.AreEqual(PaletteDetectionStatus.Idle, host.PaletteDetectionStatus);
        Assert.AreEqual("", Take(host.Context.Session));
    }

    [TestMethod]
    public async Task TransportCancellationInThemeEventCancelsCompletingPalette()
    {
        await using HostedRuntimeDriver driver = new(terminal: true);
        CliRenderer host = driver.Host;
        host.ThemeModeChanged += (_, _) => host.Context.Session.CancelTransport();
        host.KeyDown += (_, _) => Assert.Fail("No input may follow transport cancellation.");
        await driver.StartAsync();
        await driver.InputAsync(Da1);
        Task<TerminalPalette> pending = null!;
        await driver.DispatchAsync(() => pending = host.GetPaletteAsync(1));
        await driver.InputAsync("\x1b]4;0;#123456\a\x1b]10;#111111\a" +
            string.Concat(new[] { 12, 13, 14, 15, 16, 17, 19 }.Select(code => $"\x1b]{code};#333333\a")) + "\x1b]11;#222222\ax");
        await driver.JoinAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await pending.WaitAsync(Bound));
        Assert.AreEqual(ThemeMode.Dark, host.ThemeMode);
        Assert.AreEqual(PaletteDetectionStatus.Idle, host.PaletteDetectionStatus);
    }

    [TestMethod]
    [DataRow("3.5a", true)]
    [DataRow("3.6", false)]
    public async Task MaximumSweepUsesCheckedTmuxRouting(string version, bool wrap)
    {
        await using HostedRuntimeDriver driver = new(terminal: true, options: new()
        {
            Environment = new Dictionary<string, string> { ["TERM"] = "tmux-256color", ["TMUX"] = "/tmp/tmux,1,2" },
        });
        CliRenderer host = driver.Host;
        NativeSession session = host.Context.Session;
        await driver.StartAsync();
        Assert.IsFalse(Take(session).Contains("\x1b]4;0;?\a"), "The OSC 4 form waits for startup terminal identification.");
        Task<TerminalPalette>? explicitQuery = null;
        if (OperatingSystem.IsWindows()) await driver.DispatchAsync(() => explicitQuery = host.GetPaletteAsync(16));
        await driver.InputAsync($"\x1bP>|tmux {version}\x1b\\" + Da1 + "\x1b[4;480;800t");
        string initial = Take(session);
        Task<TerminalPalette> pending = null!;
        await driver.DispatchAsync(() => pending = host.GetPaletteAsync(256));
        string extension = Take(session);
        StringAssert.Contains(initial, Packet(0, 16) + ThemeQuery + "\x1b]12;?\a");
        Assert.AreEqual(Packet(16, 240), extension);
        Assert.IsFalse(initial.Contains("\x1b]13;?\a"));
        await driver.InputAsync("\x1b]4;255;#123456\a");
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(300));
        TerminalPalette palette = await pending.WaitAsync(Bound);
        if (explicitQuery is not null) await explicitQuery.WaitAsync(Bound);
        Assert.AreEqual(256, palette.Palette.Count);
        Assert.AreEqual(Color.Rgb(18, 52, 86), palette.Palette[255]);
        Assert.IsNull(palette.Palette[0]);

        string Packet(int start, int count)
        {
            string query = string.Concat(Enumerable.Range(start, count).Select(i => FormattableString.Invariant($"{(wrap ? "\x1b" : "")}\x1b]4;{i};?\a")));
            return wrap ? "\x1bPtmux;" + query + "\x1b\\" : query;
        }
    }

    private static int Count(string text, string value) => text.Split(value, StringSplitOptions.None).Length - 1;
    private static string Take(NativeSession session) => Encoding.UTF8.GetString(session.TakeMemoryOutput());
}
