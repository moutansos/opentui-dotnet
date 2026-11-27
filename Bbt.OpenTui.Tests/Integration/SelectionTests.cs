using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class SelectionTests
{
    private static CellFrame Paint(RenderContext context, int width = 20, int height = 10)
    {
        context.Session.ResizeRenderer(width, height);
        return context.Render().Presentation.GetAwaiter().GetResult()!;
    }

    private static TextRenderable Text(RenderContext context, string value, int width = 8)
    {
        TextRenderable text = new(context) { Content = value, Layout = new() { Width = width, FlexShrink = 0 } };
        context.Root.Add(text);
        return text;
    }

    private static MouseEventArgs Mouse(MouseEventKind kind, int x, int y, MouseButton button = MouseButton.Left)
        => new(kind, x, y, button);

    [TestMethod]
    public void DirectedRangesUseTreeOrderAndNativeUnicodeExtraction()
    {
        using RenderContext context = new();
        TextRenderable first = Text(context, "a界e\u0301👩‍💻z", 4);
        TextRenderable middle = Text(context, "middle\nline", 6);
        TextRenderable last = Text(context, "last", 4);
        Paint(context);
        List<SelectionChangedEventArgs> events = [];
        context.Selection.Changed += (_, change) => events.Add(change);
        context.Selection.Set(new(last, 2), new(first, 1));
        Assert.AreEqual("界e\u0301👩‍💻z\nmiddle\nline\nla", context.Selection.GetSelectedText());
        Assert.AreSame(last, context.Selection.Anchor?.Target);
        Assert.AreSame(first, context.Selection.Extent?.Target);
        CollectionAssert.AreEqual(new Renderable[] { first, middle, last }, context.Selection.Ranges.Select(range => range.Target).ToArray());
        Assert.HasCount(1, events);
        Paint(context, 8);
        Assert.AreEqual("界e\u0301👩‍💻z\nmiddle\nline\nla", context.Selection.GetSelectedText());
        Assert.HasCount(1, events, "Repainting an unchanged projection must not announce another change");
        context.Selection.Clear();
        Assert.AreEqual("", context.Selection.GetSelectedText());
        Assert.HasCount(3, events[0].Ranges, "Event ranges are immutable snapshots");
    }

    [TestMethod]
    public void ReflowMutationAndRemovedEndpointsReconcileRanges()
    {
        using RenderContext context = new();
        TextRenderable first = Text(context, "alpha beta gamma", 6);
        TextRenderable middle = Text(context, "middle");
        TextRenderable last = Text(context, "last");
        Paint(context);
        context.Selection.Set(new(first, 6), new(last, 4));
        first.Layout = first.Layout with { Width = 12 };
        context.Root.Remove(middle);
        Paint(context);
        Assert.AreEqual("beta gamma\nlast", context.Selection.GetSelectedText());
        last.Content = "x";
        Paint(context);
        Assert.AreEqual(1u, context.Selection.Extent?.Offset);
        Assert.AreEqual("beta gamma\nx", context.Selection.GetSelectedText());
        context.Root.Remove(first);
        Assert.IsNull(context.Selection.Anchor);
        Assert.AreEqual("", context.Selection.GetSelectedText());
    }

    [TestMethod]
    public void InsertionAndReorderingUseTheExistingTreeNotCachedMembership()
    {
        using RenderContext context = new();
        TextRenderable first = Text(context, "first");
        TextRenderable last = Text(context, "last");
        Paint(context);
        context.Selection.Set(new(first, 0), new(last, 4));
        TextRenderable inserted = Text(context, "inserted");
        context.Root.InsertBefore(inserted, last);
        Paint(context);
        Assert.AreEqual("first\ninserted\nlast", context.Selection.GetSelectedText());
        context.Root.InsertBefore(last, first);
        Paint(context);
        Assert.AreEqual("", context.Selection.GetSelectedText(), "The endpoints are now the end of last and start of first");
    }

    [TestMethod]
    public void EndpointOwnershipVisibilityAndEditorBoundariesAreExplicit()
    {
        using RenderContext context = new(), other = new();
        TextRenderable text = Text(context, "text"), foreign = Text(other, "foreign");
        TextareaRenderable editor = new(context) { Text = "editor" };
        context.Root.Add(editor);
        Paint(context); Paint(other);
        Assert.ThrowsExactly<ArgumentException>(() => context.Selection.Set(new(text, 0), new(foreign, 1)));
        Assert.ThrowsExactly<ArgumentException>(() => context.Selection.Set(new(text, 0), new(editor, 1)));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => context.Selection.Set(new(text, 0), new(text, 100)));
        context.Selection.Set(new(text, 0), new(text, 2));
        text.Visible = false;
        Assert.IsNull(context.Selection.Anchor);
        text.Visible = true;
        context.Selection.Set(new(text, 0), new(text, 2));
        text.Selectable = false;
        Assert.IsNull(context.Selection.Anchor);
    }

    [TestMethod]
    public void EditorKeyboardSelectionRetainsOneAnchorAndAdoptsDirectViewChanges()
    {
        using RenderContext context = new();
        TextareaRenderable editor = new(context) { Text = "a界e\u0301👩‍💻z", Layout = new() { Width = 12, Height = 2 } };
        context.Root.Add(editor);
        Paint(context);
        editor.MoveRight(true); editor.MoveRight(true); editor.MoveRight(true);
        Assert.AreEqual(0u, context.Selection.Anchor?.Offset);
        Assert.AreEqual("a界e\u0301", context.Selection.GetSelectedText());
        editor.MoveLeft(true); editor.MoveLeft(true); editor.MoveLeft(true); editor.MoveRight(true);
        Assert.AreEqual("a", context.Selection.GetSelectedText(), "Shrinking to zero must retain the keyboard anchor");
        editor.View.Select(1, 3, Color.Rgb(200, 20, 20), Color.Black);
        Assert.AreEqual("界", context.Selection.GetSelectedText());
        CellFrame frame = Paint(context);
        Assert.AreEqual(Color.Rgb(200, 20, 20), frame[1, 0].Background, "Adoption must preserve explicit editor selection colors");
        editor.InsertText("X");
        Paint(context);
        Assert.IsNull(editor.View.Selection);
        Assert.AreEqual("", context.Selection.GetSelectedText());
    }

    [TestMethod]
    public async Task PointerDragCrossesWrappedNodesAndReversesWithoutUtf16Offsets()
    {
        await using HostedRuntimeDriver driver = new(12, 8);
        TextRenderable first = Text(driver.Host.Context, "a界e\u0301👩‍💻z", 4);
        TextRenderable last = Text(driver.Host.Context, "tail", 4);
        await driver.StartAsync();
        CellRect end = await driver.ReadAsync(() => last.Bounds);
        await driver.InputAsync(Mouse(MouseEventKind.Down, 1, 0));
        await driver.InputAsync(Mouse(MouseEventKind.Drag, 2, end.Y));
        Assert.AreEqual("界e\u0301👩‍💻z\ntai", await driver.ReadAsync(() => driver.Host.Context.Selection.GetSelectedText()));
        await driver.InputAsync(Mouse(MouseEventKind.Up, 2, end.Y));
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(Mouse(MouseEventKind.Down, 2, end.Y));
        await driver.InputAsync(Mouse(MouseEventKind.Drag, 1, 0));
        Assert.AreEqual("界e\u0301👩‍💻z\ntai", await driver.ReadAsync(() => driver.Host.Context.Selection.GetSelectedText()));
        await driver.InputAsync(Mouse(MouseEventKind.Up, 1, 0));
        Assert.IsFalse(await driver.ReadAsync(() => driver.Host.Context.Selection.IsDragging));
        Assert.IsNull(await driver.ReadAsync(() => driver.Host.Context.Captured));
        await driver.RunUntilIdleAsync();
    }

    [TestMethod]
    public async Task PreventDefaultAndClippingBlockSelectionStarts()
    {
        await using HostedRuntimeDriver driver = new(12, 6);
        BoxRenderable clip = new(driver.Host.Context) { Layout = new() { Width = 4, Height = 1, Overflow = Overflow.Hidden } };
        TextRenderable text = new(driver.Host.Context) { Content = "first\nsecond", Layout = new() { Width = 8, Height = 2 } };
        driver.Host.Root.Add(clip); clip.Add(text);
        text.PointerDown += (_, pointer) => pointer.PreventDefault();
        await driver.StartAsync();
        await driver.InputAsync(Mouse(MouseEventKind.Down, 1, 0));
        Assert.IsNull(await driver.ReadAsync(driver.Host.GetSelection));
        await driver.InputAsync(Mouse(MouseEventKind.Down, 1, 1));
        Assert.IsNull(await driver.ReadAsync(driver.Host.GetSelection), "Clipped text cannot own a pointer press");
    }

    [TestMethod]
    public async Task EditorPointerUsesItsNativeScrolledViewportAndKeyboardContinuesTheRange()
    {
        await using HostedRuntimeDriver driver = new(10, 5);
        TextareaRenderable editor = new(driver.Host.Context)
        {
            Text = "zero\none\ntwo\nthree", ScrollMargin = 0,
            Layout = new() { Width = 8, Height = 2 }
        };
        driver.Host.Root.Add(editor);
        await driver.StartAsync();
        await driver.DispatchAsync(() => { editor.Focus(); editor.GotoBufferEnd(); });
        await driver.RunUntilIdleAsync();
        int y = await driver.ReadAsync(() => editor.View.Viewport!.Value.Y);
        Assert.IsGreaterThan(0, y);
        await driver.InputAsync(Mouse(MouseEventKind.Down, 0, 0));
        await driver.InputAsync(Mouse(MouseEventKind.Drag, 2, 1));
        await driver.InputAsync(Mouse(MouseEventKind.Up, 2, 1));
        Assert.AreEqual("two\nth", await driver.ReadAsync(() => driver.Host.Context.Selection.GetSelectedText()));
        await driver.DispatchAsync(() => editor.MoveRight(true));
        Assert.AreEqual("two\nthr", await driver.ReadAsync(() => driver.Host.Context.Selection.GetSelectedText()));
    }

    [TestMethod]
    public async Task BoundedAutoscrollExtendsThroughTheViewportAndStopsAtTheEnd()
    {
        await using HostedRuntimeDriver driver = new(12, 5);
        ScrollBoxRenderable box = new(driver.Host.Context) { Layout = new() { Width = 10, Height = 3 } };
        driver.Host.Root.Add(box);
        for (int i = 0; i < 12; i++) box.Add(new TextRenderable(driver.Host.Context)
        { Content = $"row{i:00}", Layout = new() { Height = 1, FlexShrink = 0 } });
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(Mouse(MouseEventKind.Down, 0, 0));
        await driver.InputAsync(Mouse(MouseEventKind.Drag, 4, 4));
        Assert.IsFalse((await driver.StateAsync()).IsIdle);
        await driver.AdvanceAsync(TimeSpan.FromSeconds(30));
        Assert.IsLessThanOrEqualTo(2, await driver.ReadAsync(() => box.ScrollTop), "Long pauses cannot cause unbounded jumps");
        await driver.RunUntilIdleAsync(30);
        Assert.AreEqual(9, await driver.ReadAsync(() => box.ScrollTop));
        StringAssert.Contains(await driver.ReadAsync(() => driver.Host.Context.Selection.GetSelectedText()), "row10\nrow1");
        await driver.InputAsync(Mouse(MouseEventKind.Up, 4, 4));
        await driver.RunUntilIdleAsync();
        Assert.IsFalse(await driver.ReadAsync(() => driver.Host.Context.Selection.IsDragging));
    }

    [TestMethod]
    public async Task RemovingEndpointOrStoppingHostReleasesAutoscroll()
    {
        await using HostedRuntimeDriver driver = new(12, 5);
        ScrollBoxRenderable box = new(driver.Host.Context) { Layout = new() { Width = 10, Height = 3 } };
        TextRenderable text = new(driver.Host.Context) { Content = string.Join('\n', Enumerable.Range(0, 30)), Layout = new() { FlexShrink = 0 } };
        driver.Host.Root.Add(box); box.Add(text);
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(Mouse(MouseEventKind.Down, 0, 0));
        await driver.InputAsync(Mouse(MouseEventKind.Drag, 2, 4));
        await driver.DispatchAsync(() => box.Remove(text));
        await driver.RunUntilIdleAsync();
        Assert.IsNull(await driver.ReadAsync(driver.Host.GetSelection));
        Assert.IsNull(await driver.ReadAsync(() => driver.Host.Context.Captured));
        await driver.DispatchAsync(() => box.Add(text));
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(Mouse(MouseEventKind.Down, 0, 0));
        await driver.InputAsync(Mouse(MouseEventKind.Drag, 2, 4));
        await driver.StopAsync();
        Assert.IsFalse(driver.Host.Context.Selection.IsDragging);
        Assert.IsNull(driver.Host.Context.Captured);
    }

    [TestMethod]
    public async Task StandaloneEditorAutoscrollIsBoundedAndReleaseReturnsTheHostToIdle()
    {
        await using HostedRuntimeDriver driver = new(12, 5);
        TextareaRenderable editor = new(driver.Host.Context)
        {
            Text = string.Join('\n', Enumerable.Range(0, 30).Select(i => $"row{i:00}")), ScrollMargin = 0,
            Layout = new() { Width = 10, Height = 3 }
        };
        driver.Host.Root.Add(editor);
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(Mouse(MouseEventKind.Down, 0, 0));
        await driver.InputAsync(Mouse(MouseEventKind.Drag, 4, 4));
        await driver.AdvanceAsync();
        await driver.AdvanceAsync();
        Assert.IsGreaterThan(0, await driver.ReadAsync(() => editor.View.Viewport!.Value.Y));
        StringAssert.Contains(await driver.ReadAsync(() => driver.Host.Context.Selection.GetSelectedText()), "row03");
        await driver.InputAsync(Mouse(MouseEventKind.Up, 4, 4));
        await driver.RunUntilIdleAsync();
        int stopped = await driver.ReadAsync(() => editor.View.Viewport!.Value.Y);
        await driver.AdvanceAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(stopped, await driver.ReadAsync(() => editor.View.Viewport!.Value.Y));
    }

    [TestMethod]
    public async Task SelectionEnteringAScrollboxCanAutoscrollAndHidingItCancelsTheGesture()
    {
        await using HostedRuntimeDriver driver = new(12, 6);
        TextRenderable first = Text(driver.Host.Context, "heading", 10);
        ScrollBoxRenderable box = new(driver.Host.Context) { Layout = new() { Width = 10, Height = 3 } };
        driver.Host.Root.Add(box);
        TextRenderable text = new(driver.Host.Context)
        {
            Content = string.Join('\n', Enumerable.Range(0, 30).Select(i => $"row{i:00}")),
            Layout = new() { FlexShrink = 0 }
        };
        box.Add(text);
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(Mouse(MouseEventKind.Down, 0, 0));
        await driver.InputAsync(Mouse(MouseEventKind.Drag, 4, 2)); // Enter the native scroll viewport before leaving it.
        await driver.InputAsync(Mouse(MouseEventKind.Drag, 4, 5));
        await driver.AdvanceAsync(); await driver.AdvanceAsync();
        Assert.IsGreaterThan(0, await driver.ReadAsync(() => box.ScrollTop));
        await driver.DispatchAsync(() => box.Visible = false);
        await driver.RunUntilIdleAsync();
        Assert.IsNull(await driver.ReadAsync(() => driver.Host.GetSelection()));
        Assert.IsFalse(await driver.ReadAsync(() => driver.Host.Context.Selection.IsDragging));
    }

    [TestMethod]
    public async Task HorizontalAutoscrollUsesNativeDisplayColumnsAndClampsAtTheBoundary()
    {
        await using HostedRuntimeDriver driver = new(12, 5);
        ScrollBoxRenderable box = new(driver.Host.Context)
        { ScrollX = true, Layout = new() { Width = 8, Height = 3 } };
        TextRenderable text = new(driver.Host.Context)
        { Content = "a界e\u0301👩‍💻abcdefghijklmnop", WrapMode = WrapMode.None, Layout = new() { Width = 23, Height = 1 } };
        driver.Host.Root.Add(box); box.Add(text);
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(Mouse(MouseEventKind.Down, 1, 0));
        await driver.InputAsync(Mouse(MouseEventKind.Drag, 10, 0));
        await driver.RunUntilIdleAsync(30);
        Assert.AreEqual(await driver.ReadAsync(() => box.HorizontalScrollBar.Maximum), await driver.ReadAsync(() => box.ScrollLeft));
        StringAssert.StartsWith(await driver.ReadAsync(() => driver.Host.Context.Selection.GetSelectedText()), "界e\u0301👩‍💻");
        await driver.InputAsync(Mouse(MouseEventKind.Up, 10, 0));
        await driver.RunUntilIdleAsync();
    }

    [TestMethod]
    public async Task UnicodeContinuationCellsExtractWholeClustersAtTheNativePaintOrigin()
    {
        await using HostedRuntimeDriver driver = new(12, 4);
        TextRenderable text = Text(driver.Host.Context, "a界e\u0301👩‍💻z", 10);
        text.Layout = text.Layout with { Padding = new() { Left = 1, Top = 1 } };
        await driver.StartAsync();
        Assert.AreEqual("a", (await driver.CaptureAsync())[0, 0].Text, "Pinned Text paints from the node origin despite Yoga padding.");
        await driver.InputAsync(Mouse(MouseEventKind.Down, 2, 0)); // Continuation cell of 界.
        await driver.InputAsync(Mouse(MouseEventKind.Drag, 5, 0)); // Continuation cell of 👩‍💻.
        Assert.AreEqual("界e\u0301👩‍💻", await driver.ReadAsync(() => driver.Host.Context.Selection.GetSelectedText()));
        await driver.InputAsync(Mouse(MouseEventKind.Up, 5, 0));
        await driver.RunUntilIdleAsync();
    }

    [TestMethod]
    public void ReparentingSelectedNodesAndShrinkingEditorsPreserveValidEndpoints()
    {
        using RenderContext context = new();
        BoxRenderable box = new(context);
        context.Root.Add(box);
        TextRenderable text = Text(context, "content");
        Paint(context);
        context.Selection.Set(new(text, 0), new(text, 7));
        box.Add(text);
        Paint(context);
        Assert.AreEqual("content", context.Selection.GetSelectedText());
        TextareaRenderable editor = new(context) { Text = "long document", Layout = new() { Width = 10, Height = 2 } };
        context.Root.Add(editor);
        Paint(context);
        editor.SelectAll();
        editor.Text = "new";
        Paint(context);
        Assert.IsTrue(context.Selection.Extent is null || context.Selection.Extent.Value.Offset <= 3);
        editor.Dispose();
        Assert.IsNull(context.Selection.Anchor);
        Assert.AreEqual("", context.Selection.GetSelectedText());
    }

    [TestMethod]
    public async Task FocusAndSelectionObserversCannotResurrectDisposedDragOwners()
    {
        await using HostedRuntimeDriver driver = new(12, 5);
        TextareaRenderable editor = new(driver.Host.Context) { Text = "editor", Layout = new() { Width = 10, Height = 2 } };
        driver.Host.Root.Add(editor);
        editor.GotFocus += (_, _) => editor.Dispose();
        await driver.StartAsync();
        await driver.InputAsync(Mouse(MouseEventKind.Down, 1, 0));
        await driver.RunUntilIdleAsync();
        Assert.IsNull(await driver.ReadAsync(() => driver.Host.Context.Selection.Anchor));
        Assert.IsNull(await driver.ReadAsync(() => driver.Host.Context.Captured));
    }

    [TestMethod]
    public async Task OtherButtonsDoNotExtendOrEndTheGestureAndPreventedReleaseStillCleansUp()
    {
        await using HostedRuntimeDriver driver = new(12, 4);
        TextRenderable text = Text(driver.Host.Context, "abcdef", 8);
        text.PointerUp += (_, pointer) => pointer.PreventDefault();
        await driver.StartAsync();
        await driver.InputAsync(Mouse(MouseEventKind.Down, 1, 0));
        await driver.InputAsync(Mouse(MouseEventKind.Drag, 3, 0));
        await driver.InputAsync(Mouse(MouseEventKind.Drag, 5, 0, MouseButton.Right));
        await driver.InputAsync(Mouse(MouseEventKind.Up, 5, 0, MouseButton.Right));
        Assert.AreEqual("bcd", await driver.ReadAsync(() => driver.Host.Context.Selection.GetSelectedText()));
        Assert.IsTrue(await driver.ReadAsync(() => driver.Host.Context.Selection.IsDragging));
        await driver.InputAsync(Mouse(MouseEventKind.Up, 5, 0));
        await driver.RunUntilIdleAsync();
        Assert.IsFalse(await driver.ReadAsync(() => driver.Host.Context.Selection.IsDragging));
        Assert.IsNull(await driver.ReadAsync(() => driver.Host.Context.Captured));
    }

    [TestMethod]
    public void CollapsedEditorSelectionResetsToTheCaretAfterTypingWithOrWithoutAPaint()
    {
        foreach (bool paintAfterEdit in new[] { false, true })
        {
            using RenderContext context = new();
            TextareaRenderable editor = new(context) { Text = "abc", Layout = new() { Width = 10, Height = 2 } };
            context.Root.Add(editor);
            Paint(context);
            editor.MoveRight(true);
            editor.MoveLeft(true);
            editor.InsertText("X");
            if (paintAfterEdit) Paint(context);
            editor.MoveRight(true);
            Assert.AreEqual("a", context.Selection.GetSelectedText());
            Assert.AreEqual(1u, context.Selection.Anchor?.Offset);
        }
    }

    [TestMethod]
    public async Task StationaryClicksAndDragsKeepTheTopmostTextTargetAcrossCaptureFrames()
    {
        await using HostedRuntimeDriver driver = new(12, 4);
        TextRenderable lower = Text(driver.Host.Context, "lower", 8);
        TextRenderable upper = Text(driver.Host.Context, "upper", 8);
        upper.Layout = new() { Position = PositionType.Absolute, Inset = new() { Left = 0, Top = 0 }, Width = 8, Height = 1 };
        upper.ZIndex = 1;
        await driver.StartAsync();
        await driver.InputAsync(Mouse(MouseEventKind.Down, 1, 0));
        await driver.RunUntilIdleAsync();
        Assert.AreSame(upper, await driver.ReadAsync(() => driver.Host.Context.HitTest(new(1, 0))),
            "Selection routing keeps its captured owner in the native grid so overlapping text stays topmost.");
        Assert.AreSame(upper, await driver.ReadAsync(() => driver.Host.GetSelection()?.Gesture?.ExtentTarget));
        Assert.AreEqual("", await driver.ReadAsync(() => driver.Host.Context.Selection.GetSelectedText()));
        await driver.InputAsync(Mouse(MouseEventKind.Drag, 3, 0));
        await driver.RunUntilIdleAsync();
        Assert.AreEqual("ppe", await driver.ReadAsync(() => driver.Host.Context.Selection.GetSelectedText()));
        await driver.InputAsync(Mouse(MouseEventKind.Up, 3, 0));
        await driver.RunUntilIdleAsync();
        Assert.AreSame(upper, await driver.ReadAsync(() => driver.Host.GetSelection()?.Gesture?.AnchorTarget));
        await driver.DispatchAsync(() => upper.Layout = upper.Layout with { Inset = new() { Left = 4, Top = 0 } });
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(Mouse(MouseEventKind.Down, 1, 0));
        await driver.InputAsync(Mouse(MouseEventKind.Drag, 6, 0));
        Assert.AreEqual("ower\nupp", await driver.ReadAsync(() => driver.Host.Context.Selection.GetSelectedText()),
            "Moving onto a different topmost widget must honor that hit, not just prefer the original owner");
        await driver.InputAsync(Mouse(MouseEventKind.Up, 6, 0));
        await driver.RunUntilIdleAsync();
    }

    [TestMethod]
    public void ScrollboxContentAndSiblingWidgetsParticipateInSelectionTreeOrder()
    {
        using RenderContext context = new();
        ScrollBoxRenderable box = new(context) { Layout = new() { Width = 10, Height = 5 } };
        TextRenderable header = new(context) { Content = "header" };
        TextRenderable body = new(context) { Content = "body" };
        TextRenderable footer = new(context) { Content = "footer" };
        context.Root.Add(header);
        context.Root.Add(box);
        box.Content.Add(body);
        context.Root.Add(footer);
        Paint(context);
        context.Selection.Set(new(header, 1), new(footer, 2));
        Assert.AreEqual("eader\nbody\nfo", context.Selection.GetSelectedText());
        CollectionAssert.AreEqual(new Renderable[] { header, body, footer }, context.Selection.Ranges.Select(range => range.Target).ToArray());
        context.Selection.Set(new(header, 1), new(body, 2));
        Assert.AreEqual("eader\nbo", context.Selection.GetSelectedText());
    }

    [TestMethod]
    public async Task ClickThenTypeThenShiftSelectionStartsAfterTheInsertedText()
    {
        await using HostedRuntimeDriver driver = new(12, 4);
        TextareaRenderable editor = new(driver.Host.Context) { Text = "abc", Layout = new() { Width = 10, Height = 2 } };
        driver.Host.Root.Add(editor);
        await driver.StartAsync();
        await driver.InputAsync(Mouse(MouseEventKind.Down, 1, 0));
        await driver.InputAsync(Mouse(MouseEventKind.Up, 1, 0));
        await driver.InputAsync("X");
        await driver.RunUntilIdleAsync();
        Assert.IsNull(await driver.ReadAsync(() => driver.Host.Context.Selection.Anchor));
        await driver.InputAsync(new KeyEventArgs("right", KeyModifiers.Shift));
        Assert.AreEqual("b", await driver.ReadAsync(() => driver.Host.Context.Selection.GetSelectedText()));
        Assert.AreEqual(2u, await driver.ReadAsync(() => driver.Host.Context.Selection.Anchor?.Offset));
    }

    [TestMethod]
    public void UnchangedEditorProjectionsDoNotReplayNativeSelectionCallbacks()
    {
        using RenderContext context = new();
        TextareaRenderable editor = new(context) { Text = "abc", Layout = new() { Width = 8, Height = 2 } };
        context.Root.Add(editor);
        Paint(context);
        context.Selection.Set(new(editor, 0), new(editor, 2));
        int projections = 0;
        editor.View.SelectionChanged += () => projections++;
        Paint(context); Paint(context);
        Assert.AreEqual("ab", context.Selection.GetSelectedText());
        Assert.AreEqual(0, projections, "Unchanged frame/extraction passes must not write selection back to native");
        context.Selection.Set(new(editor, 0), new(editor, 3));
        Assert.AreEqual(1, projections);
        context.Selection.Clear();
        Assert.AreEqual(2, projections);
    }

    [TestMethod]
    public void TextRebuildsReapplyProjectionsWithoutChangingDocumentEndpoints()
    {
        using RenderContext context = new();
        TextRenderable text = Text(context, "abc");
        Paint(context);
        context.Selection.Set(new(text, 0), new(text, 2));
        text.StyledContent = new(new StyledChunk("a", new(Color.Rgb(255, 0, 0))), new StyledChunk("bc"));
        CellFrame frame = Paint(context);
        Assert.AreEqual(Color.Rgb(0x26, 0x4f, 0x78), frame[0, 0].Background);
        Assert.AreEqual(Color.Rgb(0x26, 0x4f, 0x78), frame[1, 0].Background);
        Assert.AreEqual("ab", context.Selection.GetSelectedText());
        text.Content = "abx";
        frame = Paint(context);
        Assert.AreEqual(Color.Rgb(0x26, 0x4f, 0x78), frame[1, 0].Background);
        Assert.AreEqual("ab", context.Selection.GetSelectedText());
    }

    [TestMethod]
    public async Task NativeClickRepeatSelectsThePaintedWordAndLogicalLine()
    {
        await using HostedRuntimeDriver driver = new(20, 7, sceneMode: SceneTestMode.Retained);
        TextRenderable text = Text(driver.Host.Context, "  alpha beta  \nnext", 18);
        text.TextAlign = TextAlign.Right;
        await driver.StartAsync();
        var position = new CellPoint(13, 0);
        await Tap(driver, position);
        Assert.AreEqual("", await driver.ReadAsync(() => driver.Host.GetSelection()!.SelectedText));
        Assert.IsNull(await driver.ReadAsync(() => text.Selection));
        await Tap(driver, position with { X = 14 });
        Assert.AreEqual(SelectionBehavior.Word, await driver.ReadAsync(() => driver.Host.GetSelection()?.Gesture?.Behavior));
        Assert.AreEqual("beta", await driver.ReadAsync(text.GetSelectedText));
        Assert.AreEqual((8u, 12u), await driver.ReadAsync(() => text.Selection));
        await Tap(driver, position);
        Assert.AreEqual(SelectionBehavior.Line, await driver.ReadAsync(() => driver.Host.GetSelection()?.Gesture?.Behavior));
        Assert.AreEqual("alpha beta", await driver.ReadAsync(() => driver.Host.GetSelection()?.SelectedText));
        await driver.RunUntilIdleAsync();
        Assert.AreEqual(text.SelectionBackground, (await driver.CaptureAsync())[13, 0].Background);
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(501));
        await Tap(driver, position);
        Assert.AreEqual(SelectionBehavior.Cell, await driver.ReadAsync(() => driver.Host.GetSelection()?.Gesture?.Behavior));
        Assert.AreEqual("", await driver.ReadAsync(text.GetSelectedText));
    }

    [TestMethod]
    public async Task BoundOccupancyAndOwnedOffsetRestrictionsAreObservable()
    {
        await using HostedRuntimeDriver driver = new(12, 4);
        var context = driver.Host.Context;
        using TextBuffer document = new(context.ResourceContext) { Text = "abcdef" };
        using TextBufferView view = document.CreateView();
        TextBufferRenderable bound = new(context, view) { Layout = new() { Width = 8, Height = 1 }, SelectionOccupancy = SelectionOccupancy.Boundary };
        context.Root.Add(bound);
        TextRenderable owned = Text(context, "abcdef");
        await driver.StartAsync();
        await driver.InputAsync(Mouse(MouseEventKind.Down, 1, 0));
        await driver.InputAsync(Mouse(MouseEventKind.Drag, 3, 0));
        await driver.InputAsync(Mouse(MouseEventKind.Up, 3, 0));
        Assert.AreEqual("bc", await driver.ReadAsync(view.GetSelectedText));
        await driver.DispatchAsync(() => bound.SelectionOccupancy = SelectionOccupancy.Cell);
        Assert.AreEqual("bcd", await driver.ReadAsync(() => driver.Host.GetSelection()?.SelectedText));
        await driver.DispatchAsync(() =>
        {
            context.Selection.Set(new(bound, 1), new(bound, 2));
            Assert.AreEqual("b", context.Selection.GetSelectedText());
            Assert.ThrowsExactly<NotSupportedException>(() => owned.SelectionOccupancy = SelectionOccupancy.Boundary);
            Assert.ThrowsExactly<NotSupportedException>(() => context.Selection.Set(new(owned, 1), new(owned, 2)));
            Assert.IsNull(owned.Selection, "An unsupported range cannot leave an expanded native highlight.");
            Assert.IsNull(driver.Host.GetSelection());
        });
        await driver.RunUntilIdleAsync();
    }

    [TestMethod]
    public async Task EditorClicksWhitespaceAndSelectsNativeWordAndLine()
    {
        await using HostedRuntimeDriver driver = new(18, 4);
        TextareaRenderable editor = new(driver.Host.Context) { Text = "  alpha beta  ", Layout = new() { Width = 18, Height = 2 } };
        driver.Host.Root.Add(editor);
        await driver.StartAsync();
        await Tap(driver, new(16, 0));
        Assert.AreSame(editor, await driver.ReadAsync(() => driver.Host.Focused));
        Assert.AreEqual(14u, await driver.ReadAsync(() => editor.Buffer.CursorPosition.Offset), "Clicking past text places the caret at the end.");
        Assert.IsNull(await driver.ReadAsync(() => editor.View.Selection));
        await Tap(driver, new(9, 0));
        await Tap(driver, new(9, 0));
        Assert.AreEqual("beta", await driver.ReadAsync(editor.GetSelectedText));
        await Tap(driver, new(9, 0));
        Assert.AreEqual("alpha beta", await driver.ReadAsync(() => driver.Host.GetSelection()?.SelectedText));
    }

    [TestMethod]
    public async Task DirectEditorViewResetClearsEvenAStationaryClick()
    {
        await using HostedRuntimeDriver driver = new(12, 4);
        TextareaRenderable editor = new(driver.Host.Context) { Text = "abc" };
        driver.Host.Root.Add(editor);
        await driver.StartAsync();
        await driver.InputAsync(Mouse(MouseEventKind.Down, 1, 0));
        Assert.IsNull(await driver.ReadAsync(() => editor.View.Selection));
        Assert.AreSame(editor, await driver.ReadAsync(() => driver.Host.Context.Captured));
        await driver.DispatchAsync(editor.View.ClearSelection);
        Assert.IsNull(await driver.ReadAsync(driver.Host.GetSelection));
        Assert.IsNull(await driver.ReadAsync(() => driver.Host.Context.Captured));
        Assert.AreEqual(1u, await driver.ReadAsync(() => editor.Buffer.CursorPosition.Offset));
    }

    [TestMethod]
    public async Task HostAndContextShareSnapshotsAndNotifyCustomContributorsOnce()
    {
        await using HostedRuntimeDriver driver = new(12, 5);
        var host = driver.Host;
        TextRenderable first = Text(host.Context, "first");
        Participant custom = new(host.Context);
        host.Root.Add(custom);
        TextRenderable last = Text(host.Context, "tail");
        var hostChanges = new List<SelectionChangedEventArgs>();
        var sceneChanges = new List<SelectionChangedEventArgs>();
        EventHandler<SelectionChangedEventArgs> hosted = (sender, selection) =>
        {
            Assert.AreSame(host, sender);
            hostChanges.Add(selection);
        };
        EventHandler<SelectionChangedEventArgs> scene = (_, selection) => sceneChanges.Add(selection);
        host.Selection += hosted;
        host.Selection += hosted;
        host.Context.Selection.Changed += scene;
        host.Context.Selection.Changed += scene;
        Assert.ThrowsExactly<InvalidOperationException>(() => host.GetSelection());
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.IsTrue(host.StartSelection(first, new(1, first.Bounds.Y)));
            host.UpdateSelection(new(1, last.Bounds.Y), finishDragging: true);
            Assert.AreSame(host.GetSelection(), host.Context.Selection.GetSelection());
            Assert.AreEqual("irst\ncustom\nta", host.GetSelection()?.SelectedText);
            Assert.HasCount(2, host.GetSelection()!.Ranges, "Custom text has no native document range.");
            host.ClearSelection();
            Assert.IsNull(host.GetSelection());
            Assert.IsFalse(custom.HasSelection);
        });
        CollectionAssert.AreEqual(sceneChanges, hostChanges);
        Assert.HasCount(4, hostChanges); // start, extend, finish, clear
        Assert.AreEqual(1, custom.Clears);
        await driver.StopAsync();
        Assert.ThrowsExactly<InvalidOperationException>(() => host.ClearSelection());
    }

    [TestMethod]
    public async Task ReentrantHostNotificationSuppressesSupersededDeliveryAndCapture()
    {
        await using HostedRuntimeDriver driver = new(12, 4);
        var host = driver.Host;
        Participant custom = new(host.Context);
        host.Root.Add(custom);
        List<SelectionGesture?> later = [];
        host.Selection += (_, change) => { if (change.Gesture is not null) host.ClearSelection(); };
        host.Selection += (_, change) => later.Add(change.Gesture);
        await driver.StartAsync();
        await Tap(driver, new(1, 0));
        CollectionAssert.AreEqual(new SelectionGesture?[] { null }, later);
        Assert.IsNull(await driver.ReadAsync(host.GetSelection));
        Assert.IsNull(await driver.ReadAsync(() => host.Context.Captured));
    }

    [TestMethod]
    [DataRow("hide")]
    [DataRow("detach")]
    [DataRow("dispose")]
    public async Task CustomHooksCanRetireTheGestureWithoutResurrectingCapture(string operation)
    {
        await using HostedRuntimeDriver driver = new(12, 4);
        var host = driver.Host;
        Participant custom = new(host.Context);
        host.Root.Add(custom);
        custom.Changed = selection =>
        {
            if (selection is null) return;
            Assert.ThrowsExactly<InvalidOperationException>(host.ClearSelection);
            switch (operation)
            {
                case "hide": custom.Visible = false; custom.Visible = true; break;
                case "detach": host.Root.Remove(custom); host.Root.Add(custom); break;
                case "dispose": custom.Dispose(); break;
            }
        };
        await driver.StartAsync();
        await Tap(driver, new(1, 0));
        await driver.RunUntilIdleAsync();
        Assert.IsNull(await driver.ReadAsync(host.GetSelection));
        Assert.IsNull(await driver.ReadAsync(() => host.Context.Captured));
        Assert.IsFalse(custom.HasSelection);
        Assert.AreEqual(operation == "dispose" ? 0 : 1, custom.Clears);
    }

    [TestMethod]
    public async Task CustomGestureContinuesOnPresentedGeometryAfterResize()
    {
        await using HostedRuntimeDriver driver = new(12, 4);
        var host = driver.Host;
        Participant custom = new(host.Context);
        host.Root.Add(custom);
        await driver.StartAsync();
        await driver.InputAsync(Mouse(MouseEventKind.Down, 1, 0));
        Assert.AreSame(custom, await driver.ReadAsync(() => host.Context.Captured));
        await driver.ResizeAsync(8, 6);
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(Mouse(MouseEventKind.Drag, 4, 0));
        await driver.InputAsync(Mouse(MouseEventKind.Up, 4, 0));
        Assert.AreEqual("custom", await driver.ReadAsync(() => host.GetSelection()?.SelectedText));
        Assert.AreEqual(new CellPoint(4, 0), await driver.ReadAsync(() => host.GetSelection()?.Gesture?.Focus));
        Assert.IsFalse(await driver.ReadAsync(() => host.Context.Selection.IsDragging));
        Assert.IsNull(await driver.ReadAsync(() => host.Context.Captured));
    }

    [TestMethod]
    public async Task ShouldStartAndRecordingCallbacksCannotStartObsoleteGestures()
    {
        await using HostedRuntimeDriver driver = new(12, 4);
        var host = driver.Host;
        Participant custom = new(host.Context);
        host.Root.Add(custom);
        custom.Starting = () =>
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => host.StartSelection(custom, new(1, 0)));
            host.Root.Remove(custom);
            host.Root.Add(custom);
        };
        int recordChecks = 0;
        custom.BeforeRender += (_, _) =>
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => host.StartSelection(custom, new(1, 0)));
            recordChecks++;
        };
        await driver.StartAsync();
        await Tap(driver, new(1, 0));
        Assert.IsNull(await driver.ReadAsync(host.GetSelection));
        Assert.IsNull(await driver.ReadAsync(() => host.Context.Captured));
        Assert.AreEqual(0, custom.Clears, "The canceled start never entered the selection hook.");
        Assert.IsGreaterThan(0, recordChecks);
    }

    [TestMethod]
    public async Task PendingDraftDoesNotUseUnpresentedSelectionGeometry()
    {
        bool writable = true;
        await using HostedRuntimeDriver driver = new(20, 4, output: SessionOutput.ToWriter(bytes => writable ? bytes.Length : 0),
            sceneMode: SceneTestMode.Retained);
        var host = driver.Host;
        TextRenderable text = Text(host.Context, "first");
        int downs = 0;
        text.PointerDown += (_, _) => downs++;
        try
        {
            await driver.StartAsync();
            await driver.DispatchAsync(() => { writable = false; text.TranslateX = 10; });
            await driver.AdvanceAsync();
            Assert.AreEqual(FrameStatus.Pending, driver.Attempts[^1].Status);
            await Tap(driver, new(1, 0));
            Assert.AreEqual(1, downs, "Ordinary pointer delivery still uses the old native hit grid.");
            Assert.IsNull(await driver.ReadAsync(host.GetSelection), "The new draft's coordinates cannot project a selection from the old hit.");
        }
        finally
        {
            await driver.DispatchAsync(() => { writable = true; host.Context.Session.NotifyWritable(); });
        }
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() => Assert.IsTrue(host.StartSelection(text, new(11, 0), SelectionBehavior.Word)));
        Assert.AreEqual("first", await driver.ReadAsync(() => host.GetSelection()?.SelectedText));
    }

    [TestMethod]
    public async Task ActiveNativeSelectionUpdatesItsLocalFocusAfterViewportScroll()
    {
        await using HostedRuntimeDriver driver = new(12, 4);
        TextRenderable text = Text(driver.Host.Context, "aa\nbb\ncc");
        text.Layout = text.Layout with { Height = 1 };
        await driver.StartAsync();
        await driver.InputAsync(Mouse(MouseEventKind.Down, 0, 0));
        await driver.InputAsync(Mouse(MouseEventKind.Drag, 1, 0));
        Assert.AreEqual("aa", await driver.ReadAsync(text.GetSelectedText));
        await driver.DispatchAsync(() => text.ScrollY = 1);
        await driver.RunUntilIdleAsync();
        Assert.AreEqual("aa\nbb", await driver.ReadAsync(text.GetSelectedText), "Native UPDATE retains the document anchor after a viewport change.");
        await driver.InputAsync(Mouse(MouseEventKind.Up, 1, 0));
    }

    private static async Task Tap(HostedRuntimeDriver driver, CellPoint position)
    {
        await driver.InputAsync(Mouse(MouseEventKind.Down, position.X, position.Y));
        await driver.InputAsync(Mouse(MouseEventKind.Up, position.X, position.Y));
    }

    private sealed class Participant : Renderable
    {
        internal Participant(RenderContext context) : base(context)
        {
            Selectable = true;
            Layout = new() { Width = 8, Height = 1, FlexShrink = 0 };
        }

        private bool selected;
        internal int Clears { get; private set; }
        internal Action<LocalSelection?>? Changed { get; set; }
        internal Action? Starting { get; set; }

        public override bool ShouldStartSelection(CellPoint position)
        {
            Starting?.Invoke();
            return position.X > 0;
        }
        public override void OnSelectionChanged(LocalSelection? selection)
        {
            if (selection is null) Clears++;
            selected = selection is { } range && range.Anchor != range.Focus;
            Changed?.Invoke(selection);
        }

        public override bool HasSelection => selected;
        public override string GetSelectedText() => selected ? "custom" : "";
    }
}
