using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Sandbox;
using Bbt.OpenTui.Tests.Harness;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Tests.Rendering;

[TestClass]
public sealed class RecordedPaintTests
{
    private sealed class Custom(RenderContext context, Action<RecordingSurface> draw) : Renderable(context, recordSelf: true)
    {
        protected override void RenderSelf(RecordingSurface surface) => draw(surface);
    }

    private sealed class ReplacingBox(RenderContext context) : BoxRenderable(context)
    {
        internal void ReplaceBody(bool enabled) => SetRecordedBody(enabled);
        protected override void RenderSelf(RecordingSurface surface) => surface.DrawText("S", 1, 0, Color.White);
    }

    private static LayoutOptions At(int x, int y, int width, int height, Overflow overflow = Overflow.Visible) => new()
    { Position = PositionType.Absolute, Inset = new() { Left = x, Top = y }, Width = width, Height = height, Overflow = overflow };

    [TestMethod]
    public async Task SlotsUseNativeOrderAndResetStacksPerPhase()
    {
        await using HostedRuntimeDriver driver = new(10, 3);
        RenderContext scene = driver.Host.Context;
        List<string> calls = [];
        RecordingSurface? before = null;
        BoxRenderable parent = new(scene) { Layout = At(1, 0, 5, 2, Overflow.Hidden), Opacity = 0.5f, ZIndex = 2 };
        Custom node = new(scene, surface =>
        {
            calls.Add("self");
            Assert.ThrowsExactly<ObjectDisposedException>(() => before!.PopClip());
            surface.FillRect(0, 0, 3, 1, Color.White); // New phase does not inherit earlier custom entries.
            surface.ClearClips(); surface.PopOpacity(); // Cannot remove prepared floor.
            surface.FillRect(3, 0, 6, 1, Color.White);
            surface.DrawText("S", 2, 1, Color.White);
        }) { Layout = At(0, 0, 7, 2), Opacity = 0.5f };
        node.BeforeRender += (_, surface) =>
        {
            Assert.IsTrue(scene.ResourceContext.CheckAccess());
            Assert.AreEqual(new CellRect(1, 0, 7, 2), surface.Bounds);
            Assert.AreEqual(new CellRect(1, 0, 5, 2), surface.Clip);
            Assert.AreEqual(0.25f, surface.InheritedOpacity);
            Assert.AreEqual(1d, node.GetLayout(LayoutObservation.Paint).ScreenX);
            calls.Add("before");
            before = surface;
            surface.PushClip(0, 0, 0, 0); surface.PushOpacity(0);
        };
        node.AfterRender += (_, surface) =>
        {
            calls.Add("after");
            surface.WithClip(2, 1, 2, 1, clipped => clipped.DrawText("AA", 2, 1, Color.White));
            surface.WithOpacity(0.5f, dimmed => dimmed.FillRect(1, 1, 1, 1, Color.White));
        };
        Custom descendant = new(scene, surface => { calls.Add("descendant"); surface.DrawText("D", 3, 1, Color.White); })
        { Layout = At(2, 1, 1, 1) };
        Custom earlier = new(scene, surface => { calls.Add("earlier"); surface.DrawText("E", 0, 2, Color.White); })
        { Layout = At(0, 2, 1, 1), ZIndex = 1 };
        Custom hidden = new(scene, _ => Assert.Fail("hidden slot requested")) { Visible = false };
        node.Add(descendant); parent.Add(node);
        scene.Root.Add(parent); scene.Root.Add(earlier); scene.Root.Add(hidden);

        await driver.StartAsync();
        var frame = await driver.CaptureAsync();
        CollectionAssert.AreEqual(new[] { "earlier", "before", "self", "after", "descendant" }, calls);
        Assert.AreEqual("AD", frame.GetText(2, 1, 2));
        Assert.AreEqual("E", frame[0, 2].Text);
        Assert.AreEqual(Color.Black, frame[0, 0].Background);
        Assert.AreEqual(Color.Black, frame[6, 0].Background);
        Assert.IsTrue(frame[1, 0].Background.Red is >= 63 and <= 64);
        Assert.IsTrue(frame[5, 0].Background.Red is >= 63 and <= 64);
        Assert.IsTrue(frame[1, 1].Background.Red is >= 31 and <= 32);
        Assert.IsTrue((await driver.StateAsync()).IsIdle);
    }

    [TestMethod]
    public void OptedInSelfReplacesNativeBodyAndDisablingRestoresIt()
    {
        using RenderContext scene = new(4, 1);
        ReplacingBox box = new(scene) { Layout = At(0, 0, 4, 1), BackgroundColor = Color.White };
        box.BeforeRender += (_, surface) => surface.DrawText("B", 0, 0, Color.White);
        box.AfterRender += (_, surface) => surface.DrawText("A", 2, 0, Color.White);
        scene.Root.Add(box);
        Assert.AreEqual(Color.White, Present(scene)[3, 0].Background);
        ulong before = scene.ResourceContext.Native.Invoke(NativeOperation.Read, _ => box.HookGeneration);
        box.ReplaceBody(true);
        CellFrame replaced = Present(scene);
        Assert.AreEqual("BSA", replaced.GetText(0, 0, 3));
        Assert.AreEqual(Color.Black, replaced[3, 0].Background);
        Assert.IsGreaterThan(before, scene.ResourceContext.Native.Invoke(NativeOperation.Read, _ => box.HookGeneration));
        box.ReplaceBody(false);
        CellFrame restored = Present(scene);
        Assert.AreEqual(" ", restored[1, 0].Text);
        Assert.AreEqual("A", restored[2, 0].Text);
        Assert.AreEqual(Color.White, restored[3, 0].Background);
    }

