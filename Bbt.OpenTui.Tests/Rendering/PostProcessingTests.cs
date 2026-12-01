using System.Text;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.PostProcessing;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;
using Bbt.OpenTui.Text;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Tests.Rendering;

[TestClass]
public sealed class PostProcessingTests
{
    private static readonly Color Ink = Color.FromIndex(196, Color.Rgb(100, 50, 150));
    private static readonly Color Paper = Color.DefaultBackground(Color.Rgb(80, 40, 20, 128));

    private static FrameBufferRenderable Mount(CliRenderer host, int width, int height, Action<OptimizedBuffer> draw)
    {
        FrameBufferRenderable node = new(host.Context, width, height)
        {
            Layout = new() { Position = PositionType.Absolute, Width = width, Height = height }
        };
        draw(node.FrameBuffer);
        host.Root.Add(node);
        return node;
    }

    private static async Task<FrameSnapshot> Render(int width, int height, Action<OptimizedBuffer> draw,
        Action<FrameDrawingSurface, TimeSpan> process)
    {
        await using HostedRuntimeDriver driver = new(width, height);
        Mount(driver.Host, width, height, draw);
        driver.Host.PostProcessFailed += (_, error) => throw new InvalidOperationException("Unexpected effect failure.", error);
        driver.Host.AddPostProcess(process);
        await driver.StartAsync();
        return await driver.CaptureAsync();
    }

    private static void Fill(OptimizedBuffer buffer, Color foreground, Color background)
    {
        for (int y = 0; y < buffer.Height; y++)
        for (int x = 0; x < buffer.Width; x++)
            buffer.SetCell(x, y, new Rune('A' + x), foreground, background, TextAttributes.Bold);
    }

    private static Color Indexed(byte r, byte g, byte b, byte a = 255) => Color.FromIndex(196, Color.Rgb(r, g, b, a));
    private static Color Default(byte r, byte g, byte b, byte a = 128) => Color.DefaultBackground(Color.Rgb(r, g, b, a));

    [TestMethod]
    [DataRow("scanlines", 100, 50, 150, 40, 20, 10)]
    [DataRow("invert", 155, 205, 105, 48, 88, 108)]
    [DataRow("noise", 75, 37, 112, 60, 30, 15)]
    [DataRow("brightness", 164, 114, 214, 112, 72, 52)]
    [DataRow("gain", 50, 25, 75, 40, 20, 10)]
    [DataRow("saturation", 88, 63, 113, 65, 45, 35)]
    public async Task ColorFiltersPreservePackedIntentAndAlpha(string name, int r, int g, int b, int br, int bg, int bb)
    {
        var frame = await Render(3, 2, buffer => Fill(buffer, Ink, Paper), (surface, _) =>
        {
            switch (name)
            {
                case "scanlines": PostProcessFilters.ApplyScanlines(surface, .5f); break;
                case "invert": PostProcessFilters.ApplyInvert(surface); break;
                case "noise": PostProcessFilters.ApplyNoise(surface, .5f, seed: 1); break;
                case "brightness": PostProcessFilters.ApplyBrightness(surface, .25f, [0, 0, 1, 99, 0, 1, 1, 1, float.NaN]); break;
                case "gain": PostProcessFilters.ApplyGain(surface, .5f, [0, 0, 1]); break;
                case "saturation": PostProcessFilters.ApplySaturation(surface, .5f); break;
                default: Assert.Fail(name); break;
            }
        });

        Assert.AreEqual(new Cell("A", Indexed((byte)r, (byte)g, (byte)b), Default((byte)br, (byte)bg, (byte)bb), TextAttributes.Bold, false), frame[0, 0]);
        if (name is "scanlines" or "brightness" or "gain") Assert.AreEqual(new Cell("A", Ink, Paper, TextAttributes.Bold, false), frame[0, 1]);
        if (name == "noise") Assert.AreEqual(Indexed(61, 31, 92), frame[1, 0].Foreground);
    }

