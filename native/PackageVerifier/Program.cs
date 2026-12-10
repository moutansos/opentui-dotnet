using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

if (args is ["--snapshot-tree-sitter", string assembly, string snapshot])
{
    try { ContentsVerifier.SnapshotTreeSitterAssembly(assembly, snapshot); }
    catch (Exception error) when (error is IOException or InvalidDataException or BadImageFormatException or InvalidOperationException)
    {
        Console.Error.WriteLine(error.Message);
        Environment.ExitCode = 1;
    }
    return;
}

bool contentsOnly = args.Length == 3 && args[0] is "--contents-only" or "--contents-tests";
bool publishRoutesOnly = args is ["--publish-routes", _, _];
bool keymapOnly = args is ["--keymap-only", _, _];
bool keymapHostingOnly = args is ["--keymap-hosting-only", _, _];
bool qrCodeOnly = args is ["--qrcode-only", _, _];
bool sshOnly = args is ["--ssh-only", _, _];
bool emulated = args is ["--emulate", _, _, _];
bool windowsWithoutAot = args is ["--windows-no-aot", _] && OperatingSystem.IsWindows();
if (args.Length != 1 && !contentsOnly && !publishRoutesOnly && !keymapOnly && !keymapHostingOnly && !qrCodeOnly && !sshOnly && !emulated && !windowsWithoutAot)
    throw new ArgumentException("Usage: PackageVerifier <root> | --windows-no-aot <root> | --emulate <rid> <launcher> <root> | (--contents-only | --contents-tests | --publish-routes | --keymap-only | --keymap-hosting-only | --qrcode-only | --ssh-only) <exact.nupkg> <root>");
string root = Path.GetFullPath(args[^1]);
string sourceCommit = ContentsVerifier.SourceCommit(root);
string packageVersion = ContentsVerifier.PackageVersion(root);
string runtimeRid = emulated ? args[1] : OperatingSystem.IsWindows()
    ? "win-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()
    : OperatingSystem.IsLinux()
    ? (RuntimeInformation.RuntimeIdentifier.Contains("musl", StringComparison.Ordinal) ? "linux-musl-" : "linux-") +
        RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()
    : RuntimeInformation.RuntimeIdentifier;
string? runtimeLauncher = emulated ? Path.GetFullPath(args[2]) : null;
string consumerName = runtimeRid.StartsWith("win-", StringComparison.Ordinal) ? "Consumer.exe" : "Consumer";
if (windowsWithoutAot) Console.WriteLine("Windows package verification: JIT, trimmed and single-file; NativeAOT requires the Visual C++ linker and Windows SDK.");
string feed = Path.Combine(root, ".build_output/packages");
string scratchRoot = OperatingSystem.IsWindows() ? Path.GetTempPath() : "/tmp/opencode";
string workspace = Path.Combine(scratchRoot, "opentui-package-consumer-" + Guid.NewGuid().ToString("N"));
string cache = Path.Combine(workspace, "nuget-cache");
if (keymapOnly)
{
    await VerifyKeymapConsumer(Path.GetFullPath(args[1]));
    return;
}
if (keymapHostingOnly)
{
    await VerifyKeymapHostingConsumer(Path.GetFullPath(args[1]));
    return;
}
if (qrCodeOnly)
{
    await VerifyQrCodeConsumer(Path.GetFullPath(args[1]));
    return;
}
if (sshOnly)
{
    await VerifySshConsumer(Path.GetFullPath(args[1]));
    return;
}
string package = contentsOnly || publishRoutesOnly ? Path.GetFullPath(args[1]) : Path.Combine(feed, $"Bbt.OpenTui.{packageVersion}.nupkg");
ContentsVerifier.Verify(package, root, sourceCommit);
if (publishRoutesOnly)
{
    await VerifyPublishRoutes(package);
    return;
}
if (!contentsOnly || args[0] == "--contents-tests")
{
    string scratch = Path.Combine(scratchRoot, "opentui-package-content-tests-" + Guid.NewGuid().ToString("N"));
    bool verified = false;
    try { ContentsVerifier.TamperingChecks(package, root, sourceCommit, scratch); verified = true; }
    finally
    {
        if (verified) Directory.Delete(scratch, recursive: true); // This run's unique owned directory only.
        else Console.Error.WriteLine("Retained package test scratch for diagnostics: " + scratch);
    }
}
if (contentsOnly) return;
await VerifyPublishRoutes(package);
ContentsVerifier.VerifyTesting(Path.Combine(feed, $"Bbt.OpenTui.Testing.{packageVersion}.nupkg"), root, sourceCommit, packageVersion);
ContentsVerifier.VerifyTreeSitter(Path.Combine(feed, $"Bbt.OpenTui.TreeSitter.{packageVersion}.nupkg"), root, sourceCommit, packageVersion);
ContentsVerifier.VerifyCFonts(Path.Combine(feed, $"{ContentsVerifier.CFontsId}.{packageVersion}.nupkg"), root, sourceCommit, packageVersion);
await VerifyKeymapConsumer(Path.Combine(feed, $"{ContentsVerifier.KeymapId}.{packageVersion}.nupkg"));
await VerifyKeymapHostingConsumer(Path.Combine(feed, $"{ContentsVerifier.KeymapHostingId}.{packageVersion}.nupkg"));
await VerifyQrCodeConsumer(Path.Combine(feed, $"{ContentsVerifier.QrCodeId}.{packageVersion}.nupkg"));
await VerifySshConsumer(Path.Combine(feed, $"{ContentsVerifier.SshId}.{packageVersion}.nupkg"));
Directory.CreateDirectory(workspace);
Console.WriteLine("Package consumer workspace: " + workspace);
using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "native/opentui.lock.json")));
string nativeVersion = manifest.RootElement.GetProperty("version").GetString()!;
JsonElement nativeAsset = manifest.RootElement.GetProperty("artifacts").GetProperty(runtimeRid);
string nativeHash = nativeAsset.GetProperty("sha256").GetString()!;
string nativeFilename = nativeAsset.GetProperty("filename").GetString()!;