    [TestMethod]
    public async Task RenderRequestsSurviveRecordedPhaseAndFrameReadsAreUnavailable()
    {
        await using HostedRuntimeDriver driver = new(6, 2);
        RenderContext scene = driver.Host.Context;
        using OptimizedBuffer scratch = new(scene.ResourceContext, 2, 1);
        using Renderer renderer = new(scene.Session);
        int visits = 0;
        RecordingSurface? escaped = null;
        Custom node = new(scene, surface =>
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => scene.Render());
            Assert.ThrowsExactly<InvalidOperationException>(() => renderer.BeginFrame());
            Assert.ThrowsExactly<InvalidOperationException>(() => renderer.CaptureFrame());
            Assert.ThrowsExactly<InvalidOperationException>(() => scratch.Capture());
            Assert.ThrowsExactly<InvalidOperationException>(() => driver.Host.Resize(4, 1));
            Assert.ThrowsExactly<InvalidOperationException>(() => Task.Run(() => surface.PopClip()).GetAwaiter().GetResult());
            if (++visits == 1) driver.Host.RequestRender();
            escaped = surface;
            surface.DrawText(visits.ToString(), 0, 0, Color.White);
        }) { Layout = At(0, 0, 6, 2) };
        scene.Root.Add(node);
        await driver.StartAsync();
        Assert.AreEqual("1", (await driver.CaptureAsync())[0, 0].Text);
        Assert.ThrowsExactly<ObjectDisposedException>(() => escaped!.FillRect(0, 0, 1, 1, Color.White));
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        Assert.AreEqual("2", (await driver.CaptureAsync())[0, 0].Text);
    }

    [TestMethod]
    public void DrawRecordsPlaybackAndNativeValidationRecover()
    {
        using RenderContext scene = new(14, 4);
        using OptimizedBuffer source = new(scene.ResourceContext, 4, 1);
        using ResourceContext foreignOwner = new();
        using OptimizedBuffer foreign = new(foreignOwner, 4, 1);
        source.DrawText("AB界", 0, 0, Color.White);
        BoxRenderable node = new(scene) { Layout = At(1, 0, 12, 4, Overflow.Hidden), BackgroundColor = Color.Rgb(255, 0, 0) };
        scene.Root.Add(node);
        bool fail = false;
        node.AfterRender += (_, surface) =>
        {
            Assert.ThrowsExactly<ArgumentException>(() => surface.DrawText(new string('é', 32769), 0, 0, Color.White));
            Assert.ThrowsExactly<NativeHandleException>(() => surface.Compose(foreign, 0, 0));
            surface.DrawBox(2, 0, 10, 3, new BoxDrawingOptions
            { Border = BorderSides.All, Title = "T界", BottomTitle = "end", BorderColor = Color.White });
            surface.Compose(source, 3, 1, sourceX: 1);
            surface.Compose(source, 7, 1, sourceWidth: 0);
            surface.DrawText("!", 10, 1, Color.White, Color.Transparent, fail ? (TextAttributes)256 : TextAttributes.Bold);
            // Whole-frame matrix ignores clip/opacity; turn the outside black cell blue.
            float[] blue = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1];
            surface.ApplyColorMatrix(blue, [], channel: ColorMatrixChannel.Background);
            surface.ApplyColorMatrix(blue, [0, 3, 1, 77], channel: ColorMatrixChannel.Background);
        };
        CellFrame first = Present(scene);
        Assert.AreEqual("B", first[3, 1].Text);
        Assert.AreEqual("界", first[4, 1].Text);
        Assert.IsTrue(first[5, 1].IsContinuation);
        Assert.AreEqual(" ", first[7, 1].Text);
        Assert.AreEqual(TextAttributes.Bold, first[10, 1].Attributes);
        StringAssert.Contains(first.GetText(2, 0, 10), "T界");
        StringAssert.Contains(first.GetText(2, 2, 10), "end");
        Assert.AreEqual(Color.Rgb(0, 0, 255), first[0, 3].Background);
        Assert.AreEqual(Color.Black, first[0, 2].Background);
        fail = true;
        Assert.ThrowsExactly<NativeException>(() => scene.Render());
        Assert.AreSame(first, scene.Session.CaptureFrame());
        Assert.AreEqual(1UL, scene.Session.RendererState.PresentedFrames);
        Assert.IsTrue(scene.IsDirty);
        fail = false;
        Assert.AreEqual("!", Present(scene)[10, 1].Text);
    }

    [TestMethod]
    public async Task RecordedPrimitivesFollowFocusAndOwnTheirPayloads()
    {
        await using HostedRuntimeDriver driver = new(14, 5);
        RenderContext scene = driver.Host.Context;
        using BufferHarness scratch = new(scene.ResourceContext, 4, 2);
        scratch.Draw(b => b.DrawText("ABCD", 0, 1, Color.White));
        using var glyphs = scratch.Buffer.EncodeUnicode("界");
        using BufferHarness foreign = new(1, 1);
        using var foreignGlyphs = foreign.Buffer.EncodeUnicode("Z");
        Color red = Color.Rgb(255, 0, 0), blue = Color.Rgb(0, 0, 255);
        bool focused = false;
        RecordingSurface? escaped = null;
        BoxRenderable parent = new(scene) { Layout = At(1, 0, 13, 5, Overflow.Hidden) };
        Custom node = new(scene, surface =>
        {
            escaped = surface;
            surface.SetCell(1, 0, new Rune(focused ? 'S' : '.'), Color.White, Color.Black);
            if (!focused) return;

            Assert.ThrowsExactly<InvalidOperationException>(() => scratch.Buffer.SetRespectAlpha(true));
            Assert.ThrowsExactly<InvalidOperationException>(() => scratch.Buffer.EncodeUnicode("reentry"));
            Assert.ThrowsExactly<InvalidOperationException>(() => glyphs.Dispose());
            Assert.ThrowsExactly<NativeHandleException>(() => surface.DrawChar(foreignGlyphs, 0, 0, 0, red, blue));
            Assert.ThrowsExactly<ArgumentException>(() => surface.DrawGrid([0, 0], [0, 1], red, blue));
            Assert.ThrowsExactly<InvalidOperationException>(() => Task.Run(() =>
                surface.SetCell(1, 0, new Rune('!'), red, blue)).GetAwaiter().GetResult());

            surface.SetCell(0, 0, new Rune('!'), red, blue); // inherited scissor excludes x=0
            surface.WithOpacity(.5f, s =>
            {
                s.SetCellWithAlphaBlending(2, 0, new Rune('B'), Color.White, red);
                s.DrawChar(new Rune('C'), 3, 0, Color.White, red);
            });
            surface.DrawChar(glyphs, 0, 5, 0, Color.White, Color.Black);
            surface.DrawTextFit("界ABC", 8, 0, 3, Color.White, ellipsis: true);
            surface.DrawTextFit("overwrite", 1, 0, 0, Color.White);
            Span<int> columns = [0, 4, 7];
            surface.DrawGrid(columns, [1, 3], Color.White, Color.Black);
            columns.Fill(0);

            byte[] packed = BufferDrawingTests.PackedRow('P', 'X');
            surface.WithClip(1, 2, 1, 1, s => s.DrawPackedBuffer(packed, 1, 2, 2, 1));
            Array.Clear(packed);
            Span<byte> pixels = [255, 0, 0, 255];
            surface.DrawSupersampleBuffer(pixels, 2, 2, SupersampleFormat.Rgba8Unorm, 4);
            pixels.Clear();
            Span<float> intensities = [1, 1, 1, 1];
            surface.DrawGrayscaleBuffer(intensities[..1], 3, 2, 1, 1, red, blue);
            surface.DrawGrayscaleBuffer(intensities, 5, 2, 2, 2, supersampled: true);
            intensities.Clear();
            surface.Compose(scratch.Buffer, 8, 2, sourceX: 1, sourceY: 1, sourceWidth: 2, sourceHeight: 1);
            surface.Compose(scratch.Buffer, 11, 2, sourceX: 1, sourceY: 1, sourceWidth: 0);
            surface.ApplyColorMatrix([1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1], [0, 4, 1],
                channel: ColorMatrixChannel.Background);
        }) { Layout = At(0, 0, 13, 5), Focusable = true };
        node.GotFocus += (_, _) => { focused = true; node.RequestRender(); };
        parent.Add(node);
        scene.Root.Add(parent);
        await driver.StartAsync();
        Assert.AreEqual(".", (await driver.CaptureAsync())[1, 0].Text);
        await driver.DispatchAsync(node.Focus);
        await driver.RunUntilIdleAsync();
        Assert.AreSame(node, await driver.ReadAsync(() => scene.Focused));
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual(" SBC 界 界…   ", frame.GetText(0, 0, 14));
        Assert.IsTrue(frame[6, 0].IsContinuation && frame[9, 0].IsContinuation);
        Assert.IsTrue(frame[2, 0].Background.Red is >= 127 and <= 128);
        Assert.AreEqual(frame[2, 0].Background, frame[3, 0].Background);
        Assert.AreEqual(" ───┬──┐", frame.GetText(0, 1, 8));
        Assert.AreEqual(new Cell("P", red, blue, TextAttributes.None, false), frame[1, 2]);
        Assert.AreEqual("▘", frame[2, 2].Text);
        Assert.AreEqual(red, frame[2, 2].Foreground);
        Assert.AreEqual(new Cell("$", red, blue, TextAttributes.None, false), frame[3, 2]);
        Assert.AreEqual("$", frame[5, 2].Text);
        Assert.AreEqual("BC  ", frame.GetText(8, 2, 4));
        Assert.AreEqual(blue, frame[0, 4].Background);
        Assert.AreEqual(Color.Black, frame[1, 4].Background);
        Assert.ThrowsExactly<ObjectDisposedException>(() => escaped!.DrawPackedBuffer([], 0, 0, 0, 0));
        await driver.StopAsync();
    }

    [TestMethod]
    public void RejectedRecordedPixelDrawKeepsPresentedFrameAndCanRecover()
    {
        using RenderContext scene = new(5, 2);
        bool invalid = false, useNarrowClip = false;
        Custom node = new(scene, surface =>
        {
            surface.SetCell(0, 0, new Rune(invalid ? 'N' : 'F'), Color.White, Color.Black);
            if (!invalid) return;
            if (useNarrowClip) surface.PushClip(1, 1, 1, 1);
            surface.DrawGrayscaleBuffer([1, float.NaN], 1, 1, 2, 1);
        }) { Layout = At(0, 0, 5, 2) };
        scene.Root.Add(node);
        CellFrame previous = Present(scene);
        invalid = true;
        node.RequestRender();
        Assert.ThrowsExactly<NativeException>(() => scene.Render());
        Assert.AreSame(previous, scene.Session.CaptureFrame());
        Assert.AreEqual(1UL, scene.Session.RendererState.PresentedFrames);
        useNarrowClip = true;
        CellFrame recovered = Present(scene);
        Assert.AreEqual("N", recovered[0, 0].Text);
        Assert.AreEqual(" $   ", recovered.GetText(0, 1, 5));
    }

    [TestMethod]
    public void IndexedAndDefaultColorIntentsRoundTripThroughCaptureAndAnsiEncoder()
    {
        using ResourceContext owner = new();
        SessionRendererOptions options = new() { Environment = [new("TERM", "xterm-256color"), new("COLORTERM", "truecolor")] };
        using RenderContext scene = new(new NativeSession(owner, 4, 1, renderer: options));
        Color foreground = Color.FromIndex(196, Color.Rgb(17, 34, 51));
        Color background = Color.FromIndex(25, Color.Rgb(99, 88, 77));
        Color defaultInk = Color.DefaultForeground(Color.Rgb(48, 57, 64));
        Color defaultPaper = Color.DefaultBackground(Color.Rgb(4, 5, 6));
        Custom node = new(scene, surface =>
        {
            surface.SetCell(0, 0, new Rune('A'), foreground, defaultPaper, TextAttributes.Bold);
            surface.DrawTextFit("Z!", 1, 0, 1, defaultInk, background);
        }) { Layout = At(0, 0, 4, 1) };
        scene.Root.Add(node);
        FrameSnapshot capture = FrameSnapshot.Deserialize(new FrameSnapshot(Present(scene)).Serialize());
        Assert.AreEqual(new Cell("A", new Color(0xc411, 0x122, 51, 255), new Color(4, 0x205, 6, 255), TextAttributes.Bold, false), capture[0, 0]);
        Assert.AreEqual(new Cell("Z", new Color(48, 0x239, 64, 255), new Color(0x1963, 0x158, 77, 255), TextAttributes.None, false), capture[1, 0]);
        Assert.IsTrue(scene.Session.Capabilities.Ansi256);
        byte[] original = scene.Session.TakeMemoryOutput();
        StringAssert.Contains(Encoding.ASCII.GetString(original), "\u001b[38;5;196m\u001b[49m");
        StringAssert.Contains(Encoding.ASCII.GetString(original), "\u001b[39m\u001b[48;5;25m");

        using BufferHarness scratch = new(owner, 4, 2);
        scratch.Draw(b =>
        {
            b.DrawText("nope", 0, 0, Color.White);
            for (int i = 0; i < 2; i++)
            {
                Cell cell = capture[i, 0];
                b.SetCell(i + 1, 1, new Rune(cell.Text[0]), cell.Foreground, cell.Background, cell.Attributes);
            }
        });
        using Renderer renderer = new(owner, 4, 1, renderer: options);
        using FrameDraft draft = renderer.BeginFrame();
        draft.Surface.Compose(scratch.Buffer, 0, 0, sourceX: 1, sourceY: 1, sourceWidth: 2, sourceHeight: 1);
        draft.Surface.Compose(scratch.Buffer, 2, 0, sourceWidth: 0);
        FrameSnapshot replay = new(draft.Commit().Presentation.GetAwaiter().GetResult()!);
        Assert.AreEqual(0, capture.Diff(replay).Count);
        CollectionAssert.AreEqual(original, renderer.Session.TakeMemoryOutput());
        Assert.ThrowsExactly<ObjectDisposedException>(() => draft.Surface.Compose(scratch.Buffer, 0, 0, sourceWidth: 1));
    }

    [TestMethod]
    public unsafe void RecordSizesAndRealBoundedOverflow()
    {
        using SceneRecording stream = new();
        stream.StartPhase(1, OT_SCENE_RECORD_PHASE_SELF);
        Assert.IsTrue(stream.Bytes.IsEmpty);
        stream.StartPhase(2, OT_SCENE_RECORD_PHASE_AFTER);
        stream.Draw(OptimizedBuffer.TextRecord(-2, 5, Color.White, Color.Transparent, TextAttributes.Bold), "a界"u8);
        stream.Stack(OT_BUFFER_STACK_PUSH_SCISSOR, -2, 1, 0, 3);
        stream.Matrix(new float[16], [0, 0, 1], true, 0.5f, ColorMatrixChannel.Background);
        var bytes = stream.Bytes;
        Assert.AreEqual(16 + 88 + 32 + 104, bytes.Length);
        Assert.AreEqual(OT_SCENE_RECORD_SLOT, MemoryMarshal.Read<ot_scene_record_header>(bytes).operation);
        var text = MemoryMarshal.Read<ot_scene_record_draw>(bytes[16..]);
        Assert.AreEqual(88u, text.header.size);
        Assert.AreEqual(4u, text.text_length);
        Assert.AreEqual(default, text.source);
        var command = MemoryMarshal.Read<ot_buffer_draw_text_record>(bytes[48..]);
        Assert.AreEqual((uint)sizeof(ot_buffer_draw_text_record), command.header.struct_size);
        Assert.AreEqual(OT_BUFFER_DRAW_HAS_BACKGROUND, command.header.flags);
        Assert.IsTrue(bytes.Slice(96, 4).SequenceEqual("a界"u8));
        Assert.IsTrue(bytes.Slice(100, 4).SequenceEqual(new byte[4]));
        Assert.AreEqual(0u, MemoryMarshal.Read<ot_scene_record_stack>(bytes[104..]).width);
        var matrix = MemoryMarshal.Read<ot_scene_record_color_matrix>(bytes[136..]);
        Assert.AreEqual(3u, matrix.mask_count);
        Assert.AreEqual(1u, matrix.has_mask);
        Assert.AreEqual(104u, matrix.header.size);
        Assert.AreEqual(0, MemoryMarshal.Read<int>(bytes[^4..]));
        Assert.AreEqual((int)OT_SCENE_RECORD_BYTES_MAX, SceneRecording.CheckedEnd((int)OT_SCENE_RECORD_BYTES_MAX - 8, 7));
        Assert.ThrowsExactly<InvalidOperationException>(() => SceneRecording.CheckedEnd(8, long.MaxValue));
        Assert.ThrowsExactly<ArgumentException>(() => stream.Draw(OptimizedBuffer.ClearRecord(Color.Black), new byte[65537]));

        using RenderContext scene = new(4, 1);
        Renderable node = new(scene) { Layout = At(0, 0, 4, 1) };
        scene.Root.Add(node);
        string limit = new('é', 32768);
        Action<Renderable, RecordingSurface> overflow = (_, surface) =>
        {
            for (int i = 0; i < 1024; i++) surface.DrawText(limit, 0, 0, Color.White);
        };
        node.AfterRender += overflow;
        StringAssert.Contains(Assert.ThrowsExactly<InvalidOperationException>(() => scene.Render()).Message, "64 MiB");
        Assert.AreEqual(0UL, scene.Session.RendererState.PresentedFrames);
        node.AfterRender -= overflow;
        node.AfterRender += (_, surface) => surface.DrawText(limit, 0, 0, Color.White);
        Assert.AreEqual("é", Present(scene)[0, 0].Text);
    }

    [TestMethod]
    public void ManagedDisposalCancelsIfUncaughtAndRootedResourcesDraw()
    {
        using RenderContext scene = new(6, 2);
        using OptimizedBuffer source = new(scene.ResourceContext, 1, 1);
        source.DrawText("X", 0, 0, Color.White);
        BoxRenderable target = new(scene) { Layout = At(0, 1, 1, 1), BackgroundColor = Color.White };
        Renderable node = new(scene) { Layout = At(0, 0, 6, 1) };
        scene.Root.Add(target); scene.Root.Add(node);
        CellFrame first = Present(scene);
        Action<Renderable, RecordingSurface> killNode = (_, surface) => { surface.Compose(source, 0, 0); target.Dispose(); };
        Action<Renderable, RecordingSurface> killSource = (_, surface) => { surface.Compose(source, 0, 0); source.Dispose(); };
        foreach (var kill in new[] { killNode, killSource })
        {
            node.AfterRender += kill;
            Assert.ThrowsExactly<InvalidOperationException>(() => scene.Render());
            Assert.IsFalse(target.IsDisposed);
            Assert.IsTrue(source.IsLive);
            Assert.AreSame(first, scene.Session.CaptureFrame());
            node.AfterRender -= kill;
        }
        WeakReference<OptimizedBuffer>? temporary = null;
        WeakReference<EncodedUnicode>? temporaryGlyphs = null;
        OptimizedBuffer? pending = CreateTemporary(scene.ResourceContext);
        EncodedUnicode? pendingGlyphs = source.EncodeUnicode("界");
        Action<Renderable, RecordingSurface> create = (_, surface) =>
        {
            temporary = RecordTemporary(surface, ref pending);
            temporaryGlyphs = RecordTemporaryGlyphs(surface, ref pendingGlyphs);
        };
        Action<Renderable, RecordingSurface> collect = (_, _) =>
        {
            Assert.IsTrue(CollectAndCheck(temporary!));
            Assert.IsTrue(CollectAndCheck(temporaryGlyphs!));
        };
        node.BeforeRender += create;
        node.AfterRender += collect;
        CellFrame frame = Present(scene);
        Assert.AreEqual("T界", frame.GetText(2, 0, 3));
        Assert.IsTrue(frame[4, 0].IsContinuation);
        Assert.IsFalse(CollectAndCheck(temporary!));
        Assert.IsFalse(CollectAndCheck(temporaryGlyphs!));
        pending = CreateTemporary(scene.ResourceContext);
        pendingGlyphs = source.EncodeUnicode("界");
        node.AfterRender += (_, _) => throw new ApplicationException("cancel");
        Assert.ThrowsExactly<ApplicationException>(() => scene.Render());
        Assert.IsFalse(CollectAndCheck(temporary!));
        Assert.IsFalse(CollectAndCheck(temporaryGlyphs!));
    }

    [TestMethod]
    public void QueuedRetirementSkipsSubtreeAndEarlierCompositionButPresentsSurvivor()
    {
        using RenderContext scene = new(12, 2), siblingScene = new(scene.ResourceContext, 1, 1);
        using ResourceContext foreignOwner = new();
        using OptimizedBuffer foreign = new(foreignOwner, 1, 1), source = new(scene.ResourceContext, 1, 1);
        source.DrawText("X", 0, 0, Color.White);
        Renderable otherSession = new(siblingScene);
        BoxRenderable survivor = new(scene) { Layout = At(0, 0, 12, 2), BackgroundColor = Color.Rgb(30, 40, 50) };
        BoxRenderable parent = new(scene) { Layout = At(0, 0, 2, 1), BackgroundColor = Color.White, ZIndex = 1 };
        Custom child = new(scene, _ => Assert.Fail("Pending child painted")) { Layout = At(1, 0, 1, 1) };
        FrameBufferRenderable bound = new(scene, 1, 1) { Layout = At(8, 1, 1, 1), ZIndex = 2 };
        var surfaceBuffer = bound.FrameBuffer;
        parent.Add(child); scene.Root.Add(survivor); scene.Root.Add(parent); scene.Root.Add(bound);
        bool currentHook = false;
        int notices = 0;
        parent.AttachmentChanged += (_, args) =>
        {
            Assert.IsFalse(currentHook);
            Assert.AreEqual(AttachmentReason.Disposed, args.Reason);
            Assert.IsTrue(parent.IsDisposed && child.IsDisposed);
            Assert.IsFalse(scene.Root.Children.Contains(parent));
            survivor.BackgroundColor = Color.White; // runs after playback, applied on the next attempt
            notices++;
        };
        parent.BeforeRender += (_, surface) =>
        {
            currentHook = true;
            surface.DrawText("P", 0, 0, Color.White);
            surface.RequestRetirement(parent);
            surface.RequestRetirement(parent);
            surface.RequestRetirement(child);
            Assert.IsFalse(parent.IsDisposed || child.IsDisposed);
            currentHook = false;
        };
        parent.AfterRender += (_, _) => Assert.Fail("Later phase of retiring node ran");
        Action<Renderable, RecordingSurface> before = (_, surface) =>
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => surface.RequestRetirement(scene.Root));
            Assert.ThrowsExactly<InvalidOperationException>(() => surface.RequestRetirement(otherSession));
            Assert.ThrowsExactly<InvalidOperationException>(() => surface.RequestRetirement(surfaceBuffer));
            Assert.ThrowsExactly<NativeHandleException>(() => surface.RequestRetirement(foreign));
            surface.Compose(source, 2, 0); // encoded before intent; native stale-source skip
            surface.RequestRetirement(source);
            surface.RequestRetirement(source);
            surface.Compose(source, 3, 0); // pending source is not encoded
        };
        survivor.BeforeRender += before;
        survivor.AfterRender += (_, surface) => surface.DrawText("S", 4, 0, Color.White);
        CellFrame frame = Present(scene);
        Assert.AreEqual("    S", frame.GetText(0, 0, 5));
        Assert.AreEqual(Color.Rgb(30, 40, 50), frame[0, 0].Background);
        Assert.AreSame(survivor, scene.HitTest(new(1, 0)));
        Assert.IsTrue(parent.IsDisposed && child.IsDisposed && !bound.IsDisposed);
        Assert.AreEqual(1, notices);
        Assert.ThrowsExactly<ObjectDisposedException>(() => source.Capture());
        survivor.BeforeRender -= before;
        Assert.IsTrue(scene.IsDirty);
        Assert.AreEqual(Color.White, Present(scene)[0, 0].Background);
    }

    [TestMethod]
    public void RetirementAbortDropsIntentsButPlaybackAndNotificationFailuresKeepAcceptedState()
    {
        using RenderContext scene = new(8, 2);
        using OptimizedBuffer source = new(scene.ResourceContext, 1, 1);
        BoxRenderable victim = new(scene) { Layout = At(0, 0, 2, 1), Focusable = true };
        Renderable trigger = new(scene) { Layout = At(2, 0, 4, 1) };
        scene.Root.Add(victim); scene.Root.Add(trigger); victim.Focus();
        CellFrame previous = Present(scene);
        int focusedLoss = 0, detached = 0, cleanup = 0;
        scene.ResourceContext.Invoke(() => scene.RegisterCleanup(victim, () => cleanup++));
        victim.LostFocus += (_, args) =>
        {
            Assert.AreEqual(FocusChangeReason.Disposed, args.Reason);
            Assert.IsNull(scene.Focused);
            Assert.IsTrue(victim.IsDisposed);
            focusedLoss++;
        };
        victim.AttachmentChanged += (_, _) => throw new ApplicationException("notification failure");
        victim.AttachmentChanged += (_, _) => detached++;
        int mode = 0;
        Action<Renderable, RecordingSurface> retire = (_, surface) =>
        {
            surface.RequestRetirement(victim);
            surface.RequestRetirement(source);
            if (mode == 0) throw new ApplicationException("record failure");
            surface.DrawText("invalid", 2, 0, Color.White, attributes: (TextAttributes)256);
        };
        trigger.AfterRender += retire;
        Assert.ThrowsExactly<ApplicationException>(() => scene.Render());
        Assert.IsFalse(victim.IsDisposed);
        Assert.IsTrue(source.IsLive);
        Assert.AreSame(victim, scene.Focused);
        Assert.AreEqual(0, detached + cleanup + focusedLoss);
        mode = 1;
        var error = Assert.ThrowsExactly<AggregateException>(() => scene.Render());
        Assert.IsTrue(error.Flatten().InnerExceptions.Any(e => e is NativeException));
        Assert.IsTrue(error.Flatten().InnerExceptions.Any(e => e.Message == "notification failure"));
        Assert.IsTrue(victim.IsDisposed);
        Assert.IsFalse(source.IsLive);
        Assert.AreEqual(1, detached);
        Assert.AreEqual(1, focusedLoss);
        Assert.AreEqual(1, cleanup);
        Assert.AreSame(previous, scene.Session.CaptureFrame());
        Assert.AreNotSame(victim, scene.HitTest(new(0, 0)));
        trigger.AfterRender -= retire;
        trigger.AfterRender += (_, surface) => surface.DrawText("R", 2, 0, Color.White);
        Assert.AreEqual("R", Present(scene)[2, 0].Text);
    }

    [TestMethod]
    public void BorrowedRendererDisposalRejectsDuringRecordingAndMeasure()
    {
        using RenderContext scene = new(8, 2);
        using Renderer sync = new(scene.Session), async = new(scene.Session);
        int measure = 0, paint = 0;
        Renderable leaf = new(scene) { Layout = new() { AlignSelf = Align.FlexStart } };
        leaf.SetMeasureProvider((_, _, _, _) => { Check(); measure++; return new(2, 1); });
        leaf.AfterRender += (_, _) => { Check(); paint++; };
        scene.Root.Add(leaf);
        Present(scene);
        Assert.IsGreaterThan(0, measure);
        Assert.AreEqual(1, paint);
        Assert.AreSame(scene.Session, sync.Session);
        Assert.AreSame(scene.Session, async.Session);

        void Check()
        {
            Assert.ThrowsExactly<InvalidOperationException>(sync.Dispose);
            Assert.ThrowsExactly<InvalidOperationException>(() => async.DisposeAsync().GetAwaiter().GetResult());
            Assert.ThrowsExactly<InvalidOperationException>(() => sync.Resize(7, 1));
        }
    }

    private sealed class RetiringNode(RenderContext scene, Action cleanup) : BoxRenderable(scene)
    {
        protected override void DisposeResources() => cleanup();
    }

    [TestMethod]
    public void PostCommitCleanupFailureDoesNotUndoSubmissionOrRetirement()
    {
        using RenderContext scene = new(8, 2);
        int cleanupCount = 0;
        RetiringNode victim = new(scene, () =>
        {
            cleanupCount++;
            throw new ApplicationException("cleanup failed");
        }) { Layout = At(0, 0, 1, 1) };
        Renderable trigger = new(scene) { Layout = At(1, 0, 4, 1) };
        scene.Root.Add(victim); scene.Root.Add(trigger);
        CellFrame first = Present(scene);
        RecordingSurface? expired = null;
        Action<Renderable, RecordingSurface> retire = (_, surface) =>
        {
            expired = surface;
            surface.RequestRetirement(victim);
            surface.DrawText("new", 1, 0, Color.White);
        };
        trigger.AfterRender += retire;
        Assert.AreEqual("cleanup failed", Assert.ThrowsExactly<ApplicationException>(() => scene.Render()).Message);
        scene.Session.Pump(); // Advance real memory output; the callback error did not revoke the accepted frame.
        Assert.AreNotSame(first, scene.Session.CaptureFrame());
        Assert.AreEqual("new", scene.Session.CaptureFrame().GetText(1, 0, 3));
        Assert.IsTrue(victim.IsDisposed);
        Assert.AreEqual(1, cleanupCount);
        Assert.ThrowsExactly<ObjectDisposedException>(() => expired!.RequestRetirement(trigger));
        victim.Dispose();
        Assert.AreEqual(1, cleanupCount);
        trigger.AfterRender -= retire;
        Assert.AreEqual(" ", Present(scene)[1, 0].Text);
    }

    [TestMethod]
    public async Task RetirementResizePreservesHostedAttemptAndDeliveredSurvivor()
    {
        await using HostedRuntimeDriver driver = new(8, 2);
        RenderContext scene = driver.Host.Context;
        using Renderer renderer = new(scene.Session);
        BoxRenderable victim = new(scene) { Layout = At(0, 0, 1, 1) };
        Renderable survivor = new(scene) { Layout = At(1, 0, 4, 1) };
        scene.Root.Add(victim); scene.Root.Add(survivor);
        List<string> order = [];
        survivor.AfterRender += (_, surface) =>
        {
            if (!victim.IsDisposed) surface.RequestRetirement(victim);
            surface.DrawText("kept", 1, 0, Color.White);
        };
        victim.AttachmentChanged += (_, _) =>
        {
            order.Add("retired");
            Assert.AreEqual(OT_OUTPUT_BUSY, Assert.ThrowsExactly<NativeException>(() => renderer.Resize(9, 2)).Error.Status);
            driver.Host.Resize(9, 2);
        };
        driver.Host.FrameAttempted += (_, frame) => { if (frame.FrameId == 1) order.Add("attempted"); };
        driver.Host.FrameRendered += (_, frame) =>
        {
            if (frame.FrameId != 1) return;
            order.Add("presented");
            CellFrame delivered = driver.Host.CaptureFrame();
            Assert.AreEqual(8, delivered.Width);
            Assert.AreEqual("kept", delivered.GetText(1, 0, 4));
            Assert.AreEqual(8, scene.Session.RendererState.Width);
        };
        driver.Host.Resized += (_, size) => { if (size.Width == 9) order.Add("resized"); };
        await driver.StartAsync();
        CollectionAssert.AreEqual(new[] { "retired", "attempted", "presented", "resized" }, order);
        await driver.RunUntilIdleAsync();
        Assert.AreEqual(9, (await driver.CaptureAsync()).Width);
    }

    [TestMethod]
    public async Task HostedRetirementFailureReportsAfterAcceptedPresentation()
    {
        bool writable = false;
        await using HostedRuntimeDriver driver = new(8, 2, output: SessionOutput.ToWriter(bytes => writable ? bytes.Length : 0));
        RenderContext scene = driver.Host.Context;
        var failure = new ApplicationException("retirement cleanup");
        RetiringNode victim = new(scene, () => throw failure) { Layout = At(0, 0, 1, 1) };
        Renderable survivor = new(scene) { Layout = At(1, 0, 4, 1) };
        scene.Root.Add(victim); scene.Root.Add(survivor);
        survivor.AfterRender += (_, surface) => { surface.RequestRetirement(victim); surface.DrawText("kept", 1, 0, Color.White); };
        var run = driver.RunAsync();
        var state = await driver.ReadAsync(() => (driver.Attempts.Single().Status, driver.Frames.Count));
        Assert.AreEqual((FrameStatus.Pending, 0), state);
        Assert.IsTrue(victim.IsDisposed);
        Assert.IsFalse(run.IsCompleted);
        scene.ResourceContext.Invoke(() => { writable = true; scene.Session.NotifyWritable(); });
        Assert.AreSame(failure, await Assert.ThrowsExactlyAsync<ApplicationException>(driver.JoinAsync));
        Assert.AreEqual(driver.Attempts.Single().FrameId, driver.Frames.Single().FrameId);
        Assert.AreEqual("kept", scene.Session.CaptureFrame().GetText(1, 0, 4));
    }

    [TestMethod]
    public void RetirementAllowsLowLevelResizeOnceTheDraftIsConsumed()
    {
        using RenderContext scene = new(8, 2);
        using Renderer renderer = new(scene.Session);
        BoxRenderable victim = new(scene) { Layout = At(0, 0, 1, 1) };
        Renderable survivor = new(scene) { Layout = At(1, 0, 4, 1) };
        scene.Root.Add(victim); scene.Root.Add(survivor);
        bool retire = false;
        survivor.AfterRender += (_, surface) =>
        {
            if (retire && !victim.IsDisposed) surface.RequestRetirement(victim);
            surface.DrawText("kept", 1, 0, Color.White);
        };
        Assert.AreEqual("kept", Present(scene).GetText(1, 0, 4));
        victim.AttachmentChanged += (_, _) => renderer.Resize(9, 2);
        retire = true; // Same cells => real no-byte immediate presentation; only the hit list changes.
        FrameSubmission frame = scene.Render();
        Assert.AreEqual(FrameStatus.Rendered, frame.Status);
        Assert.AreEqual(8, frame.Presentation.GetAwaiter().GetResult()!.Width);
        Assert.AreEqual(9, scene.Session.RendererState.Width);
        Assert.IsTrue(victim.IsDisposed);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RetirementFocusLossPrecedesRefocus(bool fromLostFocus)
    {
        using RenderContext scene = new(8, 2);
        BoxRenderable victim = new(scene) { Layout = At(0, 0, 1, 1), Focusable = true };
        BoxRenderable survivor = new(scene) { Layout = At(1, 0, 4, 1), Focusable = true };
        scene.Root.Add(victim); scene.Root.Add(survivor); victim.Focus();
        List<FocusChangeReason> changes = [];
        scene.WidgetFocusChanged += (_, change) =>
        {
            Assert.AreSame(change.Current, scene.Focused);
            changes.Add(change.Reason);
        };
        if (fromLostFocus) victim.LostFocus += (_, _) => Refocus();
        else victim.AttachmentChanged += (_, _) => Refocus();
        survivor.AfterRender += (_, surface) => surface.RequestRetirement(victim);
        Present(scene);
        CollectionAssert.AreEqual(new[] { FocusChangeReason.Disposed, FocusChangeReason.Explicit }, changes);
        Assert.AreSame(survivor, scene.Focused);

        void Refocus()
        {
            Assert.IsTrue(victim.IsDisposed);
            Assert.IsNull(scene.Focused);
            survivor.Focus();
            Assert.IsNull(scene.Focused);
        }
    }

    [TestMethod]
    public void QueuedSurfaceReleaseDoesNotLetEarlierCompositionDraw()
    {
        using RenderContext scene = new(8, 2);
        FrameBufferRenderable victim = new(scene, 2, 1) { Layout = At(0, 1, 2, 1) };
        OptimizedBuffer source = victim.FrameBuffer;
        source.DrawText("XY", 0, 0, Color.White);
        Renderable survivor = new(scene) { Layout = At(0, 0, 8, 1) };
        scene.Root.Add(victim); scene.Root.Add(survivor);
        Task? release = null;
        survivor.AfterRender += (_, surface) =>
        {
            surface.Compose(source, 0, 0);
            surface.RequestRetirement(victim);
            release = Task.Run(source.Dispose); // Misuse of a borrowed facade: claim from a non-owner.
            Assert.IsTrue(SpinWait.SpinUntil(() => !source.IsLive, TimeSpan.FromSeconds(5)));
            surface.DrawText("S", 2, 0, Color.White);
        };
        CellFrame frame = Present(scene);
        release!.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        Assert.AreEqual("  S", frame.GetText(0, 0, 3));
        Assert.AreEqual("  ", frame.GetText(0, 1, 2));
        Assert.IsTrue(victim.IsDisposed);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static OptimizedBuffer CreateTemporary(ResourceContext owner)
    {
        OptimizedBuffer source = new(owner, 1, 1);
        source.DrawText("T", 0, 0, Color.White);
        return source;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<OptimizedBuffer> RecordTemporary(RecordingSurface surface, ref OptimizedBuffer? pending)
    {
        // Public creation/drawing are forbidden in RECORD. Prepare a source before recording and
        // transfer the sole facade reference from an owner-local test slot in the caller instead.
        OptimizedBuffer source = pending ?? throw new InvalidOperationException("Missing pre-created source.");
        pending = null;
        surface.Compose(source, 2, 0);
        return new(source);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<EncodedUnicode> RecordTemporaryGlyphs(RecordingSurface surface, ref EncodedUnicode? pending)
    {
        EncodedUnicode source = pending ?? throw new InvalidOperationException("Missing pre-created glyphs.");
        pending = null;
        surface.DrawChar(source, 0, 3, 0, Color.White, Color.Black);
        return new(source);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool CollectAndCheck<T>(WeakReference<T> weak) where T : class
    {
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        return weak.TryGetTarget(out _);
    }

    [TestMethod]
    public unsafe void PinnedPlaybackSkipsRawDestroyedMemberAndSource()
    {
        using RenderContext scene = new(6, 2);
        var submission = scene.Session.WithScene((owner, session, root) =>
        {
            scene.Session.SceneProperties.Flush();
            ot_handle removed = Create(42001), live = Create(42002), source = CreateBuffer();
            OptimizedBuffer.TextCore(owner, source, null, [88], 0, 0, Color.White, null, default);
            try
            {
                using FrameDraft draft = scene.Session.BeginSceneFrame(Color.Black, true, recordPaint: (stream, slots) =>
                {
                    Assert.AreEqual(2, slots.Length);
                    Assert.AreEqual(removed, slots[0].node);
                    Assert.AreEqual(live, slots[1].node);
                    ot_buffer_lease_snapshot snapshot = ot_buffer_lease_snapshot.Init();
                    ot_handle renderer = session;
                    Assert.AreEqual(OT_FRAME_BUSY, Native.ot_session_acquire_buffer_lease(owner.Pointer, &renderer, OT_SESSION_BUFFER_NEXT, &snapshot));
                    stream.StartPhase(0, OT_SCENE_RECORD_PHASE_AFTER);
                    stream.Draw(OptimizedBuffer.TextRecord(0, 0, Color.White, null, default), "D"u8);
                    stream.StartPhase(1, OT_SCENE_RECORD_PHASE_AFTER);
                    stream.Draw(OptimizedBuffer.ComposeRecord(1, 0, 0, 0, null, null), source: source);
                    stream.Draw(OptimizedBuffer.TextRecord(3, 0, Color.White, null, default), "L"u8);
                    // Raw-only fixture: intentionally bypass managed RECORD admission. The
                    // regular driver still copies slots and returns the exact ticket + stream.
                    DestroyNode(ref removed);
                    DestroySource(ref source);
                    return true;
                })!;
                return draft.Commit();
            }
            finally { DestroySource(ref source); DestroyNode(ref removed); }

            ot_handle Create(uint number)
            {
                ot_handle current = session, ancestor = root, node = default;
                owner.Check(Native.ot_scene_create_node(owner.Pointer, &current, OT_SCENE_BOX, number, &node), "fixture node");
                LayoutOptions layout = At(number == 42001 ? 0 : 1, 0, number == 42001 ? 1 : 4, 1);
                scene.Session.SceneProperties.AddRange(SceneStyle.Encode(node, number, layout));
                ot_scene_hooks hooks = ot_scene_hooks.Init();
                hooks.flags = OT_SCENE_HOOK_RENDER_AFTER; hooks.generation = 1;
                owner.Check(Native.ot_scene_set_hooks(owner.Pointer, &node, &hooks), "fixture hooks");
                owner.Check(Native.ot_scene_move_node(owner.Pointer, &node, &ancestor, number - 42001), "fixture attach");
                return node;
            }

            ot_handle CreateBuffer()
            {
                ot_handle handle = default;
                ot_buffer_options options = ot_buffer_options.Init();
                options.width = options.height = 1;
                owner.Check(Native.ot_buffer_create(owner.Pointer, &options, &handle), "fixture buffer");
                return handle;
            }

            void DestroyNode(ref ot_handle node)
            {
                if (node.context_id == 0) return;
                ot_handle value = node;
                owner.Check(Native.ot_scene_destroy_node(owner.Pointer, &value), "fixture destroy node");
                node = default;
            }

            void DestroySource(ref ot_handle buffer)
            {
                if (buffer.context_id == 0) return;
                ot_handle value = buffer;
                owner.Check(Native.ot_buffer_destroy(owner.Pointer, &value), "fixture destroy source");
                buffer = default;
            }
        });
        CellFrame frame = submission.Presentation.GetAwaiter().GetResult()!;
        Assert.AreEqual("   L", frame.GetText(0, 0, 4));
        using Renderer renderer = new(scene.Session);
        Assert.AreEqual(0u, renderer.CheckHit(0, 0));
        Assert.AreEqual(42002u, renderer.CheckHit(1, 0));
    }

    [TestMethod]
    public async Task BufferedSandboxSurfaceReadsItsOwnCellsAndResizesNatively()
    {
        await using HostedRuntimeDriver driver = new(6, 2);
        RenderContext scene = driver.Host.Context;
        DemoPaintSurface buffered = new(scene, Color.Black);
        scene.Root.Add(buffered);
        buffered.SetDrawing(buffer =>
        {
            Assert.IsTrue(scene.ResourceContext.CheckAccess());
            string content = $"{buffer.Width}x{buffer.Height}";
            buffer.DrawText(content, 0, 0, Color.White);
            Assert.AreEqual(content, buffer.Capture().GetText(0, 0, 3));
        });
        FrameBufferRenderable frameBuffer = new(scene, 2, 1) { Layout = At(2, 1, 2, 1) };
        frameBuffer.FrameBuffer.DrawText("F", 0, 0, Color.White);
        scene.Root.Add(frameBuffer);
        frameBuffer.AfterRender += (_, surface) => surface.DrawText("A", 3, 1, Color.White);
        await driver.StartAsync();
        Assert.AreEqual("6x2", (await driver.CaptureAsync()).GetText(0, 0, 3));
        Assert.AreEqual("FA", (await driver.CaptureAsync()).GetText(2, 1, 2));
        await driver.ResizeAsync(8, 3);
        await driver.RunUntilIdleAsync();
        Assert.AreEqual("8x3", (await driver.CaptureAsync()).GetText(0, 0, 3));
        OptimizedBuffer owned = frameBuffer.FrameBuffer;
        await driver.DispatchAsync(frameBuffer.Dispose);
        await driver.RunUntilIdleAsync();
        Assert.ThrowsExactly<ObjectDisposedException>(() => owned.Capture());
        Assert.AreEqual("  ", (await driver.CaptureAsync()).GetText(2, 1, 2));
    }

    [TestMethod]
    public void CustomMeasurementPreflushesSiblingAndRecoversAfterNativeReturns()
    {
        using ResourceContext owner = new();
        using RenderContext scene = new(owner, 9, 4), sibling = new(owner, 5, 2);
        using BufferHarness buffer = new(owner, 2, 1);
        BoxRenderable other = new(sibling) { Layout = At(0, 0, 1, 1) };
        sibling.Root.Add(other);
        Present(sibling);
        other.TranslateX = 2;
        int calls = 0, columns = 2;
        bool inside = false, fail = false;
        ApplicationException expected = new("measure failed");
        Custom leaf = new(scene, surface => surface.DrawText(new string('m', surface.Bounds.Width), surface.Bounds.X, surface.Bounds.Y, Color.White))
        { Layout = new() { AlignSelf = Align.FlexStart } };
        scene.Root.Add(leaf);
        leaf.SetMeasureProvider((_, mode, _, _) =>
        {
            inside = true;
            try
            {
                Assert.IsTrue(owner.CheckAccess());
                Assert.IsTrue(leaf.HasMeasureProvider);
                Assert.IsTrue(Enum.IsDefined(mode));
                Assert.AreEqual(2d, other.GetLayout(LayoutObservation.Paint).ScreenX);
                Assert.ThrowsExactly<InvalidOperationException>(() => other.TranslateX = 3);
                Assert.ThrowsExactly<InvalidOperationException>(leaf.InvalidateIntrinsicSize);
                Assert.ThrowsExactly<InvalidOperationException>(scene.MeasureLayout);
                Assert.ThrowsExactly<InvalidOperationException>(scene.RequestRender);
                Assert.ThrowsExactly<InvalidOperationException>(leaf.Dispose);
                Assert.ThrowsExactly<InvalidOperationException>(() => buffer.Buffer.DrawGrayscaleBuffer([1], 0, 0, 1, 1));
                Assert.ThrowsExactly<InvalidOperationException>(() => _ = buffer.Buffer.Opacity);
                calls++;
                if (fail) throw expected;
                return new(columns, 1);
            }
            finally { inside = false; }
        });
        Assert.ThrowsExactly<InvalidOperationException>(() => leaf.Add(new Renderable(scene)));
        scene.MeasureLayout();
        Assert.AreEqual("  ", buffer.CaptureFrame().GetText(0, 0, 2));
        Assert.AreEqual(2f, leaf.GetLayout(LayoutObservation.Yoga).Local.Width);
        Assert.AreEqual("mm ", Present(scene).GetText(0, 0, 3));
        int prior = calls;
        columns = 3;
        leaf.RequestRender();
        Assert.AreEqual("mm ", Present(scene).GetText(0, 0, 3));
        Assert.AreEqual(prior, calls);
        leaf.InvalidateIntrinsicSize();
        Assert.AreEqual("mmm", Present(scene).GetText(0, 0, 3));
        Assert.IsGreaterThan(prior, calls);

        fail = true;
        leaf.InvalidateIntrinsicSize();
        CellFrame previous = scene.Session.CaptureFrame();
        try { scene.Render(); Assert.Fail("Expected the provider error"); }
        catch (Exception error) when (ReferenceEquals(error, expected) || error is AggregateException)
        {
            Assert.IsFalse(inside);
            if (error is AggregateException errors) Assert.IsTrue(errors.Flatten().InnerExceptions.All(e => ReferenceEquals(e, expected)));
        }
        Assert.AreSame(previous, scene.Session.CaptureFrame());
        fail = false;
        Assert.AreEqual("mmm", Present(scene).GetText(0, 0, 3));
        leaf.SetMeasureProvider(null);
        Assert.IsFalse(leaf.HasMeasureProvider);
        leaf.Add(new Renderable(scene));
        Assert.AreEqual(" ", Present(scene)[0, 0].Text);
    }

    private static CellFrame Present(RenderContext scene) => scene.Render().Presentation.GetAwaiter().GetResult()!;
}