    [TestMethod]
    public async Task MatricesUseNativeMaskAndRgbaBlendSemantics()
    {
        var frame = await Render(4, 1, buffer => Fill(buffer, Ink, Paper), (surface, _) =>
        {
            surface.ApplyColorMatrix(ColorMatrices.Sepia, ReadOnlySpan<float>.Empty);
            PostProcessFilters.ApplySaturation(surface, 0);
            surface.WithClip(0, 0, 0, 0, clipped => clipped.WithOpacity(0, dimmed =>
                dimmed.ApplyColorMatrix(ColorMatrices.Greenscale, [.9f, 0, .5f, 1, 0, 1, -1, 0, 1, 2, 0],
                    channel: ColorMatrixChannel.Foreground)));
            surface.ApplyColorMatrix(ColorMatrices.Technicolor, [2, 0, 1], channel: ColorMatrixChannel.Foreground);
        });
        Assert.AreEqual(Indexed(50, 63, 75), frame[0, 0].Foreground);
        Assert.AreEqual(Indexed(0, 76, 0), frame[1, 0].Foreground);
        Assert.AreEqual(Indexed(95, 25, 180), frame[2, 0].Foreground);
        Assert.AreEqual(Ink, frame[3, 0].Foreground);
        Assert.AreEqual(Paper, frame[2, 0].Background);
    }

    [TestMethod]
    public async Task ChromaticAberrationSamplesTheOriginalRowAndKeepsWideTextIntact()
    {
        var frame = await Render(5, 1, buffer =>
        {
            for (int x = 0; x < 5; x++) buffer.SetCell(x, 0, new Rune('A' + x), Indexed((byte)(20 * x), 30, (byte)(10 * x)), Paper);
            buffer.DrawText("界", 2, 0, Indexed(40, 30, 20), Paper);
        }, (surface, _) => PostProcessFilters.ApplyChromaticAberration(surface, 2));
        Assert.AreEqual(Indexed(0, 30, 20), frame[0, 0].Foreground);
        Assert.AreEqual(Indexed(0, 30, 20), frame[1, 0].Foreground);
        Assert.AreEqual(Indexed(20, 30, 20), frame[2, 0].Foreground);
        Assert.AreEqual(frame[2, 0].Foreground, frame[3, 0].Foreground);
        Assert.AreEqual("界", frame[2, 0].Text);
        Assert.IsTrue(frame[3, 0].IsContinuation);
        Assert.AreEqual(Paper, frame[0, 0].Background);
    }

    [TestMethod]
    public async Task AsciiArtUsesLuminanceAndCheckedClippingWithoutBreakingUnicode()
    {
        var frame = await Render(6, 1, buffer =>
        {
            buffer.Clear(Color.White);
            buffer.SetCell(0, 0, new Rune('X'), Ink, Color.Black, TextAttributes.Bold);
            buffer.SetCell(1, 0, new Rune('Y'), Ink, Color.White);
            buffer.DrawText("界e\u0301Z", 2, 0, Color.White);
        }, (surface, _) => surface.WithClip(0, 0, 5, 1,
            clipped => PostProcessFilters.ApplyAsciiArt(clipped, " .#", Color.Rgb(0, 255, 0))));
        Assert.AreEqual(new Cell(" ", Indexed(0, 255, 0), Color.Black, TextAttributes.Bold, false), frame[0, 0]);
        Assert.AreEqual(new Cell("#", Indexed(0, 255, 0), Color.Black, TextAttributes.None, false), frame[1, 0]);
        Assert.AreEqual("界e\u0301Z", frame.GetText(2, 0, 4));
        Assert.IsTrue(frame[3, 0].IsContinuation);
        Assert.AreEqual(Color.Rgb(0, 255, 0), frame[5, 0].Foreground); // Color matrix is whole-frame.
    }

    [TestMethod]
    public async Task VignetteUsesCornerAttenuationAndOneWeightForWideGlyphs()
    {
        var effect = new VignetteEffect(.5f);
        var frame = await Render(4, 2, buffer =>
        {
            Fill(buffer, Ink, Paper);
            buffer.DrawText("界", 1, 1, Color.White, Color.Black);
        }, (surface, _) => effect.Apply(surface));
        Assert.AreEqual(Indexed(50, 25, 75, 128), frame[0, 0].Foreground);
        Assert.AreEqual(Default(40, 20, 10, 64), frame[0, 0].Background);
        Assert.AreEqual(Color.White, frame[1, 1].Foreground);
        Assert.AreEqual(Color.White, frame[2, 1].Foreground);
        Assert.IsTrue(frame[2, 1].IsContinuation);
    }

