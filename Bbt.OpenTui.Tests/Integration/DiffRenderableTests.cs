using System.Collections.Immutable;
using System.Threading.Channels;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class DiffRenderableTests
{
    private static readonly Color Accent = Color.Rgb(54, 180, 209);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [TestMethod]
    public async Task UnifiedUsesFirstFileAndRemapsAcrossHunksAndNoNewlineMarkers()
    {
        await using HostedRuntimeDriver driver = new(42, 8);
        var scene = driver.Host.Context;
        var diff = new DiffRenderable(scene)
        {
            Patch = "diff --git a/old name b/new name\r\n" +
                "rename from old name\r\nrename to new name\r\n--- a/old name\r\n+++ b/new name\r\n" +
                "@@ -8,2 +10,2 @@ section\r\n same\r\n---payload\r\n+++payload\r\n" +
                "@@ -19 +32 @@\r\n-古い\r\n\\ No newline at end of file\r\n+界e\u0301👩‍💻\r\n\\ No newline at end of file\r\n" +
                "--- a/ignored\r\n+++ b/ignored\r\n@@ -0,0 +1 @@\r\n+ignored\r\n",
        };
        scene.Root.Add(diff);
        await driver.StartAsync();
        var frame = await driver.CaptureAsync();
        Assert.AreEqual("old name", diff.OldPath);
        Assert.AreEqual("new name", diff.NewPath);
        Assert.IsNull(diff.ParseError);
        StringAssert.StartsWith(frame.GetText(0, 0, 42), " 10   same");
        StringAssert.StartsWith(frame.GetText(0, 1, 42), "  9 - --payload");
        StringAssert.StartsWith(frame.GetText(0, 2, 42), " 11 + ++payload");
        StringAssert.StartsWith(frame.GetText(0, 3, 42), " 19 - 古い");
        Assert.AreEqual("界", frame[6, 4].Text);
        Assert.IsTrue(frame[7, 4].IsContinuation);
        Assert.AreEqual("e\u0301", frame[8, 4].Text);
        Assert.AreEqual("👩‍💻", frame[9, 4].Text);
        Assert.IsTrue(frame[10, 4].IsContinuation);
        Assert.AreEqual("", frame.GetText(0, 5, 42).TrimEnd());
        CollectionAssert.AreEqual(new[] { 0, 3 }, diff.GetHunkRowOffsets().ToArray());
        Assert.IsFalse(frame.ToPlainText().Contains("ignored", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task MalformedAndMetadataOnlyInputReplaceNativeContentAndHits()
    {
        await using HostedRuntimeDriver driver = new(56, 6);
        var scene = driver.Host.Context;
        using var diff = new DiffRenderable(scene) { View = DiffView.Split, Patch = "@@ -0,0 +1 @@\n+ready", Layout = new() { Height = 5 } };
        scene.Root.Add(diff);
        await driver.StartAsync();
        var oldCode = await driver.ReadAsync(() => scene.HitTest(new(35, 0)));
        Assert.IsInstanceOfType<CodeRenderable>(oldCode);

        string[] invalid = ["@@ -1,2 +1 @@\n-\u001B[31mO\0\n+N", "@@ -2147483647,2 +1 @@\n-N\n+M",
            "@@ -0 +1 @@\n-N\n+M", "@@ -1 +1 @@\n\\ No newline at end of file\n-N\n+M", "@@ -1 +1 @@\n-N\n+M\n+extra", "--- old\n@@ -1 +1 @@\n-N\n+M"];
        foreach (string patch in invalid)
        {
            await driver.DispatchAsync(() => diff.Patch = patch);
            await driver.RunUntilIdleAsync();
            Assert.IsNotNull(diff.ParseError, patch);
            var frame = await driver.CaptureAsync();
            StringAssert.StartsWith(frame.ToPlainText(), "Error parsing diff:");
            Assert.IsFalse(frame.ToPlainText().Contains("ready", StringComparison.Ordinal));
            if (patch == invalid[0]) StringAssert.Contains(frame.ToPlainText(), "-�[31mO�");
        }
        Assert.IsTrue(oldCode.IsDisposed);

        await driver.DispatchAsync(() => diff.Patch = "diff --git a/old b/new\nsimilarity index 100%\nrename from old\nrename to new\n");
        await driver.RunUntilIdleAsync();
        Assert.IsNull(diff.ParseError);
        Assert.AreEqual("old", diff.OldPath);
        Assert.AreEqual("new", diff.NewPath);
        Assert.AreEqual("", (await driver.CaptureAsync()).ToPlainText().Trim());
        Assert.AreSame(diff, await driver.ReadAsync(() => scene.HitTest(new(35, 0))));

        await driver.DispatchAsync(() => diff.Patch = "@@ -1 +0,0 @@\n-bye");
        await driver.RunUntilIdleAsync();
        StringAssert.Contains((await driver.CaptureAsync()).ToPlainText(), "1 - bye");
        await driver.DispatchAsync(diff.Dispose);
        await driver.RunUntilIdleAsync();
        Assert.AreNotSame(diff, await driver.ReadAsync(() => scene.HitTest(new(35, 0))));
    }

    [TestMethod]
    public async Task SplitAlignsNativeWrappedRowsOnFirstPaintResizeAndWheelScroll()
    {
        await using HostedRuntimeDriver driver = new(28, 4);
        var scene = driver.Host.Context;
        var diff = new DiffRenderable(scene)
        {
            View = DiffView.Split, WrapMode = WrapMode.Character, SyncScroll = true, Layout = new() { Height = 4 },
            Patch = "@@ -10,3 +20,4 @@\n-abcdefghijklmnopqrst\n+Ω\n+extra\n A\n B\n@@ -42 +82 @@\n-end\n+fin",
            Colors = new() { Added = new(Accent, Color.Rgb(30, 70, 30)), AddedSign = Color.White,
                Context = new(Content: Color.Rgb(34, 58, 74)) },
        };
        scene.Root.Add(diff);
        await driver.StartAsync();
        var frame = await driver.CaptureAsync();
        Assert.AreEqual("abcdefgh", frame.GetText(6, 0, 8));
        Assert.AreEqual("ijklmnop", frame.GetText(6, 1, 8));
        Assert.AreEqual("qrst", frame.GetText(6, 2, 4));
        Assert.AreEqual("", frame.GetText(0, 1, 6).TrimEnd());
        Assert.AreEqual("Ω", frame[20, 0].Text);
        Assert.AreEqual("", frame.GetText(14, 1, 14).TrimEnd());
        Assert.AreEqual("", frame.GetText(14, 2, 14).TrimEnd());
        Assert.AreEqual("extra", frame.GetText(20, 3, 5));
        Assert.AreEqual(Accent, frame[14, 0].Background);
        Assert.AreEqual(Color.White, frame[18, 0].Foreground);
        Assert.AreEqual(diff.Colors.Added.Content, frame[27, 0].Background);
        Assert.IsInstanceOfType<LineNumberRenderable>(await driver.ReadAsync(() => scene.HitTest(new(14, 1))));
        Assert.IsInstanceOfType<CodeRenderable>(await driver.ReadAsync(() => scene.HitTest(new(20, 1))));
        CollectionAssert.AreEqual(new[] { 0, 6 }, diff.GetHunkRowOffsets().ToArray());
        CollectionAssert.AreEqual(new[] { 0, 6 }, diff.GetHunkRowOffsets(DiffSide.Right).ToArray());

        // Input over the right gutter moves both native text views and their gutters.
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Scroll, 14, 1, scroll: ScrollDirection.Down, scrollDelta: 3));
        await driver.RunUntilIdleAsync();
        Assert.AreEqual((0d, 3d), diff.GetScrollOffset());
        Assert.AreEqual(diff.GetScrollOffset(), diff.GetScrollOffset(DiffSide.Right));
        frame = await driver.CaptureAsync();
        Assert.AreEqual("extra", frame.GetText(20, 0, 5));
        Assert.AreEqual("A", frame[6, 1].Text);
        Assert.AreEqual("A", frame[20, 1].Text);
        Assert.AreEqual(diff.Colors.Context.Content, frame[27, 1].Background);
        Assert.AreEqual(" 42 - end", frame.GetText(0, 3, 9));
        Assert.AreEqual(" 82 + fin", frame.GetText(14, 3, 9));
        Assert.AreEqual(0ul, (await driver.ReadAsync(driver.Host.GetNativeStats)).FrameWork.YogaSolves);

        await driver.ResizeAsync(68, 4);
        await driver.RunUntilIdleAsync();
        Assert.AreEqual((0d, 1d), diff.GetScrollOffset());
        Assert.AreEqual(diff.GetScrollOffset(), diff.GetScrollOffset(DiffSide.Right));
        CollectionAssert.AreEqual(new[] { 0, 4 }, diff.GetHunkRowOffsets().ToArray());
        CollectionAssert.AreEqual(new[] { 0, 4 }, diff.GetHunkRowOffsets(DiffSide.Right).ToArray());
        frame = await driver.CaptureAsync();
        Assert.AreEqual("A", frame[6, 1].Text);
        Assert.AreEqual("A", frame[40, 1].Text);

        await driver.DispatchAsync(() => { diff.SyncScroll = false; diff.ScrollTo(0, 0, DiffSide.Right); });
        Assert.AreEqual((0d, 1d), diff.GetScrollOffset());
        Assert.AreEqual((0d, 0d), diff.GetScrollOffset(DiffSide.Right));
    }

    [TestMethod]
    public async Task SplitSyncsHorizontalNativeOffsetsAndHidingGuttersKeepsColors()
    {
        await using HostedRuntimeDriver driver = new(30, 3);
        var scene = driver.Host.Context;
        var diff = new DiffRenderable(scene)
        {
            Patch = "@@ -1 +8 @@\n-abcdefghijklmnopqrstuvwxyz\n+ABCDEFGHIJKLMNOPQRSTUVWXYZ",
            View = DiffView.Split, SyncScroll = true, Layout = new() { Height = 2 },
        };
        scene.Root.Add(diff);
        await driver.StartAsync();
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Scroll, 6, 0, scroll: ScrollDirection.Right, scrollDelta: 2));
        await driver.RunUntilIdleAsync();
        var frame = await driver.CaptureAsync();
        Assert.AreEqual("cde", frame.GetText(5, 0, 3));
        Assert.AreEqual("CDE", frame.GetText(20, 0, 3));
        Assert.AreEqual((2d, 0d), diff.GetScrollOffset(DiffSide.Right));
        await driver.DispatchAsync(() => diff.ShowLineNumbers = false);
        await driver.RunUntilIdleAsync();
        frame = await driver.CaptureAsync();
        Assert.AreEqual("cde", frame.GetText(0, 0, 3));
        Assert.AreEqual(diff.Colors.Removed.Content, frame[0, 0].Background);
        Assert.AreEqual("CDE", frame.GetText(15, 0, 3));
        Assert.AreEqual(diff.Colors.Added.Content, frame[15, 0].Background);
    }

    [TestMethod]
    public async Task HighlightAndMultilineConcealPreservePatchNumbersAndCancelRetiredPanes()
    {
        await using HostedRuntimeDriver driver = new(30, 6);
        var scene = driver.Host.Context;
        using SyntaxStyle theme = SyntaxStyle.FromTheme([new(["token"], new(Accent, Attributes: TextAttributes.Bold))], scene.ResourceContext);
        var provider = new GatedHighlighter(scene.ResourceContext);
        using var diff = new DiffRenderable(scene)
        {
            View = DiffView.Split, WrapMode = WrapMode.Character, Conceal = true, Filetype = "example", Highlighter = provider, SyntaxStyle = theme,
            Patch = "@@ -1,3 +7,3 @@\n-abcdefghijklmnop\n-hidden\n+界e\u0301👩‍💻\n+shown\n Z", Layout = new() { Height = 6 },
        };
        scene.Root.Add(diff);
        await driver.StartAsync();
        Reply first = await provider.Next(), second = await provider.Next();
        Reply removed = first.Content.StartsWith('a') ? first : second;
        Reply added = ReferenceEquals(removed, first) ? second : first;
        var frame = await driver.CaptureAsync();
        Assert.AreEqual("Z", frame[5, 3].Text);
        Assert.AreEqual("Z", frame[20, 3].Text);

        removed.Result.SetResult([new(0, removed.Content.IndexOf('Z'), "conceal", ConcealLines: "")]);
        added.Result.SetResult([new(0, 7, "token")]);
        await diff.HighlightingDone.WaitAsync(Timeout);
        await driver.RunUntilIdleAsync();
        frame = await driver.CaptureAsync();
        Assert.AreEqual(" 1 -", frame.GetText(0, 0, 4));
        Assert.AreEqual(" 2 -", frame.GetText(0, 1, 4));
        Assert.AreEqual("Z", frame[5, 2].Text);
        Assert.AreEqual("Z", frame[20, 2].Text);
        Assert.AreEqual("界", frame[20, 0].Text);
        Assert.AreEqual(Accent, frame[20, 0].Foreground);
        Assert.AreEqual(TextAttributes.Bold, frame[23, 0].Attributes);
        Assert.IsTrue(frame[24, 0].IsContinuation);

        await driver.DispatchAsync(diff.RefreshHighlighting);
        Reply pendingA = await provider.Next(), pendingB = await provider.Next();
        Task pending = diff.HighlightingDone;
        await driver.DispatchAsync(() => { diff.View = DiffView.Unified; diff.Highlighter = null; });
        await pending.WaitAsync(Timeout);
        Assert.IsTrue(pendingA.Token.IsCancellationRequested && pendingB.Token.IsCancellationRequested);
        pendingA.Result.SetResult([new(0, pendingA.Content.Length, "conceal")]);
        pendingB.Result.SetResult([new(0, pendingB.Content.Length, "conceal")]);
        await driver.RunUntilIdleAsync();
        frame = await driver.CaptureAsync();
        Assert.AreEqual("abcdefghijklmnop", frame.GetText(5, 0, 16));
        Assert.AreEqual("界", frame[5, 2].Text);
        Assert.AreEqual(Color.White, frame[5, 2].Foreground);

        await driver.DispatchAsync(diff.Dispose);
        Assert.IsTrue(theme.IsLive);
    }

    private sealed record Reply(string Content, CancellationToken Token)
    {
        internal TaskCompletionSource<ImmutableArray<CodeHighlight>?> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class GatedHighlighter(ResourceContext owner) : ICodeHighlighter
    {
        private readonly Channel<Reply> requests = Channel.CreateUnbounded<Reply>();
        public ResourceContext ResourceContext => owner;
        public ValueTask<ImmutableArray<CodeHighlight>?> HighlightAsync(string content, string filetype, CancellationToken cancellationToken)
        {
            var reply = new Reply(content, cancellationToken);
            requests.Writer.TryWrite(reply);
            return new(reply.Result.Task);
        }
        internal Task<Reply> Next() => requests.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
    }
}
