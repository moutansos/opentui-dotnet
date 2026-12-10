using System.Diagnostics;
using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class EmbeddedTerminalTests
{
    [TestMethod]
    public async Task LocalPtyChildReceivesInputAndResizeAndItsOutputReflows()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
        bool windows = OperatingSystem.IsWindows();
        using Process relay = new()
        {
            StartInfo = new(windows ? Path.Combine(AppContext.BaseDirectory, "WindowsConsoleVerifier.exe") : "python3")
            {
                ArgumentList = { windows ? "--embedded-relay" : Path.Combine(AppContext.BaseDirectory, "Fixtures", "embedded-terminal-pty.py") },
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            }
        };
        Assert.IsTrue(relay.Start());
        Task<string> stderr = relay.StandardError.ReadToEndAsync(deadline.Token);
        try
        {
            await using HostedRuntimeDriver driver = new(width: 14, height: 7);
            RenderContext scene = driver.Host.Context;
            var terminal = new EmbeddedTerminalRenderable(scene, new() { Columns = 10, Rows = 5 }) { TranslateX = 1, TranslateY = 1 };
            scene.Root.Add(terminal);
            List<EmbeddedTerminalDataEventArgs> outbound = [];
            List<(int, int)> resizes = [];
            terminal.Data += (_, data) => { Assert.IsTrue(driver.Host.CheckAccess()); outbound.Add(data); };
            terminal.TerminalResized += (_, size) =>
            {
                Assert.IsTrue(driver.Host.CheckAccess());
                Assert.AreEqual((size.Columns, size.Rows), terminal.Size);
                resizes.Add((size.Columns, size.Rows));
            };
            int compositions = 0;
            terminal.ScreenChanged += (_, _) =>
            {
                Assert.IsTrue(driver.Host.CheckAccess());
                Assert.AreEqual(terminal.Columns, terminal.CaptureScreen()!.Width);
                compositions++;
            };

            var initial = "\x1b[?1;1000;1004;1006;2004h\x1b[5n\x1b[1;32mPTY\x1b[0m\r\nABCDEFGHIJKLMNO"u8.ToArray();
            await TransferOutput(initial);
            await driver.StartAsync();
            var frame = await driver.RenderOnceAsync(8);
            Assert.AreEqual("PTY", frame.GetText(1, 1, 3));
            Assert.IsTrue(frame[1, 1].Attributes.HasFlag(TextAttributes.Bold));
            Assert.AreEqual("ABCDEFGHIJ", frame.GetText(1, 2, 10));
            Assert.AreEqual("KLMNO", frame.GetText(1, 3, 5));
            Assert.AreEqual(terminal.NativeNumber, driver.Backend!.CheckHit(2, 2));
            Assert.AreNotEqual(terminal.NativeNumber, driver.Backend.CheckHit(0, 0));
            Assert.HasCount(0, resizes);

            // Wire coordinates are one-based. The inset node receives a press and release at local 1,1.
            await driver.InputAsync("\x1b[<0;3;3M\x1b[<0;3;3m\x1b[A\x1b[200~one\ntwo\x1b[201~");
            Assert.IsTrue(terminal.Focused);
            var sent = await SendToChild();
            CollectionAssert.AreEqual(new[] { "\x1b[0n", "\x1b[I", "\x1b[<0;2;2M", "\x1b[<0;2;2m", "\x1bOA", "\x1b[200~one\ntwo\x1b[201~" },
                sent.Select(value => Encoding.UTF8.GetString(value.Bytes.Span)).ToArray());
            Assert.AreEqual(EmbeddedTerminalDataSource.Response, sent[0].Source);
            Assert.IsTrue(sent.Skip(1).All(value => value.Source == EmbeddedTerminalDataSource.Input));
            await TransferOutput("\x1b[5n"u8.ToArray());

            await driver.DispatchAsync(() => terminal.Layout = terminal.Layout with { Width = 6 });
            var reflow = await driver.RenderOnceAsync(8);
            CollectionAssert.AreEqual(new[] { (6, 5) }, resizes);
            Assert.AreEqual("ABCDEF", reflow.GetText(1, 2, 6));
            Assert.AreEqual("GHIJKL", reflow.GetText(1, 3, 6));
            Assert.AreEqual("MNO", reflow.GetText(1, 4, 3));
            Assert.AreNotEqual(terminal.NativeNumber, driver.Backend.CheckHit(7, 2));
            Assert.IsTrue(compositions > 1);

            await relay.StandardInput.WriteLineAsync("resize 6 5");
            await driver.InputAsync("r");
            await SendToChild();
            await TransferOutput("\r\nSIZE 6"u8.ToArray());
            Assert.AreEqual("SIZE 6", (await driver.RenderOnceAsync(8)).GetText(1, 5, 6));
            await relay.WaitForExitAsync(deadline.Token);
            Assert.AreEqual(0, relay.ExitCode, await stderr);

            async Task TransferOutput(byte[] expected)
            {
                byte[] bytes = new byte[expected.Length];
                try { await relay.StandardOutput.BaseStream.ReadExactlyAsync(bytes, deadline.Token); }
                catch (EndOfStreamException) { Assert.Fail($"PTY output ended early: {await stderr}"); }
                CollectionAssert.AreEqual(expected, bytes);
                terminal.Write(bytes);
            }

            async Task<EmbeddedTerminalDataEventArgs[]> SendToChild()
            {
                var batch = await driver.ReadAsync(() =>
                {
                    var pending = outbound.ToArray();
                    outbound.Clear();
                    return pending;
                });
                foreach (var data in batch)
                    await relay.StandardInput.WriteLineAsync($"write {Convert.ToHexString(data.Bytes.Span)}");
                return batch;
            }
        }
        finally
        {
            if (!relay.HasExited) relay.Kill(entireProcessTree: true);
            await relay.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [TestMethod]
    public void CheckedResourceComposesClippedCellsAndCopiesNativeState()
    {
        using ResourceContext owner = new(), other = new();
        using NativeEmbeddedTerminal terminal = new(owner, 8, 3, maxScrollback: 0);
        using OptimizedBuffer buffer = new(owner, 8, 3), second = new(owner, 8, 3), foreign = new(other, 8, 3);
        Assert.IsNull(terminal.Cursor);
        terminal.TransparentBackground = true;
        terminal.Write("\x1b[6 q\x1b]12;#12ab34\x07x\x1b[48;2;12;34;56m");
        terminal.Write("界\x1b[0mZ\x1b[5");
        terminal.Write("n");
        CollectionAssert.AreEqual("\x1b[0n"u8.ToArray(), terminal.DrainResponses());
        Assert.HasCount(0, terminal.DrainResponses());
        terminal.SetSelection(new(1, 0), new(3, 0));
        Assert.AreEqual("界Z", terminal.GetSelectedText());
        terminal.ClearSelection();
        terminal.ComposeTo(buffer);
        terminal.ComposeTo(second, x: -1);
        var screen = buffer.Capture();
        Assert.AreEqual("x界Z", screen.GetText(0, 0, 4));
        Assert.AreEqual(ColorIntent.Default, screen[0, 0].Background.Intent);
        Assert.AreEqual((byte)255, screen[0, 0].Background.Alpha);
        Assert.AreEqual(Color.Rgb(12, 34, 56), screen[1, 0].Background);
        Assert.IsTrue(screen[2, 0].IsContinuation);
        Assert.AreEqual("界Z", second.Capture().GetText(0, 0, 3));
        Assert.AreEqual(new EmbeddedTerminalCursor(new(4, 0), true, false, false, EmbeddedTerminalCursorStyle.Bar,
            Color.Rgb(18, 171, 52)), terminal.Cursor);
        Assert.AreEqual(new EmbeddedTerminalScroll(0, 3, 3), terminal.GetScroll());
        Assert.AreEqual(NativeHandleFailure.WrongContext, Assert.ThrowsExactly<NativeHandleException>(() => terminal.ComposeTo(foreign)).Failure);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => terminal.Resize(0, 3));
        Assert.AreEqual((8, 3), terminal.Size);
        terminal.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => terminal.Write("x"));
    }

    [TestMethod]
    public async Task NativeHitsAndSelectionAndFocusedKeyboardFollowSharedRouting()
    {
        await using HostedRuntimeDriver driver = new(width: 14, height: 6, headlessKittyInput: true);
        var scene = driver.Host.Context;
        var clip = new BoxRenderable(scene) { Layout = new() { Width = 5, Height = 2, Overflow = Overflow.Hidden } };
        var terminal = new EmbeddedTerminalRenderable(scene, new() { Columns = 10, Rows = 3 });
        clip.Add(terminal);
        scene.Root.Add(clip);
        terminal.Write("\x1b[?1004h\x1b[>3uhello world");
        List<string> sent = [];
        terminal.Data += (_, data) => sent.Add(Encoding.UTF8.GetString(data.Bytes.Span));
        driver.Host.KeyDown += (_, key) => { if (key.Key == "x") key.PreventDefault(); };
        await driver.StartAsync();
        var frame = await driver.RenderOnceAsync(5);
        Assert.AreEqual("hello", frame.GetText(0, 0, 5));
        Assert.AreEqual(" ", frame[5, 0].Text);
        Assert.AreNotEqual(terminal.NativeNumber, driver.Backend!.CheckHit(5, 0));
        await driver.InputAsync("\x1b[<0;1;1M\x1b[<32;5;1M\x1b[<0;5;1m");
        Assert.IsTrue(terminal.Focused);
        Assert.AreEqual("hello", scene.Selection.GetSelectedText());
        Assert.AreEqual("hello", terminal.GetSelectedText());
        var selected = await driver.RenderOnceAsync(5);
        Assert.AreEqual(frame[0, 0].Foreground, selected[0, 0].Background);
        await driver.InputAsync("\x1b[97;1:1u\x1b[97;1:2u\x1b[97;1:3u\x1b[120;1:1u");
        await driver.DispatchAsync(() => terminal.Visible = false);
        await driver.InputAsync("\x1b[97;1:3u");
        Assert.IsFalse(terminal.Focused);
        Assert.IsFalse(terminal.HasSelection);
        // With Kitty event types but without report-all-keys, printable press and repeat still send text.
        CollectionAssert.AreEqual(new[] { "\x1b[I", "a", "a", "\x1b[97;1:3u", "\x1b[O" }, sent,
            string.Join(", ", sent.Select(value => Convert.ToHexString(Encoding.UTF8.GetBytes(value)))));
    }

    [TestMethod]
    public void ScrollbackAndModeAwareEncoderPreserveNativeViewportAndReplyBounds()
    {
        using ResourceContext owner = new();
        using NativeEmbeddedTerminal terminal = new(owner, 8, 3);
        terminal.Write("first\r\nsecond\r\nthird\r\nfourth");
        Assert.AreEqual(new EmbeddedTerminalScroll(0, 4, 3), terminal.GetScroll());
        terminal.Scroll(-3);
        Assert.AreEqual(new EmbeddedTerminalScroll(1, 4, 3), terminal.GetScroll());
        terminal.Write("\x1b[?1049h\x1b[?1003;1006h");
        Assert.AreEqual(new EmbeddedTerminalScroll(0, 3, 3), terminal.GetScroll());
        CollectionAssert.AreEqual("\x1b[<35;2;2M"u8.ToArray(), terminal.EncodeMouse(MouseEventKind.Move, new(1, 1)));
        Assert.HasCount(0, terminal.EncodeMouse(MouseEventKind.Move, new(1, 1)));
        terminal.Write("\x1b[?1016h");
        Assert.HasCount(0, terminal.EncodeMouse(MouseEventKind.Move, new(2, 1)));
        CollectionAssert.AreEqual("one\rtwo"u8.ToArray(), terminal.EncodePaste("one\ntwo"u8));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => terminal.EncodePaste(new byte[1024 * 1024 + 1]));

        terminal.Write(string.Concat(Enumerable.Repeat("\x1b[5n", 1024 * 1024 / 4 + 1)));
        Assert.AreEqual(OT_OUTPUT_BACKPRESSURE, Assert.ThrowsExactly<NativeException>(() => terminal.DrainResponses()).Error.Status);
        byte[] retained = terminal.DrainResponses();
        Assert.HasCount(1024 * 1024, retained);
        Assert.IsTrue(retained.AsSpan(^4).SequenceEqual("\x1b[0n"u8));
        Assert.HasCount(0, terminal.DrainResponses());
    }

    [TestMethod]
    public void ResizeAndComposeCallbacksCanWriteAndDisposeOnOwner()
    {
        using RenderContext scene = new();
        scene.Session.ResizeRenderer(12, 4);
        var terminal = new EmbeddedTerminalRenderable(scene, new() { Columns = 5, Rows = 2 });
        scene.Root.Add(terminal);
        terminal.Write("first");
        bool wrote = false;
        terminal.ScreenChanged += (_, _) =>
        {
            if (wrote) return;
            wrote = true;
            terminal.Write("\r\nnext");
        };
        Assert.AreEqual("first", scene.Render().Presentation.GetAwaiter().GetResult()!.GetText(0, 0, 5));
        Assert.IsTrue(scene.IsDirty);
        Assert.AreEqual("next", scene.Render().Presentation.GetAwaiter().GetResult()!.GetText(0, 1, 4));

        terminal.TerminalResized += (_, _) => terminal.Dispose();
        terminal.TerminalResized += (_, _) => Assert.Fail("A retired terminal must not deliver further resize notifications");
        terminal.Layout = terminal.Layout with { Width = 8 };
        CellFrame result = scene.Render().Presentation.GetAwaiter().GetResult()!;
        Assert.IsTrue(terminal.IsDisposed);
        Assert.AreEqual(" ", result[0, 0].Text);
        Assert.ThrowsExactly<ObjectDisposedException>(() => terminal.Write("after dispose"));
    }

    [TestMethod]
    public void WriteAndScrollInvalidateActiveAndNewSelectionsUntilPresentation()
    {
        using RenderContext scene = new(12, 4);
        var terminal = new EmbeddedTerminalRenderable(scene, new() { Columns = 6, Rows = 2 });
        scene.Root.Add(terminal);
        terminal.Write("old\r\nabc\r\nend");
        CellFrame Present() => scene.Render().Presentation.GetAwaiter().GetResult()!;
        var selection = scene.Selection;
        Assert.AreEqual("abc", Present().GetText(0, 0, 3));
        Assert.IsTrue(selection.Start(terminal, new(0, 0)));
        selection.Update(new(2, 0));
        Assert.AreEqual("abc", selection.GetSelectedText());

        terminal.Write("\x1b[1;1HXYZ");
        Assert.AreSame(terminal, scene.HitTest(new(0, 0)), "Ordinary input still sees the old presented hit.");
        selection.Update(new(2, 0), finishDragging: true);
        Assert.IsNull(selection.GetSelection());
        Assert.IsFalse(selection.Start(terminal, new(0, 0), SelectionBehavior.Word));
        terminal.OnSelectionChanged(new(new(new(0, 0)), new(new(2, 0)), SelectionBehavior.Cell, false));
        Assert.IsFalse(terminal.HasSelection);
        Assert.AreEqual("", terminal.GetSelectedText());

        Assert.AreEqual("XYZ", Present().GetText(0, 0, 3));
        Assert.IsTrue(selection.Start(terminal, new(0, 0)));
        selection.Update(new(2, 0));
        Assert.AreEqual("XYZ", terminal.GetSelectedText());

        terminal.Scroll(-1);
        Assert.IsNull(selection.GetSelection());
        Assert.IsFalse(selection.Start(terminal, new(0, 0)));
        Assert.AreEqual("", terminal.GetSelectedText());
        Assert.AreEqual("old", Present().GetText(0, 0, 3));
        Assert.IsTrue(selection.Start(terminal, new(0, 0)));
        selection.Update(new(2, 0));
        Assert.AreEqual("old", selection.GetSelectedText());
    }

    [TestMethod]
    public void WriteAfterComposeCannotBorrowTheFrameThatIsAboutToPresent()
    {
        using RenderContext scene = new(12, 4);
        var terminal = new EmbeddedTerminalRenderable(scene, new() { Columns = 6, Rows = 2 });
        scene.Root.Add(terminal);
        terminal.Write("abc");
        int compositions = 0;
        terminal.ScreenChanged += (_, _) =>
        {
            if (++compositions != 1) return;
            Assert.AreEqual("abc", terminal.CaptureScreen()!.GetText(0, 0, 3));
            terminal.Write("\rXYZ");
        };

        CellFrame old = scene.Render().Presentation.GetAwaiter().GetResult()!;
        Assert.AreEqual("abc", old.GetText(0, 0, 3));
        Assert.AreSame(terminal, scene.HitTest(new(0, 0)));
        Assert.IsFalse(scene.Selection.Start(terminal, new(0, 0)));
        Assert.AreEqual("", terminal.GetSelectedText());

        CellFrame next = scene.Render().Presentation.GetAwaiter().GetResult()!;
        Assert.AreEqual("XYZ", next.GetText(0, 0, 3));
        Assert.AreEqual("abc", old.GetText(0, 0, 3));
        Assert.IsTrue(scene.Selection.Start(terminal, new(0, 0)));
        scene.Selection.Update(new(2, 0));
        Assert.AreEqual("XYZ", scene.Selection.GetSelectedText());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PendingPresentationCannotAuthorizeALaterViewport(bool remove)
    {
        bool writable = true;
        await using HostedRuntimeDriver driver = new(width: 12, height: 4,
            output: SessionOutput.ToWriter(bytes => writable ? bytes.Length : 0), sceneMode: SceneTestMode.Retained);
        var host = driver.Host;
        var terminal = new EmbeddedTerminalRenderable(host.Context, new() { Columns = 6, Rows = 2 });
        host.Root.Add(terminal);
        terminal.Write("abc");
        List<(bool Started, bool Hit)> deliveredOlderViewport = [];
        host.FrameRendered += (_, _) =>
        {
            if (host.CaptureFrame().GetText(0, 0, 3) != "XYZ") return;
            deliveredOlderViewport.Add((host.StartSelection(terminal, new(0, 0)),
                ReferenceEquals(terminal, host.Context.HitTest(new(0, 0)))));
        };
        await driver.StartAsync();
        try
        {
            await driver.DispatchAsync(() =>
            {
                Assert.IsTrue(host.StartSelection(terminal, new(0, 0)));
                host.UpdateSelection(new(2, 0));
                Assert.AreEqual("abc", terminal.GetSelectedText());
                writable = false;
                terminal.Write("\rXYZ");
            });
            await driver.AdvanceAsync();
            Assert.AreEqual(FrameStatus.Pending, driver.Attempts[^1].Status);
            await driver.DispatchAsync(() =>
            {
                Assert.AreEqual("XYZ", terminal.CaptureScreen()!.GetText(0, 0, 3));
                Assert.AreSame(terminal, host.Context.HitTest(new(0, 0)));
                Assert.IsFalse(host.StartSelection(terminal, new(0, 0)));
                Assert.IsNull(host.GetSelection());
                Assert.AreEqual("", terminal.GetSelectedText());
                terminal.Write("\r123");
                if (remove) host.Root.Remove(terminal);
            });
        }
        finally
        {
            await driver.DispatchAsync(() => { writable = true; host.Context.Session.NotifyWritable(); });
        }

        await driver.RunUntilIdleAsync();
        CollectionAssert.AreEqual(new[] { (false, !remove) }, deliveredOlderViewport);
        if (remove) await driver.DispatchAsync(() => host.Root.Add(terminal));
        Assert.AreEqual("123", (await driver.RenderOnceAsync(8)).GetText(0, 0, 3));
        await driver.DispatchAsync(() =>
        {
            Assert.IsTrue(host.StartSelection(terminal, new(0, 0)));
            host.UpdateSelection(new(2, 0));
            Assert.AreEqual("123", host.GetSelection()?.SelectedText);
        });
    }

    [TestMethod]
    public async Task PendingRepaintKeepsExistingSelectionCopyableThroughPointerRelease()
    {
        bool writable = true;
        await using HostedRuntimeDriver driver = new(width: 12, height: 4,
            output: SessionOutput.ToWriter(bytes => writable ? bytes.Length : 0), sceneMode: SceneTestMode.Retained);
        var host = driver.Host;
        var terminal = new EmbeddedTerminalRenderable(host.Context, new() { Columns = 6, Rows = 2 });
        host.Root.Add(terminal);
        terminal.Write("abcdef");
        await driver.StartAsync();
        await driver.InputAsync("\x1b[<0;1;1M\x1b[<32;3;1M");
        Assert.AreSame(terminal, host.Context.Captured);
        Assert.AreEqual("abc", terminal.GetSelectedText());
        List<string> notifications = [];
        try
        {
            await driver.DispatchAsync(() =>
            {
                host.Context.Selection.Changed += (_, change) => notifications.Add(change.SelectedText);
                writable = false;
                terminal.TransparentBackground = true;
            });
            await driver.AdvanceAsync();
            Assert.AreEqual(FrameStatus.Pending, driver.Attempts[^1].Status);
            await driver.DispatchAsync(() =>
            {
                Assert.IsFalse(host.StartSelection(terminal, new(4, 0)), "Pending output still blocks new selections.");
                Assert.IsTrue(terminal.HasSelection);
                Assert.AreEqual("abc", terminal.GetSelectedText());
            });
            // The release finishes the previously admitted range without projecting its new endpoint.
            await driver.InputAsync("\x1b[<0;5;1m");
            await driver.DispatchAsync(() =>
            {
                Assert.IsNull(host.Context.Captured);
                var selection = host.GetSelection();
                Assert.AreEqual(false, selection?.Gesture?.IsDragging);
                Assert.AreEqual(new CellPoint(2, 0), selection?.Gesture?.Focus);
                Assert.AreEqual("abc", selection?.SelectedText);
                Assert.AreEqual("abc", terminal.GetSelectedText());
                CollectionAssert.AreEqual(new[] { "abc" }, notifications);
            });
        }
        finally
        {
            await driver.DispatchAsync(() => { writable = true; host.Context.Session.NotifyWritable(); });
        }
        await driver.RunUntilIdleAsync();
        Assert.AreEqual("abc", terminal.GetSelectedText());
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task ForwardedPressKeepsFirstDragAndReleaseOutsideTheTerminal(bool selectable, bool drag)
    {
        await using HostedRuntimeDriver driver = new(width: 14, height: 6);
        var host = driver.Host;
        var terminal = new EmbeddedTerminalRenderable(host.Context, new() { Columns = 6, Rows = 3, Selectable = selectable });
        host.Root.Add(terminal);
        terminal.Write("\x1b[?1002;1006h");
        List<string> sent = [];
        terminal.Data += (_, data) => sent.Add(Encoding.UTF8.GetString(data.Bytes.Span));
        int dragEnds = 0;
        terminal.PointerDragEnd += (_, _) => dragEnds++;

        await driver.StartAsync();
        await driver.InputAsync("\x1b[<0;2;2M");
        if (selectable)
        {
            Assert.AreSame(terminal, host.Context.Captured);
            terminal.Write("next"); // Child output invalidates local selection, but not its pending mouse release.
        }
        Assert.IsNull(host.Context.Captured);
        Assert.AreNotSame(terminal, host.Context.HitTest(new(12, 4)));
        if (drag) await driver.InputAsync("\x1b[<32;13;5M");
        await driver.InputAsync("\x1b[<0;13;5m");
        string[] expected = drag ? ["\x1b[<0;2;2M", "\x1b[<32;6;3M", "\x1b[<0;6;3m"] : ["\x1b[<0;2;2M", "\x1b[<0;6;3m"];
        CollectionAssert.AreEqual(expected, sent);
        Assert.AreEqual(drag ? 1 : 0, dragEnds);
        Assert.IsNull(host.Context.Captured);
        Assert.IsNull(host.Context.Selection.GetSelection());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ChordedPressesRetainBothButtonsIndependently(bool captureLeft)
    {
        await using HostedRuntimeDriver driver = new(width: 14, height: 6);
        var host = driver.Host;
        var terminal = new EmbeddedTerminalRenderable(host.Context, new() { Columns = 6, Rows = 3, Selectable = false });
        host.Root.Add(terminal);
        terminal.Write("\x1b[?1002;1006h");
        List<string> sent = [];
        terminal.Data += (_, data) => sent.Add(Encoding.UTF8.GetString(data.Bytes.Span));
        await driver.StartAsync();

        await driver.InputAsync("\x1b[<0;2;2M");
        if (captureLeft)
        {
            await driver.InputAsync("\x1b[<32;3;2M");
            Assert.AreSame(terminal, host.Context.Captured);
        }
        await driver.InputAsync("\x1b[<2;3;2M\x1b[<2;13;5m\x1b[<0;13;5m");
        string[] expected = captureLeft
            ? ["\x1b[<0;2;2M", "\x1b[<32;3;2M", "\x1b[<2;3;2M", "\x1b[<2;6;3m", "\x1b[<0;6;3m"]
            : ["\x1b[<0;2;2M", "\x1b[<2;3;2M", "\x1b[<2;6;3m", "\x1b[<0;6;3m"];
        CollectionAssert.AreEqual(expected, sent);
        Assert.IsNull(host.Context.Captured);

        await driver.InputAsync("\x1b[<0;2;2M");
        await driver.InputAsync(new TerminalFocusEventArgs(false));
        await driver.InputAsync("\x1b[<0;13;5m");
        Assert.HasCount(expected.Length + 1, sent, "A lost terminal focus retires press routes.");
    }

    [TestMethod]
    public void ReentrantDataDeliversEachBatchInOrderAndStopsOnDisposal()
    {
        using RenderContext scene = new(12, 4);
        var terminal = new EmbeddedTerminalRenderable(scene);
        scene.Root.Add(terminal);
        terminal.Write("\x1b[?1004h");
        List<string> received = [];
        bool dispose = false;
        terminal.Data += (_, data) =>
        {
            if (!data.Bytes.Span.SequenceEqual("\x1b[0n"u8)) return;
            terminal.Write("\x1b[6n");
            terminal.Focus();
            if (dispose) terminal.Dispose();
        };
        terminal.Data += (_, data) => received.Add(Encoding.UTF8.GetString(data.Bytes.Span));
        terminal.Write("\x1b[5n");
        CollectionAssert.AreEqual(new[] { "\x1b[0n", "\x1b[1;1R", "\x1b[I" }, received);

        received.Clear();
        dispose = true;
        terminal.Write("\x1b[5n");
        Assert.IsTrue(terminal.IsDisposed);
        Assert.HasCount(0, received);
    }

    [TestMethod]
    public async Task StoppingInResizeCallbackInterruptsRemainingResizeAndComposeNotifications()
    {
        await using HostedRuntimeDriver driver = new(width: 14, height: 6);
        var host = driver.Host;
        var terminal = new EmbeddedTerminalRenderable(host.Context, new() { Columns = 6, Rows = 3 });
        host.Root.Add(terminal);
        bool stopped = false;
        terminal.TerminalResized += (_, size) =>
        {
            Assert.AreEqual(8, size.Columns);
            stopped = true;
            host.Stop();
        };
        terminal.TerminalResized += (_, _) => Assert.Fail("Resize delivery continued after Stop.");
        terminal.ScreenChanged += (_, _) => Assert.IsFalse(stopped, "A stopped resize composed a new screen.");
        await driver.StartAsync();
        await driver.DispatchAsync(() => terminal.Layout = terminal.Layout with { Width = 8 });
        await driver.AdvanceAsync();
        await driver.JoinAsync();
        Assert.IsTrue(stopped);
    }

    [TestMethod]
    public void AcceptedResizeStillNotifiesWhenSelectionCleanupHidesTheNode()
    {
        using RenderContext scene = new(12, 4);
        var terminal = new EmbeddedTerminalRenderable(scene, new() { Columns = 6, Rows = 2 });
        scene.Root.Add(terminal);
        terminal.Write("abc");
        scene.Render().Presentation.GetAwaiter().GetResult();
        Assert.IsTrue(scene.Selection.Start(terminal, new(0, 0)));
        scene.Selection.Update(new(2, 0));
        scene.Selection.Changed += (_, change) =>
        {
            if (change.Gesture is null) terminal.Visible = false;
        };
        List<int> sizes = [];
        terminal.TerminalResized += (_, size) => sizes.Add(size.Columns);
        terminal.Layout = terminal.Layout with { Width = 8 };
        scene.Render().Presentation.GetAwaiter().GetResult();
        Assert.IsFalse(terminal.Visible);
        Assert.AreEqual(8, terminal.Columns);
        CollectionAssert.AreEqual(new[] { 8 }, sizes);
    }

    [TestMethod]
    public async Task AcceptedResizeSurvivesPauseFromSelectionCleanup()
    {
        await using HostedRuntimeDriver driver = new(width: 14, height: 6);
        var host = driver.Host;
        var terminal = new EmbeddedTerminalRenderable(host.Context, new() { Columns = 6, Rows = 3 });
        host.Root.Add(terminal);
        terminal.Write("abc");
        List<(int Columns, int Rows)> sizes = [];
        terminal.TerminalResized += (_, size) => sizes.Add((size.Columns, size.Rows));
        bool paused = false;
        terminal.ScreenChanged += (_, _) => Assert.IsFalse(paused, "The paused preparation must not compose again.");

        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.IsTrue(host.StartSelection(terminal, new(0, 0)));
            host.UpdateSelection(new(2, 0));
            host.Context.Selection.Changed += (_, selection) =>
            {
                if (selection.Gesture is not null) return;
                paused = true;
                host.Pause();
            };
            terminal.Layout = terminal.Layout with { Width = 8 };
        });
        await driver.AdvanceAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.IsTrue(paused);
            Assert.AreEqual((8, 3), terminal.Size);
            CollectionAssert.AreEqual(new[] { (8, 3) }, sizes, "The accepted resize must reach the PTY even though paint paused.");
            paused = false;
            host.Resume();
        });
        await driver.RenderOnceAsync(8);
        CollectionAssert.AreEqual(new[] { (8, 3) }, sizes, "Resume does not re-announce the same accepted grid.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task StoppingInDataCallbackDropsReentrantOutputAndRemainingListeners(bool childQuery)
    {
        await using HostedRuntimeDriver driver = new(width: 14, height: 6);
        var host = driver.Host;
        var terminal = new EmbeddedTerminalRenderable(host.Context, new() { Columns = 6, Rows = 3 });
        host.Root.Add(terminal);
        terminal.Focus();
        var first = new List<EmbeddedTerminalDataSource>();
        terminal.Data += (_, data) =>
        {
            first.Add(data.Source);
            Assert.HasCount(1, first);
            terminal.Write("\x1b[6n");
            host.Stop();
        };
        terminal.Data += (_, _) => Assert.Fail("Data delivery continued after Stop.");
        await driver.StartAsync();
        if (childQuery) await driver.DispatchAsync(() => terminal.Write("\x1b[5n"));
        else await driver.InputAsync("a");
        await driver.JoinAsync();
        CollectionAssert.AreEqual(new[] { childQuery ? EmbeddedTerminalDataSource.Response : EmbeddedTerminalDataSource.Input }, first);
    }

    [TestMethod]
    public async Task LegacyChildDoesNotReceiveTextSynthesizedForKittySuperShortcut()
    {
        await using HostedRuntimeDriver driver = new(width: 14, height: 6, headlessKittyInput: true);
        var host = driver.Host;
        var terminal = new EmbeddedTerminalRenderable(host.Context, new() { Columns = 6, Rows = 3 });
        host.Root.Add(terminal);
        terminal.Focus();
        List<string> sent = [];
        terminal.Data += (_, data) => sent.Add(Encoding.UTF8.GetString(data.Bytes.Span));
        await driver.StartAsync();
        await driver.InputAsync("\x1b[97;9u\x1b[97;1u\x1b[A\x1b[97;5u");
        CollectionAssert.AreEqual(new[] { "a", "\x1b[A", "\u0001" }, sent);
    }

    [TestMethod]
    public async Task LegacyControlCaretAndUnderscoreReachTheChild()
    {
        await using HostedRuntimeDriver driver = new(width: 14, height: 6);
        var host = driver.Host;
        var terminal = new EmbeddedTerminalRenderable(host.Context, new() { Columns = 6, Rows = 3 });
        host.Root.Add(terminal);
        terminal.Focus();
        List<byte> sent = [];
        terminal.Data += (_, data) => sent.AddRange(data.Bytes.ToArray());
        await driver.StartAsync();
        await driver.InputAsync(new byte[] { 0x1c, 0x1d, 0x1e, 0x1f });
        CollectionAssert.AreEqual(new byte[] { 0x1c, 0x1d, 0x1e, 0x1f }, sent);
    }
}