    [TestMethod]
    public async Task CloudsApplySeededPerlinAttenuationToBackgroundOnly()
    {
        await using HostedRuntimeDriver driver = new(2, 2);
        CloudsEffect effect = new(scale: 2, density: 1, darkness: .5, seed: 13);
        Mount(driver.Host, 2, 2, buffer => Fill(buffer, Ink, Paper));
        driver.Host.AddPostProcess(effect.Apply);
        driver.Host.PostProcessFailed += (_, error) => throw new InvalidOperationException("Unexpected clouds failure.", error);
        await driver.StartAsync();
        var frame = await driver.CaptureAsync();
        Assert.AreEqual(new Cell("A", Ink, Default(60, 30, 15, 96), TextAttributes.Bold, false), frame[0, 0]);
        Assert.AreEqual(Default(60, 30, 15, 96), frame[1, 1].Background);
        await driver.DispatchAsync(driver.Host.RequestRender);
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(101));
        var next = await driver.CaptureAsync();
        Assert.AreNotEqual(frame[1, 1].Background, next[1, 1].Background);
        Assert.AreEqual(ColorIntent.Default, next[1, 1].Background.Intent);
        Assert.AreEqual(Ink, next[1, 1].Foreground);
    }

    [TestMethod]
    public async Task FlamesBlendThePinnedHeatGradientIntoBackgroundOnly()
    {
        FlamesEffect effect = new(scale: 1, intensity: .8, seed: 13);
        var frame = await Render(2, 2, buffer => Fill(buffer, Ink, Default(10, 4, 12)), (surface, _) => effect.Apply(surface, TimeSpan.Zero));
        Assert.AreEqual(new Cell("A", Ink, Default(102, 20, 12), TextAttributes.Bold, false), frame[0, 0]);
        Assert.AreEqual(Default(117, 69, 12), frame[1, 0].Background);
        Assert.AreEqual(Default(33, 5, 12), frame[0, 1].Background);
    }

    [TestMethod]
    public async Task CrtRollingBarUsesManualTimeAndFreshlyPaintedCells()
    {
        await using HostedRuntimeDriver driver = new(2, 4);
        CrtRollingBarEffect effect = new(speed: 10, height: .5, intensity: .5, fadeDistance: 0);
        Mount(driver.Host, 2, 4, buffer => Fill(buffer, Ink, Paper));
        driver.Host.AddPostProcess(effect.Apply);
        driver.Host.PostProcessFailed += (_, error) => throw new InvalidOperationException("Unexpected CRT failure.", error);
        await driver.StartAsync();
        var first = await driver.CaptureAsync();
        Assert.AreEqual(Indexed(150, 75, 225), first[0, 0].Foreground);
        Assert.AreEqual(Paper, first[0, 1].Background);
        await driver.DispatchAsync(driver.Host.RequestRender);
        await driver.AdvanceAsync();
        var next = await driver.CaptureAsync();
        Assert.AreEqual(Ink, next[0, 0].Foreground);
        Assert.AreEqual(Indexed(150, 75, 225), next[0, 1].Foreground);
        Assert.AreEqual(Default(120, 60, 30), next[0, 1].Background);
        Assert.AreEqual(Indexed(150, 75, 225), first[0, 0].Foreground, "The earlier snapshot is owned.");
    }

    [TestMethod]
    public async Task RainbowTextKeepsWideContinuationsAndAdvancesHue()
    {
        await using HostedRuntimeDriver driver = new(5, 1);
        RainbowTextEffect effect = new();
        Mount(driver.Host, 5, 1, buffer =>
        {
            buffer.DrawText("界", 0, 0, Color.FromIndex(196, Color.White));
            buffer.SetCell(2, 0, new Rune('N'), Ink, Color.Black);
        });
        driver.Host.AddPostProcess(effect.Apply);
        driver.Host.PostProcessFailed += (_, error) => throw new InvalidOperationException("Unexpected rainbow failure.", error);
        await driver.StartAsync();
        var first = await driver.CaptureAsync();
        Assert.AreEqual(Indexed(255, 0, 0), first[0, 0].Foreground);
        Assert.AreEqual(first[0, 0].Foreground, first[1, 0].Foreground);
        Assert.IsTrue(first[1, 0].IsContinuation);
        Assert.AreEqual(Ink, first[2, 0].Foreground);
        await driver.DispatchAsync(driver.Host.RequestRender);
        await driver.AdvanceAsync();
        var next = await driver.CaptureAsync();
        Assert.AreEqual(Indexed(255, 153, 0), next[0, 0].Foreground);
        Assert.AreEqual("界", next[0, 0].Text);
    }

    [TestMethod]
    public async Task BloomUsesOriginalBrightSourcesAndClippedRadius()
    {
        BloomEffect effect = new(threshold: .5, strength: .4, radius: 2);
        var frame = await Render(4, 1, buffer =>
        {
            Fill(buffer, Indexed(25, 25, 25), Default(15, 15, 15));
            buffer.SetCell(0, 0, new Rune('B'), Color.White, Color.Black);
        }, (surface, _) => effect.Apply(surface));
        Assert.AreEqual(Color.White, frame[0, 0].Foreground);
        Assert.AreEqual(Indexed(101, 101, 101), frame[1, 0].Foreground);
        Assert.AreEqual(Default(91, 91, 91), frame[1, 0].Background);
        Assert.AreEqual(Indexed(25, 25, 25), frame[2, 0].Foreground);
    }

    [TestMethod]
    public async Task DistortionMovesPlainCellsWithTheirPackedColorsButSkipsWideRows()
    {
        DistortionEffect effect = new(seed: 1)
        { GlitchChancePerSecond = 100, MaxGlitchLines = 1, ColorGlitchChance = 0, ShiftFlipRatio = 0 };
        var frame = await Render(4, 1, buffer =>
        {
            Fill(buffer, Ink, Paper);
            buffer.SetCell(0, 0, new Rune('A'), Color.White, Color.Black, TextAttributes.Italic);
        }, (surface, _) => effect.Apply(surface, TimeSpan.FromSeconds(.1)));
        Assert.AreEqual("DCBA", frame.GetText(0, 0, 4));
        Assert.AreEqual(new Cell("D", Ink, Paper, TextAttributes.Bold, false), frame[0, 0]);
        Assert.AreEqual(new Cell("A", Color.White, Color.Black, TextAttributes.Italic, false), frame[3, 0]);

        var wide = await Render(4, 1, buffer => buffer.DrawText("A界B", 0, 0, Color.White),
            (surface, _) => effect.Apply(surface, TimeSpan.Zero));
        Assert.AreEqual("A界B", wide.GetText(0, 0, 4));
        Assert.IsTrue(wide[2, 0].IsContinuation);
    }

    [TestMethod]
    public async Task DistortionWrapsLargeShiftsRespectsClipAndPreservesColorIntentOnRecolor()
    {
        DistortionEffect shift = new(seed: 1)
        { GlitchChancePerSecond = 100, MaxGlitchLines = 1, ColorGlitchChance = 0, ShiftFlipRatio = 1, MaxShiftAmount = 100 };
        var moved = await Render(4, 1, buffer => Fill(buffer, Ink, Paper), (surface, _) =>
            surface.WithClip(1, 0, 2, 1, clipped => shift.Apply(clipped, TimeSpan.FromSeconds(.1))));
        Assert.AreEqual("ADAD", moved.GetText(0, 0, 4));

        DistortionEffect recolor = new(seed: 1) { GlitchChancePerSecond = 100, MaxGlitchLines = 1, ColorGlitchChance = 1 };
        var colored = await Render(1, 1, buffer => Fill(buffer, Ink, Paper),
            (surface, _) => recolor.Apply(surface, TimeSpan.FromSeconds(.1)));
        Assert.AreEqual(new Cell("A", Indexed(164, 7, 63), Default(82, 252, 174), TextAttributes.Bold, false), colored[0, 0]);
    }

    [TestMethod]
    public async Task CharacterEffectsPreserveRealHyperlinks()
    {
        await using HostedRuntimeDriver driver = new(5, 1);
        const string url = "https://example.test/post-process";
        TextRenderable text = new(driver.Host.Context)
        {
            Layout = new() { Width = 5, Height = 1 },
            StyledContent = new(new StyledChunk("A", new(Attributes: TextAttributes.Italic, Link: url)), new StyledChunk("BCDE"))
        };
        driver.Host.Root.Add(text);
        DistortionEffect flip = new(seed: 1)
        { GlitchChancePerSecond = 100, MaxGlitchLines = 1, ColorGlitchChance = 0, ShiftFlipRatio = 0 };
        driver.Host.AddPostProcess((surface, _) => flip.Apply(surface, TimeSpan.FromSeconds(.1)));
        driver.Host.AddPostProcess((surface, _) => PostProcessFilters.ApplyAsciiArt(surface, "."));
        driver.Host.PostProcessFailed += (_, error) => throw new InvalidOperationException("Unexpected link failure.", error);
        await driver.StartAsync();
        var frame = await driver.CaptureAsync();
        Assert.AreEqual("A....", frame.GetText(0, 0, 5));
        Assert.AreNotEqual(0u, frame[0, 0].LinkId);
        Assert.AreEqual(TextAttributes.Italic, (TextAttributes)((uint)frame[0, 0].Attributes & 255));
        Assert.AreEqual(url, await driver.ReadAsync(() => driver.Host.Context.GetLinkAt(new(0, 0))));
        Assert.IsNull(await driver.ReadAsync(() => driver.Host.Context.GetLinkAt(new(4, 0))));
    }

    [TestMethod]
    public async Task AThrowInsideTheQualifiedLeaseCancelsTheFrameAndTheSameHostCanRetry()
    {
        await using HostedRuntimeDriver driver = new(6, 1);
        CliRenderer host = driver.Host;
        TextRenderable text = new(host.Context) { Content = "A", Layout = new() { Position = PositionType.Absolute, Width = 1, Height = 1 } };
        host.Root.Add(text);
        await driver.StartAsync();
        var before = await driver.CaptureAsync();
        Assert.AreSame(text, await driver.ReadAsync(() => host.Context.HitTest(new(0, 0))));

        var failure = new ApplicationException("post process failed under the lease");
        List<Exception> errors = [];
        FrameDrawingSurface? failedSurface = null;
        host.PostProcessFailed += (_, error) =>
        {
            errors.Add(error);
            Assert.AreEqual("A", host.CaptureFrame()[0, 0].Text);
            Assert.ThrowsExactly<ObjectDisposedException>(() => failedSurface!.Capture());
        };
        void Fail(FrameDrawingSurface surface, TimeSpan _) => surface.WithColors(cells =>
        {
            failedSurface = surface;
            cells.SetForeground(4, 0, Color.White);
            throw failure;
        });
        int completed = 0;
        await driver.DispatchAsync(() =>
        {
            host.AddPostProcess((surface, _) => surface.DrawText("B", 3, 0, Color.White));
            host.AddPostProcess(Fail);
            host.AddPostProcess((_, _) => completed++);
            text.Layout = text.Layout with { Inset = new() { Left = 4 } };
        });
        await driver.AdvanceAsync();
        Assert.AreSame(failure, errors.Single());
        Assert.AreEqual(0, completed);
        Assert.AreEqual(1, driver.Attempts.Count);
        Assert.AreEqual(1, driver.Frames.Count);
        Assert.AreEqual(before.Serialize(), (await driver.CaptureAsync()).Serialize());
        Assert.AreSame(text, await driver.ReadAsync(() => host.Context.HitTest(new(0, 0))));
        Assert.AreNotSame(text, await driver.ReadAsync(() => host.Context.HitTest(new(4, 0))));
        Assert.AreEqual(0, await driver.RunUntilIdleAsync());

        await driver.DispatchAsync(() => { host.RemovePostProcess(Fail); host.RequestRender(); });
        await driver.AdvanceAsync();
        Assert.AreEqual(1, completed);
        Assert.AreEqual(2, driver.Attempts.Count);
        Assert.AreEqual(2, driver.Frames.Count);
        Assert.AreEqual("BA", (await driver.CaptureAsync()).GetText(3, 0, 2));
        Assert.AreSame(text, await driver.ReadAsync(() => host.Context.HitTest(new(4, 0))));
    }

    [TestMethod]
    public async Task OwnerScopedCallbacksSeeNativePlaybackAndRunInStableRegistrationOrder()
    {
        await using HostedRuntimeDriver driver = new(6, 1);
        using ResourceContext foreignOwner = new();
        using OptimizedBuffer foreign = new(foreignOwner, 1, 1);
        CliRenderer host = driver.Host;
        List<string> calls = [];
        FrameDrawingSurface? saved = null;
        Renderable node = new(host.Context) { Layout = new() { Width = 6, Height = 1 } };
        node.AfterRender += (_, recording) =>
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => host.AddPostProcess(Second));
            recording.DrawText("X", 0, 0, Color.White);
        };
        host.Root.Add(node);
        void Second(FrameDrawingSurface surface, TimeSpan _)
        {
            calls.Add("second");
            Assert.ThrowsExactly<ObjectDisposedException>(() => saved!.Capture());
            Assert.AreEqual("XY", surface.Capture().GetText(0, 0, 2));
        }
        host.PostProcessFailed += (_, error) => throw new InvalidOperationException("Unexpected ownership failure.", error);
        host.AddPostProcess((surface, _) =>
        {
            if (saved is not null) return;
            calls.Add("first");
            Assert.IsTrue(host.CheckAccess());
            Assert.AreEqual("X", surface.Capture()[0, 0].Text);
            Task.Run(() => Assert.ThrowsExactly<NativeThreadAccessException>(() => surface.Capture()))
                .WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            NativeHandleException wrong = Assert.ThrowsExactly<NativeHandleException>(() => surface.Compose(foreign, 0, 0));
            Assert.AreEqual(NativeHandleFailure.WrongContext, wrong.Failure);
            Assert.ThrowsExactly<InvalidOperationException>(() => host.Context.Render());
            saved = surface;
            surface.DrawText("Y", 1, 0, Color.White);
            host.RemovePostProcess(Second);
            host.AddPostProcess((_, _) => calls.Add("next"));
        });
        host.AddPostProcess(Second);
        await driver.StartAsync();
        CollectionAssert.AreEqual(new[] { "first", "second" }, calls);
        Assert.AreEqual("XY", (await driver.CaptureAsync()).GetText(0, 0, 2));
        await driver.AdvanceAsync(TimeSpan.FromSeconds(1));
        Assert.AreEqual(1, driver.Attempts.Count, "Registration alone stays idle.");
        await driver.DispatchAsync(host.RequestRender);
        CollectionAssert.AreEqual(new[] { "first", "second", "next" }, calls);
        Assert.AreEqual("X ", (await driver.CaptureAsync()).GetText(0, 0, 2));
    }

    [TestMethod]
    public async Task LowLevelLeaseCannotCommitUntilReleasedAndRejectsRevokedStorage()
    {
        using Renderer renderer = new(2, 1);
        var previous = renderer.RenderOnce(surface => surface.DrawText("P", 0, 0, Color.Rgb(20, 40, 60)));
        await previous.Presentation;
        using (FrameDraft draft = renderer.BeginFrame())
        {
            draft.Surface.DrawText("A", 0, 0, Ink);
            draft.Surface.WithColors(cells =>
            {
                Assert.AreEqual(Ink, cells.GetForeground(0, 0));
                cells.SetForeground(0, 0, Color.White);
                Assert.AreEqual(Indexed(255, 255, 255), cells.GetForeground(0, 0));
                Assert.AreEqual(new Cell("P", Color.Rgb(20, 40, 60), Color.Black, TextAttributes.None, false), draft.CaptureEncoderComparison()[0, 0]);
                var blocked = Assert.Throws<NativeException>(() => draft.Commit());
                Assert.AreEqual(OT_FRAME_BUSY, blocked.Error.Status);
                draft.Dispose();
                try { cells.SetForeground(0, 0, Color.White); Assert.Fail("Cancelled draft lease allowed a write."); }
                catch (NativeException stale) { Assert.AreEqual(OT_STALE_LEASE, stale.Error.Status); }
            });
            Assert.ThrowsExactly<ObjectDisposedException>(() => draft.Surface.WithColors(_ => Assert.Fail("Consumed lease")));
        }
        var submission = renderer.RenderOnce(surface => surface.DrawText("B", 0, 0, Color.White));
        Assert.AreEqual("B", (await submission.Presentation)![0, 0].Text);
    }
}
