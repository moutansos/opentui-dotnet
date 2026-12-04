using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Testing;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class MarkdownRenderableTests
{
    // Exact character frames, top-level roles and Y/height from OpenTUI 0.8.4's
    // headless renderer, with its native library and real Markdown grammar.
    [TestMethod]
    public async Task MatchesPinnedDocumentTreeAndCharacterFrame()
    {
        await using HostedRuntimeDriver driver = new(60, 40);
        var scene = driver.Host.Context;
        List<MarkdownNodeKind> kinds = [];
        var markdown = new MarkdownRenderable(scene)
        {
            Options = new()
            {
                RenderNode = (node, ctx) => { kinds.Add(node.Kind); return node.Kind == MarkdownNodeKind.Paragraph ? ctx.DefaultRender() : null; },
                TableOptions = new() { WidthMode = TextTableColumnWidthMode.Content, CellPaddingX = 1 },
            },
            Content = """
                # Release

                A **bold** and *italic* line with `code`.

                9. nine
                10. ten

                > quoted

                ---

                ```ts
                let answer = 42
                ```

                | A | B |
                |---|---|
                | 1 | 2 |
                """,
        };
        scene.Root.Add(markdown);
        await driver.StartAsync();
        CollectionAssert.AreEqual(new[] { MarkdownNodeKind.Heading, MarkdownNodeKind.Paragraph, MarkdownNodeKind.List,
            MarkdownNodeKind.Quote, MarkdownNodeKind.Rule, MarkdownNodeKind.Code, MarkdownNodeKind.Table }, kinds);
        var children = markdown.Children;
        CollectionAssert.AreEqual(new[] { typeof(TextRenderable), typeof(TextRenderable), typeof(BoxRenderable),
            typeof(BoxRenderable), typeof(BoxRenderable), typeof(CodeRenderable), typeof(TextTableRenderable) },
            children.Select(child => child.GetType()).ToArray());
        CollectionAssert.AreEqual(new[] { (0, 1), (2, 1), (4, 2), (7, 1), (9, 1), (11, 1), (13, 5) },
            children.Select(child => (child.Bounds.Y, child.Bounds.Height)).ToArray());
        var code = (CodeRenderable)children[5];
        Assert.AreEqual("typescript", code.Filetype);
        Assert.AreEqual("let answer = 42", code.PlainText);
        var heading = ((TextRenderable)children[0]).TextNode;
        Assert.ThrowsExactly<InvalidOperationException>(() => heading.Children[0].Text = "overwritten");
        var outside = new TextRenderable(scene);
        Assert.ThrowsExactly<InvalidOperationException>(() => outside.Add(heading.Children[0]));
        var frame = await driver.CaptureAsync();
        Assert.AreEqual("""
            Release

            A bold and italic line with code.

             9. nine
            10. ten

            │ quoted

            ────────────────────────────────────────────────────────────

            let answer = 42

            ┌───┬───┐
            │ A │ B │
            ├───┼───┤
            │ 1 │ 2 │
            └───┴───┘
            """, Frame(frame));
        Assert.IsTrue(frame[0, 0].Attributes.HasFlag(TextAttributes.Bold));
        Assert.IsTrue(frame[2, 2].Attributes.HasFlag(TextAttributes.Bold));
        Assert.IsTrue(frame[11, 2].Attributes.HasFlag(TextAttributes.Italic));
        Assert.AreSame(children[6], scene.HitTest(new(2, 14)));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 2, 14, MouseButton.Left));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Up, 7, 16, MouseButton.Left));
        Assert.AreEqual("A\tB\n1\t2", await driver.ReadAsync(scene.Selection.GetSelectedText));
    }

    [TestMethod]
    public async Task MatchesPinnedNestedListAndVisibleMarkersSnapshots()
    {
        await using HostedRuntimeDriver driver = new(60, 40);
        var scene = driver.Host.Context;
        var markdown = new MarkdownRenderable(scene)
        {
            Content = """
                1. First ordered item with `inline code`.
                2. Second ordered item before a nested list:
                   - Nested bullet before fenced code:

                     ```ts
                     const nested = true
                     ```

                3. Third ordered item after the nested fence.
                """,
        };
        scene.Root.Add(markdown);
        await driver.StartAsync();
        Assert.AreEqual("""
            1. First ordered item with inline code.
            2. Second ordered item before a nested list:
               - Nested bullet before fenced code:

                 const nested = true

            3. Third ordered item after the nested fence.
            """, Frame(await driver.CaptureAsync()));
        var list = markdown.Children.Single();
        Assert.IsInstanceOfType<BoxRenderable>(list);
        Assert.AreEqual(7, list.Bounds.Height);
        Assert.AreEqual(3, list.Children.Count);
        var nested = list.Children[1].Children[1].Children[1];
        Assert.IsInstanceOfType<BoxRenderable>(nested);
        Assert.IsInstanceOfType<CodeRenderable>(nested.Children[0].Children[1].Children[1]);

        const string visible = "**bold** and *italic* with `inline code`";
        await driver.DispatchAsync(() => { markdown.Options = markdown.Options with { Conceal = false }; markdown.Content = visible; });
        Assert.AreEqual(visible, Frame(await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses)));

        await driver.DispatchAsync(() => markdown.Content = "> one\n>\n> two\n\n- [x] task");
        Assert.AreEqual("│ one\n│\n│ two\n\n- [x] task", Frame(await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses)));
    }

    [TestMethod]
    public async Task LongStreamBuildsOnlyTheChangingTailAndKeepsPresentedPrefixNodes()
    {
        await using HostedRuntimeDriver driver = new(40, 20);
        var scene = driver.Host.Context;
        int calls = 0;
        var markdown = new MarkdownRenderable(scene)
        {
            Options = new() { Streaming = true, RenderNode = (_, _) => { calls++; return null; } },
            Content = string.Join("\n\n", Enumerable.Range(0, 128).Select(i => $"Block {i:d3}")) + "\n\nTail",
        };
        scene.Root.Add(markdown);
        await driver.StartAsync();
        var initial = markdown.Children.ToArray();
        Assert.AreEqual(129, initial.Length);
        Assert.AreEqual(129, calls);

        for (int i = 0; i < 12; i++)
        {
            var previousTail = markdown.Children[^1];
            await driver.DispatchAsync(() => markdown.Content += " more");
            Assert.IsTrue(previousTail.IsDisposed);
            Assert.AreEqual(130 + i, calls);
            CollectionAssert.AreEqual(initial[..^1], markdown.Children.Take(128).ToArray());
        }
        var tail = markdown.Children[^1];
        await driver.DispatchAsync(() => markdown.Content += "\n\nOne more block");
        Assert.AreSame(tail, markdown.Children[^2]);
        Assert.AreEqual(142, calls);
        Assert.AreSame(initial[0], await driver.ReadAsync(() => scene.HitTest(new(0, 0))));

        await driver.DispatchAsync(() => markdown.Content += "\n\n- Existing list item");
        var list = markdown.Children[^1];
        await driver.DispatchAsync(() => markdown.Content += "\n\nParagraph after the list");
        Assert.AreSame(list, markdown.Children[^2]);
        Assert.AreEqual(144, calls);
    }

    [TestMethod]
    public async Task EveryStreamingBoundaryMatchesAFullRenderAndRepairsEarlyReferences()
    {
        const string first = "[early][id]\n\nStable\n\nChange";
        const string rest = "\n---\n\n```ts\nx\n```extra\n```\n\n| A | B |\n|---|---|\n| x\n\n[id]: https://example.test";
        await using HostedRuntimeDriver driver = new(45, 28);
        await using HostedRuntimeDriver baseline = new(45, 28);
        var scene = driver.Host.Context;
        var markdown = new MarkdownRenderable(scene) { Streaming = true, Content = first };
        var fresh = new MarkdownRenderable(baseline.Host.Context);
        scene.Root.Add(markdown);
        baseline.Host.Context.Root.Add(fresh);
        await driver.StartAsync();
        await baseline.StartAsync();
        var early = markdown.Children[0];
        var stable = markdown.Children[1];
        for (int length = 1; length <= rest.Length; length++)
        {
            string source = first + rest[..length];
            await driver.DispatchAsync(() => markdown.Content = source);
            await baseline.DispatchAsync(() => { fresh.Content = ""; fresh.Content = source; });
            var actual = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
            var expected = await baseline.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
            Assert.AreEqual(Frame(expected), Frame(actual), $"UTF-16 boundary {length}");
            Assert.HasCount(0, expected.Diff(actual), $"UTF-16 boundary {length}");
            CollectionAssert.AreEqual(fresh.Children.Select(child => child.GetType()).ToArray(),
                markdown.Children.Select(child => child.GetType()).ToArray(), $"UTF-16 boundary {length}");
        }
        Assert.IsTrue(early.IsDisposed);
        Assert.AreSame(stable, markdown.Children[1]);
        Assert.AreEqual("https://example.test", await driver.ReadAsync(() => scene.GetLinkAt(new(0, 0))));
        Assert.AreEqual("x\n```extra", markdown.Children.OfType<CodeRenderable>().Single().PlainText);
        var table = markdown.Children.OfType<TextTableRenderable>().Single();
        Assert.AreEqual(2, table.Content[1]!.Count);
        Assert.IsTrue(string.IsNullOrEmpty(table.Content[1]![1]?.ToString()));
        await driver.DispatchAsync(() => markdown.Streaming = false);
        Assert.AreSame(stable, markdown.Children[1]);
    }

    [TestMethod]
    public async Task HookTransfersOnlyValidNodesAndClosesTheDefaultFactory()
    {
        await using HostedRuntimeDriver driver = new(35, 10);
        using RenderContext foreignScene = new(12, 4);
        using TextRenderable foreign = new(foreignScene);
        var scene = driver.Host.Context;
        var markdown = new MarkdownRenderable(scene);
        TextRenderable occupied = new(scene) { Content = "sibling" };
        scene.Root.Add(markdown);
        scene.Root.Add(occupied);
        MarkdownRenderNodeContext? expired = null;
        Renderable? abandoned = null;
        TextRenderable? custom = null;
        Dictionary<string, MarkdownNodeRenderer> map = new()
        {
            ["typescriptreact"] = (node, ctx) =>
            {
                Assert.AreEqual("typescriptreact", node.Language);
                Assert.AreEqual("hello", node.Text);
                expired = ctx;
                abandoned = ctx.DefaultRender();
                Assert.AreSame(abandoned, ctx.DefaultRender());
                return custom = new TextRenderable(ctx.Context) { Content = "custom" };
            },
        };
        markdown.Options = markdown.Options with { CodeBlockRenderers = map };
        map.Clear();
        markdown.Content = "``` .TSX title=Example\nhello\n```";
        Assert.IsTrue(abandoned!.IsDisposed);
        Assert.ThrowsExactly<InvalidOperationException>(() => expired!.DefaultRender());
        Assert.ThrowsExactly<InvalidOperationException>(() => scene.Root.Add(custom!));
        Assert.ThrowsExactly<InvalidOperationException>(() => custom!.Dispose());
        custom!.Content = "updated custom";
        await driver.StartAsync();
        StringAssert.Contains(Frame(await driver.CaptureAsync()), "updated custom");

        await driver.DispatchAsync(() =>
        {
            var before = markdown.Options;
            foreach (var invalid in new Renderable[] { foreign, occupied, custom, markdown, scene.Root, abandoned })
                Assert.ThrowsExactly<InvalidOperationException>(() => markdown.Options = before with { RenderNode = (_, _) => invalid });
            Assert.ThrowsExactly<InvalidOperationException>(() => markdown.Options = before with
            {
                RenderNode = (_, ctx) =>
                {
                    abandoned = ctx.DefaultRender();
                    markdown.Content = "reentrant";
                    return null;
                },
            });
            Assert.IsTrue(abandoned!.IsDisposed);
            Assert.AreSame(before, markdown.Options);
            Assert.AreSame(custom, markdown.Children.Single());
            Assert.AreSame(scene.Root, occupied.Parent);
            Assert.IsFalse(foreign.IsDisposed);
            markdown.Content = "next";
        });
        Assert.IsTrue(custom.IsDisposed);
        Assert.AreEqual("next", ((TextRenderable)markdown.Children.Single()).PlainText);
    }

    [TestMethod]
    public async Task RecordingAndMeasurementRejectBeforeAnyMarkdownHookOrTreeChange()
    {
        using RenderContext scene = new(30, 8);
        int calls = 0;
        var markdown = new MarkdownRenderable(scene)
        {
            Options = new() { RenderNode = (_, _) => { calls++; return null; } },
            Content = "stable",
        };
        var measurement = new MeasurementMutation(scene, () => markdown.Content = "measure");
        scene.Root.Add(markdown);
        scene.Root.Add(measurement);
        Assert.ThrowsExactly<InvalidOperationException>(scene.MeasureLayout);
        Assert.AreEqual(1, calls);
        Assert.AreEqual("stable", markdown.Content);
        measurement.Dispose();
        Action<Renderable, RecordingSurface> hook = (_, _) => markdown.Content = "paint";
        markdown.BeforeRender += hook;
        Assert.ThrowsExactly<InvalidOperationException>(() => scene.Render());
        markdown.BeforeRender -= hook;
        Assert.AreEqual(1, calls);
        Assert.AreEqual("stable", markdown.Content);
        markdown.Content = "accepted";
        Assert.AreEqual("accepted", Frame(new FrameSnapshot((await scene.Render().Presentation)!)));
    }

    [TestMethod]
    public async Task TablePresetsAndSafeLinksUseNativeCellsWithoutLoadingMarkup()
    {
        await using HostedRuntimeDriver driver = new(48, 18);
        var scene = driver.Host.Context;
        using var theme = SyntaxStyle.FromTheme([new(["markup.heading"], new(Color.Rgb(80, 141, 202)))], scene.ResourceContext);
        var markdown = new MarkdownRenderable(scene)
        {
            Options = new() { SyntaxStyle = theme, TableOptions = new() { Style = MarkdownTableStyle.Columns, Selectable = false } },
            Content = """
                [safe](https://example.test) [blocked](javascript:alert) <script>text</script>

                ![picture](https://example.test/never-fetched.png)

                | Head | Status |
                |---|---|
                | é界 | ~~old~~ |
                """,
        };
        scene.Root.Add(markdown);
        await driver.StartAsync();
        var frame = await driver.CaptureAsync();
        var table = (TextTableRenderable)markdown.Children[2];
        var paragraph = markdown.Children[0];
        StringAssert.Contains(Frame(frame), "<script>text</script>");
        Assert.AreEqual("picture", ((TextRenderable)markdown.Children[1]).PlainText);
        Assert.AreEqual("https://example.test", await driver.ReadAsync(() => scene.GetLinkAt(new(0, 0))));
        int blocked = Frame(frame).IndexOf("blocked", StringComparison.Ordinal);
        Assert.IsTrue(blocked is > 0 and < 48);
        Assert.IsNull(await driver.ReadAsync(() => scene.GetLinkAt(new(blocked, 0))));
        Assert.IsFalse(table.Border);
        Assert.IsFalse(table.Selectable);
        Assert.AreEqual(2, table.ColumnGap);
        Assert.AreEqual(Color.Rgb(80, 141, 202), frame[0, table.Bounds.Y].Foreground);
        Assert.IsTrue(table.Content[1]![1]!.Chunks.Single().Style.Attributes.HasFlag(TextAttributes.Strikethrough));

        await driver.DispatchAsync(() => markdown.Options = markdown.Options with
        {
            TableOptions = new() { Style = MarkdownTableStyle.Grid, WidthMode = TextTableColumnWidthMode.Content,
                BorderStyle = BorderStyle.Double, CellPaddingX = 1 },
        });
        Assert.AreSame(paragraph, markdown.Children[0]);
        Assert.IsTrue(table.IsDisposed);
        table = (TextTableRenderable)markdown.Children[2];
        frame = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.IsTrue(table.Selectable);
        Assert.AreEqual("╔", frame[0, table.Bounds.Y].Text);
    }

    [TestMethod]
    public async Task AttachmentFailureReportsAfterTheNewDocumentIsAccepted()
    {
        using RenderContext scene = new(22, 8);
        var markdown = new MarkdownRenderable(scene) { Content = "before" };
        var old = markdown.Children.Single();
        scene.Root.Add(markdown);
        var failing = new InvalidOperationException("attachment failure");
        var options = new MarkdownOptions
        {
            RenderNode = (node, ctx) =>
            {
                if (node.Source != "after") return null;
                var custom = new TextRenderable(ctx.Context) { Content = "now visible" };
                custom.AttachmentChanged += (_, args) =>
                {
                    if (args.Reason != AttachmentReason.Inserted) return;
                    Assert.AreEqual("after", markdown.Content);
                    Assert.IsTrue(old.IsDisposed);
                    Assert.AreSame(custom, markdown.Children.Single());
                    Assert.ThrowsExactly<InvalidOperationException>(scene.MeasureLayout);
                    Assert.ThrowsExactly<InvalidOperationException>(() => scene.Session.BeginFrame());
                    throw failing;
                };
                return custom;
            },
        };
        markdown.Options = options;
        old = markdown.Children.Single();
        Assert.AreSame(failing, Assert.ThrowsExactly<InvalidOperationException>(() => markdown.Content = "after"));
        Assert.AreEqual("now visible", Frame(new FrameSnapshot((await scene.Render().Presentation)!)));
        markdown.Content = "retry";
        Assert.AreEqual("retry", Frame(new FrameSnapshot((await scene.Render().Presentation)!)));
    }

    private sealed class MeasurementMutation : Renderable
    {
        internal MeasurementMutation(RenderContext scene, Action action) : base(scene)
        {
            SetMeasureProvider((_, _, _, _) => { action(); return new LayoutSize(1, 1); });
        }
    }

    private static string Frame(FrameSnapshot frame) => frame.ToPlainText(trimTrailingSpaces: true).TrimEnd();
}
