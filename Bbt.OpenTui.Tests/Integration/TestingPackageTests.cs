using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class TestingPackageTests
{
    [TestMethod]
    public void ManualTimeCoalescesPeriodsAndUsesRegistrationOrder()
    {
        ManualTimeProvider clock = new();
        List<string> calls = [];
        TimeSpan period = TimeSpan.FromMilliseconds(1);
        using ITimer first = clock.CreateTimer(_ => calls.Add("first"), null, period, period);
        using ITimer second = clock.CreateTimer(_ => calls.Add("second"), null, period, TimeSpan.Zero);

        Assert.AreEqual(DateTimeOffset.UnixEpoch, clock.GetUtcNow());
        Assert.AreEqual(period, clock.UntilNextTimer);
        clock.Advance(TimeSpan.FromTicks(1));
        Assert.IsEmpty(calls);
        clock.Advance(TimeSpan.FromSeconds(1));

        CollectionAssert.AreEqual(new[] { "first", "second" }, calls);
        Assert.AreEqual(1, clock.PendingTimers);
        Assert.AreEqual(DateTimeOffset.UnixEpoch.AddSeconds(1).AddTicks(1), clock.GetUtcNow());
        clock.Advance(TimeSpan.Zero);
        Assert.HasCount(2, calls);
        clock.Advance(period);
        Assert.HasCount(3, calls);
        first.Dispose();
        Assert.IsNull(clock.UntilNextTimer);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ManualTimeRunsTheWholeDueBatchBeforeReportingFailures(bool multipleFailures)
    {
        ManualTimeProvider clock = new();
        List<string> calls = [];
        FormatException firstFailure = new("first callback");
        InvalidOperationException secondFailure = new("second callback");
        using ITimer later = clock.CreateTimer(_ => calls.Add("disposed"), null, TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);
        using ITimer nested = clock.CreateTimer(_ => calls.Add("nested"), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        using ITimer first = clock.CreateTimer(_ =>
        {
            calls.Add("first");
            later.Dispose();
            nested.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);
            clock.Advance(TimeSpan.Zero);
            throw firstFailure;
        }, null, TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        using ITimer second = clock.CreateTimer(_ =>
        {
            calls.Add("second");
            if (multipleFailures) throw secondFailure;
        }, null, TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        using ITimer last = clock.CreateTimer(_ => calls.Add("last"), null, TimeSpan.Zero, Timeout.InfiniteTimeSpan);

        if (multipleFailures)
        {
            AggregateException error = Assert.ThrowsExactly<AggregateException>(() => clock.Advance(TimeSpan.Zero));
            CollectionAssert.AreEqual(new Exception[] { firstFailure, secondFailure }, error.InnerExceptions.ToArray());
        }
        else Assert.AreSame(firstFailure, Assert.ThrowsExactly<FormatException>(() => clock.Advance(TimeSpan.Zero)));

        Assert.AreEqual(0, clock.PendingTimers);
        clock.Advance(TimeSpan.FromSeconds(1));
        CollectionAssert.AreEqual(new[] { "first", "nested", "second", "last" }, calls);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ThrowingTimerDoesNotStrandAPacedNativeFrame(bool advanceThroughFlush)
    {
        await using TestRenderer test = await TestRenderer.CreateAsync(new() { TargetFps = 10 });
        TimeSpan frameInterval = TimeSpan.FromMilliseconds(100);
        FormatException timerFailure = new("callback failed before the frame deadline ran");
        // Register before the render is scheduled, so this application timer runs first.
        using ITimer broken = test.Clock.CreateTimer(_ => throw timerFailure, null, frameInterval, Timeout.InfiniteTimeSpan);
        await test.DispatchAsync(() => test.Renderer.Root.Add(new TextRenderable(test.Renderer.Context) { Content = "ready" }));
        Assert.AreEqual(" ", (await test.CaptureAsync()).GetText(0, 0, 1));

        Assert.AreSame(timerFailure, await Assert.ThrowsExactlyAsync<FormatException>(() =>
            advanceThroughFlush ? test.FlushAsync(maxPasses: 1) : test.AdvanceAsync(frameInterval)));
        await test.FlushAsync();
        Assert.AreEqual(frameInterval, test.Clock.GetElapsedTime(0));
        Assert.AreEqual("ready", (await test.CaptureAsync()).GetText(0, 0, 5));
    }

    [TestMethod]
    public async Task PresentationAndRecorderOwnTheDeliveredFrames()
    {
        await using TestRenderer test = await TestRenderer.CreateAsync(new() { Width = 12, Height = 2 });
        using FrameRecorder recorder = new(test, capacity: 2);
        recorder.Start();
        FrameSnapshot unchanged = await test.RenderOnceAsync(); // Even an unchanged scene gets a new presentation.
        TextRenderable text = await test.ReadAsync(() =>
        {
            TextRenderable label = new(test.Renderer.Context) { Content = "界", Foreground = Color.Rgb(0, 255, 0) };
            test.Renderer.Root.Add(label);
            return label;
        });
        Assert.IsEmpty(unchanged.Diff(await test.CaptureAsync()));
        FrameSnapshot edited = await test.WaitForFrameAsync(frame => frame[0, 0].Text == "界");
        Assert.IsTrue(edited[1, 0].IsContinuation);
        Assert.AreEqual(text.Foreground, edited[0, 0].Foreground);
        Assert.IsEmpty(edited.Diff(FrameSnapshot.Deserialize(edited.Serialize())));

        await test.ResizeAsync(14, 2);
        FrameSnapshot resized = await test.RenderOnceAsync();
        recorder.Stop();
        await test.RenderOnceAsync();
        Assert.AreEqual(1L, recorder.DroppedFrames);
        CollectionAssert.AreEqual(new long[] { 1, 2 }, recorder.Frames.Select(frame => frame.Number).ToArray());
        Assert.IsTrue(recorder.Frames[0].FrameId < recorder.Frames[1].FrameId);
        Assert.AreEqual(TimeSpan.FromMilliseconds(200), recorder.Frames[0].Elapsed);
        Assert.AreEqual(TimeSpan.FromMilliseconds(300), recorder.Frames[1].Elapsed);
        await test.DisposeAsync();
        Assert.IsEmpty(edited.Diff(recorder.Frames[0].Snapshot));
        Assert.AreEqual(12, edited.Width);
        Assert.AreEqual(14, resized.Width);
        Assert.IsTrue(edited.Diff(resized).Any(line => line.StartsWith("Dimensions:", StringComparison.Ordinal)));
        Assert.ThrowsExactly<ObjectDisposedException>(() => test.CaptureAsync());
    }

    [TestMethod]
    [DataRow(TestKeyboardMode.Legacy)]
    [DataRow(TestKeyboardMode.ModifyOtherKeys)]
    public async Task NamedKeysTypeAndPasteThroughTheRealInputSource(TestKeyboardMode mode)
    {
        await using TestRenderer test = await TestRenderer.CreateAsync(new() { KeyboardMode = mode });
        List<KeyEventArgs> keys = [];
        List<PasteEventArgs> pastes = [];
        await test.DispatchAsync(() =>
        {
            test.Renderer.KeyDown += (_, key) => keys.Add(key);
            test.Renderer.Paste += (_, paste) => pastes.Add(paste);
        });

        await test.Keyboard.PressKeyAsync("escape");
        await test.Keyboard.PressKeyAsync("tab", KeyModifiers.Shift);
        await test.Keyboard.PressKeyAsync("up", KeyModifiers.Control | KeyModifiers.Alt);
        await test.Keyboard.PressKeyAsync("f3", KeyModifiers.Shift);
        await test.Keyboard.TypeTextAsync("A🧪");
        await test.Keyboard.PasteAsync("a\né👩‍💻");

        CollectionAssert.AreEqual(new[] { "escape", "tab", "up", "f3", "a", "🧪" }, keys.Select(key => key.Key).ToArray());
        Assert.AreEqual(KeyModifiers.Shift, keys[1].Modifiers);
        Assert.AreEqual(mode == TestKeyboardMode.Legacy ? InputProtocol.Legacy : InputProtocol.ModifyOtherKeys, keys[1].Protocol);
        Assert.AreEqual(KeyModifiers.Control | KeyModifiers.Alt, keys[2].Modifiers);
        Assert.AreEqual(KeyModifiers.Shift, keys[3].Modifiers);
        Assert.AreEqual("A", keys[4].Text);
        Assert.AreEqual("🧪", keys[5].Text);
        Assert.AreEqual("a\né👩‍💻", pastes.Single().Text);
        Assert.IsTrue(pastes.Single().IsComplete);
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    [DataRow(TerminalInputParserMode.Shadow)]
    public async Task LegacyControlChordsStayDistinctFromNamedControlKeys(TerminalInputParserMode parserMode)
    {
        await using TestRenderer test = await TestRenderer.CreateAsync(new() { ParserMode = parserMode });
        List<KeyEventArgs> keys = [];
        await test.DispatchAsync(() => test.Renderer.KeyDown += (_, key) => keys.Add(key));

        foreach ((string letter, string namedKey, string rawSequence) in new[]
        {
            ("h", "backspace", "\x7f"), ("i", "tab", "\t"), ("j", "linefeed", "\n"), ("m", "enter", "\r"),
        })
        {
            foreach (KeyModifiers modifiers in new[] { KeyModifiers.Control, KeyModifiers.Alt | KeyModifiers.Control })
            foreach (string spelling in new[] { letter, letter.ToUpperInvariant() })
            {
                await test.Keyboard.PressKeyAsync(spelling, modifiers);
                KeyEventArgs key = keys.Single();
                Assert.AreEqual((letter, modifiers, InputProtocol.ModifyOtherKeys), (key.Key, key.Modifiers, key.Protocol));
                Assert.IsNull(key.Text);
                keys.Clear();
            }

            await test.Keyboard.PressKeyAsync(namedKey);
            KeyEventArgs named = keys.Single();
            Assert.AreEqual((namedKey, KeyModifiers.None, InputProtocol.Legacy, rawSequence),
                (named.Key, named.Modifiers, named.Protocol, named.RawSequence));
            keys.Clear();
        }

        await test.Keyboard.PressKeyAsync("c", KeyModifiers.Control);
        KeyEventArgs ctrlC = keys.Single();
        Assert.AreEqual(("c", KeyModifiers.Control, InputProtocol.Legacy, "\x03"),
            (ctrlC.Key, ctrlC.Modifiers, ctrlC.Protocol, ctrlC.RawSequence));
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    [DataRow(TerminalInputParserMode.Shadow)]
    public async Task KittyReportsHaveRealModifiersAndEventKindsWithoutNegotiating(TerminalInputParserMode parserMode)
    {
        await using TestRenderer test = await TestRenderer.CreateAsync(new() { KeyboardMode = TestKeyboardMode.Kitty, ParserMode = parserMode });
        List<KeyEventArgs> keys = [];
        await test.DispatchAsync(() =>
        {
            Assert.IsFalse(test.Renderer.Capabilities.KittyKeyboard);
            test.Renderer.KeyDown += (_, key) => keys.Add(key);
            test.Renderer.KeyUp += (_, key) => keys.Add(key);
        });
        const KeyModifiers modifiers = KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Super | KeyModifiers.Hyper | KeyModifiers.Meta;
        await test.Keyboard.PressKeyAsync("pageup", modifiers);
        await test.Keyboard.PressKeyAsync("pageup", modifiers, KeyEventKind.Repeat);
        await test.Keyboard.PressKeyAsync("pageup", modifiers, KeyEventKind.Release);
        await test.Keyboard.PressKeyAsync("🧪");

        Assert.HasCount(4, keys);
        CollectionAssert.AreEqual(new[] { KeyEventKind.Press, KeyEventKind.Repeat, KeyEventKind.Release }, keys.Take(3).Select(key => key.Kind).ToArray());
        foreach (KeyEventArgs key in keys.Take(3))
        {
            Assert.AreEqual(InputProtocol.KittyKeyboard, key.Protocol);
            Assert.AreEqual("pageup", key.Key);
            Assert.AreEqual(modifiers, key.Modifiers);
            Assert.IsNull(key.Text);
        }
        Assert.AreEqual("\x1b[57354;63:3u", keys[2].RawSequence);
        Assert.AreEqual("🧪", keys[3].Text);
    }

    [TestMethod]
    public async Task MouseRoutesClickDragAndHorizontalScrollAgainstPresentedHits()
    {
        await using TestRenderer test = await TestRenderer.CreateAsync(new() { Width = 24, Height = 4 });
        List<PointerEventArgs> downs = [], ups = [], drags = [], scrolls = [];
        List<CellPoint> drops = [];
        await test.DispatchAsync(() =>
        {
            BoxRenderable from = new(test.Renderer.Context) { Layout = new() { Width = 8, Height = 2 } };
            BoxRenderable to = new(test.Renderer.Context) { Layout = new() { Width = 8, Height = 2 } };
            from.PointerDown += (_, pointer) => downs.Add(pointer);
            from.PointerUp += (_, pointer) => ups.Add(pointer);
            from.PointerDrag += (_, pointer) => drags.Add(pointer);
            to.PointerDrop += (_, pointer) => drops.Add(pointer.LocalPosition);
            to.PointerScroll += (_, pointer) => scrolls.Add(pointer);
            test.Renderer.Root.Add(from);
            test.Renderer.Root.Add(to);
        });
        await test.FlushAsync();
        await test.Mouse.ClickAsync(new(1, 1), MouseButton.Right, KeyModifiers.Shift | KeyModifiers.Alt);
        await test.Mouse.DragAsync(new(1, 0), new(4, 3), steps: 3);
        await test.Mouse.ScrollAsync(new(4, 3), ScrollDirection.Left, KeyModifiers.Control);

        Assert.HasCount(2, downs);
        Assert.HasCount(2, ups);
        Assert.AreEqual(MouseButton.Right, downs[0].Button);
        Assert.AreEqual(KeyModifiers.Shift | KeyModifiers.Alt, downs[0].Modifiers);
        CollectionAssert.AreEqual(new[] { new CellPoint(2, 1), new CellPoint(3, 2), new CellPoint(4, 3) }, drags.Select(pointer => pointer.Position).ToArray());
        Assert.AreEqual(new CellPoint(4, 1), drops.Single());
        Assert.AreEqual(ScrollDirection.Left, scrolls.Single().Scroll);
        Assert.AreEqual(KeyModifiers.Control, scrolls.Single().Modifiers);
        Assert.AreEqual(InputProtocol.SgrMouse, scrolls.Single().Terminal!.Protocol);
        Assert.AreEqual(new CellPoint(4, 3), test.Mouse.Position);
        Assert.IsEmpty(test.Mouse.PressedButtons);
    }

    [TestMethod]
    public async Task WaitsDriveManualDeadlinesAndDistinguishVisualAndSchedulerIdle()
    {
        await using TestRenderer test = await TestRenderer.CreateAsync();
        bool ready = false;
        using ITimer timer = test.Clock.CreateTimer(_ =>
        {
            Assert.IsTrue(test.Renderer.CheckAccess());
            ready = true;
        }, null, TimeSpan.FromMilliseconds(35), Timeout.InfiniteTimeSpan);
        await Assert.ThrowsExactlyAsync<TimeoutException>(() => test.WaitForAsync(() => ready, maxPasses: 0));
        Assert.AreEqual(0L, test.Clock.GetTimestamp());
        await test.WaitForAsync(() => ready, maxPasses: 1);
        Assert.AreEqual(TimeSpan.FromMilliseconds(35), test.Clock.GetElapsedTime(0));
        await test.WaitForAsync(() => ready, maxPasses: 0);

        using (test.Renderer.RequestLive())
        {
            await test.WaitForVisualIdleAsync(quietFrames: 2, maxPasses: 2);
            await Assert.ThrowsExactlyAsync<TimeoutException>(() => test.FlushAsync(maxPasses: 1));
        }
        await test.FlushAsync();
        await Assert.ThrowsExactlyAsync<TimeoutException>(() => test.WaitForFrameAsync(_ => false, maxPasses: 1));

        TextRenderable label = await test.ReadAsync(() =>
        {
            TextRenderable text = new(test.Renderer.Context);
            test.Renderer.Root.Add(text);
            return text;
        });
        int count = 0;
        using IDisposable changing = test.Renderer.AddFrameCallback(_ => label.Content = (++count).ToString());
        TimeoutException exhausted = await Assert.ThrowsExactlyAsync<TimeoutException>(() => test.WaitForVisualIdleAsync(maxPasses: 2));
        StringAssert.Contains(exhausted.Message, "Last presented frame:");
    }
}
