using System.Text.Json;
using Bbt.OpenTui.Fonts;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class ASCIIFontRenderableTests
{
    private static readonly Color Red = Color.Rgb(255, 0, 0), Green = Color.Rgb(0, 255, 0), Paper = Color.Rgb(17, 34, 51);
    internal static IReadOnlyDictionary<string, ASCIIFontFace> PinnedFaces { get; } = new Dictionary<string, ASCIIFontFace>
    {
        [nameof(CFonts.Tiny)] = CFonts.Tiny, [nameof(CFonts.Block)] = CFonts.Block, [nameof(CFonts.Shade)] = CFonts.Shade,
        [nameof(CFonts.Slick)] = CFonts.Slick, [nameof(CFonts.Huge)] = CFonts.Huge, [nameof(CFonts.Grid)] = CFonts.Grid,
        [nameof(CFonts.Pallet)] = CFonts.Pallet,
    }.AsReadOnly();

    // Captured through createTestRenderer/ASCIIFontRenderable in pinned OpenTUI 0.8.4.
    [TestMethod]
    [DataRow(nameof(CFonts.Tiny))]
    [DataRow(nameof(CFonts.Block))]
    [DataRow(nameof(CFonts.Shade))]
    [DataRow(nameof(CFonts.Slick))]
    [DataRow(nameof(CFonts.Huge))]
    [DataRow(nameof(CFonts.Grid))]
    [DataRow(nameof(CFonts.Pallet))]
    public async Task MatchesPinnedReferenceCellsAndBands(string faceName)
    {
        ASCIIFontFace face = PinnedFaces[faceName];
        using JsonDocument fixtures = Fixtures();
        var selected = fixtures.RootElement.EnumerateArray().Where(row => row.TryGetProperty("font", out var font) &&
            font.GetString() == faceName.ToLowerInvariant()).ToArray();
        Assert.HasCount(2, selected);
        await using HostedRuntimeDriver driver = new(80, 14);
        ASCIIFontRenderable art = new(driver.Host.Context, face) { BackgroundColor = Paper, Colors = [Red, Green] };
        driver.Host.Root.Add(art);
        await driver.StartAsync();
        foreach (JsonElement fixture in selected)
        {
            string text = fixture.GetProperty("text").GetString()!;
            int width = fixture.GetProperty("width").GetInt32(), height = fixture.GetProperty("height").GetInt32();
            Assert.AreEqual((width, height), ASCIIFont.MeasureText(text, face));
            await driver.DispatchAsync(() => art.Text = text);
            FrameSnapshot frame = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
            Assert.AreEqual(new CellRect(0, 0, width, height), art.Bounds);
            string[] rows = Rows(fixture), bands = Strings(fixture.GetProperty("bands"));
            for (int y = 0; y < height; y++)
            {
                Assert.AreEqual(rows[y], frame.GetText(0, y, width), $"{faceName} row {y}");
                Assert.AreEqual(width, bands[y].Length);
                for (int x = 0; x < width; x++)
                {
                    var cell = frame[x, y];
                    Assert.AreEqual(Paper, cell.Background, $"{faceName} paper at ({x}, {y})");
                    Assert.AreEqual(bands[y][x] switch { '1' => Red, '2' => Green, _ => Color.White }, cell.Foreground,
                        $"{faceName} ink at ({x}, {y})");
                }
            }
            Assert.AreSame(art, await driver.ReadAsync(() => driver.Host.Context.HitTest(new(width - 1, height - 1))));
            Assert.AreNotSame(art, await driver.ReadAsync(() => driver.Host.Context.HitTest(new(width, 0))));
        }
    }

    [TestMethod]
    public void BufferDrawClipsSignedOriginsAndFallsBackToFirstBand()
    {
        using ResourceContext context = new();
        using OptimizedBuffer buffer = new(context, 8, 5);
        buffer.Clear(Paper);
        buffer.WithClip(0, 1, 4, 3, target => ASCIIFont.Draw(target, "A", CFonts.Pallet, -1, -1, [Red], Color.Transparent));
        CellFrame actual = buffer.Capture();
        Assert.AreEqual("    ", actual.ToPlainText().Split('\n')[0][..4]);
        Assert.AreEqual("║─║║", actual.ToPlainText().Split('\n')[1][..4]);
        Assert.AreEqual(Red, actual[1, 1].Foreground, "Pallet's second band falls back to red");
        Assert.AreEqual(Paper, actual[1, 1].Background);
        Assert.AreEqual(" ", actual[4, 1].Text, "Native scissor limits ink");
        Assert.AreEqual((0, 11), ASCIIFont.MeasureText("", CFonts.Huge));
        Assert.AreEqual((14, 2), ASCIIFont.MeasureText("H👩‍💻HI", CFonts.Tiny), "Unknown UTF-16 units take the space width with no extra advance");
        Assert.ThrowsExactly<ArgumentNullException>(() => ASCIIFont.MeasureText("A", null!));
    }

    [TestMethod]
    public void BufferDrawClipsByInkExtentWithoutChangingAdvance()
    {
        ASCIIFontFace face = new(2, 0, new Dictionary<char, string[]> { [' '] = [" ", " "], ['A'] = ["#", "###"] });
        using ResourceContext context = new();
        using OptimizedBuffer buffer = new(context, 4, 2);
        buffer.Clear(Paper);

        ASCIIFont.Draw(buffer, "A", face, x: -1);

        CellFrame frame = buffer.Capture();
        Assert.AreEqual("    ", frame.GetText(0, 0, 4));
        Assert.AreEqual("##  ", frame.GetText(0, 1, 4));
        Assert.AreEqual((2, 2), ASCIIFont.MeasureText("AA", face));
    }

    [TestMethod]
    public async Task NativePointerCopiesSourceAndPaintsWholeGraphemesInBothDirections()
    {
        await using HostedRuntimeDriver driver = new(30, 8);
        RenderContext context = driver.Host.Context;
        ASCIIFontRenderable art = new(context, CFonts.Tiny) { Text = "hi👩‍💻e\u0301Z", SelectionBackground = Paper, SelectionForeground = Green };
        context.Root.Add(art);
        await driver.StartAsync();
        await driver.InputAsync(Mouse(MouseEventKind.Down, 4, 0)); // I
        Assert.AreEqual("", await driver.ReadAsync(context.Selection.GetSelectedText));
        await driver.InputAsync(Mouse(MouseEventKind.Drag, 7, 1)); // inside the original ZWJ grapheme
        await driver.InputAsync(Mouse(MouseEventKind.Up, 7, 1));
        Assert.AreEqual("i👩‍💻", art.GetSelectedText());
        Assert.AreEqual((1, 7), art.Selection);
        Assert.AreEqual("i👩‍💻", await driver.ReadAsync(context.Selection.GetSelectedText));
        Assert.IsEmpty(await driver.ReadAsync(() => context.Selection.Ranges));
        FrameSnapshot frame = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.AreEqual(Green, frame[4, 0].Foreground);
        Assert.AreEqual(Paper, frame[10, 1].Background, "Even the fallback columns of the original grapheme are highlighted");
        Assert.AreEqual(Color.Black, frame[11, 1].Background);

        await driver.InputAsync(Mouse(MouseEventKind.Down, 14, 0)); // combining mark inside e + accent
        await driver.InputAsync(Mouse(MouseEventKind.Drag, 12, 1));
        await driver.InputAsync(Mouse(MouseEventKind.Up, 12, 1));
        Assert.AreEqual("e\u0301", art.GetSelectedText(), "Moving inside one glyph group still occupies the entire text element");
        Assert.AreEqual((7, 9), art.Selection);
        Assert.IsNull(await driver.ReadAsync(() => context.Captured));
    }

    [TestMethod]
    public async Task SelectsWordsAndLogicalLinesAndContributesToStructuralCopy()
    {
        await using HostedRuntimeDriver driver = new(64, 8);
        RenderContext context = driver.Host.Context;
        var before = new TextRenderable(context) { Content = "before" };
        var art = new ASCIIFontRenderable(context, CFonts.Tiny) { Text = "  a/b, cd \r\n tail\t" };
        var after = new TextRenderable(context) { Content = "after" };
        context.Root.Add(before);
        context.Root.Add(art);
        context.Root.Add(after);
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            var point = new CellPoint(4, art.Bounds.Y);
            Assert.IsTrue(context.Selection.Start(art, point, SelectionBehavior.Word));
            Assert.AreEqual("a/b", art.GetSelectedText());
            context.Selection.Update(point, finishDragging: true);
            Assert.IsTrue(context.Selection.Start(art, point, SelectionBehavior.Line));
            Assert.AreEqual("a/b, cd", art.GetSelectedText());
            context.Selection.Update(point, finishDragging: true);
            Assert.IsTrue(context.Selection.Start(after, new(1, after.Bounds.Y)));
            context.Selection.Update(new(0, before.Bounds.Y), finishDragging: true);
            Assert.AreEqual("before\n  a/b, cd \r\n tail\t\naf", context.Selection.GetSelectedText());
            Assert.AreEqual((0, art.Text.Length), art.Selection);
            Assert.ThrowsExactly<ArgumentException>(() => context.Selection.Set(new(art, 0), new(art, 1)));
            art.Selectable = false;
            Assert.IsFalse(art.HasSelection);
            Assert.IsFalse(context.Selection.GetSelectedText().Contains("a/b", StringComparison.Ordinal));
        });
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FinishedBitmapSelectionReprojectsStructuralEdgesWhileNewHitsArePending(bool mouse)
    {
        bool writable = true;
        await using HostedRuntimeDriver driver = new(24, 8,
            output: SessionOutput.ToWriter(bytes => writable ? bytes.Length : 0), sceneMode: SceneTestMode.Retained);
        RenderContext context = driver.Host.Context;
        var first = new ASCIIFontRenderable(context, CFonts.Tiny) { Text = "abc", SelectionBackground = Paper };
        var last = new ASCIIFontRenderable(context, CFonts.Tiny) { Text = "xyz", SelectionBackground = Paper };
        context.Root.Add(first);
        context.Root.Add(last);
        await driver.StartAsync();
        int lastY = last.Bounds.Y;
        if (mouse)
        {
            await driver.InputAsync(Mouse(MouseEventKind.Down, 0, 0));
            await driver.InputAsync(Mouse(MouseEventKind.Drag, 0, lastY));
            await driver.InputAsync(Mouse(MouseEventKind.Up, 0, lastY));
        }
        else await driver.DispatchAsync(() =>
        {
            Assert.IsTrue(driver.Host.StartSelection(first, new(0, 0)));
            driver.Host.UpdateSelection(new(0, lastY), finishDragging: true);
        });
        await driver.RunUntilIdleAsync();
        try
        {
            await driver.DispatchAsync(() =>
            {
                Assert.AreEqual("abc\nx", context.Selection.GetSelectedText());
                Assert.IsFalse(context.Selection.IsDragging);
                Assert.IsNull(context.Captured);
                writable = false;
                context.Root.InsertBefore(last, first);
            });
            await driver.AdvanceAsync();
            Assert.AreEqual(FrameStatus.Pending, driver.Attempts[^1].Status);
            await driver.DispatchAsync(() =>
            {
                Assert.AreSame(first, context.HitTest(new(0, 0)), "The old presented hit survives while output is pending.");
                Assert.IsFalse(driver.Host.StartSelection(first, new(0, 0)), "Pending geometry cannot admit a new gesture.");
                Assert.AreEqual("xyz\na", context.Selection.GetSelectedText());
                Assert.AreEqual((0, 1), first.Selection);
                Assert.AreEqual((0, 3), last.Selection);
                Assert.IsFalse(context.Selection.IsDragging);
            });
        }
        finally
        {
            await driver.DispatchAsync(() => { writable = true; context.Session.NotifyWritable(); });
        }
        await driver.RunUntilIdleAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual(Paper, frame[8, 0].Background);
        Assert.AreEqual(Color.Black, frame[8, lastY].Background);
        Assert.AreSame(last, await driver.ReadAsync(() => context.HitTest(new(0, 0))));
        Assert.AreEqual("xyz\na", await driver.ReadAsync(context.Selection.GetSelectedText));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void EditingNewBitmapExtentBeforeItsFirstProjectionCancelsOnlyThatGesture(bool replaceFace)
    {
        using RenderContext context = new(24, 12);
        var first = new SelectionHook(context) { Selectable = true, Layout = new() { Width = 8, Height = 1 } };
        var last = new ASCIIFontRenderable(context, CFonts.Tiny) { Text = "xyz" };
        context.Root.Add(first);
        context.Root.Add(last);
        Present();
        Assert.IsTrue(context.Selection.Start(first, new(0, 0)));
        CellPoint extentPoint = new(0, last.Bounds.Y);
        bool replaced = false;
        FrameSubmission? repainted = null;
        first.Hook = part =>
        {
            if (part is not { Focus.Edge: SelectionEdge.End } || replaced) return;
            Assert.IsFalse(last.HasSelection);
            if (replaceFace) last.Font = CFonts.Block;
            else last.Text = "abc";
            Assert.AreSame(last, context.HitTest(extentPoint), "The source edit did not publish a new hit.");
            replaced = true;
        };
        context.Selection.Changed += (_, change) =>
        {
            if (!replaced || repainted is not null) return;
            Assert.IsNull(change.Gesture, "No snapshot may retain a hit on the replaced source.");
            Assert.IsNull(context.Selection.GetSelection());
            Assert.IsFalse(context.Selection.Start(last, extentPoint));
            repainted = context.Render();
        };

        context.Selection.Update(extentPoint, finishDragging: true);

        Assert.IsTrue(replaced);
        Assert.IsNotNull(repainted);
        Assert.IsNotNull(repainted.Presentation.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult());
        Assert.IsNull(context.Selection.GetSelection());
        Assert.IsTrue(context.Selection.Start(last, extentPoint));
        Assert.AreSame(last, context.Selection.GetSelection()?.Gesture?.AnchorTarget);
        Assert.IsTrue(context.Selection.IsDragging, "The old update must not finish the replacement gesture.");
        context.Selection.Update(new(last.Bounds.Width - 1, last.Bounds.Y), finishDragging: true);
        Assert.AreEqual(replaceFace ? "xyz" : "abc", context.Selection.GetSelectedText());
        Assert.IsFalse(context.Selection.IsDragging);

        void Present() => context.Render().Presentation.GetAwaiter().GetResult();
    }

    [TestMethod]
    public async Task ChangesFencePendingHitsAndRetirementReleasesTheBoundSurface()
    {
        bool writable = true;
        await using HostedRuntimeDriver driver = new(24, 8,
            output: SessionOutput.ToWriter(bytes => writable ? bytes.Length : 0), sceneMode: SceneTestMode.Retained);
        RenderContext context = driver.Host.Context;
        var parent = new BoxRenderable(context) { Layout = new() { Width = 8, Height = 4, Overflow = Overflow.Hidden } };
        var art = new ASCIIFontRenderable(context, CFonts.Tiny) { Text = "hello" };
        context.Root.Add(parent);
        parent.Add(art);
        await driver.StartAsync();
        Assert.AreNotSame(art, await driver.ReadAsync(() => context.HitTest(new(8, 0))));
        var owned = art.Surface!;
        SelectionChangedEventArgs? snapshot = null;
        try
        {
            await driver.DispatchAsync(() =>
            {
                Assert.IsTrue(driver.Host.StartSelection(art, new(0, 0)));
                driver.Host.UpdateSelection(new(5, 0), finishDragging: true);
                snapshot = driver.Host.GetSelection();
                Assert.AreEqual("he", snapshot?.SelectedText);
                writable = false;
                art.Font = CFonts.Block;
                art.Text = "an";
                Assert.IsNull(driver.Host.GetSelection());
                Assert.IsFalse(driver.Host.StartSelection(art, new(0, 0)));
            });
            await driver.AdvanceAsync();
            Assert.AreEqual(FrameStatus.Pending, driver.Attempts[^1].Status);
            await driver.DispatchAsync(() =>
            {
                Assert.AreSame(art, context.HitTest(new(0, 0)));
                Assert.IsFalse(driver.Host.StartSelection(art, new(0, 0)));
            });
        }
        finally
        {
            await driver.DispatchAsync(() => { writable = true; context.Session.NotifyWritable(); });
        }
        await driver.RunUntilIdleAsync();
        Assert.AreEqual("he", snapshot?.SelectedText);
        await driver.DispatchAsync(() =>
        {
            Assert.IsTrue(driver.Host.StartSelection(art, new(1, 0)));
            art.AfterRender += (_, paint) =>
            {
                Assert.ThrowsExactly<InvalidOperationException>(() => art.Text = "interrupted");
                Assert.ThrowsExactly<InvalidOperationException>(() => paint.RequestRetirement(owned));
                paint.RequestRetirement(art);
            };
        });
        await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.IsTrue(art.IsDisposed);
        Assert.ThrowsExactly<ObjectDisposedException>(() => owned.Capture());
        Assert.AreNotSame(art, await driver.ReadAsync(() => context.HitTest(new(1, 0))));
        Assert.IsNull(await driver.ReadAsync(driver.Host.GetSelection));
    }

    [TestMethod]
    public async Task SelectBitmapNamesMatchPinAndRetainDefaultKeyMouseAndWindowing()
    {
        await using HostedRuntimeDriver driver = new(14, 8);
        RenderContext context = driver.Host.Context;
        var select = new SelectRenderable<int>(context)
        {
            Layout = new() { Width = 14, Height = 8 }, Font = CFonts.Tiny, ItemSpacing = 1,
            Options = [new("Hi", "Alpha", 5), new("Go", "Beta", 6)],
        };
        context.Root.Add(select);
        select.Focus();
        int activated = -1, downs = 0;
        select.ItemSelected += (_, change) => activated = change.Option.Value;
        select.PointerDown += (_, _) => downs++;
        await driver.StartAsync();
        using JsonDocument fixtures = Fixtures();
        FrameSnapshot frame = await driver.CaptureAsync();
        string[] rows = Rows(fixtures.RootElement.EnumerateArray().Single(row => row.TryGetProperty("select", out _)));
        CollectionAssert.AreEqual(rows, Enumerable.Range(0, 8).Select(y => frame.GetText(0, y, 14)).ToArray());
        Assert.AreEqual(select.SelectedTextColor, frame[3, 1].Foreground);
        Assert.AreEqual(select.SelectedBackgroundColor, frame[13, 2].Background);
        Assert.AreEqual(select.FocusedBackgroundColor, frame[13, 3].Background, "Spacing stays outside the selection fill");

        await driver.InputAsync(Mouse(MouseEventKind.Down, 3, 5));
        await driver.InputAsync(Mouse(MouseEventKind.Up, 3, 5));
        Assert.AreEqual(1, downs);
        Assert.AreEqual(0, select.SelectedIndex, "The existing Select mouse policy routes hits without changing the keyboard selection");
        Assert.IsNull(await driver.ReadAsync(context.Selection.GetSelection));
        await driver.DispatchAsync(() =>
        {
            select.Options = [.. select.Options, new("OPEN", "Gamma", 7), new("Last", "Delta", 8)];
            select.ShowScrollIndicator = true;
        });
        await driver.InputAsync("\x1b[1;2B");
        await driver.InputAsync("\r");
        Assert.AreEqual(8, activated);
        frame = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.AreEqual("Gamma", frame.GetText(3, 2, 5));
        Assert.AreEqual("Delta", frame.GetText(3, 6, 5));
        Assert.AreEqual(Color.Rgb(0x66, 0x66, 0x66), frame[13, 7].Foreground);

        await driver.DispatchAsync(() =>
        {
            select.Font = null;
            select.ItemSpacing = 0;
        });
        frame = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.AreEqual("▶ Last", frame.GetText(1, 6, 6));
        Assert.AreEqual(8, select.SelectedOption?.Value);
    }

    [TestMethod]
    public async Task SelectBoundsOnlyConsumeVisibleBitmapInkEvenForVeryLongLabels()
    {
        await using HostedRuntimeDriver driver = new(9, 5);
        RenderContext context = driver.Host.Context;
        var clip = new BoxRenderable(context) { Layout = new() { Width = 6, Height = 2, Overflow = Overflow.Hidden } };
        var select = new SelectRenderable<int>(context)
        {
            Layout = new() { Width = 6, Height = 5 }, Font = CFonts.Tiny, ShowSelectionIndicator = false,
            ShowDescription = false, ShowScrollIndicator = true,
            Options = [new(new string('O', 100_000), "", 1), new("HI", "", 2), new("GO", "", 3)],
        };
        context.Root.Add(clip);
        clip.Add(select);
        await driver.StartAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual(" █▀█ █", frame.GetText(0, 0, 6));
        Assert.AreEqual(" █▄█ █", frame.GetText(0, 1, 6));
        Assert.AreEqual(Color.Rgb(0x66, 0x66, 0x66), frame[5, 1].Foreground, "The thumb keeps its cell on a bitmap row");
        Assert.AreNotSame(select, await driver.ReadAsync(() => context.HitTest(new(2, 2))));
        Assert.AreEqual(100_000, select.SelectedOption!.Name.Length);
    }

    private static MouseEventArgs Mouse(MouseEventKind kind, int x, int y) => new(kind, x, y, MouseButton.Left);
    private static JsonDocument Fixtures() => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Snapshots", "ascii-font-0.8.4.json")));
    private static string[] Rows(JsonElement fixture) => Strings(fixture.GetProperty("rows"));
    private static string[] Strings(JsonElement array) => array.EnumerateArray().Select(row => row.GetString()!).ToArray();

    private sealed class SelectionHook(RenderContext context) : Renderable(context)
    {
        internal Action<LocalSelection?>? Hook { get; set; }
        public override void OnSelectionChanged(LocalSelection? selection) => Hook?.Invoke(selection);
    }
}
