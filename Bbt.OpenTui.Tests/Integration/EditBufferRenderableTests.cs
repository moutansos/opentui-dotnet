using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Tests.Integration;

/// <summary>EditBufferRenderable on the production tree: Yoga owns the viewport, native owns wrapping and
/// caret scrolling, and content or cursor changes arrive from drained native events.</summary>
[TestClass]
public sealed class EditBufferRenderableTests
{
    private static CellFrame Paint(RenderContext context, int width = 20, int height = 8)
    {
        using OptimizedBuffer buffer = new(width, height);
        buffer.Clear(Color.Black);
        context.Paint(buffer);
        return buffer.Capture();
    }

    private static string Row(CellFrame frame, int y) => frame.GetText(0, y, frame.Width).TrimEnd();

    [TestMethod]
    public void LayoutResizeAndFocusShareOneNativeEditor()
    {
        using RenderContext context = new();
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
        using RenderContext context = new();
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

        using Renderer renderer = new(20, 6);
        editor.PlaceCursor(renderer); // Not focused yet: nothing to hide.

        editor.Focus();
        editor.PlaceCursor(renderer);
        editor.ShowCursor = false;
        editor.PlaceCursor(renderer);
        editor.ShowCursor = true;

        editor.Layout = new() { Position = PositionType.Absolute, Inset = new() { Left = 20 }, Width = 6, Height = 1 };
        Paint(context);
        Assert.IsFalse(panel.Bounds.Contains(new(editor.Bounds.X, editor.Bounds.Y)));
        editor.PlaceCursor(renderer); // The caret is outside the clipping ancestor, so the cursor is hidden.

        editor.Visible = false;
        Paint(context);
        editor.PlaceCursor(renderer);
        editor.Visible = true;
        Paint(context);
        Assert.AreEqual(new EditorViewport(0, 0, 6, 1), editor.View.Viewport, "Hiding keeps the viewport for the next show");
    }

    [TestMethod]
    public void ContentChangesDrainNativeEventsAndDisposalReleasesOnce()
    {
        using RenderContext context = new();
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
        Assert.AreEqual(notified + 1, changes.Count, "A hidden edit notifies once, not again when shown");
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
    }

    private static async Task<FrameSnapshot> SettleAsync(HostedRuntimeDriver driver)
    {
        await driver.RunUntilIdleAsync();
        return await driver.CaptureAsync();
    }
}
