using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Keymap.Hosting;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;
using Bbt.OpenTui.Text;
using static Bbt.OpenTui.Interop.NativeConstants;
using static Bbt.OpenTui.Text.StyledText;

namespace Bbt.OpenTui.Tests.Integration;

/// <summary>EditBufferRenderable on the production tree: Yoga owns the viewport, native owns wrapping and
/// caret scrolling, and content or cursor changes arrive from drained native events.</summary>
[TestClass]
public sealed class EditBufferRenderableTests
{
    private static CellFrame Paint(RenderContext context) =>
        context.Render(Color.Black).Presentation.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult()!;

    private static unsafe ot_scene_cursor_state Cursor(RenderContext scene) => scene.Session.WithHandle((owner, session) =>
    {
        var cursor = ot_scene_cursor_state.Init();
        owner.Check(Native.ot_scene_get_cursor_state(owner.Pointer, &session, &cursor), "ot_scene_get_cursor_state", session);
        return cursor;
    });

    private static string Row(CellFrame frame, int y) => frame.GetText(0, y, frame.Width).TrimEnd();

    [TestMethod]
    public void LayoutResizeAndFocusShareOneNativeEditor()
    {
        using RenderContext context = new(20, 8);
        BoxRenderable panel = new(context, "panel")
        {
            Layout = new() { Width = 6, Height = 5, Padding = new(1) }
        };
        EditBufferRenderable editor = new(context, "editor")
        {
            Text = "界界界界",
            WrapMode = WrapMode.Character,
            ScrollMargin = 0,
            Layout = new() { Width = LayoutValue.Percent(100), Height = 2 }
        };
        List<EditorChangeKind> changes = [];
        editor.Changed += (_, change) => changes.Add(change.Kind);
        context.Root.Add(panel);
        panel.Add(editor);

        CellFrame frame = Paint(context);
        Assert.AreEqual(new CellRect(1, 1, 4, 2), editor.Bounds);
        // Padding indents the drawing without shrinking the viewport, matching text renderables.
        Assert.AreEqual(new EditorViewport(0, 0, 4, 2), editor.View.Viewport);
        Assert.AreEqual(" 界界", Row(frame, 1));
        Assert.AreEqual(" 界界", Row(frame, 2));
        Assert.AreEqual(0, changes.Count, "Assigning the initial text notifies before a listener exists");

        editor.Focus();
        editor.Buffer.Cursor = (0, editor.Buffer.EndOfLine.Column);
        frame = Paint(context);

        Assert.AreEqual(1u, editor.VisualCursor.VisualRow, "The caret is on the wrapped remainder");
        Assert.AreEqual(" 界界", Row(frame, 2));
        Assert.IsTrue(changes.Count > 0);

        editor.Layout = editor.Layout with { Width = 4, Height = 1 };
        frame = Paint(context);
        Assert.AreEqual(1, editor.View.Viewport?.Y, "A shorter box scrolls to keep the caret visible");
        Assert.AreEqual(0u, editor.VisualCursor.VisualRow, "The caret stays on the first visible row");
        StringAssert.Contains(frame.GetText(0, 1, 8), "界");

        Assert.ThrowsExactly<InvalidOperationException>(() => editor.Add(new Renderable(context)));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => editor.ScrollMargin = float.NaN);
    }

    [TestMethod]
    public void TerminalCursorFollowsFocusAndClipping()
    {
        using RenderContext context = new(26, 8);
        BoxRenderable panel = new(context, "panel")
        {
            Layout = new() { Width = 8, Height = 4, Overflow = Overflow.Hidden }
        };
        EditBufferRenderable editor = new(context, "editor")
        {
            Text = "hello",
            Layout = new() { Width = 6, Height = 1 }
        };
        context.Root.Add(panel);
        panel.Add(editor);
        Paint(context);

        Assert.AreEqual(0u, Cursor(context).visible);

        editor.Focus();
        editor.CursorColor = Color.Rgb(17, 27, 37);
        editor.CursorStyle = new(EditorCursorShape.Underline, Blinking: false);
        Paint(context);
        var cursor = Cursor(context);
        Assert.AreEqual((1u, 1u, 1u, 2u, 0u), (cursor.visible, cursor.x, cursor.y, cursor.style, cursor.blinking));
        Assert.IsTrue(Math.Abs(17 / 255f - cursor.r) < 0.001f);
        editor.ShowCursor = false;
        Paint(context);
        Assert.AreEqual(0u, Cursor(context).visible);
        editor.ShowCursor = true;

        editor.Layout = new() { Position = PositionType.Absolute, Inset = new() { Left = 20 }, Width = 6, Height = 1 };
        Paint(context);
        Assert.IsFalse(panel.Bounds.Contains(new(editor.Bounds.X, editor.Bounds.Y)));
        var clipped = Cursor(context);
        Assert.AreEqual((1u, 21u), (clipped.visible, clipped.x),
            "Pinned overflow clips the body but leaves the editor in the paint membership used for cursor placement");
        Assert.AreEqual("", Row(context.Session.CaptureFrame(), 0));

        editor.Visible = false;
        Paint(context);
        Assert.AreEqual(0u, Cursor(context).visible);
        editor.Visible = true;
        Paint(context);
        Assert.AreEqual(new EditorViewport(0, 0, 6, 1), editor.View.Viewport, "Hiding keeps the viewport for the next show");
    }

    [TestMethod]
    public void ContentChangesDrainNativeEventsAndDisposalReleasesOnce()
    {
        using RenderContext context = new(20, 8);
        EditBufferRenderable editor = new(context, "editor")
        {
            Text = "hello",
            Layout = new() { Width = 10, Height = 2 }
        };
        List<EditorChangeKind> changes = [];
        editor.Changed += (_, change) => changes.Add(change.Kind);
        context.Root.Add(editor);
        editor.Buffer.Cursor = (0, editor.Buffer.EndOfLine.Column);
        editor.InsertText("!");
        Paint(context);

        Assert.IsTrue(changes.Contains(EditorChangeKind.Content));
        Assert.AreEqual("hello!", editor.Text);

        editor.Visible = false;
        Paint(context);
        int notified = changes.Count;
        editor.Buffer.Cursor = (0, editor.Buffer.EndOfLine.Column);
        editor.InsertText("?");
        editor.Visible = true;
        Paint(context);
        CollectionAssert.AreEqual(new[] { EditorChangeKind.Cursor, EditorChangeKind.Content }, changes.Skip(notified).ToArray(),
            "A direct checked cursor command and a widget edit each notify before re-show; neither is replayed by paint");
        Assert.AreEqual("hello!?", editor.Text);

        editor.Select(0, editor.Buffer.EndOfLine.Offset, Color.White, Color.Black);
        Assert.IsNotNull(editor.View.Selection);
        editor.Backspace();
        Assert.AreEqual("", editor.Text);
        Assert.IsNull(editor.View.Selection);

        EditorView view = editor.View;
        editor.Dispose();
        editor.Dispose();

        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = editor.Text);
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = view.VisualCursor);
        Assert.ThrowsExactly<ObjectDisposedException>(() => editor.InsertText("x"));
    }

    [TestMethod]
    public async Task HostedEditorWrapsScrollsAndPaintsTheCaret()
    {
        await using HostedRuntimeDriver driver = new(width: 12, height: 5);
        EditBufferRenderable editor = new(driver.Host.Context, "editor")
        {
            Text = "one two three four",
            WrapMode = WrapMode.Word,
            ScrollMargin = 0,
            Layout = new() { Width = 8, Height = 2 }
        };
        driver.Host.Root.Add(editor);
        await driver.StartAsync();

        await driver.DispatchAsync(() =>
        {
            editor.Focus();
            editor.Buffer.Cursor = (0, 0);
            editor.MoveToLineEnd();
            editor.MoveDown();
            editor.MoveDown();
        });
        FrameSnapshot frame = await SettleAsync(driver);

        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(new EditorViewport(0, 1, 8, 2), editor.View.Viewport);
            Assert.AreEqual(1u, editor.VisualCursor.VisualRow);
            Assert.AreEqual("four", editor.Text.Split(' ')[3]);
        });
        Assert.AreEqual("three", frame.GetText(0, 0, 5));
        Assert.AreEqual("four", frame.GetText(0, 1, 4));
        var cursor = Cursor(driver.Host.Context);
        Assert.AreEqual((1u, 2u), (cursor.visible, cursor.y));
    }

    [TestMethod]
    public async Task PlaceholderSelectionCannotSurviveTheFirstAcceptedEdit()
    {
        await using HostedRuntimeDriver driver = new(12, 3);
        TextareaRenderable editor = new(driver.Host.Context, new TextareaRenderable.TextareaOptions { Placeholder = "Placeholder" })
        {
            Layout = new() { Width = 12, Height = 1 },
        };
        driver.Host.Root.Add(editor);
        await driver.StartAsync();
        await driver.DispatchAsync(editor.Focus);
        foreach (string initial in new[] { "", "\u200b" })
        {
            editor.Text = initial;
            await SettleAsync(driver);
            editor.Select(0, 1, Color.White, Color.Black);
            Assert.AreEqual("P", editor.View.GetSelectedText(), "Native displays the placeholder at zero document extent, even with bytes");
            await driver.InputAsync("A");
            Assert.IsNull(editor.View.Selection);
            await driver.InputAsync("B");
            Assert.AreEqual("A" + initial + "B", editor.Text, "Native insertion still preserves any existing zero-width bytes");
            Assert.AreEqual("AB", (await SettleAsync(driver)).GetText(0, 0, 2));
        }

        editor.Text = "ab";
        editor.Select(0, 1, Color.White, Color.Black);
        await driver.InputAsync("X");
        Assert.AreEqual("Xb", editor.Text, "A real document selection still replaces its bytes");
        editor.Undo();
        Assert.AreEqual("b", editor.Text);
    }

    [TestMethod]
    public async Task NativeScrollCullingHidesTheFocusedEditorWithoutMovingFocus()
    {
        await using HostedRuntimeDriver driver = new(20, 10);
        var scene = driver.Host.Context;
        BoxRenderable scroll = new(scene) { Layout = new() { Width = 12, Height = 5 } };
        scene.Mutate(() => ConfigureScroll(scroll));
        scene.Root.Add(scroll);
        for (int i = 0; i < 6; i++) scroll.Add(new Renderable(scene) { Layout = new() { Height = 1 } });
        InputRenderable editor = new(scene) { Value = "edit", Layout = new() { Width = 8 } };
        scroll.Add(editor);
        for (int i = 0; i < 9; i++) scroll.Add(new Renderable(scene) { Layout = new() { Height = 1 } });
        CellPoint? local = null;
        editor.PointerDown += (_, pointer) => { local = pointer.LocalPosition; editor.Focus(); };
        await driver.StartAsync();
        await driver.DispatchAsync(() => Scroll(scroll, 2));
        await SettleAsync(driver);
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 2, 4, MouseButton.Left));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Up, 2, 4, MouseButton.Left));
        Assert.AreEqual(new CellPoint(2, 0), local);
        Assert.AreEqual("edit", (await SettleAsync(driver)).GetText(0, 4, 4));
        var cursor = Cursor(scene);
        Assert.AreEqual((1u, 3u, 5u), (cursor.visible, cursor.x, cursor.y));

        await driver.DispatchAsync(() => Scroll(scroll, 0));
        Assert.AreEqual("        ", (await SettleAsync(driver)).GetText(0, 6, 8));
        Assert.AreEqual(0u, Cursor(scene).visible, "The native scroll filter removed the editor from paint membership");
        Assert.AreSame(editor, driver.Host.Focused);
        local = null;
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 2, 6, MouseButton.Left));
        Assert.IsNull(local);
        await driver.InputAsync("x");
        Assert.AreEqual("edxit", editor.Value);

        static unsafe void ConfigureScroll(Renderable box)
        {
            var owner = box.Context.ResourceContext.Native.State;
            box.Context.Session.SceneProperties.Flush();
            var node = box.NodeHandle(owner);
            var options = ot_scene_scroll_options.Init();
            options.axes = OT_SCENE_SCROLL_Y;
            options.culling = 1;
            options.bars[0].policy = options.bars[1].policy = OT_SCENE_SCROLL_BAR_NEVER;
            options.bars[0].thickness = options.bars[1].thickness = 1;
            owner.Check(Native.ot_scene_set_scroll(owner.Pointer, &node, &options), "ot_scene_set_scroll", node);
        }

        static unsafe void Scroll(Renderable box, int offset)
        {
            var owner = box.Context.ResourceContext.Native.State;
            var node = box.NodeHandle(owner);
            owner.Check(Native.ot_scene_scroll_to(owner.Pointer, &node, 0, offset, 0, null), "ot_scene_scroll_to", node);
            box.RequestRender();
        }
    }

    [TestMethod]
    public async Task TenThousandLinesTypeThroughNativeEditorWithoutManagedPreparation()
    {
        await using HostedRuntimeDriver driver = new(24, 8);
        var scene = driver.Host.Context;
        const string line = "lorem ipsum dolor sit amet";
        TextareaRenderable editor = new(scene) { Text = string.Join('\n', Enumerable.Repeat(line, 10_000)),
            Layout = new() { Width = 14, Height = 3 }, ScrollMargin = 0f };
        scene.Root.Add(editor);
        await driver.StartAsync();
        await driver.DispatchAsync(() => { editor.Focus(); editor.GotoLine(5000); });
        await SettleAsync(driver);
        var before = scene.Session.GetSceneStats();
        Assert.AreEqual(10_000u, editor.LineCount);

        for (int i = 1; i <= 3; i++)
        {
            await driver.InputAsync("x");
            FrameSnapshot frame = await SettleAsync(driver);
            var work = scene.Session.GetSceneStats();
            Assert.IsTrue(work.work_frame_id > before.work_frame_id);
            Assert.AreEqual(0u, work.host_requests, "No managed editor lifecycle, paint or measure request");
            Assert.IsTrue(work.view_preparations > 0);
            Assert.AreEqual(0u, work.full_path_reasons);
            Assert.AreEqual(3u, work.damage_rows, "Only the three editor rows are damaged");
            string inserted = new('x', i);
            var caret = editor.VisualCursor; // Observe only after the delivered frame, never in the key handler.
            Assert.AreEqual(inserted, frame.GetText(0, (int)caret.VisualRow, i));
            Assert.AreEqual(inserted + line, editor.GetTextRangeByCoords(5000, 0, 5001, 0).TrimEnd('\n'));
            Assert.AreEqual(line, editor.GetTextRangeByCoords(5001, 0, 5002, 0).TrimEnd('\n'));
            Assert.AreEqual((uint)i, editor.LogicalCursor.Column);
            before = work;
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OptionsEditingHelpersStyledPlaceholderWheelAndKeyPolicyUseNativeCells(bool keymapDriven)
    {
        await using HostedRuntimeDriver driver = new(14, 5);
        var scene = driver.Host.Context;
        Color marker = Color.Rgb(40, 50, 60), highlight = Color.Rgb(90, 80, 70);
        using SyntaxStyle syntax = new(scene.ResourceContext);
        TextHighlightStyle token = syntax.Register("token", new(Foreground: highlight, Attributes: TextAttributes.Bold));
        TextareaRenderable editor = new(scene, new TextareaRenderable.TextareaOptions
        {
            StyledPlaceholder = Compose($"{Bold(Fg(marker, "Tip"))}"),
        }) { Layout = new() { Width = 12, Height = 2 }, SyntaxStyle = syntax };
        scene.Root.Add(editor);
        await driver.StartAsync();
        if (keymapDriven) await driver.DispatchAsync(() => new OpenTuiKeymap(driver.Host).RegisterTextarea(editor));
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual("Tip", frame.GetText(0, 0, 3));
        Assert.AreEqual(marker, frame[0, 0].Foreground);
        Assert.IsTrue((frame[0, 0].Attributes & TextAttributes.Bold) != 0);
        Assert.ThrowsExactly<ArgumentException>(() => editor.StyledPlaceholder = Compose($"{Link("https://example.org", "invalid")}"));
        Assert.AreEqual("Tip", editor.Placeholder);

        editor.Text = "\tone \ntwo\nthree\nfour\nfive";
        editor.TabIndicator = new('>');
        editor.TabIndicatorColor = marker;
        editor.SelectionOccupancy = SelectionOccupancy.Boundary;
        editor.AddLineHighlight(0, 2, 5, token, reference: 7);
        Assert.AreEqual(1, editor.GetLineHighlights(0).Count);
        Assert.AreEqual(5u, editor.LineCount);
        frame = await SettleAsync(driver);
        Assert.AreEqual("> one", frame.GetText(0, 0, 5));
        Assert.AreEqual(marker, frame[0, 0].Foreground);
        Assert.AreEqual(highlight, frame[2, 0].Foreground);
        editor.RemoveHighlights(7);
        Assert.AreEqual(0, editor.GetLineHighlights(0).Count);
        Assert.AreEqual(SelectionOccupancy.Boundary, editor.View.SelectionOccupancy);

        editor.ScrollSpeed = 32;
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Scroll, 1, 1, MouseButton.None, scroll: ScrollDirection.Down));
        Assert.AreEqual("three", (await SettleAsync(driver)).GetText(0, 0, 5));
        Assert.AreEqual(2, editor.ScrollY);

        int traits = 0;
        editor.TraitsChanged += (_, _) => traits++;
        editor.Traits = new(EditorCapture.Submit, Suspend: true, Status: "busy");
        editor.Traits = editor.Traits;
        editor.Text = "one two";
        editor.Focus();
        editor.GotoBufferEnd();
        await driver.InputAsync("!");
        Assert.AreEqual("one two", editor.Text);
        editor.Traits = default;
        Assert.AreEqual(2, traits);
        await driver.InputAsync(new KeyEventArgs("backspace", KeyModifiers.Meta));
        await driver.InputAsync("\nnext");
        Assert.AreEqual("one \nnext", editor.Text);
        editor.GotoLine(1);
        Assert.AreEqual(1u, editor.LogicalCursor.Row);
        editor.ReplaceText("replacement");
        editor.Undo();
        Assert.AreEqual("one \nnext", editor.Text);
        editor.TabIndicator = null;
        editor.TabIndicatorColor = null;
        editor.StyledPlaceholder = null;
    }

    [TestMethod]
    public void RejectedConstructorReleasesNativeSlotsWithoutCallingSubclassCleanup()
    {
        using ResourceContext owner = new(new ResourceContextOptions { ObjectCapacity = 32 });
        using RenderContext scene = new(owner, 12, 3);
        BoxRenderable panel = new(scene) { Layout = new() { Height = 1 } };
        scene.Root.Add(panel);
        int cleanups = 0;
        for (int i = 0; i < 40; i++)
        {
            panel.BackgroundColor = new Color(0x8000, 0, 0, 255);
            var rejected = Assert.ThrowsExactly<ScenePropertyException>(() => new CleanupTextarea(scene, () => cleanups++));
            Assert.AreEqual(OT_INVALID_ARGUMENT, rejected.Error.Status);
            Assert.IsTrue(rejected.Discarded);
            panel.BackgroundColor = Color.Transparent;
        }
        Assert.AreEqual(0, cleanups);
        var editor = new CleanupTextarea(scene, () => cleanups++) { Text = "alive" };
        scene.Root.Add(editor);
        Assert.AreEqual("alive", Row(Paint(scene), 1));
        EditBuffer document = editor.Buffer;
        EditorView view = editor.View;
        editor.Dispose();
        Assert.AreEqual(1, cleanups);
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = document.LineCount);
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = view.Selection);
    }

    private sealed class CleanupTextarea(RenderContext scene, Action cleanup) : TextareaRenderable(scene)
    {
        protected override void DisposeResources()
        {
            cleanup();
            base.DisposeResources();
        }
    }

    private static async Task<FrameSnapshot> SettleAsync(HostedRuntimeDriver driver)
    {
        await driver.RunUntilIdleAsync();
        return await driver.CaptureAsync();
    }
}
