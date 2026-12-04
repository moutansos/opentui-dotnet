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

    [TestMethod]
    public async Task HtmlBlocksAndTagsStayLiteralWithoutSuppressingAdjacentMarkdown()
    {
        using RenderContext scene = new(85, 14);
        const string html = "<script>\n[hello](https://example.test) **bold**\n\u001b[31m\n</script>";
        const string tag = "<span title=\"[link](https://tag.test) **keep**\">";
        var markdown = new MarkdownRenderable(scene)
        {
            Content = html + "\n\nBefore " + tag + " **outside** </span> [visit](https://real.test)",
        };
        scene.Root.Add(markdown);
        var frame = (await scene.Render().Presentation)!;
        var script = (TextRenderable)markdown.Children[0];
        var prose = (TextRenderable)markdown.Children[1];
        Assert.AreEqual(html.Replace('\u001b', '\uFFFD'), script.PlainText);
        StringAssert.Contains(prose.PlainText, tag + " outside </span>");
        int y = prose.Bounds.Y;
        Assert.IsNull(scene.GetLinkAt(new(1, 1)));
        Assert.IsFalse(frame[31, 1].Attributes.HasFlag(TextAttributes.Bold));
        Assert.IsNull(scene.GetLinkAt(new(23, y)));
        Assert.IsFalse(frame[7 + tag.IndexOf("keep", StringComparison.Ordinal), y].Attributes.HasFlag(TextAttributes.Bold));
        int outside = prose.PlainText.IndexOf("outside", StringComparison.Ordinal);
        Assert.IsTrue(frame[outside, y].Attributes.HasFlag(TextAttributes.Bold));
        int visit = prose.PlainText.IndexOf("visit", StringComparison.Ordinal);
        Assert.AreEqual("https://real.test", scene.GetLinkAt(new(visit, y)));
    }

    [TestMethod]
    public async Task MatchesPinnedGfmRaggedRowsEscapedPipesAndLonePipes()
    {
        await using HostedRuntimeDriver driver = new(60, 22);
        var scene = driver.Host.Context;
        const string header = "| A | B |\n|---|---|";
        var markdown = new MarkdownRenderable(scene)
        {
            Options = new() { Streaming = true, TableOptions = new() { WidthMode = TextTableColumnWidthMode.Content, CellPaddingX = 1 } },
            Content = header + "\n|",
        };
        scene.Root.Add(markdown);
        await driver.StartAsync();
        var table = (TextTableRenderable)markdown.Children.Single();
        var frame = await driver.CaptureAsync();
        Assert.AreEqual("┌───┬───┐\n│ A │ B │\n├───┼───┤\n│   │   │\n└───┴───┘", Frame(frame));
        Assert.AreSame(table, scene.HitTest(new(2, 3)));

        await driver.DispatchAsync(() => markdown.Content = header + "\n| x | y |\nshort\n| `a\\|b` | **z** | extra |\n|\n| last | end |\n|");
        table = (TextTableRenderable)markdown.Children.Single();
        frame = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.AreEqual("""
            ┌───────┬─────┐
            │ A     │ B   │
            ├───────┼─────┤
            │ x     │ y   │
            ├───────┼─────┤
            │ short │     │
            ├───────┼─────┤
            │ a|b   │ z   │
            ├───────┼─────┤
            │       │     │
            ├───────┼─────┤
            │ last  │ end │
            ├───────┼─────┤
            │       │     │
            └───────┴─────┘
            """, Frame(frame));
        Assert.AreEqual(15, table.Bounds.Height);
        Assert.IsTrue(frame[10, 7].Attributes.HasFlag(TextAttributes.Bold));

        await driver.DispatchAsync(() => markdown.Content += "\n\n|\n\nSeparate paragraph");
        Assert.AreSame(table, markdown.Children[0]);
        Assert.AreEqual("|", ((TextRenderable)markdown.Children[1]).PlainText);

        await driver.DispatchAsync(() => markdown.Content = "> - | A | B |\n>   |---|---|\n>   |\n>   \\|\n>   short\n>\n>   |\n>\n> | outside");
        var quote = markdown.Children.Single();
        var itemContent = quote.Children[0].Children[0].Children[1];
        table = (TextTableRenderable)itemContent.Children[0];
        Assert.HasCount(4, table.Content);
        Assert.IsTrue(table.Content[1]!.All(cell => cell is null));
        Assert.AreEqual("|", table.Content[2]![0]!.ToString());
        Assert.AreEqual("short", table.Content[3]![0]!.ToString());
        Assert.AreEqual("|", ((TextRenderable)itemContent.Children[1]).PlainText);
        Assert.AreEqual("| outside", ((TextRenderable)quote.Children[1]).PlainText);
        frame = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.AreEqual("|", frame[table.Bounds.X + 2, table.Bounds.Y + 5].Text);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task MatchesPinnedLonePipeBlockBoundaries(bool indentedCode)
    {
        await using HostedRuntimeDriver driver = new(60, 18);
        var scene = driver.Host.Context;
        const string prefix = "| A | B |\n|---|---|\n|";
        List<MarkdownNode> nodes = [];
        var markdown = new MarkdownRenderable(scene)
        {
            Options = new()
            {
                Streaming = true,
                RenderNode = (node, _) => { nodes.Add(node); return null; },
                TableOptions = new() { WidthMode = TextTableColumnWidthMode.Content, CellPaddingX = 1 },
            },
            Content = prefix,
        };
        scene.Root.Add(markdown);
        await driver.StartAsync();
        var table = (TextTableRenderable)markdown.Children.Single();
        string separator = indentedCode ? "\n    |\n" : "\n---\n\n";
        string last = indentedCode ? "| a | b |" : "After";
        await driver.DispatchAsync(() => markdown.Content += separator + last);
        var frame = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);

        Assert.AreSame(table, markdown.Children[0]);
        CollectionAssert.AreEqual(new[] { MarkdownNodeKind.Table, indentedCode ? MarkdownNodeKind.Code : MarkdownNodeKind.Rule,
            MarkdownNodeKind.Paragraph }, nodes.Select(node => node.Kind).ToArray());
        Assert.AreEqual(prefix, nodes[0].Source);
        Assert.AreEqual(indentedCode ? "    |" : "---", nodes[1].Source);
        string middle = indentedCode ? "|" : new string('─', 60);
        Assert.AreEqual($"┌───┬───┐\n│ A │ B │\n├───┼───┤\n│   │   │\n└───┴───┘\n\n{middle}\n\n{last}", Frame(frame));
        CollectionAssert.AreEqual(new[] { (0, 5), (6, 1), (8, 1) }, markdown.Children.Select(node => (node.Bounds.Y, node.Bounds.Height)).ToArray());
        Assert.AreSame(table, scene.HitTest(new(2, 3)));
        if (indentedCode)
        {
            var code = (CodeRenderable)markdown.Children[1];
            Assert.AreEqual("|", code.Content);
            Assert.AreSame(code, scene.HitTest(new(0, 6)));
        }
        else Assert.IsInstanceOfType<BoxRenderable>(markdown.Children[1]);
    }

    [TestMethod]
    public async Task LinkedImageAltCellsUseEnclosingTargetWithoutPromotingBlockedLinks()
    {
        using RenderContext scene = new(64, 10);
        var markdown = new MarkdownRenderable(scene)
        {
            Content = """
                [![cover](https://img.test)](https://article.test)

                ![cover](https://img.test)

                [*![cover](https://img.test)*](javascript:blocked)
                """,
        };
        scene.Root.Add(markdown);
        var cells = (await scene.Render().Presentation)!;
        var children = markdown.Children;
        for (int i = 0; i < children.Count; i++)
        {
            int y = children[i].Bounds.Y;
            Assert.AreEqual("cover", cells.GetText(0, y, 5));
            Assert.AreSame(children[i], scene.HitTest(new(1, y)));
            string? url = i switch { 0 => "https://article.test", 1 => "https://img.test", _ => null };
            for (int x = 0; x < 5; x++) Assert.AreEqual(url, scene.GetLinkAt(new(x, y)));
        }
    }

    [TestMethod]
    public async Task ReplacementPublishesSelectionAndAllNotificationsOnlyAfterCommit()
    {
        using RenderContext scene = new(48, 15);
        const string before = "first\n\nold A\n\nold B\n\nthird";
        const string after = "first\n\nnew A\n\nnew B\n\nthird";
        var markdown = new MarkdownRenderable(scene);
        List<string> observed = [];
        var failed = new InvalidOperationException("renderer failed");
        var subscriberError = new InvalidOperationException("selection subscriber failed");
        bool reject = true, observing = false;
        Renderable? staged = null;
        IReadOnlyList<Renderable> original = [];
        markdown.Options = new()
        {
            RenderNode = (node, ctx) =>
            {
                if (node.Source == "new B" && reject)
                {
                    Assert.AreEqual(before, markdown.Content);
                    CollectionAssert.AreEqual(original.ToArray(), markdown.Children.ToArray());
                    throw failed;
                }
                var child = new TextRenderable(ctx.Context) { Content = node.Source, Focusable = node.Source == "old B" };
                if (node.Source == "new A") staged = child;
                child.LostFocus += (_, args) =>
                {
                    if (!observing || scene.IsOwnerTeardown) return;
                    Assert.AreEqual(FocusChangeReason.Disposed, args.Reason);
                    AssertCommitted();
                    observed.Add("focus loss");
                };
                child.AttachmentChanged += (_, change) =>
                {
                    if (!observing || scene.IsOwnerTeardown) return;
                    observed.Add($"{node.Source}:{change.Reason}");
                    AssertCommitted();
                };
                return child;
            },
        };
        markdown.Content = before;
        scene.Root.Add(markdown);
        await scene.Render().Presentation;
        original = markdown.Children;
        scene.Selection.Set(new(original[0], 0), new(original[^1], 5));
        original[2].Focus();
        Assert.AreEqual("first\nold A\nold B\nthird", scene.Selection.GetSelectedText());
        scene.Selection.Changed += SelectionChanged;
        observing = true;

        Assert.AreSame(failed, Assert.ThrowsExactly<InvalidOperationException>(() => markdown.Content = after));
        Assert.IsTrue(staged!.IsDisposed);
        Assert.IsEmpty(observed);
        Assert.AreEqual(before, markdown.Content);
        CollectionAssert.AreEqual(original.ToArray(), markdown.Children.ToArray());
        Assert.AreEqual("first\nold A\nold B\nthird", scene.Selection.GetSelectedText());
        Assert.AreSame(original[2], scene.Focused);

        reject = false;
        Exception? observedFailure = null;
        try { markdown.Content = after; }
        catch (Exception error) { observedFailure = error; }
        Assert.AreSame(subscriberError, observedFailure, observedFailure?.ToString());
        CollectionAssert.AreEqual(new[] { "selection", "focus loss", "old A:Disposed", "old B:Disposed", "new A:Inserted", "new B:Inserted" }, observed);
        AssertCommitted();
        Assert.IsTrue(original[1].IsDisposed && original[2].IsDisposed);
        Assert.IsNull(scene.Focused);
        Assert.AreEqual("first\nnew A\nnew B\nthird", scene.Selection.GetSelectedText());
        observing = false;
        scene.Selection.Changed -= SelectionChanged;
        markdown.Content = "retry";
        Assert.AreEqual("retry", ((TextRenderable)markdown.Children.Single()).PlainText);

        void SelectionChanged(object? sender, SelectionChangedEventArgs args)
        {
            observed.Add("selection");
            AssertCommitted();
            Assert.IsFalse(original[2].IsFocusEligible);
            Assert.AreEqual("first\nnew A\nnew B\nthird", args.SelectedText);
            Assert.ThrowsExactly<InvalidOperationException>(() => markdown.Content = "reentrant attempt");
            throw subscriberError;
        }

        void AssertCommitted()
        {
            Assert.AreEqual(after, markdown.Content);
            CollectionAssert.AreEqual(new[] { "first", "new A", "new B", "third" }, markdown.Children.Cast<TextRenderable>().Select(child => child.PlainText).ToArray());
            Assert.AreSame(original[0], markdown.Children[0]);
            Assert.AreSame(original[^1], markdown.Children[^1]);
            Assert.IsNull(original[1].Parent);
            Assert.IsNull(original[2].Parent);
        }
    }

    [TestMethod]
    public async Task CompletedIndentedCodeAndWrappedDefaultsKeepOwnedNativeContent()
    {
        using RenderContext scene = new(32, 12);
        int codeCalls = 0;
        CodeRenderable? wrappedCode = null;
        TextBufferView? applicationView = null;
        var markdown = new MarkdownRenderable(scene)
        {
            Options = new()
            {
                Streaming = true,
                RenderNode = (node, ctx) =>
                {
                    if (node.Kind != MarkdownNodeKind.Code) return null;
                    codeCalls++;
                    var code = (CodeRenderable)ctx.DefaultRender();
                    Assert.ThrowsExactly<InvalidOperationException>(() => _ = code.View);
                    var wrapper = new BoxRenderable(ctx.Context);
                    wrapper.Add(code);
                    wrappedCode = code;
                    return wrapper;
                },
                CodeBlockRenderers = new Dictionary<string, MarkdownNodeRenderer>
                {
                    ["application"] = (_, ctx) =>
                    {
                        var code = new CodeRenderable(ctx.Context) { Content = "application" };
                        applicationView = code.View;
                        return code;
                    },
                },
            },
            Content = "    indented",
        };
        scene.Root.Add(markdown);
        var indented = markdown.Children.Single();
        Assert.AreEqual(1, codeCalls);
        markdown.Content += "\n\ntail";
        Assert.AreSame(indented, markdown.Children[0]);
        Assert.AreEqual(1, codeCalls);
        Assert.ThrowsExactly<InvalidOperationException>(() => wrappedCode!.Content = "corrupted");
        Assert.ThrowsExactly<InvalidOperationException>(() => _ = wrappedCode!.View);
        Assert.AreEqual("indented", (await scene.Render().Presentation)!.GetText(0, 0, 8));

        // A caller's own CodeRenderable remains writable after transfer.
        markdown.Options = markdown.Options with { RenderNode = null };
        markdown.Content += "\n\n```application\nignored\n```";
        var custom = (CodeRenderable)markdown.Children[^1];
        Assert.AreSame(applicationView, custom.View);
        applicationView!.Document.Text = "changed";
        Assert.AreEqual("changed", custom.PlainText);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task NestedDefaultWrappersCannotLeaveOrRetireIndependently(bool retireDocumentInRecording)
    {
        using RenderContext scene = new(36, 12);
        var markdown = new MarkdownRenderable(scene);
        scene.Root.Add(markdown);
        BoxRenderable? outer = null, inner = null;
        CodeRenderable? fallback = null;
        TextRenderable? custom = null;
        bool insertionChecked = false;
        markdown.Options = new()
        {
            RenderNode = (_, ctx) =>
            {
                fallback = (CodeRenderable)ctx.DefaultRender();
                inner = new BoxRenderable(ctx.Context);
                inner.Add(fallback);
                custom = new TextRenderable(ctx.Context) { Content = "free" };
                inner.Add(custom);
                outer = new BoxRenderable(ctx.Context);
                outer.Add(inner);
                outer.AttachmentChanged += (_, change) =>
                {
                    if (change.Reason != AttachmentReason.Inserted) return;
                    Assert.ThrowsExactly<InvalidOperationException>(() => scene.Root.Add(inner!));
                    Assert.ThrowsExactly<InvalidOperationException>(() => inner!.Dispose());
                    insertionChecked = true;
                };
                return outer;
            },
        };
        markdown.Content = "```text\noriginal\n```";
        Assert.IsTrue(insertionChecked);
        Assert.ThrowsExactly<InvalidOperationException>(() => scene.Root.Add(inner!));
        Assert.ThrowsExactly<InvalidOperationException>(() => outer!.Remove(inner!));
        Assert.ThrowsExactly<InvalidOperationException>(() => inner!.Dispose());
        Assert.AreSame(outer, inner!.Parent);
        Assert.AreSame(inner, fallback!.Parent);
        inner.Opacity = 0.8f;
        custom!.Content = "movable";
        scene.Root.Add(custom);
        Assert.AreSame(scene.Root, custom.Parent);

        using var recorder = new BoxRenderable(scene) { Layout = new() { Height = 1 } };
        bool recordingChecked = false;
        Action<Renderable, RecordingSurface> checkRetirement = (_, surface) =>
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => surface.RequestRetirement(inner));
            Assert.ThrowsExactly<InvalidOperationException>(() => surface.RequestRetirement(fallback));
            recordingChecked = true;
            if (retireDocumentInRecording) surface.RequestRetirement(markdown);
        };
        recorder.BeforeRender += checkRetirement;
        scene.Root.Add(recorder);
        var frame = (await scene.Render().Presentation)!;
        recorder.BeforeRender -= checkRetirement;
        Assert.IsTrue(recordingChecked);
        if (!retireDocumentInRecording)
        {
            Assert.AreEqual("original", frame.GetText(0, 0, 8));
            Assert.AreSame(fallback, scene.HitTest(new(0, 0)));
            markdown.Dispose();
        }
        Assert.IsTrue(markdown.IsDisposed && outer!.IsDisposed && inner.IsDisposed && fallback.IsDisposed);
        Assert.IsFalse(custom.IsDisposed);
        frame = (await scene.Render().Presentation)!;
        StringAssert.Contains(frame.ToPlainText(), "movable");
        Assert.IsFalse(frame.ToPlainText().Contains("original", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task NestedMarkdownCannotOwnAnotherDocumentsDefault(bool wrapInInnerBlock)
    {
        using RenderContext scene = new(36, 12);
        MarkdownRenderable? nested = null;
        BoxRenderable? innerBlock = null;
        CodeRenderable? fallback = null;
        TextRenderable? staged = null;
        List<AttachmentReason> announcements = [];
        bool conflict = true;
        const string initial = "accepted";
        const string replacement = "staged\n\n```text\noriginal\n```";
        var markdown = new MarkdownRenderable(scene)
        {
            Options = new()
            {
                RenderNode = (node, ctx) =>
                {
                    if (node.Source == "staged")
                    {
                        staged = new TextRenderable(ctx.Context) { Content = "staged" };
                        staged.AttachmentChanged += (_, change) => announcements.Add(change.Reason);
                        return staged;
                    }
                    if (node.Kind != MarkdownNodeKind.Code) return null;

                    var code = (CodeRenderable)ctx.DefaultRender();
                    fallback = code;
                    code.AttachmentChanged += (_, change) => announcements.Add(change.Reason);
                    nested = new MarkdownRenderable(ctx.Context);
                    nested.AttachmentChanged += (_, change) => announcements.Add(change.Reason);
                    if (conflict)
                    {
                        nested.Options = new()
                        {
                            RenderNode = (_, inner) =>
                            {
                                if (!wrapInInnerBlock) return code;
                                innerBlock = new BoxRenderable(inner.Context);
                                innerBlock.AttachmentChanged += (_, change) => announcements.Add(change.Reason);
                                innerBlock.Add(code);
                                return innerBlock;
                            },
                        };
                        nested.Content = "internal block";
                        return nested;
                    }

                    // A custom wrapper can contain a default and an independent document.
                    nested.Content = "independent";
                    var wrapper = new BoxRenderable(ctx.Context);
                    wrapper.Add(code);
                    wrapper.Add(nested);
                    return wrapper;
                },
            },
            Content = initial,
        };
        scene.Root.Add(markdown);
        var accepted = markdown.Children.Single();
        var before = (await scene.Render().Presentation)!;
        Assert.AreSame(accepted, scene.HitTest(new(0, 0)));

        var rejection = Assert.ThrowsExactly<InvalidOperationException>(() => markdown.Content = replacement);
        StringAssert.Contains(rejection.Message, "belongs to its own render attempt");
        Assert.AreEqual(initial, markdown.Content);
        Assert.AreSame(accepted, markdown.Children.Single());
        Assert.IsEmpty(announcements);
        Assert.IsTrue(staged!.IsDisposed && fallback!.IsDisposed);
        // The detached inner document and its rejected custom result were never transferred.
        Assert.AreEqual("", nested!.Content);
        Assert.IsEmpty(nested.Children);
        if (wrapInInnerBlock) Assert.IsEmpty(innerBlock!.Children);
        innerBlock?.Dispose();
        nested.Dispose();
        var after = (await scene.Render().Presentation)!;
        Assert.AreEqual(before.ToPlainText(), after.ToPlainText());
        Assert.AreSame(accepted, scene.HitTest(new(0, 0)));

        conflict = false;
        markdown.Content = replacement;
        var recoveredFallback = fallback!;
        var recoveredNested = nested!;
        Assert.IsTrue(accepted.IsDisposed);
        recoveredNested.Content = "updated independently";
        var repaired = (await scene.Render().Presentation)!;
        Assert.AreEqual("original", repaired.GetText(0, recoveredFallback.Bounds.Y, 8));
        Assert.AreEqual("updated independently", repaired.GetText(0, recoveredNested.Bounds.Y, 21));
        Assert.AreSame(recoveredFallback, scene.HitTest(new(0, recoveredFallback.Bounds.Y)));
        recoveredNested.Content = "";
        _ = await scene.Render().Presentation;
        Assert.AreSame(recoveredFallback, scene.HitTest(new(0, recoveredFallback.Bounds.Y)));
        Assert.AreEqual(replacement, markdown.Content);
        markdown.Content = "retired";
        Assert.IsTrue(recoveredFallback.IsDisposed && recoveredNested.IsDisposed);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task AttachedMarkdownCannotAdoptAnotherAttemptsDefault(bool outerThrows, bool wrapped)
    {
        using RenderContext scene = new(38, 10);
        var inner = new MarkdownRenderable(scene) { Streaming = true, Content = "independent" };
        var outer = new MarkdownRenderable(scene);
        scene.Root.Add(inner);
        scene.Root.Add(outer);

        Renderable? fallback = null;
        BoxRenderable? wrapper = null;
        TextRenderable? replacement = null;
        InvalidOperationException? rejection = null;
        var hookFailure = new InvalidOperationException("outer callback failed");
        List<AttachmentReason> notices = [];
        outer.Options = new()
        {
            RenderNode = (node, ctx) =>
            {
                if (node.Kind != MarkdownNodeKind.Code) return null;
                var part = ctx.DefaultRender();
                fallback = part;
                part.AttachmentChanged += (_, change) => notices.Add(change.Reason);
                if (wrapped)
                {
                    wrapper = new BoxRenderable(ctx.Context);
                    wrapper.AttachmentChanged += (_, change) => notices.Add(change.Reason);
                    wrapper.Add(part);
                }

                try { inner.Options = inner.Options with { RenderNode = (_, _) => wrapper ?? part }; }
                catch (InvalidOperationException error) { rejection = error; }
                if (outerThrows) throw hookFailure;
                return replacement = new TextRenderable(ctx.Context) { Content = "custom result" };
            },
        };
        outer.Content = "accepted";
        _ = await scene.Render().Presentation;
        var beforeInner = inner.Children.Single();
        var beforeOuter = outer.Children.Single();
        var beforeOptions = inner.Options;
        const string source = "```text\nreserved source\n```";

        if (outerThrows) Assert.AreSame(hookFailure,
            Assert.ThrowsExactly<InvalidOperationException>(() => outer.Content = source));
        else outer.Content = source;

        Assert.IsNotNull(rejection);
        StringAssert.Contains(rejection.Message, "belongs to its own render attempt");
        Assert.IsTrue(fallback!.IsDisposed);
        Assert.IsEmpty(notices);
        Assert.AreSame(beforeOptions, inner.Options);
        Assert.AreEqual("independent", inner.Content);
        Assert.AreSame(beforeInner, inner.Children.Single());
        Assert.AreSame(outerThrows ? beforeOuter : replacement, outer.Children.Single());
        Assert.AreEqual(outerThrows ? "accepted" : source, outer.Content);
        if (wrapped)
        {
            Assert.IsEmpty(wrapper!.Children);
            wrapper.Dispose();
        }

        var frame = (await scene.Render().Presentation)!;
        Assert.AreEqual("independent", frame.GetText(0, 0, 11));
        Assert.AreSame(beforeInner, scene.HitTest(new(0, 0)));
        Assert.IsFalse(frame.ToPlainText().Contains("reserved source", StringComparison.Ordinal));
        inner.Content += "\n\nsecond";
        frame = (await scene.Render().Presentation)!;
        Assert.AreSame(beforeInner, inner.Children[0]);
        Assert.AreEqual("second", frame.GetText(0, inner.Children[1].Bounds.Y, 6));
    }

    [TestMethod]
    public async Task ProvisionalDefaultCanBeAssembledButNotPublishedOrDisposedOutsideItsAttempt()
    {
        using RenderContext scene = new(34, 10);
        using var detached = new MarkdownRenderable(scene);
        var owned = new BoxRenderable(scene);
        detached.Options = new() { RenderNode = (_, _) => owned };
        detached.Content = "detached composite";
        var hidden = new BoxRenderable(scene) { Visible = false };
        scene.Root.Add(hidden);
        var markdown = new MarkdownRenderable(scene);
        scene.Root.Add(markdown);
        BoxRenderable? wrapper = null;
        Renderable? fallback = null;
        markdown.Options = new()
        {
            RenderNode = (_, ctx) =>
            {
                var part = ctx.DefaultRender();
                fallback = part;
                Assert.ThrowsExactly<InvalidOperationException>(() => scene.Root.Add(part));
                Assert.ThrowsExactly<InvalidOperationException>(() => part.Dispose());
                using var first = new BoxRenderable(ctx.Context);
                first.Add(part);
                Assert.IsTrue(first.Remove(part));
                var inner = new BoxRenderable(ctx.Context);
                inner.Add(part);
                var result = new BoxRenderable(ctx.Context);
                result.Add(inner);
                Assert.ThrowsExactly<InvalidOperationException>(() => hidden.Add(result));
                Assert.ThrowsExactly<InvalidOperationException>(() => owned.Add(result));
                Assert.ThrowsExactly<InvalidOperationException>(() => result.Dispose());
                Assert.AreSame(inner, part.Parent);
                return wrapper = result;
            },
        };
        markdown.Content = "```text\nowned\n```";
        var frame = (await scene.Render().Presentation)!;
        Assert.AreSame(wrapper, markdown.Children.Single());
        Assert.AreEqual("owned", frame.GetText(0, fallback!.Bounds.Y, 5));
        Assert.AreSame(fallback, scene.HitTest(new(0, fallback.Bounds.Y)));
        Assert.IsEmpty(owned.Children);
        Assert.IsEmpty(hidden.Children);
        markdown.Dispose();
        Assert.IsTrue(wrapper!.IsDisposed && fallback.IsDisposed);
    }

    [TestMethod]
    public async Task NestedHookCannotPublishOrDisposeTheDefaultContainerWhileItIsBeingBuilt()
    {
        using RenderContext scene = new(34, 10);
        var peer = new MarkdownRenderable(scene) { Content = "peer" };
        var markdown = new MarkdownRenderable(scene);
        scene.Root.Add(peer);
        scene.Root.Add(markdown);
        var stable = peer.Children.Single();
        Renderable? first = null, second = null;
        markdown.Options = new()
        {
            CodeBlockRenderers = new Dictionary<string, MarkdownNodeRenderer>
            {
                ["text"] = (node, ctx) =>
                {
                    if (node.Text == "first") return first = ctx.DefaultRender();
                    var buildingQuote = first!.Parent!;
                    Assert.ThrowsExactly<InvalidOperationException>(() => scene.Root.Add(buildingQuote));
                    using var detached = new BoxRenderable(ctx.Context);
                    Assert.ThrowsExactly<InvalidOperationException>(() => detached.Add(buildingQuote));
                    Assert.ThrowsExactly<InvalidOperationException>(() => buildingQuote.Add(detached));
                    Assert.ThrowsExactly<InvalidOperationException>(() => peer.Options = peer.Options with
                    {
                        RenderNode = (_, _) => buildingQuote,
                    });
                    Assert.ThrowsExactly<InvalidOperationException>(buildingQuote.Dispose);
                    return second = ctx.DefaultRender();
                },
            },
        };
        markdown.Content = "> ```text\n> first\n> ```\n>\n> ```text\n> second\n> ```";
        var frame = (await scene.Render().Presentation)!;
        Assert.AreSame(stable, peer.Children.Single());
        Assert.AreEqual("peer", frame.GetText(0, 0, 4));
        var quote = markdown.Children.Single();
        Assert.AreSame(quote, first!.Parent);
        Assert.AreSame(quote, second!.Parent);
        Assert.AreEqual("first", frame.GetText(first.Bounds.X, first.Bounds.Y, 5));
        Assert.AreEqual("second", frame.GetText(second.Bounds.X, second.Bounds.Y, 6));
        markdown.Dispose();
        Assert.IsTrue(quote.IsDisposed && first.IsDisposed && second.IsDisposed);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task CandidateAcceptedDuringUnusedDefaultCleanupStaysWithItsNewParent(bool cleanupThrows, bool useComposite)
    {
        using RenderContext scene = new(40, 14);
        var markdown = new MarkdownRenderable(scene);
        Renderable destination = useComposite ? new MarkdownRenderable(scene) : new BoxRenderable(scene);
        var cleanupFailure = new InvalidOperationException("unused default cleanup failed");
        TextRenderable? candidate = null;
        TextRenderable? staged = null;
        bool reclaim = true;
        List<AttachmentReason> candidateNotices = [], stagedNotices = [];
        const string source = "staged\n\n> ```cleanup\n> ignored\n> ```";
        markdown.Options = new()
        {
            RenderNode = (node, ctx) =>
            {
                if (node.Source == "staged")
                {
                    staged = new TextRenderable(ctx.Context) { Content = node.Source };
                    staged.AttachmentChanged += (_, change) => stagedNotices.Add(change.Reason);
                    return staged;
                }
                if (node.Kind != MarkdownNodeKind.Quote) return null;
                _ = ctx.DefaultRender();
                candidate = new TextRenderable(ctx.Context) { Content = "owned elsewhere" };
                candidate.AttachmentChanged += (_, change) => candidateNotices.Add(change.Reason);
                return candidate;
            },
            CodeBlockRenderers = new Dictionary<string, MarkdownNodeRenderer>
            {
                ["cleanup"] = (_, ctx) => new CleanupRenderable(ctx.Context, () =>
                {
                    if (!reclaim) return;
                    if (destination is MarkdownRenderable peer)
                    {
                        peer.Options = new() { RenderNode = (_, _) => candidate };
                        peer.Content = "peer accepted";
                    }
                    else destination.Add(candidate!);
                    if (cleanupThrows) throw cleanupFailure;
                }),
            },
        };
        markdown.Content = "stable";
        scene.Root.Add(markdown);
        scene.Root.Add(destination);
        _ = await scene.Render().Presentation;
        var old = markdown.Children.Single();

        var rejection = Assert.ThrowsExactly<InvalidOperationException>(() => markdown.Content = source);
        if (cleanupThrows) Assert.AreSame(cleanupFailure, rejection);
        else StringAssert.Contains(rejection.Message, "detached, unowned");
        var preserved = candidate!;
        Assert.IsFalse(preserved.IsDisposed);
        Assert.AreSame(destination, preserved.Parent);
        Assert.AreSame(preserved, destination.Children.Single());
        CollectionAssert.AreEqual(new[] { AttachmentReason.Inserted }, candidateNotices);
        Assert.AreEqual("stable", markdown.Content);
        Assert.AreSame(old, markdown.Children.Single());
        Assert.IsTrue(staged!.IsDisposed);
        Assert.IsEmpty(stagedNotices);
        Assert.AreSame(old, scene.HitTest(new(0, 0)));

        var frame = (await scene.Render().Presentation)!;
        Assert.AreEqual("stable", frame.GetText(0, 0, 6));
        Assert.AreEqual("owned elsewhere", frame.GetText(0, preserved.Bounds.Y, 15));
        Assert.AreSame(preserved, scene.HitTest(new(0, preserved.Bounds.Y)));

        reclaim = false;
        markdown.Content = source;
        Assert.AreSame(candidate, markdown.Children[^1]);
        markdown.Dispose();
        Assert.IsTrue(candidate!.IsDisposed);
        Assert.IsFalse(preserved.IsDisposed);
        Assert.AreSame(preserved, destination.Children.Single());
        frame = (await scene.Render().Presentation)!;
        Assert.AreEqual("owned elsewhere", frame.GetText(0, preserved.Bounds.Y, 15));
        Assert.AreSame(preserved, scene.HitTest(new(0, preserved.Bounds.Y)));
    }

    [TestMethod]
    public async Task NativeStageRollbackKeepsOtherClaimedRootsPrivateDuringCleanup()
    {
        using RenderContext scene = new(40, 12);
        Renderable deep = scene.Root;
        for (int level = 1; level <= 253; level++)
        {
            var box = new BoxRenderable(scene);
            deep.Add(box);
            deep = box;
        }

        var destination = new BoxRenderable(scene);
        var sibling = new TextRenderable(scene) { Content = "unrelated" };
        destination.Add(sibling);
        scene.Root.Add(destination);
        Renderable? first = null, second = null;
        bool reject = true, cleaned = false;
        List<AttachmentReason> stagedNotices = [];
        const string before = "stable\n\nend", after = "stable\n\nnew A\n\nnew B\n\nend";
        var markdown = new MarkdownRenderable(scene);
        markdown.Options = new()
        {
            Streaming = true,
            RenderNode = (node, ctx) =>
            {
                if (!reject || node.Source is not ("new A" or "new B")) return null;
                if (node.Source == "new A")
                {
                    first = new CleanupRenderable(ctx.Context, () =>
                    {
                        Assert.AreEqual(before, markdown.Content);
                        Assert.IsNull(second!.Parent);
                        Assert.ThrowsExactly<InvalidOperationException>(() => destination.Add(second));
                        Assert.ThrowsExactly<InvalidOperationException>(second.Dispose);
                        cleaned = true;
                    }) { Layout = new() { Height = 1 } };
                    first.AttachmentChanged += (_, change) => stagedNotices.Add(change.Reason);
                    return first;
                }
                var tooDeep = new BoxRenderable(ctx.Context);
                tooDeep.Add(new TextRenderable(ctx.Context) { Content = node.Source });
                tooDeep.AttachmentChanged += (_, change) => stagedNotices.Add(change.Reason);
                return second = tooDeep;
            },
        };
        markdown.Content = before;
        deep.Add(markdown);
        var initial = (await scene.Render().Presentation)!;
        var old = markdown.Children.ToArray();
        scene.Selection.Set(new(old[0], 0), new(old[1], 3));
        int selectionChanges = 0;
        scene.Selection.Changed += (_, _) => selectionChanges++;

        var failure = Assert.ThrowsExactly<NativeException>(() => markdown.Content = after);
        Assert.AreEqual(Bbt.OpenTui.Interop.NativeConstants.OT_OBJECT_LIMIT, failure.Error.Status);
        StringAssert.Contains(failure.Message, "ot_scene_move_node");
        Assert.IsTrue(cleaned && first!.IsDisposed && second!.IsDisposed);
        Assert.IsEmpty(stagedNotices);
        Assert.AreEqual(0, selectionChanges);
        Assert.AreEqual(before, markdown.Content);
        CollectionAssert.AreEqual(old, markdown.Children.ToArray());
        Assert.AreSame(sibling, destination.Children.Single());
        var rolledBack = (await scene.Render().Presentation)!;
        Assert.AreEqual(initial.ToPlainText(), rolledBack.ToPlainText());
        Assert.AreSame(old[0], scene.HitTest(new(0, old[0].Bounds.Y)));

        reject = false;
        markdown.Content = after;
        var frame = (await scene.Render().Presentation)!;
        StringAssert.Contains(frame.ToPlainText(), "new B");
        Assert.AreSame(sibling, destination.Children.Single());
    }

    private sealed class CleanupRenderable(RenderContext scene, Action cleanup) : Renderable(scene)
    {
        protected override void DisposeResources() => cleanup();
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
