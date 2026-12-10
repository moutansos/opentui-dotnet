using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bbt.OpenTui.Interop;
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
        string scratch = CreateScratch();
        string library = Path.Combine(scratch, "grammar" + LibraryExtension);
        File.Copy(BundledLibrary, library);
        TreeSitterAsset binary = Asset(library);
        TreeSitterAsset query = Write("highlight.scm", "(identifier) @custom.name");
        TreeSitterAsset injection = Write("injection.scm", "((template_string (string_fragment) @injection.content) (#set! injection.language \"typescript\"))");
        TreeSitterParser parser = new("example", binary, "tree_sitter_javascript", query)
        {
            Aliases = [" EX ", "ex", " example "], Extensions = [".xlang"], FileNames = ["Myfile"], Injections = injection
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

        TreeSitterAsset missing = new(Path.Combine(scratch, "missing" + LibraryExtension), binary.Sha256, binary.Provenance);
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.RegisterParserAsync(parser with { Library = missing, Aliases = [" TypeScript "] }));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.RegisterParserAsync(parser with { Library = missing, FileType = " JAVASCRIPTREACT ", Aliases = [] }));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.RegisterParserAsync(parser with { Library = missing, FileType = " Ex ", Aliases = [] }));
        Assert.AreEqual("typescript", await client.ResolveFileTypeAsync("typescript"));
        Assert.AreEqual("javascript", await client.ResolveFileTypeAsync("javascriptreact"));
        Assert.AreEqual("example", await client.ResolveFileTypeAsync("ex"));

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
        await client.RegisterParserAsync(new(" EX ", binary, "tree_sitter_javascript", Write("ex.scm", "(identifier) @ex")));
        Assert.AreEqual("ex", await client.ResolveFileTypeAsync("EX"));
        Assert.AreEqual("example", await client.ResolveFileTypeAsync("new"));

        TreeSitterAsset Write(string name, string content) => WriteAsset(scratch, name, content);
    }

    [TestMethod]
    public async Task LocalLuaPredicatesMatchPinnedUpstreamAndInvalidRegularExpressionsStillFail()
    {
        using ResourceContext owner = new();
        await using TreeSitterClient client = new(owner);
        string scratch = CreateScratch();
        using JsonDocument fixture = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures/tree-sitter-local-opentui-0.8.4.json")));
        string source = fixture.RootElement.GetProperty("source").GetString()!;
        JsonElement[] rows = fixture.RootElement.GetProperty("predicates").EnumerateArray().ToArray();
        string query = string.Join('\n', rows.Select((row, i) =>
        {
            string predicate = row[0].GetString()!;
            return $"((identifier) @p{i} (#{predicate.Insert(predicate.IndexOf(' '), $" @p{i}")}))";
        }));
        TreeSitterParser parser = new("test-lang", Asset(BundledLibrary), "tree_sitter_javascript", WriteAsset(scratch, "lua.scm", query))
        {
            Aliases = ["test-lang-react"]
        };

        await client.RegisterParserAsync(parser);
        TreeSitterHighlight exact = await client.HighlightAsync(source, "test-lang");
        TreeSitterHighlight alias = await client.HighlightAsync(source, "test-lang-react");
        CollectionAssert.AreEqual(exact.Captures.ToArray(), alias.Captures.ToArray());
        for (int i = 0; i < rows.Length; i++)
        {
            string captured = string.Join(' ', exact.Captures.Where(c => c.Group == $"p{i}").Select(c => source[c.Start..c.End]));
            Assert.AreEqual(rows[i][1].GetString(), captured, rows[i][0].GetString());
        }

        TreeSitterAsset invalidRegex = WriteAsset(scratch, "invalid-regex.scm", "((identifier) @test (#match? @test \"[z-a]\"))");
        await Assert.ThrowsExactlyAsync<RegexParseException>(() => client.RegisterParserAsync(parser with { Highlights = invalidRegex }));
        CollectionAssert.AreEqual(exact.Captures.ToArray(), (await client.HighlightAsync(source, "test-lang-react")).Captures.ToArray());
    }

    [TestMethod]
    public async Task LocalRegistrationLoadsVerifiedModuleWithRetainedModuleAndCallbackReentry()
    {
        string scratch = CreateScratch();
        TreeSitterAsset javaScript = await BuildProbe(scratch, "retained-js", "tree_sitter_javascript", retainOnLinux: true);
        TreeSitterAsset typeScript = await BuildProbe(scratch, "normal-ts", "tree_sitter_typescript");
        TreeSitterParser js = new("test-lang", javaScript, "tree_sitter_probe", WriteAsset(scratch, "js.scm", "(identifier) @local.js"));
        TreeSitterParser ts = new("test-lang", typeScript, "tree_sitter_probe", WriteAsset(scratch, "ts.scm", "(type_alias_declaration) @local.ts"));
        await using TestRenderer test = await TestRenderer.CreateAsync();
        ResourceContext owner = test.Renderer.Context.ResourceContext;

        await using TreeSitterClient first = new(owner);
        await first.PreloadParserAsync("ts");
        await first.RegisterParserAsync(js);
        TreeSitterHighlight initial = await first.HighlightAsync("const n = 1", "test-lang");
        Assert.AreEqual("local.js", initial.Captures.Single().Group);

        // ELF NODELETE retains the JS module even after closing the client. On Windows,
        // retain it through the first client while the second repeatedly loads the same export.
        if (!OperatingSystem.IsWindows()) await first.DisposeAsync();
        await using TreeSitterClient client = new(owner);
        await client.RegisterParserAsync(ts);
        for (int i = 0; i < 6; i++)
        {
            TreeSitterParser replacement = ts with { Highlights = WriteAsset(scratch, $"ts-{i}.scm", $"(type_alias_declaration) @local.ts{i}") };
            Task? registered = null;
            TreeSitterHighlight result = await client.HighlightAsync("type Example = string;", "test-lang", _ =>
            {
                Assert.IsTrue(owner.CheckAccess());
                registered = client.RegisterParserAsync(replacement);
            }).WaitAsync(Deadline);
            Assert.AreEqual(i == 0 ? "local.ts" : $"local.ts{i - 1}", result.Captures.Single().Group);
            await registered!.WaitAsync(Deadline);
        }
        Assert.AreEqual("local.ts5", (await client.HighlightAsync("type Example = string;", "test-lang")).Captures.Single().Group);
        if (OperatingSystem.IsWindows())
        {
            Assert.AreEqual("local.js", (await first.HighlightAsync("const n = 1", "test-lang")).Captures.Single().Group);
            string jsSnapshot = FindSnapshot(javaScript);
            string tsSnapshot = FindSnapshot(typeScript);
            await client.DisposeAsync();
            Assert.IsFalse(Directory.Exists(Path.GetDirectoryName(tsSnapshot)));
            Assert.IsTrue(File.Exists(jsSnapshot));
            await first.DisposeAsync();
            Assert.IsFalse(Directory.Exists(Path.GetDirectoryName(jsSnapshot)));
        }
    }

    private static string FindSnapshot(TreeSitterAsset asset) => Directory
        .EnumerateDirectories(Path.GetTempPath(), $"bbt-opentui-grammar-{Environment.ProcessId}-*")
        .Select(directory => Path.Combine(directory, "grammar.dll"))
        .Single(path => File.Exists(path) && Asset(path).Sha256 == asset.Sha256);

    private static string LibraryExtension => OperatingSystem.IsWindows() ? ".dll" : ".so";
    private static string BundledLibrary => Path.Combine(AppContext.BaseDirectory, "runtimes", NativeRuntime.HostRid,
        "native", OperatingSystem.IsWindows() ? "bbt-opentui-tree-sitter.dll" : "libbbt-opentui-tree-sitter.so");

    private static string CreateScratch()
    {
        if (OperatingSystem.IsWindows()) return Directory.CreateTempSubdirectory("tree-sitter-test-").FullName;
        string scratch = Path.Combine("/tmp/opencode", "tree-sitter-test-" + Guid.NewGuid().ToString("N"));
        return Directory.CreateDirectory(scratch).FullName;
    }

    private static TreeSitterAsset Asset(string path) => new(path, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), "issue #114 test fixture");

    private static TreeSitterAsset WriteAsset(string directory, string name, string content)
    {
        string path = Path.Combine(directory, name);
        File.WriteAllText(path, content);
        return Asset(path);
    }

    private static async Task<TreeSitterAsset> BuildProbe(string directory, string name, string language, bool retainOnLinux = false)
    {
        string library = Path.Combine(directory, name + LibraryExtension);
        string source = Path.Combine(directory, name + ".c");
        string compiler;
        string[] args;
        if (OperatingSystem.IsWindows())
        {
            // Native already loaded the verified bundle before invoking a local grammar export.
            // The probe only calls Kernel32. Avoid building Zig's MinGW CRT on a cold runner.
            File.WriteAllText(source, $$"""
                typedef struct HINSTANCE__ *HMODULE;
                typedef __INTPTR_TYPE__ (__stdcall *FARPROC)(void);
                typedef const void *(*language_fn)(void);
                __declspec(dllimport) HMODULE __stdcall GetModuleHandleW(const __WCHAR_TYPE__ *name);
                __declspec(dllimport) FARPROC __stdcall GetProcAddress(HMODULE module, const char *name);
                int __stdcall DllMain(HMODULE module, unsigned long reason, void *reserved) { return 1; }
                __declspec(dllexport) const void *tree_sitter_probe(void) {
                    HMODULE module = GetModuleHandleW(L"bbt-opentui-tree-sitter.dll");
                    language_fn language = module ? (language_fn)GetProcAddress(module, "{{language}}") : 0;
                    return language ? language() : 0;
                }
                """);
            compiler = Environment.GetEnvironmentVariable("TREE_SITTER_CC_WIN_X64") ?? "zig";
            args = ["cc", "-target", "x86_64-windows-gnu", "-O2", "-shared", "-nostdlib", "-fno-stack-protector",
                "-e", "DllMain", "-lkernel32", source, "-o", library];
        }
        else
        {
            File.WriteAllText(source, $"extern const void *{language}(void); const void *tree_sitter_probe(void) {{ return {language}(); }}\n");
            compiler = Environment.GetEnvironmentVariable("CC") ?? "cc";
            args = ["-fPIC", "-shared", "-Wl,-z,defs", source, BundledLibrary, "-o", library];
            if (retainOnLinux) args = [.. args, "-Wl,-z,nodelete"];
        }
        ProcessStartInfo start = new(compiler) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in args) start.ArgumentList.Add(argument);
        using Process process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start the C compiler '{compiler}'.");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        Task completed = Task.WhenAll(process.WaitForExitAsync(), stdout, stderr);
        TimeSpan compilerDeadline = TimeSpan.FromMinutes(2);
        try
        {
            await completed.WaitAsync(compilerDeadline);
        }
        catch (TimeoutException timeout)
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) when (process.HasExited) { }
            try { await completed.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (TimeoutException) { } // A child may still hold a redirected pipe handle.
            throw new TimeoutException($"C compiler '{compiler}' timed out after {compilerDeadline} building '{library}'.\n{Diagnostics()}", timeout);
        }
        if (process.ExitCode != 0)
            Assert.Fail($"C compiler '{compiler}' exited with {process.ExitCode} building '{library}'.\n{Diagnostics()}");
        return Asset(library);

        string Diagnostics() => $"stdout:\n{Captured(stdout)}\nstderr:\n{Captured(stderr)}";
        static string Captured(Task<string> stream) => stream.IsCompletedSuccessfully ? stream.Result : "<output did not close>";
    }
}