File.WriteAllText(Path.Combine(workspace, "Directory.Build.props"), "<Project />");
File.WriteAllText(Path.Combine(workspace, "Directory.Packages.props"), "<Project />");
File.WriteAllText(Path.Combine(workspace, "Consumer.csproj"), $$"""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup>
  <ItemGroup><PackageReference Include="Bbt.OpenTui.Testing" Version="[{{packageVersion}}]" /></ItemGroup>
</Project>
""");
// Compile the actual runnable README example, including its assertions, in every consumer mode.
ReadmeSample.VerifyFixtures();
string guide = File.ReadAllText(Path.Combine(root, "Bbt.OpenTui.Testing", "README.md"));
(string imports, string body) = ReadmeSample.Extract(guide);
File.WriteAllText(Path.Combine(workspace, "TestingSample.cs"), $$"""
{{imports}}
internal static class TestingSample
{
    internal static async Task RunAsync()
    {
{{body}}
    }
}
""");
File.WriteAllText(Path.Combine(workspace, "Program.cs"), $$"""
using Bbt.OpenTui;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
if (args.Contains("--expect-load-failure"))
{
    try { using ResourceContext owner = new(); using OptimizedBuffer bad = new(owner, 1, 1); return 9; }
    catch (Exception ex) when (ex is InvalidDataException or DllNotFoundException) { Console.WriteLine("EXPECTED: " + ex.Message); return 0; }
}
using (Renderer renderer = new(10, 2))
using (EditBuffer edit = new(renderer.ResourceContext))
using (NativeEventSink events = new(edit))
using (LayoutTree layout = new())
{
    int callingThread = Environment.CurrentManagedThreadId;
    int layoutThread = callingThread;
    layout.Root.SetWidth(10); layout.Root.SetHeight(2); layout.Calculate(10, 2);
    if (layout.Root.Layout.Width != 10) throw new Exception("layout");
    layout.Root.SetHeight(0, LayoutUnit.Auto);
    layout.Root.AddChild().SetMeasureFunc((_, _, _, _) => { layoutThread = Environment.CurrentManagedThreadId; return new(3, 2); });
    layout.Calculate(10, 8);
    if (layout.Root.Layout.Height != 8 || layoutThread == callingThread) throw new Exception("layout owner and measurement");
    edit.Insert("Hi界");
    if (!events.Drain().Contains(EditChangeKind.ContentChanged) || events.Drain().Count != 0) throw new Exception("events");
    edit.SetStyle(Color.White, Color.Black);
    using EditorView view = edit.CreateView(10, 2);
    using (OptimizedBuffer surface = new(renderer.ResourceContext, 10, 2))
    {
        surface.Clear(Color.Black);
        view.Draw(surface);
        renderer.RenderOnce(next => next.Compose(surface, 0, 0)).Presentation.GetAwaiter().GetResult();
    }
    CellFrame frame = renderer.CaptureFrame();
    if (frame.GetText(0, 0, 4) != "Hi界" || !frame[3, 0].IsContinuation) throw new Exception("frame");
    renderer.RenderOnce(next => next.DrawText("two", 0, 1, Color.White), background: Color.Black).Presentation.GetAwaiter().GetResult();
    if (renderer.CaptureFrame().GetText(0, 1, 3) != "two") throw new Exception("commit");
    renderer.Resize(3, 1);
    renderer.RenderOnce(next => next.DrawText("end", 0, 0, Color.White), background: Color.Black).Presentation.GetAwaiter().GetResult();
    if (renderer.CaptureFrame().ToPlainText() != "end") throw new Exception("resize");
    if (NativeDiagnostics.Version != "{{nativeVersion}}" || NativeDiagnostics.Sha256 != "{{nativeHash}}" ||
        Path.GetFileName(NativeDiagnostics.AssetPath) != "{{nativeFilename}}") throw new Exception("identity");
    using (RenderContext plainScene = new(renderer.ResourceContext, 18, 8))
    {
        using (CodeRenderable code = new(plainScene) { Content = "no parser", Filetype = "ts", DrawUnstyledText = false })
        {
            plainScene.Root.Add(code);
            CellFrame? fallback = plainScene.Render().Presentation.GetAwaiter().GetResult();
            if (fallback?.GetText(0, 0, 9) != "no parser" || code.PlainText != "no parser" || !code.HighlightingDone.IsCompletedSuccessfully)
                throw new Exception("core-only code fallback");
        }
        using MarkdownRenderable markdown = new(plainScene) { Streaming = true, Content = "# Ready\n\n```ts\nplain fence" };
        plainScene.Root.Add(markdown);
        var heading = markdown.Children[0];
        markdown.Content += "\n```";
        markdown.Streaming = false;
        CellFrame? formatted = plainScene.Render().Presentation.GetAwaiter().GetResult();
        if (formatted?.GetText(0, 0, 5) != "Ready" || formatted.GetText(0, 2, 11) != "plain fence" ||
            !ReferenceEquals(heading, markdown.Children[0]) || markdown.Children[1] is not CodeRenderable { Filetype: "typescript" })
            throw new Exception("core-only Markdown after streaming");
    }
    using (RenderContext bitmapScene = new(renderer.ResourceContext, 10, 6))
    {
        var glyphs = new Dictionary<char, string[]> { [' '] = [" ", " "], ['A'] = ["<c2>#</c2>#", " #"] };
        ASCIIFontFace face = new(2, 1, glyphs);
        glyphs['A'][0] = "??";
        glyphs.Clear();
        Color bitmapInk = Color.Rgb(50, 200, 150);
        using ASCIIFontRenderable banner = new(bitmapScene, face) { Text = "aA", Colors = [Color.White, bitmapInk] };
        using SelectRenderable<int> options = new(bitmapScene)
        {
            Options = [new("A", "info", 1)], Font = face, ShowSelectionIndicator = false,
            Layout = new() { Width = 10, Height = 3 },
        };
        bitmapScene.Root.Add(banner);
        bitmapScene.Root.Add(options);
        CellFrame bitmapFrame = await bitmapScene.Render().Presentation ?? throw new Exception("core-only bitmap presentation");
        if (ASCIIFont.MeasureText(banner.Text, face) != (5, 2) || bitmapFrame.GetText(0, 0, 5) != "## ##" ||
            bitmapFrame[0, 0].Foreground != bitmapInk || bitmapFrame.GetText(1, 2, 2) != "##" || bitmapFrame.GetText(1, 4, 4) != "info")
            throw new Exception("core-only bitmap rendering with an owned custom face");
        if (!bitmapScene.Selection.Start(banner, new(0, 0))) throw new Exception("core-only bitmap selection admission");
        bitmapScene.Selection.Update(new(3, 0), finishDragging: true);
        if (bitmapScene.Selection.GetSelectedText() != "aA") throw new Exception("core-only bitmap selection copy");
    }
    using RenderContext context = new(renderer.ResourceContext, 8, 6);
    using Renderer scene = new(context.Session);
    BoxRenderable box = new(context) { Border = BorderSides.All, Layout = new() { Width = LayoutValue.Percent(100) } };
    TextRenderable text = new(context) { Content = "Hi界 world" };
    context.Root.Add(box); box.Add(text);
    context.Render(scene, Color.Black).Presentation.GetAwaiter().GetResult();
    if (text.Bounds.Height != 2 || scene.CaptureFrame().GetText(1, 1, 4) != "Hi界") throw new Exception("renderable measurement");
    text.Content = "updated";
    scene.Resize(12, 6); context.Render(scene, Color.Black).Presentation.GetAwaiter().GetResult();
    if (text.Bounds.Height != 1 || scene.CaptureFrame().GetText(1, 1, 7) != "updated") throw new Exception("renderable resize");
    InputRenderable input = new(context, new InputRenderable.InputOptions { Placeholder = "Name", MaxLength = 2 });
    context.Root.Add(input);
    int edits = 0;
    input.InputChanged += (_, _) => edits++;
    for (int i = 0; i < 300; i++) input.Value = i % 2 == 0 ? "👩‍💻界" : "e\u0301";
    if (input.Value != "e\u0301" || edits != 300) throw new Exception("input replacement reuse");
    input.InsertText("界X");
    if (input.Value != "e\u0301界") throw new Exception("input grapheme limit");
    input.MaxLength = 0;
    input.Undo(); input.Redo();
    if (input.Value != "" || !input.Submit()) throw new Exception("input constrained history");
    input.MaxLength = 3;
    input.Value = "ab";
    input.InsertText("\u200B");
    input.Select(1, 2, Color.Black, Color.White);
    input.InsertText("XY");
    if (input.Value != "aX\u200B" || !input.Buffer.CanUndo) throw new Exception("input zero-column suffix");
    input.InsertText("ignored");
    if (input.Redo() || input.Value != "aX\u200B") throw new Exception("input rejected trial redo");
    input.Value = "👩";
    input.MaxLength = 1;
    input.InsertText("\u200D💻");
    input.Select(2, 4, Color.Black, Color.White);
    input.InsertText("X");
    if (input.Redo() || input.Value != "👩‍💻") throw new Exception("input rejected replacement redo");
    edit.Text = "a\r\nb\rc\nd";
    if (edit.Text != "a\nb\nc\nd") throw new Exception("editor newline replacement");
    context.Render(scene, Color.Black).Presentation.GetAwaiter().GetResult();
    using RenderContext scrolling = new(renderer.ResourceContext, 12, 6);
    ScrollBoxRenderable scroll = new(scrolling)
    {
        StickyScroll = true, StickyStart = StickyEdge.Bottom,
        Layout = new() { Width = 12, Height = 5 }
    };
    TextRenderable log = new(scrolling) { Content = string.Join('\n', Enumerable.Range(0, 20)), Layout = new() { FlexShrink = 0 } };
    scroll.Add(log);
    scrolling.Root.Add(scroll);
    scrolling.Render(Color.Black).Presentation.GetAwaiter().GetResult();
    if (scroll.ScrollTop != 15 || scroll.Viewport.Bounds.Width != 11) throw new Exception("scroll geometry");
    log.Content += "\n20";
    scrolling.Render(Color.Black).Presentation.GetAwaiter().GetResult();
    if (scroll.ScrollTop != 16 || !scroll.IsFollowing) throw new Exception("sticky growth");
    scroll.ScrollTop = 2;
    log.Content += "\n21";
    scrolling.Render(Color.Black).Presentation.GetAwaiter().GetResult();
    if (scroll.ScrollTop != 2 || !scroll.HasManualScroll) throw new Exception("manual scroll");
    using RenderContext ranges = new(renderer.ResourceContext, 12, 6);
    SliderRenderable slider = new(ranges)
    {
        Min = -10, Max = 10, Step = .5, ViewportSize = 1,
        KeyBindings = [new("l", SliderAction.Increase)],
        Layout = new() { Width = 12, Height = 1 }
    };
    ranges.Root.Add(slider);
    int valueChanges = 0;
    slider.ValueChanged += (_, change) => { if (change.Value != slider.Value) throw new Exception("slider event snapshot"); valueChanges++; };
    slider.Value = 3.25;
    slider.Value = 3.5;
    if (slider.Value != 3.5 || valueChanges != 1) throw new Exception("slider stepping");
    if (!slider.KeyMap.TryGetAction("l", Bbt.OpenTui.Input.KeyModifiers.None, out SliderAction action) || action != SliderAction.Increase)
        throw new Exception("slider key map");
    slider.Focus();
    CellFrame sliderFrame = ranges.Render(Color.Black).Presentation.GetAwaiter().GetResult()!;
    if (slider.ThumbBounds != new CellRect(8, 0, 1, 1) || sliderFrame[8, 0].Text != "▌")
        throw new Exception("slider half-cell rendering");
    renderer.SetCursor(3, 4, true);
    if (renderer.Cursor != new CursorState(3, 4, true)) throw new Exception("native cursor snapshot");
    using TextBuffer styled = new(renderer.ResourceContext);
    using TextBufferView styledView = styled.CreateView();
    for (int i = 0; i < 300; i++)
        styled.SetStyledText(new StyledText(new StyledChunk("a界", new TextStyle(Color.Rgb(255, 0, 0), Attributes: TextAttributes.Bold)),
            new StyledChunk("e\u0301👩‍💻", new TextStyle(Link: "https://opentui.com"))));
    if (styled.DisplayLength != 6 || styled.Utf16ToDisplayOffset(2) != 3 || styled.DisplayOffsetToUtf16(2) != 2)
        throw new Exception("styled native coordinates");
    styledView.SetViewport(0, 0, 8, 2);
    if (styledView.GetLogicalLineInfo()[0].Width != 6) throw new Exception("styled native line info");
    using SyntaxStyle syntax = new(renderer.ResourceContext);
    TextHighlightStyle accent = syntax.Register("accent", new TextStyle(Color.Rgb(0, 255, 0)));
    styled.SetSyntaxStyle(syntax);
    styled.AddHighlight(0, 1, accent, reference: 7);
    using OptimizedBuffer styledFrame = new(renderer.ResourceContext, 8, 2);
    styledFrame.Clear(Color.Black);
    styledView.Draw(styledFrame);
    if (styledFrame.Capture()[0, 0].Foreground != Color.Rgb(0, 255, 0)) throw new Exception("styled highlight registry");
    styled.RemoveHighlights(7);
    styled.Text = "abcdefghij";
    styledView.SetViewport(0, 0, 6, 1);
    styledView.SetTruncate(true);
    styledFrame.Clear(Color.Black);
    styledView.Draw(styledFrame);
    if (styledFrame.Capture().GetText(0, 0, 6) != "a...ij") throw new Exception("styled replacement preserves view ellipsis");
    using RenderContext inline = new(renderer.ResourceContext, 8, 3);
    TextRenderable flow = new(inline) { Attributes = TextAttributes.Bold };
    TextNode sentence = flow.Add("hello ", new TextStyle(Color.Rgb(255, 0, 0)));
    TextNode leaf = sentence.Add("界", new TextStyle(Attributes: TextAttributes.Italic));
    inline.Root.Add(flow);
    CellFrame inlineFrame = inline.Render(Color.Black).Presentation.GetAwaiter().GetResult()!;
    if (flow.Children.Count != 0 || inlineFrame[6, 0].Attributes != (TextAttributes.Bold | TextAttributes.Italic))
        throw new Exception("inline inherited styles");
    leaf.Text = "world";
    inline.Render(Color.Black).Presentation.GetAwaiter().GetResult();
    if (flow.Bounds.Height != 2 || flow.GetLineInfo().Count != 2) throw new Exception("inline mutation reflow");
    using RenderContext selection = new(renderer.ResourceContext, 8, 3);
    TextRenderable firstText = new(selection) { Content = "a界e\u0301👩‍💻", Layout = new() { Width = 4 } };
    TextRenderable lastText = new(selection) { Content = "tail" };
    selection.Root.Add(firstText);
    selection.Root.Add(lastText);
    selection.Render(Color.Black).Presentation.GetAwaiter().GetResult();
    selection.Selection.Set(new(lastText, 2), new(firstText, 1));
    if (selection.Selection.GetSelectedText() != "界e\u0301👩‍💻\nta" || selection.Selection.Ranges.Count != 2)
        throw new Exception("coordinated native selection");
    TextareaRenderable selectedEditor = new(selection) { Text = "a界b", Layout = new() { Width = 6, Height = 1 } };
    selection.Root.Add(selectedEditor);
    selectedEditor.MoveRight(true);
    selectedEditor.MoveRight(true);
    if (selection.Selection.GetSelectedText() != "a界" || selectedEditor.Buffer.DocumentLength != 4
        || selectedEditor.View.GetLogicalLineInfo().Count != 1)
        throw new Exception("coordinated editor selection");
    selection.Selection.Clear();
    if (selectedEditor.View.Selection is not null) throw new Exception("selection projection clear");
}
TextReader inputBeforeSample = Console.In;
TextWriter outputBeforeSample = Console.Out, errorBeforeSample = Console.Error;
await TestingSample.RunAsync();
if (!ReferenceEquals(inputBeforeSample, Console.In) || !ReferenceEquals(outputBeforeSample, Console.Out) || !ReferenceEquals(errorBeforeSample, Console.Error))
    throw new Exception("Testing renderer changed process console streams");
Console.WriteLine("OK");
return 0;
""");

