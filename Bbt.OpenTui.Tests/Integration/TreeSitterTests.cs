using System.Security.Cryptography;
using System.Text.Json;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Text;
using Bbt.OpenTui.TreeSitter;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class TreeSitterTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);

    [TestMethod]
    public async Task DefaultQueriesMatchPinnedUpstreamWorkerSnapshots()
    {
        await using TestRenderer test = await TestRenderer.CreateAsync();
        ResourceContext owner = test.Renderer.Context.ResourceContext;
        await using TreeSitterClient client = new(owner);
        using JsonDocument fixtures = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures/tree-sitter-opentui-0.8.4.json")));
        foreach (JsonElement fixture in fixtures.RootElement.EnumerateArray())
        {
            string source = fixture.GetProperty("source").GetString()!;
            string fileType = fixture.GetProperty("filetype").GetString()!;
            TreeSitterHighlight actual = await client.HighlightAsync(source, fileType, _ => Assert.IsTrue(owner.CheckAccess())).WaitAsync(Deadline);
            Assert.IsTrue(actual.HasParser, fileType);
            TreeSitterCapture[] expected = fixture.GetProperty("captures").EnumerateArray().Select(row => ReadCapture(row, source.Length)).ToArray();
            CollectionAssert.AreEqual(expected, actual.Captures.ToArray(), $"{fileType}: {source}");
        }
    }

    private static TreeSitterCapture ReadCapture(JsonElement row, int length)
    {
        JsonElement meta = row.GetArrayLength() == 4 ? row[3] : default;
        string? Read(string key) => meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty(key, out JsonElement value) ? value.GetString() : null;
        bool containsInjection = meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty("containsInjection", out JsonElement contains) && contains.GetBoolean();
        // The pinned WASM worker exposes its synthetic EOF LF in one capture. The client
        // always returns offsets safe to use against the original .NET snapshot.
        return new(Math.Min(length, row[0].GetInt32()), Math.Min(length, row[1].GetInt32()), row[2].GetString()!,
            Read("injectionLang"), containsInjection, Read("conceal"), Read("concealLines"));
    }

    [TestMethod]
    public async Task IncrementalUnicodeEditsAndLanguageChangesMatchFreshParsesAndPaintOnOwner()
    {
        await using TestRenderer test = await TestRenderer.CreateAsync(new() { Width = 30, Height = 3 });
        var context = test.Renderer.Context;
        ResourceContext owner = context.ResourceContext;
        await using TreeSitterClient client = new(owner);
        using TextBuffer buffer = new(owner);
        using TextBufferView view = buffer.CreateView();
        using SyntaxStyle theme = new(owner);
        using TextBufferRenderable node = new(context, view);
        Color green = Color.Rgb(0, 240, 0);
        TextHighlightStyle keyword = theme.Register("keyword", new(green));
        await test.DispatchAsync(() => { buffer.SetSyntaxStyle(theme); context.Root.Add(node); });

        const string before = "const message = \"👩界\";\nlet old = 1;";
        const string after = "const message = \"👨é\";\nlet newer = 42;";
        List<long> versions = [];
        void Apply(TreeSitterHighlight snapshot)
        {
            Assert.IsTrue(owner.CheckAccess());
            versions.Add(snapshot.Version!.Value);
            buffer.Text = snapshot.Text;
            TreeSitterCapture first = snapshot.Captures.First(capture => capture.Group == "keyword");
            buffer.AddHighlight(buffer.Utf16ToDisplayOffset(first.Start), buffer.Utf16ToDisplayOffset(first.End), keyword);
        }

        Task<TreeSitterHighlight> first = client.UpdateDocumentAsync(1, 1, before, "doc.ts", Apply);
        Task<TreeSitterHighlight> second = client.UpdateDocumentAsync(1, 2, after, ".ts", Apply);
        Assert.IsFalse((await first.WaitAsync(Deadline)).UsedPreviousTree);
        TreeSitterHighlight edited = await second.WaitAsync(Deadline);
        Assert.IsTrue(edited.UsedPreviousTree);
        Assert.AreEqual(2L, edited.Version);
        Assert.AreEqual(after, edited.Text);
        CollectionAssert.AreEqual(new long[] { 1, 2 }, versions);
        TreeSitterHighlight fresh = await client.HighlightAsync(after, "typescript");
        CollectionAssert.AreEqual(fresh.Captures.ToArray(), edited.Captures.ToArray());
        Assert.IsTrue(edited.Captures.Any(c => c.Group == "number" && after[c.Start..c.End] == "42"));
        var frame = await test.RenderOnceAsync();
        Assert.AreEqual("const", frame.GetText(0, 0, 5));
        Assert.AreEqual(green, frame[0, 0].Foreground);

        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => client.UpdateDocumentAsync(1, 2, before, "typescript"));
        Assert.IsFalse((await client.UpdateDocumentAsync(1, 3, "const changed = 3;", "zig")).UsedPreviousTree);
        Assert.IsTrue(await client.CloseDocumentAsync(1));
        Assert.IsFalse(await client.CloseDocumentAsync(1));
        Assert.IsFalse((await client.UpdateDocumentAsync(1, 1, before, "typescript")).UsedPreviousTree);
        Assert.AreEqual(before, (await first).Text);

        const string markdown = "# 👩\n\n```ts\nconst n = 1;\n```";
        const string changed = "# 👨\n\n```tsx\nconst View = <Tag/>;\n```\n";
        await client.UpdateDocumentAsync(2, 1, markdown, "markdown");
        TreeSitterHighlight incrementalMarkdown = await client.UpdateDocumentAsync(2, 2, changed, "markdown");
        Assert.IsTrue(incrementalMarkdown.UsedPreviousTree);
        CollectionAssert.AreEqual((await client.HighlightAsync(changed, "markdown")).Captures.ToArray(), incrementalMarkdown.Captures.ToArray());
        Assert.IsTrue(incrementalMarkdown.Captures.Any(c => c.InjectionLanguage == "typescriptreact" && c.Group == "tag"));
    }

    [TestMethod]
    [DataRow("request")]
    [DataRow("dispose")]
    [DataRow("lifetime")]
    public async Task CancellationAndDisposalSuppressQueuedOwnerDeliveryWithoutJoiningOwner(string ending)
    {
        await using TestRenderer test = await TestRenderer.CreateAsync();
        ResourceContext owner = test.Renderer.Context.ResourceContext;
        using CancellationTokenSource lifetime = new();
        await using TreeSitterClient client = new(owner, lifetime.Token);
        using CancellationTokenSource cancellation = new();
        using ManualResetEventSlim release = new();
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task blocked = owner.InvokeAsync(() =>
        {
            entered.SetResult();
            Assert.IsTrue(release.Wait(Deadline));
        });
        int deliveries = 0;
        try
        {
            await entered.Task.WaitAsync(Deadline);
            Task<TreeSitterHighlight> highlighting = client.UpdateDocumentAsync(7, 1, "const a = 5;", "ts", _ => deliveries++, cancellation.Token);
            // This worker-only operation is admitted after parsing and queuing delivery.
            // Its completion while the owner is held also proves the parser lane is independent.
            Assert.AreEqual("typescriptreact", await client.ResolveFileTypeAsync("src/example.tsx").WaitAsync(Deadline));
            Assert.IsFalse(highlighting.IsCompleted);
            switch (ending)
            {
                case "request": cancellation.Cancel(); break;
                case "dispose": await client.DisposeAsync().AsTask().WaitAsync(Deadline); break;
                case "lifetime": lifetime.Cancel(); break;
            }
            await Assert.ThrowsAsync<OperationCanceledException>(() => highlighting.WaitAsync(Deadline));
        }
        finally { release.Set(); await blocked; }

        await test.DispatchAsync(() => Assert.AreEqual(0, deliveries));
        if (ending != "request")
            await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => client.ResolveFileTypeAsync("ts"));
        else
        {
            await Assert.ThrowsAsync<OperationCanceledException>(() => client.UpdateDocumentAsync(7, 2, "const skipped = 6;", "ts", cancellationToken: cancellation.Token));
            Assert.IsTrue((await client.UpdateDocumentAsync(7, 2, "const b = 5;", "ts")).UsedPreviousTree);
        }
    }

    [TestMethod]
    public async Task OwnerCallbackCanReenterAndItsFailuresDoNotStopTheParser()
    {
        await using TestRenderer test = await TestRenderer.CreateAsync();
        ResourceContext owner = test.Renderer.Context.ResourceContext;
        await using TreeSitterClient client = new(owner);
        Task<TreeSitterHighlight>? followup = null;
        FormatException failure = new("application callback");
        Task<TreeSitterHighlight> first = client.HighlightAsync("const a = 2;", "typescript", _ =>
        {
            Assert.IsTrue(owner.CheckAccess());
            followup = client.HighlightAsync("const b = 3;", "javascript", _ => Assert.IsTrue(owner.CheckAccess()));
            throw failure;
        });
        Assert.AreSame(failure, await Assert.ThrowsExactlyAsync<FormatException>(() => first.WaitAsync(Deadline)));
        Assert.IsTrue((await followup!.WaitAsync(Deadline)).HasParser);
        TaskCompletionSource callbackReturned = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task closed = client.HighlightAsync("const c = 4;", "ts", _ =>
        {
            client.DisposeAsync().AsTask().WaitAsync(Deadline).GetAwaiter().GetResult();
            callbackReturned.SetResult();
        });
        await Assert.ThrowsAsync<OperationCanceledException>(() => closed.WaitAsync(Deadline));
        await callbackReturned.Task.WaitAsync(Deadline);
    }

    [TestMethod]
    public async Task ClosedOwnerRejectsDeliveryAndClosesClient()
    {
        using ResourceContext owner = new();
        await using TreeSitterClient client = new(owner);
        await client.UpdateDocumentAsync(1, 1, "const a = 2;", "ts");
        owner.Dispose();
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => client.HighlightAsync("new", "ts", _ => Assert.Fail("Owner is closed.")));
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => client.PreloadParserAsync("ts"));
    }

    [TestMethod]
    public async Task LocalRegistrationChecksHashesQueriesAndAliasesBeforeReplacingLiveGrammar()
    {
        using ResourceContext owner = new();
        await using TreeSitterClient client = new(owner);
        string scratch = Path.Combine("/tmp/opencode", "tree-sitter-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        string library = Path.Combine(scratch, "grammar.so");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "libbbt-opentui-tree-sitter.so"), library);
        TreeSitterAsset binary = Asset(library);
        TreeSitterAsset query = Write("highlight.scm", "(identifier) @custom.name");
        TreeSitterAsset injection = Write("injection.scm", "((template_string (string_fragment) @injection.content) (#set! injection.language \"typescript\"))");
        TreeSitterParser parser = new("example", binary, "tree_sitter_javascript", query)
        {
            Aliases = ["ex"], Extensions = [".xlang"], FileNames = ["Myfile"], Injections = injection
        };

        Assert.AreEqual("csharp", TreeSitterFileTypes.FromPath(@"C:\code\source.cs"));
        Assert.AreEqual("typescriptreact", TreeSitterFileTypes.FromInfoString(".TSX {1}"));
        Assert.AreEqual("dockerfile", TreeSitterFileTypes.FromPath("src/Dockerfile"));
        Assert.IsFalse((await client.HighlightAsync("hello", "source.cs")).HasParser);
        await client.RegisterParserAsync(parser);
        Assert.AreEqual("example", await client.ResolveFileTypeAsync(@"C:\work\myfile"));
        Assert.AreEqual("example", await client.ResolveFileTypeAsync("./source.XLANG"));

        const string text = "let value = `const x = 9;`;";
        TreeSitterHighlight first = await client.UpdateDocumentAsync(1, 1, text, "EX");
        Assert.IsTrue(first.Captures.Any(c => c.Group == "custom.name" && text[c.Start..c.End] == "value"));
        Assert.IsTrue(first.Captures.Any(c => c.Group == "keyword" && c.InjectionLanguage == "typescript" && text[c.Start..c.End] == "const"));

        File.AppendAllText(query.Path, "; changed");
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => client.RegisterParserAsync(parser));
        TreeSitterAsset wrongHash = new(binary.Path, new string('0', 64), binary.Provenance);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => client.RegisterParserAsync(parser with { Library = wrongHash, Highlights = Asset(query.Path) }));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => client.RegisterParserAsync(parser with { Highlights = Write("bad.scm", "(missing_node) @bad") }));
        Assert.IsTrue((await client.UpdateDocumentAsync(1, 2, text, "EX")).UsedPreviousTree);

        await client.RegisterParserAsync(parser with { Highlights = Write("replacement.scm", "(identifier) @replacement"), Aliases = ["new"] });
        Assert.IsNull(await client.ResolveFileTypeAsync("ex"));
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => client.UpdateDocumentAsync(1, 2, text, "new"));
        TreeSitterHighlight replaced = await client.UpdateDocumentAsync(1, 3, text, "new");
        Assert.IsFalse(replaced.UsedPreviousTree);
        Assert.IsTrue(replaced.Captures.Any(c => c.Group == "replacement"));

        TreeSitterAsset Write(string name, string content)
        {
            string path = Path.Combine(scratch, name);
            File.WriteAllText(path, content);
            return Asset(path);
        }

        static TreeSitterAsset Asset(string path) => new(path, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), "issue #114 test fixture");
    }
}
