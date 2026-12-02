using System.Collections.Immutable;
using System.Threading.Channels;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;
using Bbt.OpenTui.TreeSitter;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class CodeRenderableTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly Color Accent = Color.Rgb(55, 180, 205);
    private static readonly Color Paper = Color.Rgb(30, 50, 60);

    [TestMethod]
    public async Task StreamingKeepsTheLastStyledViewUntilTheLatestRealParseIsPresented()
    {
        bool writable = true;
        await using HostedRuntimeDriver driver = new(30, 5, output: SessionOutput.ToWriter(bytes => writable ? bytes.Length : 0),
            sceneMode: SceneTestMode.Retained);
        var scene = driver.Host.Context;
        await using TreeSitterClient client = new(scene.ResourceContext);
        using SyntaxStyle style = Theme(scene);
        var hooks = Channel.CreateUnbounded<HighlightReply>();
        const string first = "const a = 1;", second = first + "\nconst b = 2;", latest = second + "\nconst c = 3;";
        using CodeRenderable code = new(scene)
        {
            Content = first, Filetype = "typescript", SyntaxStyle = style, DrawUnstyledText = false, Streaming = true,
            OnHighlight = (captures, context, token) =>
            {
                var hook = new HighlightReply(context.Content, token, scene.ResourceContext.CheckAccess(), captures);
                hooks.Writer.TryWrite(hook);
                return new(hook.Result.Task);
            },
            Highlighter = client,
        };
        scene.Root.Add(code);
        await driver.StartAsync();
        HighlightReply initial = await Receive(hooks);
        Assert.IsTrue(initial.OnOwner);
        Assert.IsTrue(initial.Captures.Any(c => c.Group == "keyword" && first[c.Start..c.End] == "const"));
        Assert.IsTrue(await driver.ReadAsync(() => code.IsHighlighting));
        Assert.AreEqual(first, await driver.ReadAsync(() => code.PlainText), "The native view measures the gated initial source.");
        Assert.AreEqual("     ", (await driver.CaptureAsync()).GetText(0, 0, 5));
        initial.Result.SetResult(null);
        await code.HighlightingDone.WaitAsync(Timeout);
        await driver.RunUntilIdleAsync();
        Assert.AreEqual(Accent, (await driver.CaptureAsync())[0, 0].Foreground);

        Task stale = await driver.ReadAsync(() => { code.Content = second; return code.HighlightingDone; });
        HighlightReply superseded = await Receive(hooks);
        Assert.AreEqual(second, superseded.Content);
        var stillFirst = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.AreEqual(first, stillFirst.GetText(0, 0, first.Length));
        Assert.AreEqual(Accent, stillFirst[0, 0].Foreground);
        Assert.AreEqual("     ", stillFirst.GetText(0, 1, 5));
        Assert.AreEqual(1u, await driver.ReadAsync(() => code.LineCount));

        Task current = await driver.ReadAsync(() => { code.Content = latest; return code.HighlightingDone; });
        HighlightReply accepted = await Receive(hooks);
        Assert.AreEqual(latest, accepted.Content);
        await stale.WaitAsync(Timeout); // The old hook still hasn't returned.
        Assert.IsTrue(superseded.Token.IsCancellationRequested);
        superseded.Result.SetResult([new(0, second.Length, "conceal")]);
        Assert.AreEqual(first, await driver.ReadAsync(() => code.PlainText));

        try
        {
            await driver.DispatchAsync(() => writable = false);
            accepted.Result.SetResult(null);
            await current.WaitAsync(Timeout);
            await driver.AdvanceAsync();
            Assert.AreEqual(FrameStatus.Pending, (await driver.ReadAsync(() => driver.Attempts[^1])).Status);
            Assert.AreEqual(latest, await driver.ReadAsync(() => code.PlainText));
            Assert.AreEqual("     ", (await driver.CaptureAsync()).GetText(0, 2, 5), "Publication of text is not transport delivery.");
            Assert.IsFalse(await driver.ReadAsync(() => driver.Host.StartSelection(code, new(0, 0))),
                "The newly uploaded document cannot project selection against the previous frame.");
        }
        finally { await driver.DispatchAsync(() => { writable = true; scene.Session.NotifyWritable(); }); }
        await driver.RunUntilIdleAsync();
        var captured = await driver.CaptureAsync();
        Assert.AreEqual("const c = 3;", captured.GetText(0, 2, 12));
        Assert.AreEqual(Accent, captured[0, 2].Foreground);
        Assert.IsFalse(await driver.ReadAsync(() => code.IsHighlighting));
    }

    [TestMethod]
    public async Task EveryHighlightSettingSupersedesAnUndeliveredReply()
    {
        await using HostedRuntimeDriver driver = new(16, 3);
        var scene = driver.Host.Context;
        using SyntaxStyle first = Theme(scene);
        using SyntaxStyle second = SyntaxStyle.FromTheme([new(["base"], new(Paper))], scene.ResourceContext);
        var source = new GatedHighlighter(scene.ResourceContext);
        var replacement = new GatedHighlighter(scene.ResourceContext);
        using CodeRenderable code = new(scene) { Content = "old", Filetype = "ts", SyntaxStyle = first, Highlighter = source };
        scene.Root.Add(code);
        await driver.StartAsync();
        var request = await source.Next();
        Task pending = code.HighlightingDone;
        List<string> highlights = [], chunks = [];
        Action[] mutations = [
            () => code.Content = "new", () => code.Filetype = "tsx", () => code.SyntaxStyle = second,
            () => code.Conceal = false, () => code.DrawUnstyledText = false, () => code.Streaming = true,
            () => code.BaseHighlight = "base",
            () => code.OnHighlight = (_, context, _) => { highlights.Add(context.Content); return ValueTask.FromResult<ImmutableArray<CodeHighlight>?>([]); },
            () => code.OnChunks = (_, context, _) => { chunks.Add(context.Source.Content); return ValueTask.FromResult<StyledText?>(null); },
            () => code.Highlighter = replacement,
        ];
        foreach ((Action mutate, int index) in mutations.Select((mutate, index) => (mutate, index)))
        {
            Task superseded = pending;
            pending = await driver.ReadAsync(() => { mutate(); return code.HighlightingDone; });
            var next = await (index == mutations.Length - 1 ? replacement : source).Next();
            Assert.IsFalse(next.OnOwner, "The provider starts off the UI owner.");
            await superseded.WaitAsync(Timeout);
            Assert.IsTrue(request.Token.IsCancellationRequested);
            Assert.AreNotSame(superseded, pending);
            request.Result.SetResult([new(0, request.Content.Length, "conceal")]);
            request = next;
        }
        Assert.AreEqual("new", request.Content);
        Assert.IsFalse(request.Token.IsCancellationRequested);
        await driver.RunUntilIdleAsync();
        Assert.AreEqual("   ", (await driver.CaptureAsync()).GetText(0, 0, 3));
        request.Result.SetResult([]);
        await pending.WaitAsync(Timeout);
        await driver.RunUntilIdleAsync();
        var frame = await driver.CaptureAsync();
        Assert.AreEqual("new", frame.GetText(0, 0, 3));
        Assert.AreEqual(Paper, frame[0, 0].Foreground);
        CollectionAssert.AreEqual(new[] { "new" }, highlights);
        CollectionAssert.AreEqual(new[] { "new" }, chunks);
    }

    [TestMethod]
    public async Task HooksKeepGraphemesStylesLinksAndSelectionInTheNativeView()
    {
        await using HostedRuntimeDriver driver = new(6, 8);
        var scene = driver.Host.Context;
        const string content = "界e\u0301👩‍💻z\nnext", link = "https://opentui.com/code";
        using SyntaxStyle style = SyntaxStyle.FromTheme([
            new(["base"], new(Paper, Attributes: TextAttributes.Italic)),
            new(["mark"], new(Accent, Attributes: TextAttributes.Bold)),
            new(["mark.accent"], new(ClearAttributes: TextAttributes.Italic)),
        ], scene.ResourceContext);
        var source = new GatedHighlighter(scene.ResourceContext);
        CodeChunkContext? chunkContext = null;
        bool highlightOwner = false, chunksOwner = false;
        using CodeRenderable code = new(scene)
        {
            Content = content, Filetype = "example", SyntaxStyle = style, BaseHighlight = "base", WrapMode = WrapMode.Character,
            OnHighlight = (captures, _, _) =>
            {
                highlightOwner = scene.ResourceContext.CheckAccess();
                return ValueTask.FromResult<ImmutableArray<CodeHighlight>?>(captures.Add(new(2, 3, "mark.accent")));
            },
            OnChunks = (text, context, _) =>
            {
                chunksOwner = scene.ResourceContext.CheckAccess();
                chunkContext = context;
                return ValueTask.FromResult<StyledText?>(new StyledText(text.Chunks.Select(chunk =>
                    chunk.Text == "👩‍💻" ? StyledText.Link(link, chunk) : chunk)));
            },
            Highlighter = source,
        };
        scene.Root.Add(code);
        using TextRenderable plain = new(scene) { Content = content, WrapMode = WrapMode.Character };
        scene.Root.Add(plain);
        await driver.StartAsync();
        // A combining mark and the middle of the emoji both snap to whole source elements.
        (await source.Next()).Result.SetResult([new(2, 3, "mark"), new(4, 5, "mark.variant"), new(5, 5, "ignored")]);
        await code.HighlightingDone.WaitAsync(Timeout);
        await driver.RunUntilIdleAsync();
        Assert.IsTrue(highlightOwner && chunksOwner);
        Assert.IsNotNull(chunkContext);
        Assert.AreEqual(content, chunkContext.Source.Content);
        CollectionAssert.AreEqual(new CodeSourceRange[] { new(0, 1), new(1, 3), new(3, 8), new(8, 14) }, chunkContext.SourceRanges.ToArray());
        var frame = await driver.CaptureAsync();
        Assert.AreEqual("e\u0301", frame[2, 0].Text);
        Assert.AreEqual(Accent, frame[2, 0].Foreground);
        Assert.AreEqual(TextAttributes.Bold, frame[2, 0].Attributes);
        Assert.AreEqual("👩‍💻", frame[3, 0].Text);
        Assert.IsTrue(frame[4, 0].IsContinuation);
        Assert.AreEqual(link, await driver.ReadAsync(() => scene.GetLinkAt(new(3, 0))));
        CollectionAssert.AreEqual(plain.GetLogicalLineInfo().ToArray(), code.GetLogicalLineInfo().ToArray());
        CollectionAssert.AreEqual(plain.GetLineSources(0, 3).ToArray(), code.GetLineSources(0, 3).ToArray());
        await driver.DispatchAsync(() =>
        {
            Assert.AreSame(code, scene.HitTest(new(3, 0)));
            Assert.IsTrue(driver.Host.StartSelection(code, new(0, 0)));
            driver.Host.UpdateSelection(new(4, 0), finishDragging: true);
        });
        await driver.RunUntilIdleAsync();
        Assert.AreEqual("界e\u0301👩‍💻", code.GetSelectedText());
        Assert.AreEqual(code.SelectionBackground, (await driver.CaptureAsync())[3, 0].Background);
    }

    [TestMethod]
    public async Task PackagedMarkdownConcealAndInjectionUseTheRenderedNativeDocument()
    {
        await using HostedRuntimeDriver driver = new(30, 10);
        var scene = driver.Host.Context;
        await using TreeSitterClient client = new(scene.ResourceContext);
        using SyntaxStyle style = Theme(scene);
        const string content = "# Title\n\n**bold**\n\n```ts\nconst x = 42;\n```";
        using CodeRenderable code = new(scene) { Content = content, Filetype = "markdown", SyntaxStyle = style, Highlighter = client };
        scene.Root.Add(code);
        await driver.StartAsync();
        await code.HighlightingDone.WaitAsync(Timeout);
        await driver.RunUntilIdleAsync();
        string rendered = code.PlainText;
        Assert.AreEqual(content, code.Content);
        StringAssert.StartsWith(rendered, "Title\n\n");
        StringAssert.Contains(rendered, "bold");
        Assert.DoesNotContain("**", rendered);
        int row = Array.FindIndex(rendered.Split('\n'), line => line.StartsWith("const", StringComparison.Ordinal));
        Assert.IsGreaterThanOrEqualTo(0, row);
        Assert.AreEqual(Accent, (await driver.CaptureAsync())[0, row].Foreground);
        CollectionAssert.AreEqual(Enumerable.Range(0, (int)code.LineCount).Select(i => (uint)i).ToArray(), code.GetLineSources(0, 10).ToArray());
        await driver.DispatchAsync(() => code.Conceal = false);
        await code.HighlightingDone.WaitAsync(Timeout);
        await driver.RunUntilIdleAsync();
        Assert.AreEqual(content, code.PlainText);
        Assert.AreEqual("# Title", (await driver.CaptureAsync()).GetText(0, 0, 7));
        Assert.AreEqual(Accent, (await driver.CaptureAsync())[0, 5].Foreground);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ReentrantHookCannotPublishOrEnterTheNextStageOfItsOldSnapshot(bool reenterInChunks)
    {
        await using HostedRuntimeDriver driver = new(12, 3);
        var scene = driver.Host.Context;
        using SyntaxStyle style = Theme(scene);
        var source = new GatedHighlighter(scene.ResourceContext);
        using CodeRenderable code = new(scene)
        {
            Content = "old", Filetype = "example", SyntaxStyle = style, DrawUnstyledText = false,
        };
        var chunks = new List<string>();
        code.OnHighlight = (captures, context, _) =>
        {
            if (!reenterInChunks && context.Content == "old")
            {
                code.Content = "new";
                return ValueTask.FromResult<ImmutableArray<CodeHighlight>?>([new(0, 3, "conceal")]);
            }
            return ValueTask.FromResult<ImmutableArray<CodeHighlight>?>(captures);
        };
        code.OnChunks = (text, context, _) =>
        {
            chunks.Add(context.Source.Content);
            if (reenterInChunks && context.Source.Content == "old")
            {
                code.Content = "new";
                return ValueTask.FromResult<StyledText?>(new StyledText("BAD"));
            }
            return ValueTask.FromResult<StyledText?>(text);
        };
        code.Highlighter = source;
        scene.Root.Add(code);
        await driver.StartAsync();
        var old = await source.Next();
        Task previous = code.HighlightingDone;
        old.Result.SetResult([new(0, 3, "keyword")]);
        var next = await source.Next();
        Assert.AreEqual("new", next.Content);
        Assert.IsTrue(old.Token.IsCancellationRequested);
        await previous.WaitAsync(Timeout);
        await driver.RunUntilIdleAsync();
        Assert.AreEqual("   ", (await driver.CaptureAsync()).GetText(0, 0, 3));
        next.Result.SetResult([new(0, 3, "keyword")]);
        await code.HighlightingDone.WaitAsync(Timeout);
        await driver.RunUntilIdleAsync();
        var frame = await driver.CaptureAsync();
        Assert.AreEqual("new", frame.GetText(0, 0, 3));
        Assert.AreEqual(Accent, frame[0, 0].Foreground);
        CollectionAssert.AreEqual(reenterInChunks ? new[] { "old", "new" } : new[] { "new" }, chunks);
    }

    [TestMethod]
    public async Task ClearFallbackAndRejectedInputsLeaveNoStalePaint()
    {
        await using HostedRuntimeDriver driver = new(16, 3);
        var scene = driver.Host.Context;
        var source = new GatedHighlighter(scene.ResourceContext);
        using ResourceContext foreign = new();
        await using TreeSitterClient foreignClient = new(foreign);
        using SyntaxStyle foreignStyle = new(foreign);
        using SyntaxStyle retired = new(scene.ResourceContext);
        retired.Dispose();
        using CodeRenderable code = new(scene)
        {
            Content = "plain", Filetype = "example", DrawUnstyledText = false, Foreground = Paper,
        };
        scene.Root.Add(code);
        await driver.StartAsync();
        Assert.AreEqual(Paper, (await driver.CaptureAsync())[0, 0].Foreground);
        Assert.AreEqual("plain", (await driver.CaptureAsync()).GetText(0, 0, 5), "No provider draws plain text immediately.");
        Assert.IsTrue(code.HighlightingDone.IsCompletedSuccessfully);
        await driver.DispatchAsync(() => code.Highlighter = source);
        var request = await source.Next();
        Task old = code.HighlightingDone;
        await driver.DispatchAsync(() =>
        {
            Assert.ThrowsExactly<ArgumentException>(() => code.Highlighter = foreignClient);
            Assert.ThrowsExactly<NativeHandleException>(() => code.SyntaxStyle = foreignStyle);
            Assert.ThrowsExactly<ObjectDisposedException>(() => code.SyntaxStyle = retired);
            Assert.ThrowsExactly<System.Text.EncoderFallbackException>(() => code.Content = "\uD800");
            Assert.AreSame(source, code.Highlighter);
            Assert.AreSame(old, code.HighlightingDone);
            Assert.IsFalse(request.Token.IsCancellationRequested);
        });
        var callback = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registered = request.Token.Register(() => callback.TrySetResult(scene.ResourceContext.CheckAccess()));
        await driver.DispatchAsync(() => code.Content = "");
        await old.WaitAsync(Timeout);
        Assert.IsFalse(await callback.Task.WaitAsync(Timeout), "A cancellation listener must not run inside owner mutation.");
        request.Result.SetException(new InvalidOperationException("A late uncooperative failure"));
        await driver.RunUntilIdleAsync();
        Assert.AreEqual("     ", (await driver.CaptureAsync()).GetText(0, 0, 5));

        await driver.DispatchAsync(() => { code.DrawUnstyledText = true; code.Content = "unknown"; });
        request = await source.Next();
        await driver.RunUntilIdleAsync();
        Assert.AreEqual("unknown", (await driver.CaptureAsync()).GetText(0, 0, 7));
        request.Result.SetResult(null);
        await code.HighlightingDone.WaitAsync(Timeout);
        Assert.AreEqual("unknown", code.PlainText);

        await driver.DispatchAsync(() => code.OnChunks = (_, _, _) => throw new InvalidOperationException("Bad hook"));
        (await source.Next()).Result.SetResult([]);
        await code.HighlightingDone.WaitAsync(Timeout);
        await driver.DispatchAsync(() => { code.Filetype = null; code.Content = "fallback"; });
        await driver.RunUntilIdleAsync();
        Assert.AreEqual("fallback", (await driver.CaptureAsync()).GetText(0, 0, 8));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RetiringTheNodeOrOwnerCancelsAnOutstandingChunksHook(bool closeOwner)
    {
        await using HostedRuntimeDriver driver = new(18, 3);
        var scene = driver.Host.Context;
        var source = new GatedHighlighter(scene.ResourceContext);
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var completion = new TaskCompletionSource<StyledText?>(TaskCreationOptions.RunContinuationsAsynchronously);
        CodeRenderable code = new(scene, "replaceable")
        {
            Content = "old", Filetype = "example", DrawUnstyledText = false,
            OnChunks = (_, _, token) => { entered.TrySetResult(token); return new(completion.Task); },
            Highlighter = source,
        };
        scene.Root.Add(code);
        await driver.StartAsync();
        var pending = code.HighlightingDone;
        (await source.Next()).Result.SetResult([]);
        CancellationToken canceled = await entered.Task.WaitAsync(Timeout);
        if (closeOwner) await driver.DisposeAsync();
        else await driver.DispatchAsync(() =>
        {
            code.Dispose();
            scene.Root.Add(new CodeRenderable(scene, "replaceable") { Content = "replacement" });
        });
        await pending.WaitAsync(Timeout);
        Assert.IsTrue(canceled.IsCancellationRequested);
        completion.SetResult(new StyledText("STALE"));
        Assert.IsTrue(code.IsDisposed);
        if (!closeOwner)
        {
            await driver.RunUntilIdleAsync();
            Assert.AreEqual("replacement", (await driver.CaptureAsync()).GetText(0, 0, 11));
        }
    }

    [TestMethod]
    public async Task ReplacingTheFiletypeWhileChunksArePendingKeepsTheLastSettledFallback()
    {
        await using HostedRuntimeDriver driver = new(18, 3);
        var scene = driver.Host.Context;
        var source = new GatedHighlighter(scene.ResourceContext);
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = new TaskCompletionSource<StyledText?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using CodeRenderable code = new(scene)
        {
            Content = "plain", Filetype = "example", DrawUnstyledText = false, Streaming = true,
            OnChunks = (_, _, token) => { entered.TrySetResult(token); return new(late.Task); },
            Highlighter = source,
        };
        scene.Root.Add(code);
        (await source.Next()).Result.SetResult(null);
        await code.HighlightingDone.WaitAsync(Timeout);
        await driver.StartAsync();

        Task pending = await driver.ReadAsync(() => { code.Content = "appended"; return code.HighlightingDone; });
        (await source.Next()).Result.SetResult([]);
        var token = await entered.Task.WaitAsync(Timeout);
        await driver.RunUntilIdleAsync();
        Assert.AreEqual("plain   ", (await driver.CaptureAsync()).GetText(0, 0, 8));
        await driver.DispatchAsync(() => code.Filetype = null);
        await pending.WaitAsync(Timeout);
        Assert.IsTrue(token.IsCancellationRequested);
        late.SetResult(new StyledText("STALE"));
        await driver.RunUntilIdleAsync();
        Assert.AreEqual("appended", (await driver.CaptureAsync()).GetText(0, 0, 8));
    }

    [TestMethod]
    public async Task CulledStreamingUpdateMeasuresNewNativeRowsWithoutPaintingThePreview()
    {
        await using HostedRuntimeDriver driver = new(22, 5);
        var scene = driver.Host.Context;
        using SyntaxStyle style = Theme(scene);
        var source = new GatedHighlighter(scene.ResourceContext);
        var scroll = new ScrollBoxRenderable(scene) { Layout = new() { Height = 4 } };
        scene.Root.Add(scroll);
        // The pinned native scene only enables culling for containers with at least 16 children.
        for (int row = 0; row < 16; row++) scroll.Add(new BoxRenderable(scene) { Layout = new() { Height = 1, FlexShrink = 0 } });
        var code = new CodeRenderable(scene)
        {
            Content = "old", Filetype = "example", Streaming = true, DrawUnstyledText = false, SyntaxStyle = style,
            Highlighter = source,
        };
        scroll.Add(code);
        (await source.Next()).Result.SetResult([new(0, 3, "keyword")]);
        await code.HighlightingDone.WaitAsync(Timeout);
        await driver.StartAsync();
        Assert.AreEqual(17, scroll.ScrollHeight);
        await driver.DispatchAsync(() => code.Content += "\nnew\nmore");
        var append = await source.Next();
        await driver.RunUntilIdleAsync();
        Assert.AreEqual(19, scroll.ScrollHeight, "The native scroll container measures the new source while code is culled.");
        await driver.DispatchAsync(() => scroll.ScrollTo(int.MaxValue));
        await driver.RunUntilIdleAsync();
        Assert.AreEqual("   ", (await driver.CaptureAsync()).GetText(0, 2, 3));
        append.Result.SetResult([new(4, 7, "keyword")]);
        await code.HighlightingDone.WaitAsync(Timeout);
        await driver.RunUntilIdleAsync();
        var frame = await driver.CaptureAsync();
        Assert.AreEqual("new", frame.GetText(0, 2, 3));
        Assert.AreEqual(Accent, frame[0, 2].Foreground);
    }

    private static SyntaxStyle Theme(RenderContext scene) => SyntaxStyle.FromTheme([new(["keyword"], new(Accent))], scene.ResourceContext);

    private static Task<T> Receive<T>(Channel<T> channel) => channel.Reader.ReadAsync().AsTask().WaitAsync(Timeout);

    private sealed record HighlightReply(string Content, CancellationToken Token, bool OnOwner, ImmutableArray<CodeHighlight> Captures = default)
    {
        internal TaskCompletionSource<ImmutableArray<CodeHighlight>?> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class GatedHighlighter(ResourceContext owner) : ICodeHighlighter
    {
        private readonly Channel<HighlightReply> requests = Channel.CreateUnbounded<HighlightReply>();
        public ResourceContext ResourceContext => owner;
        public ValueTask<ImmutableArray<CodeHighlight>?> HighlightAsync(string content, string filetype, CancellationToken cancellationToken)
        {
            var reply = new HighlightReply(content, cancellationToken, owner.CheckAccess());
            requests.Writer.TryWrite(reply);
            return new(reply.Result.Task); // Deliberately allows late replies after cancellation.
        }
        internal Task<HighlightReply> Next() => Receive(requests);
    }
}