File.WriteAllText(Path.Combine(workspace, "NuGet.Config"), $"""
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="{System.Security.SecurityElement.Escape(feed)}" />
    <add key="nuget" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local"><package pattern="Bbt.OpenTui" /><package pattern="Bbt.OpenTui.Testing" /></packageSource>
    <packageSource key="nuget"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
""");

await Run("dotnet", ["build", "-c", "Release"]);
using (JsonDocument dependencies = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(workspace, "obj/project.assets.json"))))
    if (dependencies.RootElement.GetProperty("libraries").EnumerateObject().Any(library =>
        library.Name.StartsWith(ContentsVerifier.CFontsId + "/", StringComparison.OrdinalIgnoreCase) ||
        library.Name.StartsWith(ContentsVerifier.QrCodeId + "/", StringComparison.OrdinalIgnoreCase)))
        throw new Exception("Core-only restore pulled in an optional cfonts or QR Code companion");
await Smoke("dotnet", [Path.Combine(workspace, "bin/Release/net10.0/Consumer.dll")]);

foreach (string mode in PublishModes("self-contained", "single-file", "aot"))
{
    Console.WriteLine($"[Package {mode}]");
    string destination = Path.Combine(workspace, mode);
    List<string> publish = new() { "publish", "-c", "Release", "-r", runtimeRid, "--self-contained", "true", "-o", destination };

    if (mode == "aot") publish.Add("-p:PublishAot=true");
    else publish.Add("-p:PublishTrimmed=true");

    if (mode == "single-file")
    {
        publish.Add("-p:PublishSingleFile=true");
        publish.Add("-p:IncludeNativeLibrariesForSelfExtract=true");
    }

    await Run("dotnet", publish);
    string consumer = Path.Combine(destination, consumerName);
    await Smoke(consumer, []);

    // The companion POSIX PTY isolation probe uses termios; Smoke above also runs on Windows.
    if (mode == "aot" && OperatingSystem.IsLinux())
        await Run("python3", [Path.Combine(root, "native/verify-headless.py"), consumer,
            ..(runtimeLauncher is null ? Array.Empty<string>() : new[] { runtimeLauncher })]);

    if (mode == "self-contained")
    {
        string library = Path.Combine(destination, nativeFilename);
        await VerifyInvalidAssets(library, consumer);
    }
}

