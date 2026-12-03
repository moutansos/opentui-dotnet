using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class LineNumberRenderableTests
{
    private const string Document = "abcdefghijklmnopqr\nZ\nQ\nR";
    private static readonly Color Paper = Color.Rgb(35, 50, 65);
    private static readonly Color GutterColor = Color.Rgb(50, 75, 100);
    private static readonly LayoutOptions Viewport = new() { Height = 3, FlexGrow = 1, FlexShrink = 1 };

    [TestMethod]
    public async Task CodeFollowsNativeWrapResizeAndFractionalScrollWithoutChangingHitsOrSelection()
    {
        await using HostedRuntimeDriver driver = new(12, 5);
        RenderContext scene = driver.Host.Context;
        CodeRenderable code = new(scene) { Content = Document, Layout = Viewport, WrapMode = WrapMode.Character };
        LineNumberRenderable lines = new(scene, code);
        scene.Root.Add(lines);
        await driver.StartAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        AssertRow(frame, 0, " 1 abcdefghi");
        AssertRow(frame, 1, "   jklmnopqr");
        AssertRow(frame, 2, " 2 Z");

        await driver.DispatchAsync(() => code.ScrollY = 1.75);
        await driver.RunUntilIdleAsync();
        frame = await driver.CaptureAsync();
        AssertRow(frame, 0, "   jklmnopqr");
        AssertRow(frame, 1, " 2 Z");
        AssertRow(frame, 2, " 3 Q");
        var stats = await driver.ReadAsync(driver.Host.GetNativeStats);
        Assert.AreEqual(0ul, stats.FrameWork.YogaSolves, "Internal scrolling should prepare the native view without solving Yoga.");

        Assert.AreSame(lines, await driver.ReadAsync(() => scene.HitTest(new(1, 0))));
        Assert.AreSame(code, await driver.ReadAsync(() => scene.HitTest(new(3, 0))));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 1, 0, MouseButton.Left));
        Assert.IsFalse(await driver.ReadAsync(() => scene.Selection.IsDragging));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Up, 1, 0, MouseButton.Left));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 3, 0, MouseButton.Left));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Up, 5, 0, MouseButton.Left));
        Assert.AreEqual("jkl", await driver.ReadAsync(() => scene.Selection.GetSelectedText()));

        await driver.DispatchAsync(() => code.ScrollY = 0);
        await driver.ResizeAsync(8, 5);
        await driver.RunUntilIdleAsync();
        frame = await driver.CaptureAsync();
        AssertRow(frame, 0, " 1 abcde");
        AssertRow(frame, 1, "   fghij");
        AssertRow(frame, 2, "   klmno");
        CollectionAssert.AreEqual(new uint[] { 0, 1, 2, 3, 0 },
            (await driver.ReadAsync(() => code.GetLineInfo(0, 5))).Select(line => line.WrapIndex).ToArray());
    }

    [TestMethod]
    public async Task TextareaTracksWheelCaretAndDirectNativeDocumentEdits()
    {
        await using HostedRuntimeDriver driver = new(12, 5);
        RenderContext scene = driver.Host.Context;
        TextareaRenderable editor = new(scene) { Text = Document, Layout = Viewport, WrapMode = WrapMode.Character, ScrollMargin = 0 };
        ILineInfoProvider provider = editor;
        LineNumberRenderable lines = new(scene, editor);
        lines.SetLineColor(0, new(GutterColor, Paper));
        scene.Root.Add(lines);
        await driver.StartAsync();
        AssertRow(await driver.CaptureAsync(), 0, " 1 abcdefghi");
        Assert.AreEqual(5, await driver.ReadAsync(() => provider.VirtualLineCount));
        CollectionAssert.AreEqual(new uint[] { 0, 0, 1, 2, 3 }, (await driver.ReadAsync(() => provider.GetLineSources(0, 5))).ToArray());

        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Scroll, 4, 0, MouseButton.None, scroll: ScrollDirection.Down));
        await driver.RunUntilIdleAsync();
        Assert.AreEqual(1, await driver.ReadAsync(() => editor.ScrollY));
        FrameSnapshot frame = await driver.CaptureAsync();
        AssertRow(frame, 0, "   jklmnopqr");
        AssertRow(frame, 1, " 2 Z");
        Assert.AreEqual(GutterColor, frame[0, 0].Background);
        Assert.AreEqual(Paper, frame[3, 0].Background);

        await driver.DispatchAsync(() => editor.GotoLine(3));
        await driver.RunUntilIdleAsync();
        Assert.AreEqual(2, await driver.ReadAsync(() => editor.ScrollY));
        AssertRow(await driver.CaptureAsync(), 2, " 4 R");

        await driver.DispatchAsync(() =>
        {
            editor.Buffer.Text = "new\nlast";
            // The checked editor owns scrolling; reset the accepted viewport after the replacement.
            editor.View.SetViewport(0, 0, editor.Bounds.Width, editor.Bounds.Height);
        });
        await driver.RunUntilIdleAsync();
        AssertRow(await driver.CaptureAsync(), 0, " 1 new");
        AssertRow(await driver.CaptureAsync(), 1, " 2 last");
    }

    [TestMethod]
    public async Task TextareaNumbersTheActivePlaceholderAndResizesOnRealTypingAndClearing()
    {
        await using HostedRuntimeDriver driver = new(18, 13);
        RenderContext scene = driver.Host.Context;
        TextareaRenderable editor = new(scene)
        {
            Placeholder = string.Join('\n', Enumerable.Range(1, 11).Select(number => $"line {number}")),
            Layout = Viewport with { Height = 11 }, WrapMode = WrapMode.Character,
        };
        ILineInfoProvider provider = editor;
        LineNumberRenderable lines = new(scene, editor);
        scene.Root.Add(lines);
        editor.Focus();
        await driver.StartAsync();

        FrameSnapshot frame = await driver.CaptureAsync();
        AssertRow(frame, 0, "  1 line 1");
        AssertRow(frame, 9, " 10 line 10");
        AssertRow(frame, 10, " 11 line 11");
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(1u, editor.LineCount, "The public editor count describes the editable document.");
            EditorViewport? viewport = editor.View.Viewport;
            Assert.AreEqual(11u, provider.LineCount);
            Assert.AreEqual(new CellRect(4, 0, 14, 11), editor.Bounds);
            Assert.AreEqual(viewport, editor.View.Viewport, "The intrinsic count must not resize or scroll the native view.");
            lines.Foreground = Color.White;
        });
        await driver.RunUntilIdleAsync();
        var stats = await driver.ReadAsync(driver.Host.GetNativeStats);
        Assert.AreEqual(0ul, stats.FrameWork.YogaSolves, "Measuring the active view in a paint-only frame must not dirty Yoga.");

        await driver.InputAsync("X");
        await driver.RunUntilIdleAsync();
        frame = await driver.CaptureAsync();
        AssertRow(frame, 0, " 1 X");
        AssertRow(frame, 10, "");
        Assert.AreEqual("X", await driver.ReadAsync(() => editor.Text));
        Assert.AreEqual(1u, await driver.ReadAsync(() => provider.LineCount));
        Assert.AreSame(editor, await driver.ReadAsync(() => scene.HitTest(new(3, 0))));

        await driver.InputAsync("\x7f");
        await driver.RunUntilIdleAsync();
        frame = await driver.CaptureAsync();
        AssertRow(frame, 9, " 10 line 10");
        AssertRow(frame, 10, " 11 line 11");
        Assert.AreEqual("", await driver.ReadAsync(() => editor.Text));
        Assert.AreEqual(11u, await driver.ReadAsync(() => provider.LineCount));
        Assert.AreSame(lines, await driver.ReadAsync(() => scene.HitTest(new(3, 0))));

        await driver.DispatchAsync(() => editor.Placeholder = null);
        await driver.RunUntilIdleAsync();
        frame = await driver.CaptureAsync();
        AssertRow(frame, 0, " 1");
        AssertRow(frame, 10, "");
        Assert.AreEqual(1u, await driver.ReadAsync(() => provider.LineCount));
    }

    [TestMethod]
    public async Task DecorationsUseLogicalKeysNativeWidthsAndOwnedSettings()
    {
        await using HostedRuntimeDriver driver = new(21, 5);
        RenderContext scene = driver.Host.Context;
        CodeRenderable code = new(scene) { Content = "abcdefghijk\nB\nC", WrapMode = WrapMode.Character, Layout = new() { FlexGrow = 1 } };
        var signMap = new Dictionary<uint, LineSign> { [0] = new("界", Color.White, "!", Color.Black), [1] = new("+") };
        var hidden = new HashSet<uint> { 1 };
        LineNumberRenderable lines = new(scene, code)
        {
            GutterLayout = new(MinWidth: 5, PaddingRight: 2, MinDigits: 2, MinAfterWidth: 3),
            LineNumberOffset = 8,
            LineNumbers = new Dictionary<uint, int> { [2] = -27 },
            HideLineNumbers = hidden, LineSigns = signMap,
            Background = Color.Rgb(20, 25, 30),
        };
        lines.SetLineColor(0, GutterColor);
        lines.SetLineColor(1, new(Content: Paper));
        signMap.Clear();
        hidden.Clear();
        scene.Root.Add(lines);
        await driver.StartAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual(11, await driver.ReadAsync(() => code.Bounds.X));
        Assert.AreEqual("界", frame[0, 0].Text);
        Assert.IsTrue(frame[1, 0].IsContinuation);
        Assert.AreEqual("9!", frame.GetText(5, 0, 2));
        Assert.AreEqual(Color.Black, frame[6, 0].Foreground);
        Assert.AreEqual("k", frame[11, 1].Text);
        Assert.AreEqual(" ", frame[5, 1].Text);
        Assert.AreEqual(GutterColor, frame[0, 1].Background);
        Assert.AreEqual(Color.Rgb(40, 60, 80), frame[11, 1].Background);
        Assert.AreEqual("+", frame[1, 2].Text);
        Assert.AreEqual(" ", frame[5, 2].Text);
        Assert.AreEqual(Paper, frame[20, 2].Background);
        Assert.AreEqual("-27", frame.GetText(3, 3, 3));

        await driver.DispatchAsync(() =>
        {
            Assert.ThrowsExactly<ArgumentException>(() => lines.SetLineSign(0, new(new string('x', 65_537))));
            Assert.AreEqual("界", lines.LineSigns[0].Before);
            lines.ShowLineNumbers = false;
        });
        await driver.RunUntilIdleAsync();
        frame = await driver.CaptureAsync();
        Assert.AreEqual(0, await driver.ReadAsync(() => code.Bounds.X));
        AssertRow(frame, 0, "abcdefghijk");
        AssertRow(frame, 1, "B");
        Assert.AreEqual(Paper, frame[20, 1].Background, "Hiding the gutter keeps the content line decoration.");
    }

    [TestMethod]
    public async Task LogicalDigitChangesResizeAndReparentingUsesAcceptedChildren()
    {
        await using HostedRuntimeDriver driver = new(16, 4);
        RenderContext scene = driver.Host.Context;
        TextRenderable text = new(scene, "target") { Content = "one", Layout = Viewport };
        LineNumberRenderable first = new(scene, text);
        LineNumberRenderable second = new(scene) { ShowLineNumbers = false };
        scene.Root.Add(first);
        await driver.StartAsync();
        AssertRow(await driver.CaptureAsync(), 0, " 1 one");

        await driver.DispatchAsync(() => text.Content = string.Join('\n', Enumerable.Repeat("x", 10)));
        await driver.RunUntilIdleAsync();
        AssertRow(await driver.CaptureAsync(), 0, "  1 x");
        Assert.AreEqual(4, await driver.ReadAsync(() => text.Bounds.X));

        await driver.DispatchAsync(() =>
        {
            // Reparent without calling Remove; the source must observe the accepted edge even if detached.
            scene.Root.Remove(first);
            second.Add(text);
            Assert.IsNull(first.Target);
            Assert.IsEmpty(first.Children);
            Assert.AreSame(text, second.GetRenderable("target"));
            Assert.AreSame(text, second.FindDescendantById("target"));
            Assert.AreSame(second, text.Parent);
            first.Dispose();
            Assert.IsFalse(text.IsDisposed);
            scene.Root.Add(second);
        });
        await driver.RunUntilIdleAsync();
        AssertRow(await driver.CaptureAsync(), 0, "x");
        await driver.DispatchAsync(() =>
        {
            second.ShowLineNumbers = true;
            text.Dispose();
            Assert.IsNull(second.Target);
            TextRenderable replacement = new(scene) { Content = "z" };
            second.InsertBefore(replacement);
            Assert.AreSame(replacement, second.Target);
        });
        await driver.RunUntilIdleAsync();
        AssertRow(await driver.CaptureAsync(), 0, " 1 z");
        await driver.DispatchAsync(() =>
        {
            var replacement = second.Target!;
            second.ClearTarget();
            Assert.IsNull(replacement.Parent);
            Assert.IsFalse(replacement.IsDisposed);
            Assert.AreEqual(0, second.Add(replacement));
            second.Dispose();
            Assert.IsTrue(replacement.IsDisposed);
        });
        await driver.RunUntilIdleAsync();
        AssertRow(await driver.CaptureAsync(), 0, "");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task FirstRetirementPresentationDropsOnlyTargetDecorationsInEitherPaintOrder(bool retireFirst)
    {
        await using HostedRuntimeDriver driver = new(16, 5);
        RenderContext scene = driver.Host.Context;
        CodeRenderable code = new(scene) { Content = "target\nlast", Layout = Viewport with { Height = 2 } };
        LineNumberRenderable lines = new(scene, code)
        {
            Layout = new() { Width = 16, Height = 3, Position = PositionType.Absolute, Inset = new() { Top = 0 } },
            Background = GutterColor,
        };
        lines.SetLineColor(0, new(GutterColor, Paper));
        lines.SetLineColor(1, new(GutterColor, Paper));
        lines.SetLineSign(0, new(Before: ">", After: "!"));

        Renderable trigger = new(scene)
        {
            Layout = new() { Width = 16, Height = 1, Position = PositionType.Absolute, Inset = new() { Top = 3 } },
        };
        scene.Root.Add(retireFirst ? trigger : lines);
        scene.Root.Add(retireFirst ? lines : trigger);

        bool retire = false;
        List<string> callbacks = [];
        RecordingSurface? expired = null;
        trigger.AfterRender += (_, surface) =>
        {
            callbacks.Add("trigger");
            if (retire && !code.IsDisposed) surface.RequestRetirement(code);
            surface.DrawText("kept", 0, 3, Color.White);
        };
        lines.BeforeRender += (_, surface) =>
        {
            callbacks.Add("before");
            surface.DrawText("B", 12, 2, Color.White);
            expired = surface;
        };
        lines.AfterRender += (_, surface) =>
        {
            callbacks.Add("after");
            surface.DrawText("A", 13, 2, Color.White);
        };

        CellFrame? firstRetiredFrame = null;
        Renderable? firstRetiredHit = null;
        driver.Host.FrameRendered += (_, _) =>
        {
            if (!retire || !code.IsDisposed || firstRetiredFrame is not null) return;
            firstRetiredFrame = driver.Host.CaptureFrame();
            firstRetiredHit = scene.HitTest(new(5, 0));
        };
        await driver.StartAsync();
        FrameSnapshot initial = await driver.CaptureAsync();
        AssertRow(initial, 0, "> 1! target");
        Assert.AreEqual(GutterColor, initial[0, 1].Background);
        Assert.AreEqual(Paper, initial[15, 1].Background);
        Assert.AreSame(code, await driver.ReadAsync(() => scene.HitTest(new(5, 0))));

        await driver.DispatchAsync(() => { callbacks.Clear(); retire = true; trigger.RequestRender(); });
        await driver.AdvanceAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.HasCount(2, driver.Frames, "Inspect the first retirement presentation before its follow-up frame.");
            Assert.IsNotNull(firstRetiredFrame);
            Assert.AreEqual(new CellRect(0, 0, 16, 3), lines.Bounds);
            Assert.AreSame(lines, firstRetiredHit);
            Assert.IsNull(lines.Target);
            Assert.AreEqual("BA", firstRetiredFrame.GetText(12, 2, 2));
            Assert.AreEqual("kept", firstRetiredFrame.GetText(0, 3, 4));
            for (int row = 0; row < 2; row++)
            {
                Assert.AreEqual(new string(' ', 16), firstRetiredFrame.GetText(0, row, 16));
                for (int column = 0; column < 16; column++)
                    Assert.AreEqual(initial[15, 4].Background, firstRetiredFrame[column, row].Background);
            }
            string[] expected = retireFirst ? ["trigger", "before", "after"] : ["before", "after", "trigger"];
            CollectionAssert.AreEqual(expected, callbacks);
            Assert.ThrowsExactly<ObjectDisposedException>(() => expired!.DrawText("stale", 0, 0, Color.White));
        });
    }

    [TestMethod]
    public async Task ClippingUsesBothNativePaintBoxesAndDoesNotExposePartialWideSigns()
    {
        await using HostedRuntimeDriver driver = new(15, 6);
        RenderContext scene = driver.Host.Context;
        BoxRenderable clip = new(scene)
        {
            Layout = new() { Width = 9, Height = 3, Overflow = Overflow.Hidden, Margin = new() { Left = 2, Top = 1 } },
        };
        CodeRenderable code = new(scene)
        {
            Content = "abcdefghijklmn\nZ\nQ\nR", WrapMode = WrapMode.Character,
            Layout = new() { FlexGrow = 1, FlexShrink = 1, Height = 6 },
        };
        LineNumberRenderable lines = new(scene, code)
        {
            Layout = new() { Width = 12, Height = 6 }, TranslateX = -0.75, TranslateY = -1.75,
        };
        lines.SetLineSign(0, new("界"));
        lines.SetLineSign(1, new("+"));
        lines.SetLineColor(0, new(GutterColor, Paper));
        clip.Add(lines);
        scene.Root.Add(clip);
        await driver.StartAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        AssertRow(frame, 0, "");
        AssertRow(frame, 1, "      hijkl");
        AssertRow(frame, 2, "  + 2 Z");
        AssertRow(frame, 3, "    3 Q");
        AssertRow(frame, 4, "");
        Assert.AreEqual(GutterColor, frame[2, 1].Background);
        Assert.AreEqual(Paper, frame[10, 1].Background);
        Assert.AreNotEqual(Paper, frame[11, 1].Background);
        Assert.AreSame(lines, await driver.ReadAsync(() => scene.HitTest(new(2, 2))));
        Assert.AreSame(code, await driver.ReadAsync(() => scene.HitTest(new(10, 1))));
        foreach (CellPoint outside in new CellPoint[] { new(1, 2), new(11, 1), new(6, 0), new(6, 4) })
        {
            var hit = await driver.ReadAsync(() => scene.HitTest(outside));
            Assert.AreNotSame(lines, hit);
            Assert.AreNotSame(code, hit);
        }

        // Reveal the start row without changing the left clip. The two-cell sign starts
        // one column before it; the buffer must not write half of that glyph.
        await driver.DispatchAsync(() => lines.TranslateY = 0);
        await driver.RunUntilIdleAsync();
        frame = await driver.CaptureAsync();
        Assert.AreEqual(" ", frame[2, 1].Text);
        Assert.IsFalse(frame[2, 1].IsContinuation);
        AssertRow(frame, 1, "    1 abcde");

        // The target can be inset independently. Numbers follow its native Y, not the gutter's Y.
        await driver.DispatchAsync(() => code.Layout = code.Layout with { Margin = new() { Top = 1 } });
        await driver.RunUntilIdleAsync();
        frame = await driver.CaptureAsync();
        AssertRow(frame, 1, "");
        AssertRow(frame, 2, "    1 abcde");
    }

    [TestMethod]
    public async Task AncestorScrollClipsWrappedRowsAndUpdatesARevealedTarget()
    {
        await using HostedRuntimeDriver driver = new(12, 5);
        RenderContext scene = driver.Host.Context;
        ScrollBoxRenderable scroll = new(scene) { Layout = new() { Width = 12, Height = 3 } };
        scroll.VerticalScrollBar.Visibility = ScrollBarVisibility.Hidden;
        TextRenderable text = new(scene)
        {
            Content = Document, WrapMode = WrapMode.Character, Layout = new() { FlexGrow = 1, FlexShrink = 1 },
        };
        LineNumberRenderable lines = new(scene, text) { Layout = new() { FlexShrink = 0 } };
        scroll.Add(lines);
        for (int i = 0; i < 20; i++)
            scroll.Add(new TextRenderable(scene) { Content = "below", Layout = new() { Height = 1 } });
        scene.Root.Add(scroll);
        await driver.StartAsync();
        AssertRow(await driver.CaptureAsync(), 0, " 1 abcdefghi");

        await driver.DispatchAsync(() => scroll.ScrollTop = 1);
        await driver.RunUntilIdleAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        AssertRow(frame, 0, "   jklmnopqr");
        AssertRow(frame, 1, " 2 Z");
        AssertRow(frame, 2, " 3 Q");
        AssertRow(frame, 3, "");

        await driver.DispatchAsync(() => scroll.ScrollTop = 12);
        await driver.RunUntilIdleAsync();
        AssertRow(await driver.CaptureAsync(), 0, "below");
        await driver.DispatchAsync(() => text.Content = string.Join('\n', Enumerable.Repeat("up", 10)));
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() => scroll.ScrollTop = 0);
        await driver.RunUntilIdleAsync();
        AssertRow(await driver.CaptureAsync(), 0, "  1 up");
    }

    [TestMethod]
    public async Task CustomProviderUsesItsAcceptedNativeRowsAndCanExplicitlyRequestRefresh()
    {
        await using HostedRuntimeDriver driver = new(12, 4);
        RenderContext scene = driver.Host.Context;
        var custom = new CustomLineProvider(scene) { Layout = new() { FlexGrow = 1 } };
        LineNumberRenderable lines = new(scene, custom) { Layout = new() { Height = 4 } };
        scene.Root.Add(lines);
        await driver.StartAsync();
        AssertRow(await driver.CaptureAsync(), 0, " 1 abcdefghi");
        AssertRow(await driver.CaptureAsync(), 1, "   jk");
        await driver.DispatchAsync(() =>
        {
            custom.FirstLogicalRow = 10;
            custom.RequestRender();
        });
        await driver.RunUntilIdleAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        AssertRow(frame, 0, " 11 abcdefgh");
        AssertRow(frame, 1, "    ijk");
        AssertRow(frame, 2, " 12 Z");

        await driver.DispatchAsync(() => custom.ChangeFirstRowDuringPreparation(100));
        await driver.RunUntilIdleAsync();
        AssertRow(await driver.CaptureAsync(), 0, " 101 abcdefg");
    }

    // A composed provider with a native text leaf and legacy ILineInfoProvider members only;
    // the interface's new window method must work without a provider-specific adapter.
    private sealed class CustomLineProvider : Renderable, ILineInfoProvider
    {
        private readonly TextRenderable text;
        private uint? pendingFirstRow;

        internal CustomLineProvider(RenderContext context) : base(context)
        {
            text = new(context) { Content = "abcdefghijk\nZ", WrapMode = WrapMode.Character };
            Add(text);
            RegisterLifecycle();
        }

        internal uint FirstLogicalRow { get; set; }
        public uint LineCount => FirstLogicalRow + text.LineCount;
        public int VirtualLineCount => text.VirtualLineCount;
        public double ScrollY => text.ScrollY;

        public IReadOnlyList<TextLineInfo> GetLogicalLineInfo() => text.GetLogicalLineInfo()
            .Select(row => row with { SourceLine = row.SourceLine + FirstLogicalRow }).ToArray();

        public IReadOnlyList<uint> GetLineSources(int startLine, int lineCount) => text.GetLineSources(startLine, lineCount)
            .Select(source => source + FirstLogicalRow).ToArray();

        internal void ChangeFirstRowDuringPreparation(uint value)
        {
            pendingFirstRow = value;
            RequestRender();
        }

        protected override void OnLifecyclePass()
        {
            if (pendingFirstRow is not { } row) return;
            FirstLogicalRow = row;
            pendingFirstRow = null;
        }
    }

    private static void AssertRow(FrameSnapshot frame, int row, string expected) =>
        Assert.AreEqual(expected, frame.GetText(0, row, frame.Width).TrimEnd(), $"Row {row}");
}
