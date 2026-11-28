using System.Text;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class NativeBoxTests
{
    private static readonly BorderCharacters Glyphs = new(new('A'), new('B'), new('C'), new('D'),
        new('-'), new(0x10400), new('1'), new('2'), new('3'), new('4'), new('+'));

    private sealed class ProbeBox(RenderContext context) : BoxRenderable(context)
    {
        public int RecordedBodies { get; private set; }
        protected override void RenderSelf(RecordingSurface surface) => RecordedBodies++;
    }

    [TestMethod]
    public async Task FocusRepaintsRetainedBoxAndInheritedTitleWithoutManagedDrawing()
    {
        await using HostedRuntimeDriver driver = new(12, 6);
        var scene = driver.Host.Context;
        Color normal = Color.Rgb(230, 200, 25), active = Color.Rgb(100, 210, 80);
        ProbeBox box = new(scene) { BorderColor = normal, Focusable = true, Layout = new() { Height = 3 }, Title = "Focus" };
        var child = new TextRenderable(scene) { Focusable = true, Content = "child" };
        box.Add(child);
        scene.Root.Add(box);

        await driver.StartAsync();
        Assert.AreEqual(BorderSides.All, box.Border);
        Assert.AreEqual(Color.Rgb(0, 170, 255), box.FocusedBorderColor);
        AssertColors(await driver.CaptureAsync(), normal);
        var previous = scene.Session.GetSceneStats();

        await driver.DispatchAsync(box.Focus);
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        AssertColors(await driver.CaptureAsync(), Color.Rgb(0, 170, 255));
        var focused = scene.Session.GetSceneStats();
        Assert.IsTrue(focused.work_frame_id > previous.work_frame_id);
        Assert.AreEqual(3u, focused.damage_rows);
        Assert.AreEqual(0u, focused.full_path_reasons);

        await driver.DispatchAsync(() =>
        {
            child.Focus();
            box.FocusedBorderColor = active;
            Assert.IsTrue(box.HasFocusedDescendant);
            Assert.IsFalse(box.Focused);
        });
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        AssertColors(await driver.CaptureAsync(), active);

        await driver.DispatchAsync(() => box.Focusable = false);
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        AssertColors(await driver.CaptureAsync(), normal);
        Assert.IsTrue(child.Focused);

        await driver.DispatchAsync(() => box.Focusable = true);
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        AssertColors(await driver.CaptureAsync(), active);
        await driver.DispatchAsync(child.Blur);
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        AssertColors(await driver.CaptureAsync(), normal);
        Assert.AreEqual(0, await driver.ReadAsync(() => box.RecordedBodies));

        static void AssertColors(FrameSnapshot frame, Color color)
        {
            Assert.AreEqual("┌─Focus────┐", frame.GetText(0, 0, 12));
            Assert.AreEqual(color, frame[0, 0].Foreground);
            Assert.AreEqual(color, frame[2, 0].Foreground);
        }
    }

    [TestMethod]
    public async Task CustomGlyphsAndClearingRepaintBandsWithoutLosingTitlesOrSides()
    {
        await using HostedRuntimeDriver driver = new(12, 6);
        var scene = driver.Host.Context;
        var box = new BoxRenderable(scene)
        {
            BorderStyle = BorderStyle.Double, Title = "Hi", BottomTitle = "End", BottomTitleAlignment = TitleAlignment.Right,
            TitleColor = Color.Rgb(200, 20, 40), Layout = new() { Height = 3 },
        };
        scene.Root.Add(box);
        await driver.StartAsync();
        Assert.AreEqual("╔═Hi═══════╗", (await driver.CaptureAsync()).GetText(0, 0, 12));

        await driver.DispatchAsync(() => box.CustomBorderChars = Glyphs);
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        var custom = await driver.CaptureAsync();
        Assert.AreEqual("A-Hi-------B", custom.GetText(0, 0, 12));
        Assert.AreEqual("C------End-D", custom.GetText(0, 2, 12));
        Assert.AreEqual("𐐀", custom[0, 1].Text);
        Assert.AreEqual(box.TitleColor, custom[2, 0].Foreground);
        var band = scene.Session.GetSceneStats();
        Assert.AreEqual(3u, band.damage_rows);
        Assert.AreEqual(0u, band.full_path_reasons);
        await driver.DispatchAsync(driver.Host.RequestRender);
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        var skip = scene.Session.GetSceneStats();
        Assert.IsTrue(skip.work_frame_id > band.work_frame_id);
        Assert.AreEqual(0u, skip.damage_rows);
        Assert.AreEqual(0u, skip.full_path_reasons);
        Assert.AreEqual(0, custom.Diff(await driver.CaptureAsync()).Count);

        await driver.DispatchAsync(() => box.BorderStyle = BorderStyle.Double);
        Assert.AreEqual<BorderCharacters?>(Glyphs, box.CustomBorderChars, "Reassigning the current enabled style is a no-op.");
        Assert.AreEqual(0, await driver.RunUntilIdleAsync());
        await driver.DispatchAsync(() => box.CustomBorderChars = null);
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        Assert.AreEqual("╚══════End═╝", (await driver.CaptureAsync()).GetText(0, 2, 12));
        Assert.AreEqual(3u, scene.Session.GetSceneStats().damage_rows);

        await driver.DispatchAsync(() =>
        {
            box.Border = BorderSides.None;
            box.CustomBorderChars = Glyphs;
            Assert.AreEqual(BorderSides.None, box.Border, "Custom glyphs do not enable sides.");
            box.Border = BorderSides.Top | BorderSides.Left;
            box.FocusedBorderColor = Color.White;
        });
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        var partial = await driver.CaptureAsync();
        Assert.AreEqual("A-Hi--------", partial.GetText(0, 0, 12));
        Assert.AreEqual("𐐀", partial[0, 2].Text);
        Assert.AreEqual(" ", partial[11, 2].Text);

        await driver.DispatchAsync(() =>
        {
            box.BorderStyle = BorderStyle.Heavy;
            Assert.IsNull(box.CustomBorderChars);
            Assert.AreEqual(BorderSides.Top | BorderSides.Left, box.Border);
        });
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        var heavy = await driver.CaptureAsync();
        Assert.AreEqual("┏━Hi━━━━━━━━", heavy.GetText(0, 0, 12), "The native style record itself resets the glyphs.");
        Assert.AreEqual("┃", heavy[0, 2].Text);

        // A later details upload must not bring back the override cleared by the native style record.
        await driver.DispatchAsync(() => box.TitleAlignment = TitleAlignment.Center);
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        heavy = await driver.CaptureAsync();
        Assert.AreEqual("┏━━━━Hi━━━━━", heavy.GetText(0, 0, 12));
        Assert.AreEqual(box.TitleColor, heavy[5, 0].Foreground);
        Assert.AreEqual("End", box.BottomTitle);
    }

    [TestMethod]
    public async Task TitleFitsByNativeColumnsAndCanBeClearedIndependently()
    {
        await using HostedRuntimeDriver driver = new(12, 6);
        var scene = driver.Host.Context;
        Color fill = Color.Rgb(22, 33, 44), title = Color.Rgb(210, 110, 15);
        var box = new BoxRenderable(scene)
        {
            Border = BorderSides.Top | BorderSides.Bottom, Layout = new() { Width = 7, Height = 3 },
            BackgroundColor = fill, ShouldFill = false,
            Title = "界e\u0301", TitleAlignment = TitleAlignment.Right, TitleColor = title,
            BottomTitle = "wide", BottomTitleAlignment = TitleAlignment.Center,
        };
        scene.Root.Add(box);
        await driver.StartAsync();

        var frame = await driver.CaptureAsync();
        Assert.AreEqual("──界e\u0301──", frame.GetText(0, 0, 7));
        Assert.IsTrue(frame[3, 0].IsContinuation);
        Assert.AreEqual(title, frame[4, 0].Foreground);
        Assert.AreEqual("───────", frame.GetText(0, 2, 7), "Oversized titles are omitted, not truncated.");
        Assert.AreNotEqual(fill, frame[0, 1].Background);

        await driver.DispatchAsync(() =>
        {
            box.Title = "";
            box.BottomTitle = "o\nl\x1b\u0085d";
            box.TitleColor = null;
            box.ShouldFill = true;
        });
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        frame = await driver.CaptureAsync();
        Assert.AreEqual("───────", frame.GetText(0, 0, 7));
        Assert.AreEqual("──old──", frame.GetText(0, 2, 7), "The pinned checked title path hides controls in a single row.");
        Assert.AreEqual(Color.White, frame[2, 2].Foreground);
        Assert.AreEqual(fill, frame[0, 1].Background);

        await driver.DispatchAsync(() => box.BottomTitle = null);
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        Assert.AreEqual("───────", (await driver.CaptureAsync()).GetText(0, 2, 7));
    }

    [TestMethod]
    public async Task RejectedBoxDetailsAndPaintLeavePublishedStateAndAcceptedCellsIntact()
    {
        await using HostedRuntimeDriver driver = new(12, 6);
        var scene = driver.Host.Context;
        Color malformed = new(0xffff, 0xffff, 0xffff, 0xffff);
        var box = new BoxRenderable(scene)
        {
            Border = BorderSides.Top, CustomBorderChars = Glyphs, Title = "old", Layout = new() { Height = 1 },
        };
        var bare = new BoxRenderable(scene) { Focusable = true, Layout = new() { Height = 2 } };
        scene.Root.Add(box);
        scene.Root.Add(bare);
        await driver.StartAsync();
        var accepted = await driver.CaptureAsync();
        Assert.AreEqual("--old-------", accepted.GetText(0, 0, 12));

        await driver.DispatchAsync(() =>
        {
            Assert.ThrowsExactly<ArgumentException>(() => box.CustomBorderChars = default(BorderCharacters));
            Assert.ThrowsExactly<ArgumentException>(() => box.CustomBorderChars = Glyphs with { Vertical = new Rune('\n') });
            foreach (var replacement in new[] { Glyphs with { Horizontal = new Rune('界') }, Glyphs with { Cross = new Rune('\u0301') } })
            {
                var error = Assert.ThrowsExactly<NativeException>(() => box.CustomBorderChars = replacement);
                Assert.AreEqual(OT_INVALID_ARGUMENT, error.Error.Status);
                Assert.AreEqual("ot_scene_set_box_details", error.Error.Operation);
            }
            Assert.ThrowsExactly<ArgumentException>(() => box.Title = new string('é', 32769));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => box.BottomTitleAlignment = (TitleAlignment)99);
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => box.BorderStyle = (BorderStyle)99);
            Assert.AreEqual(OT_INVALID_ARGUMENT, Assert.ThrowsExactly<NativeException>(() => box.TitleColor = malformed).Error.Status);
            Assert.AreEqual(OT_INVALID_ARGUMENT, Assert.ThrowsExactly<NativeException>(() => bare.FocusedBorderColor = malformed).Error.Status);
            Assert.AreEqual(OT_INVALID_ARGUMENT, Assert.ThrowsExactly<NativeException>(() => bare.BorderColor = malformed).Error.Status);
            Assert.AreEqual(Color.Rgb(0, 170, 255), bare.FocusedBorderColor);
            Assert.AreEqual(Color.White, bare.BorderColor);
            Assert.AreEqual(BorderSides.None, bare.Border);

            // A failed flush of older requested paint must not enqueue a later, unreported reset.
            box.BackgroundColor = malformed;
            Assert.AreEqual(nameof(BoxRenderable.BackgroundColor),
                Assert.ThrowsExactly<ScenePropertyException>(() => box.BorderStyle = BorderStyle.Rounded).Property);
            Assert.AreEqual(BorderStyle.Single, box.BorderStyle);
            Assert.AreEqual(BorderSides.Top, box.Border);
            Assert.AreEqual<BorderCharacters?>(Glyphs, box.CustomBorderChars);
            Assert.AreEqual("old", box.Title);
            Assert.IsNull(box.TitleColor);
        });
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        Assert.AreEqual(0, accepted.Diff(await driver.CaptureAsync()).Count);

        await driver.DispatchAsync(() =>
        {
            bare.FocusedBorderColor = Color.White;
            Assert.AreEqual(BorderSides.All, bare.Border);
            bare.Focus();
        });
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        var recovered = await driver.CaptureAsync();
        Assert.AreEqual("┌──────────┐", recovered.GetText(0, 1, 12));
        Assert.AreEqual(Color.White, recovered[0, 1].Foreground);
    }
}