Console.WriteLine("Package verification passed: " + workspace);

string treeSitterWorkspace = workspace + "-tree-sitter";
Directory.CreateDirectory(treeSitterWorkspace);
TreeSitterConsumer.Prepare(treeSitterWorkspace, packageVersion, File.ReadAllText(Path.Combine(workspace, "NuGet.Config")));
Console.WriteLine("Tree-sitter package consumer workspace: " + treeSitterWorkspace);
await VerifyTreeSitterPublishRoutes(treeSitterWorkspace);
foreach (string mode in PublishModes("trimmed", "single-file", "aot"))
{
    Console.WriteLine($"[Tree-sitter package {mode}]");
    List<string> publish = ["publish", "-c", "Release", "-r", runtimeRid, "--self-contained", "true", "-o", mode];
    publish.Add(mode == "aot" ? "-p:PublishAot=true" : "-p:PublishTrimmed=true");
    if (mode == "single-file") publish.AddRange(["-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true"]);
    await Run("dotnet", publish, directory: treeSitterWorkspace);
    await Smoke(Path.Combine(treeSitterWorkspace, mode, consumerName), mode == "single-file" ? [] : ["--check-user-parser"], treeSitterWorkspace);
}

string treeSitterLibrary = Path.Combine(treeSitterWorkspace, "trimmed", ContentsVerifier.TreeSitterLibrary(runtimeRid));
string treeSitterExe = Path.Combine(treeSitterWorkspace, "trimmed", consumerName);
await VerifyInvalidAssets(treeSitterLibrary, treeSitterExe, treeSitterWorkspace);
Console.WriteLine("Tree-sitter package verification passed: " + treeSitterWorkspace);

string cfontsWorkspace = workspace + "-cfonts";
Directory.CreateDirectory(cfontsWorkspace);
CFontsConsumer.Prepare(cfontsWorkspace, packageVersion, File.ReadAllText(Path.Combine(workspace, "NuGet.Config")), root);
Console.WriteLine("cfonts package consumer workspace: " + cfontsWorkspace);
await Run("dotnet", ["build", "-c", "Release"], directory: cfontsWorkspace);
await Smoke("dotnet", ["bin/Release/net10.0/Consumer.dll"], cfontsWorkspace);
foreach (string mode in PublishModes("trimmed", "single-file", "aot"))
{
    Console.WriteLine($"[cfonts package {mode}]");
    List<string> publish = ["publish", "-c", "Release", "-r", runtimeRid, "--self-contained", "true", "-o", mode];
    publish.Add(mode == "aot" ? "-p:PublishAot=true" : "-p:PublishTrimmed=true");
    if (mode == "single-file") publish.AddRange(["-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true"]);
    await Run("dotnet", publish, directory: cfontsWorkspace);
    await Smoke(Path.Combine(cfontsWorkspace, mode, consumerName), [], cfontsWorkspace);
}
Console.WriteLine("cfonts package verification passed: " + cfontsWorkspace);

async Task VerifyPublishRoutes(string exactPackage)
{
    string directory = workspace + "-publish-routes";
    string localFeed = Path.Combine(directory, "feed");
    Directory.CreateDirectory(localFeed);
    File.Copy(exactPackage, Path.Combine(localFeed, $"Bbt.OpenTui.{packageVersion}.nupkg"));
    Console.WriteLine("Native publish-route workspace: " + directory);
    File.WriteAllText(Path.Combine(directory, "NuGet.Config"), """
<configuration>
  <packageSources><clear /><add key="local" value="feed" /><add key="nuget" value="https://api.nuget.org/v3/index.json" /></packageSources>
  <packageSourceMapping>
    <packageSource key="local"><package pattern="Bbt.OpenTui" /></packageSource>
    <packageSource key="nuget"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
""");
    File.WriteAllText(Path.Combine(directory, "Consumer.csproj"), $$"""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><UseAppHost>false</UseAppHost><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup>
  <ItemGroup><PackageReference Include="Bbt.OpenTui" Version="[{{packageVersion}}]" /></ItemGroup>
</Project>
""");
    using JsonDocument locked = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "native/opentui.lock.json")));
    string version = locked.RootElement.GetProperty("version").GetString()!;
    uint abi = locked.RootElement.GetProperty("abiVersion").GetUInt32();
    JsonProperty[] assets = locked.RootElement.GetProperty("artifacts").EnumerateObject().ToArray();
    using ZipArchive archive = ZipFile.OpenRead(exactPackage);
    foreach (JsonProperty asset in assets)
    {
        string rid = asset.Name;
        string filename = asset.Value.GetProperty("filename").GetString()!;
        string hash = asset.Value.GetProperty("sha256").GetString()!;
        File.WriteAllText(Path.Combine(directory, "Program.cs"), $$"""
using Bbt.OpenTui;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Layout;

const string rid = "{{rid}}";
try
{
    if (NativeDiagnostics.Version != "{{version}}" || NativeDiagnostics.AbiVersion != {{abi}} || NativeDiagnostics.Sha256 != "{{hash}}" ||
        NativeDiagnostics.AssetPath != Path.Combine(AppContext.BaseDirectory, "{{filename}}"))
        throw new Exception("Wrong published native asset.");
}
catch (DllNotFoundException ex) when (args is ["--expect-missing"] && ex.Message.Contains($"({rid}) missing", StringComparison.Ordinal))
{
    Console.WriteLine("OK");
    return;
}
catch (InvalidDataException ex) when (args is ["--expect-checksum-mismatch"] && ex.Message.Contains($"checksum mismatch for {rid}", StringComparison.Ordinal))
{
    Console.WriteLine("OK");
    return;
}
if (args.Length != 0) throw new Exception("The strict loader accepted a missing or substituted asset.");
using Renderer renderer = new(8, 1);
renderer.RenderOnce(next => next.DrawText("hi界", 0, 0, Color.White)).Presentation.GetAwaiter().GetResult();
CellFrame frame = renderer.CaptureFrame();
if (frame.Rid != rid || frame.GetText(0, 0, 4) != "hi界" || !frame[3, 0].IsContinuation)
    throw new Exception("Published native asset did not submit the expected frame.");
using LayoutTree layout = new();
layout.Root.SetWidth(3);
layout.Calculate(8, 1);
if (layout.Root.Layout.Width != 3) throw new Exception("Published standalone Yoga did not calculate the expected width.");
Console.WriteLine("OK");
""");
        string output = Path.Combine(directory, rid);
        await Run("dotnet", ["publish", "-c", "Release", "-r", rid, "--self-contained", "false", "-o", output], directory: directory);

        using JsonDocument restored = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "obj/project.assets.json")));
        JsonElement nativeAssets = restored.RootElement.GetProperty("targets").GetProperty($"net10.0/{rid}")
            .GetProperty($"Bbt.OpenTui/{packageVersion}").GetProperty("native");
        string expected = ContentsVerifier.NativeAssetPath(rid, asset.Value);
        if (!nativeAssets.EnumerateObject().Select(entry => entry.Name).SequenceEqual(new[] { expected }))
            throw new InvalidDataException($"NuGet did not select exactly {expected} for {rid}.");

        string library = Path.Combine(output, filename);
        using (FileStream payload = File.OpenRead(library))
            if (payload.Length != asset.Value.GetProperty("bytes").GetInt64() || Convert.ToHexStringLower(SHA256.HashData(payload)) != hash)
                throw new InvalidDataException($"Publish selected the wrong native bytes for {rid}.");
        foreach (string otherName in assets.Select(candidate => candidate.Value.GetProperty("filename").GetString()!).Distinct(StringComparer.Ordinal))
            if (otherName != filename && File.Exists(Path.Combine(output, otherName)))
                throw new InvalidDataException($"Publish copied an unrelated OpenTUI asset {otherName} for {rid}.");

        string consumer = Path.Combine(output, "Consumer.dll");
        if (rid == runtimeRid)
        {
            await Smoke("dotnet", [consumer], directory);
            string original = library + ".verified";
            File.Move(library, original);
            try
            {
                await Smoke("dotnet", [consumer, "--expect-missing"], directory);
                JsonProperty oppositePlatform = assets.First(candidate => candidate.Value.GetProperty("filename").GetString() != filename);
                string otherPath = Path.Combine(output, oppositePlatform.Value.GetProperty("filename").GetString()!);
                archive.GetEntry(ContentsVerifier.NativeAssetPath(oppositePlatform.Name, oppositePlatform.Value))!.ExtractToFile(otherPath);
                await Smoke("dotnet", [consumer, "--expect-missing"], directory);
                File.Delete(otherPath);
                if (assets.FirstOrDefault(candidate => candidate.Name != rid) is { Value.ValueKind: JsonValueKind.Object } different)
                {
                    archive.GetEntry(ContentsVerifier.NativeAssetPath(different.Name, different.Value))!.ExtractToFile(library);
                    await Smoke("dotnet", [consumer, "--expect-checksum-mismatch"], directory);
                }
            }
            finally { File.Move(original, library, overwrite: true); }
        }
        string evidence = rid == runtimeRid ? "runtime probe passed" : "cross-target publish";
        Console.WriteLine($"Exact NuGet publish route verified: {rid} -> {expected}; {evidence}: {consumer}");
    }
}

async Task VerifyTreeSitterPublishRoutes(string directory)
{
    const string packageId = "Bbt.OpenTui.TreeSitter";
    string[] rids = ContentsVerifier.TreeSitterPackageRids();
    if (!rids.Contains(runtimeRid, StringComparer.Ordinal))
        throw new InvalidDataException($"TreeSitterRids must include the consumer runtime {runtimeRid}.");

    using ZipArchive archive = ZipFile.OpenRead(Path.Combine(feed, $"{packageId}.{packageVersion}.nupkg"));
    foreach (string rid in rids)
    {
        string output = Path.Combine(directory, rid);
        await Run("dotnet", ["publish", "-c", "Release", "-r", rid, "--self-contained", "false", "-p:UseAppHost=false", "-o", output],
            directory: directory);
        using JsonDocument restored = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "obj/project.assets.json")));
        JsonElement nativeAssets = restored.RootElement.GetProperty("targets").GetProperty($"net10.0/{rid}")
            .GetProperty($"{packageId}/{packageVersion}").GetProperty("native");
        string expected = ContentsVerifier.TreeSitterNativePath(rid);
        if (!nativeAssets.EnumerateObject().Select(entry => entry.Name).SequenceEqual(new[] { expected }))
            throw new InvalidDataException($"NuGet did not select exactly {expected} for {rid}.");

        using Stream library = archive.GetEntry(expected)!.Open();
        using FileStream published = File.OpenRead(Path.Combine(output, ContentsVerifier.TreeSitterLibrary(rid)));
        if (!SHA256.HashData(library).AsSpan().SequenceEqual(SHA256.HashData(published)))
            throw new InvalidDataException($"Publish selected the wrong Tree-sitter native bytes for {rid}.");
        if (rid == runtimeRid) await Smoke("dotnet", [Path.Combine(output, "Consumer.dll")], directory);
        Console.WriteLine($"Exact Tree-sitter publish route verified: {rid} -> {expected}");
    }
}

async Task VerifySshConsumer(string exactPackage)
{
    ContentsVerifier.VerifySsh(exactPackage, root, sourceCommit, packageVersion);
    string directory = workspace + "-ssh";
    string localFeed = Path.Combine(directory, "feed");
    Directory.CreateDirectory(localFeed);
    File.Copy(exactPackage, Path.Combine(localFeed, Path.GetFileName(exactPackage)));
    string core = $"Bbt.OpenTui.{packageVersion}.nupkg";
    File.Copy(Path.Combine(Path.GetDirectoryName(exactPackage)!, core), Path.Combine(localFeed, core));
    File.WriteAllText(Path.Combine(directory, "NuGet.Config"), $$"""
<configuration>
  <packageSources><clear /><add key="local" value="feed" /><add key="nuget" value="https://api.nuget.org/v3/index.json" /></packageSources>
  <packageSourceMapping>
    <packageSource key="local"><package pattern="Bbt.OpenTui" /><package pattern="{{ContentsVerifier.SshId}}" /></packageSource>
    <packageSource key="nuget"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
""");
    File.WriteAllText(Path.Combine(directory, "Consumer.csproj"), $$"""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup>
  <ItemGroup><PackageReference Include="{{ContentsVerifier.SshId}}" Version="[{{packageVersion}}]" /></ItemGroup>
</Project>
""");
    File.WriteAllText(Path.Combine(directory, "Program.cs"), """
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Ssh;
using Microsoft.DevTunnels.Ssh;
using Microsoft.DevTunnels.Ssh.Messages;

using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
CancellationToken token = deadline.Token;
using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
using var peerPin = new Microsoft.DevTunnels.Ssh.Algorithms.ECDsa.KeyPair();
peerPin.ImportParameters(key.ExportParameters(false));
byte[] expected = peerPin.GetPublicKeyBytes().ToArray();
var closed = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
await using var server = SshApplicationServer.Listen(new()
{
    EndPoint = new(IPAddress.Loopback, 0), HostKeyPem = key.ExportECPrivateKeyPem(),
    AuthenticatePassword = (user, password) => user == "smoke" && password == "ephemeral",
}, session =>
{
    var renderer = session.Renderer;
    renderer.Root.Add(new TextRenderable(renderer.Context) { Content = "Packed OpenTUI SSH" });
    closed.TrySetResult(session.Completion);
});
using var tcp = new TcpClient();
await tcp.ConnectAsync(server.LocalEndPoint, token);
using var client = new SshClientSession(SshSessionConfiguration.Default, new TraceSource("Package SSH client", SourceLevels.Off));
client.Authenticating += (_, args) => args.AuthenticationTask = Task.FromResult<ClaimsPrincipal?>(
    args.PublicKey!.GetPublicKeyBytes().ToArray().AsSpan().SequenceEqual(expected) ? new ClaimsPrincipal() : null);
await client.ConnectAsync(tcp.GetStream(), token);
if (!await client.AuthenticateAsync(new("smoke", "ephemeral"), token)) throw new Exception("SSH authentication");
using var channel = await client.OpenChannelAsync(token);
var output = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var text = new StringBuilder();
channel.DataReceived += (_, data) =>
{
    text.Append(Encoding.UTF8.GetString(data.ToArray()));
    if (text.ToString().Contains("Packed OpenTUI SSH", StringComparison.Ordinal)) output.TrySetResult();
    if (data.Count > 0) channel.AdjustWindow((uint)data.Count);
};
if (!await channel.RequestAsync(new ShellRequestMessage { WantReply = true }, token)) throw new Exception("SSH application channel");
await output.Task.WaitAsync(token);
await channel.SendAsync(Microsoft.DevTunnels.Ssh.Buffer.Empty, token);
await (await closed.Task.WaitAsync(token)).WaitAsync(token);
Console.WriteLine("OK");
""");
    await Run("dotnet", ["build", "-c", "Release"], directory: directory);
    await Smoke("dotnet", ["bin/Release/net10.0/Consumer.dll"], directory);
    Console.WriteLine("OpenTUI SSH package consumer passed (JIT): " + directory);
}

async Task VerifyQrCodeConsumer(string exactPackage)
{
    ContentsVerifier.VerifyQrCode(exactPackage, root, sourceCommit, packageVersion);
    string directory = workspace + "-qrcode";
    string localFeed = Path.Combine(directory, "feed");
    Directory.CreateDirectory(localFeed);
    File.Copy(exactPackage, Path.Combine(localFeed, Path.GetFileName(exactPackage)));
    string core = $"Bbt.OpenTui.{packageVersion}.nupkg";
    File.Copy(Path.Combine(Path.GetDirectoryName(exactPackage)!, core), Path.Combine(localFeed, core));
    File.WriteAllText(Path.Combine(directory, "NuGet.Config"), $$"""
<configuration>
  <packageSources><clear /><add key="local" value="feed" /><add key="nuget" value="https://api.nuget.org/v3/index.json" /></packageSources>
  <packageSourceMapping>
    <packageSource key="local"><package pattern="Bbt.OpenTui" /><package pattern="{{ContentsVerifier.QrCodeId}}" /></packageSource>
    <packageSource key="nuget"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
""");
    File.WriteAllText(Path.Combine(directory, "Consumer.csproj"), $$"""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup>
  <ItemGroup><PackageReference Include="{{ContentsVerifier.QrCodeId}}" Version="[{{packageVersion}}]" /></ItemGroup>
</Project>
""");
    string guide = File.ReadAllText(Path.Combine(root, ContentsVerifier.QrCodeId, "README.md"));
    (string imports, string body) = ReadmeSample.Extract(guide);
    File.WriteAllText(Path.Combine(directory, "Program.cs"), imports + "\n" + body);
    await Run("dotnet", ["build", "-c", "Release"], directory: directory);
    await Smoke("dotnet", ["bin/Release/net10.0/Consumer.dll"], directory);
    foreach (string mode in PublishModes("trimmed", "single-file", "aot"))
    {
        List<string> publish = ["publish", "-c", "Release", "-r", runtimeRid, "--self-contained", "true", "-o", mode];
        publish.Add(mode == "aot" ? "-p:PublishAot=true" : "-p:PublishTrimmed=true");
        if (mode == "single-file") publish.AddRange(["-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true"]);
        await Run("dotnet", publish, directory: directory);
        await Smoke(Path.Combine(directory, mode, consumerName), [], directory);
    }
    Console.WriteLine($"QR Code package consumer passed (JIT, trimmed, single-file{AotSummary()}): {directory}");
}

async Task VerifyKeymapConsumer(string exactPackage)
{
    ContentsVerifier.VerifyKeymap(exactPackage, root, sourceCommit, packageVersion);
    string directory = workspace + "-keymap";
    string standaloneFeed = Path.Combine(directory, "feed");
    Directory.CreateDirectory(standaloneFeed);
    File.Copy(exactPackage, Path.Combine(standaloneFeed, Path.GetFileName(exactPackage)));
    File.WriteAllText(Path.Combine(directory, "NuGet.Config"), """
<configuration>
  <packageSources><clear /><add key="local" value="feed" /></packageSources>
</configuration>
""");
    File.WriteAllText(Path.Combine(directory, "Consumer.csproj"), $$"""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup>
  <ItemGroup><PackageReference Include="{{ContentsVerifier.KeymapId}}" Version="[{{packageVersion}}]" /></ItemGroup>
</Project>
""");
    string guide = File.ReadAllText(Path.Combine(root, ContentsVerifier.KeymapId, "README.md"));
    (string imports, string body) = ReadmeSample.Extract(guide);
    File.WriteAllText(Path.Combine(directory, "Program.cs"), imports + "\n" + body);
    await Run("dotnet", ["build", "-c", "Release"], directory: directory);
    await Smoke("dotnet", ["bin/Release/net10.0/Consumer.dll"], directory);
    Console.WriteLine("Standalone Keymap package consumer passed: " + directory);
}

async Task VerifyKeymapHostingConsumer(string exactPackage)
{
    ContentsVerifier.VerifyKeymap(exactPackage, root, sourceCommit, packageVersion, hosting: true);
    string directory = workspace + "-keymap-hosting";
    string localFeed = Path.Combine(directory, "feed");
    Directory.CreateDirectory(localFeed);
    File.Copy(exactPackage, Path.Combine(localFeed, Path.GetFileName(exactPackage)));
    foreach (string id in new[] { "Bbt.OpenTui", "Bbt.OpenTui.Testing", ContentsVerifier.KeymapId })
    {
        string name = $"{id}.{packageVersion}.nupkg";
        File.Copy(Path.Combine(Path.GetDirectoryName(exactPackage)!, name), Path.Combine(localFeed, name));
    }
    File.WriteAllText(Path.Combine(directory, "NuGet.Config"), """
<configuration>
  <packageSources>
    <clear /><add key="local" value="feed" /><add key="nuget" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local"><package pattern="Bbt.OpenTui" /><package pattern="Bbt.OpenTui.*" /></packageSource>
    <packageSource key="nuget"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
""");
    File.WriteAllText(Path.Combine(directory, "Consumer.csproj"), $$"""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup>
  <ItemGroup>
    <PackageReference Include="{{ContentsVerifier.KeymapHostingId}}" Version="[{{packageVersion}}]" />
    <PackageReference Include="Bbt.OpenTui.Testing" Version="[{{packageVersion}}]" />
  </ItemGroup>
</Project>
""");
    string guide = File.ReadAllText(Path.Combine(root, ContentsVerifier.KeymapHostingId, "README.md"));
    (string imports, string body) = ReadmeSample.Extract(guide);
    File.WriteAllText(Path.Combine(directory, "Program.cs"), imports + "\n" + body);
    await Run("dotnet", ["build", "-c", "Release"], directory: directory);
    await Smoke("dotnet", ["bin/Release/net10.0/Consumer.dll"], directory);
    foreach (string mode in PublishModes("trimmed", "aot"))
    {
        string property = mode == "aot" ? "-p:PublishAot=true" : "-p:PublishTrimmed=true";
        await Run("dotnet", ["publish", "-c", "Release", "-r", runtimeRid, "--self-contained", "true", "-o", mode, property], directory: directory);
        await Smoke(Path.Combine(directory, mode, consumerName), [], directory);
    }
    Console.WriteLine($"OpenTUI Keymap package consumer passed (JIT, trimmed{AotSummary()}): {directory}");
}

IEnumerable<string> PublishModes(params string[] modes) => windowsWithoutAot ? modes.Where(mode => mode != "aot") : modes;

string AotSummary() => windowsWithoutAot ? "" : ", NativeAOT";

async Task VerifyInvalidAssets(string library, string consumer, string? directory = null)
{
    string original = library + ".original";
    File.Move(library, original);
    try
    {
        await RequireFailure("missing");
        await File.WriteAllBytesAsync(library, [0, 1, 2]);
        await RequireFailure("checksum mismatch");
    }
    finally { File.Move(original, library, overwrite: true); }

    async Task RequireFailure(string expected)
    {
        string output = await RunConsumer(consumer, ["--expect-load-failure"], directory);
        if (!output.StartsWith("EXPECTED: ", StringComparison.Ordinal) || !output.Contains(expected, StringComparison.Ordinal))
            throw new InvalidDataException($"{Path.GetFileName(library)}: expected {expected}, got {output}");
    }
}

async Task Smoke(string file, IEnumerable<string> arguments, string? directory = null)
{
    string output = await RunConsumer(file, arguments, directory);
    if (output.Replace("\r\n", "\n") != "OK\n")
        throw new Exception("Consumer leaked native output or failed: " + output);
}

Task<string> RunConsumer(string file, IEnumerable<string> arguments, string? directory = null)
{
    if (Path.GetFileName(file) == "Consumer" && runtimeRid.StartsWith("win-", StringComparison.Ordinal)) file += ".exe";
    return runtimeLauncher is null
        ? Run(file, arguments, quiet: true, directory: directory)
        : Run(runtimeLauncher, file == "dotnet" ? arguments : new[] { file }.Concat(arguments), quiet: true, directory: directory);
}

async Task<string> Run(string file, IEnumerable<string> arguments, bool quiet = false, string? directory = null)
{
    ProcessStartInfo info = new(file)
    {
        WorkingDirectory = directory ?? workspace,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        RedirectStandardInput = true
    };

    foreach (string argument in arguments)
        info.ArgumentList.Add(argument);

    info.Environment["NUGET_PACKAGES"] = directory is null ? cache : Path.Combine(directory, "nuget-cache");
    info.Environment["TERM"] = "dumb";
    info.Environment["COLUMNS"] = "1";
    info.Environment["LINES"] = "1";
    info.Environment["OTUI_SHOW_STATS"] = "1"; // Test defaults ignore the process overlay setting.
    info.Environment["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = Path.Combine(directory ?? workspace, "extracted");

    using Process process = Process.Start(info) ?? throw new Exception("Unable to start " + file);
    process.StandardInput.Close();

    Task<string> stdout = process.StandardOutput.ReadToEndAsync();
    Task<string> stderr = process.StandardError.ReadToEndAsync();

    using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(8));

    try
    {
        await process.WaitForExitAsync(deadline.Token);
    }
    catch
    {
        process.Kill(entireProcessTree: true);
        throw;
    }

    string output = await stdout, error = await stderr;

    if (!quiet)
    {
        Console.Write(output);
        Console.Error.Write(error);
    }

    if (process.ExitCode != 0) throw new Exception($"{file} exited {process.ExitCode}\n{output}\n{error}");
    if (quiet && error.Length != 0) throw new Exception("Consumer wrote stderr: " + error);

    return output;
}
