using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;

bool contentsOnly = args.Length == 3 && args[0] is "--contents-only" or "--contents-tests";
if (args.Length != 1 && !contentsOnly) throw new ArgumentException("Usage: PackageVerifier <root> | --contents-only <exact.nupkg> <root> | --contents-tests <exact.nupkg> <root>");
string root = Path.GetFullPath(contentsOnly ? args[2] : args.Single());
string packageVersion = ContentsVerifier.PackageVersion(root);
string package = contentsOnly ? Path.GetFullPath(args[1]) : Path.Combine(root, $".build_output/packages/Bbt.OpenTui.{packageVersion}.nupkg");
ContentsVerifier.Verify(package, root);
if (contentsOnly)
{
    if (args[0] == "--contents-tests")
    {
        string scratch = Path.Combine("/tmp/opencode", "issue83-package-content-tests-" + Guid.NewGuid().ToString("N"));
        bool verified = false;
        try { ContentsVerifier.TamperingChecks(package, root, scratch); verified = true; }
        finally
        {
            if (verified) Directory.Delete(scratch, recursive: true); // This run's unique owned directory only.
            else Console.Error.WriteLine("Retained package test scratch for diagnostics: " + scratch);
        }
    }
    return;
}
string workspace = Path.Combine(root, ".build_output/consumers", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(workspace);
using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "native/opentui.lock.json")));
string nativeVersion = manifest.RootElement.GetProperty("version").GetString()!;
string nativeHash = manifest.RootElement.GetProperty("artifacts").GetProperty("linux-x64").GetProperty("sha256").GetString()!;

File.WriteAllText(Path.Combine(workspace, "Directory.Build.props"), "<Project />");
File.WriteAllText(Path.Combine(workspace, "Directory.Packages.props"), "<Project />");
File.WriteAllText(Path.Combine(workspace, "Consumer.csproj"), $$"""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup>
  <ItemGroup><PackageReference Include="Bbt.OpenTui" Version="{{packageVersion}}" /></ItemGroup>
</Project>
""");
File.WriteAllText(Path.Combine(workspace, "Program.cs"), $$"""
using Bbt.OpenTui;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
if (args.Contains("--expect-load-failure"))
{
    try { using OptimizedBuffer bad = new(1, 1); return 9; }
    catch (Exception ex) when (ex is InvalidDataException or DllNotFoundException) { Console.WriteLine("EXPECTED: " + ex.Message); return 0; }
}
using (NativeEventSink events = new())
using (EditBuffer edit = new(events))
using (Renderer renderer = new(10, 2))
using (LayoutTree layout = new())
{
    layout.Root.SetWidth(10); layout.Root.SetHeight(2); layout.Calculate(10, 2);
    if (layout.Root.Layout.Width != 10) throw new Exception("layout");
    edit.Insert("Hi界");
    if (events.Drain().Count == 0) throw new Exception("events");
    edit.SetStyle(Color.White, Color.Black);
    using EditorView view = edit.CreateView(10, 2);
    using (OptimizedBuffer next = renderer.NextBuffer) { next.Clear(Color.Black); view.Draw(next); }
    renderer.RenderOnce();
    CellFrame frame = renderer.CaptureFrame();
    if (frame.GetText(0, 0, 4) != "Hi界" || !frame[3, 0].IsContinuation) throw new Exception("frame");
    using (OptimizedBuffer next = renderer.NextBuffer) { next.Clear(Color.Black); next.DrawText("two", 0, 1, Color.White); }
    renderer.RenderOnce();
    if (renderer.CaptureFrame().GetText(0, 1, 3) != "two") throw new Exception("commit");
    renderer.Resize(3, 1);
    using (OptimizedBuffer next = renderer.NextBuffer) { next.Clear(Color.Black); next.DrawText("end", 0, 0, Color.White); }
    renderer.RenderOnce();
    if (renderer.CaptureFrame().ToPlainText() != "end") throw new Exception("resize");
    if (NativeDiagnostics.Version != "{{nativeVersion}}" || NativeDiagnostics.Sha256 != "{{nativeHash}}") throw new Exception("identity");
    using RenderContext context = new();
    BoxRenderable box = new(context) { Border = BorderSides.All, Layout = new() { Width = LayoutValue.Percent(100) } };
    TextRenderable text = new(context) { Content = "Hi界 world" };
    context.Root.Add(box); box.Add(text);
    renderer.Resize(8, 6); context.Render(renderer, Color.Black);
    if (text.Bounds.Height != 2 || renderer.CaptureFrame().GetText(1, 1, 4) != "Hi界") throw new Exception("renderable measurement");
    text.Content = "updated";
    renderer.Resize(12, 6); context.Render(renderer, Color.Black);
    if (text.Bounds.Height != 1 || renderer.CaptureFrame().GetText(1, 1, 7) != "updated") throw new Exception("renderable resize");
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
    context.Render(renderer, Color.Black);
    using RenderContext scrolling = new();
    ScrollBoxRenderable scroll = new(scrolling)
    {
        StickyScroll = true, StickyStart = StickyEdge.Bottom,
        Layout = new() { Width = 12, Height = 5 }
    };
    TextRenderable log = new(scrolling) { Content = string.Join('\n', Enumerable.Range(0, 20)), Layout = new() { FlexShrink = 0 } };
    scroll.Add(log);
    scrolling.Root.Add(scroll);
    renderer.Resize(12, 6);
    scrolling.Render(renderer, Color.Black);
    if (scroll.ScrollTop != 15 || scroll.Viewport.Bounds.Width != 11) throw new Exception("scroll geometry");
    log.Content += "\n20";
    scrolling.Render(renderer, Color.Black);
    if (scroll.ScrollTop != 16 || !scroll.IsFollowing) throw new Exception("sticky growth");
    scroll.ScrollTop = 2;
    log.Content += "\n21";
    scrolling.Render(renderer, Color.Black);
    if (scroll.ScrollTop != 2 || !scroll.HasManualScroll) throw new Exception("manual scroll");
    using RenderContext ranges = new();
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
    ranges.Render(renderer, Color.Black);
    if (slider.ThumbBounds != new CellRect(8, 0, 1, 1) || renderer.CaptureFrame()[8, 0].Text != "▌")
        throw new Exception("slider half-cell rendering");
    renderer.SetCursor(3, 4, true);
    if (renderer.Cursor != new CursorState(3, 4, true)) throw new Exception("native cursor snapshot");
    using TextBuffer styled = new();
    using TextBufferView styledView = styled.CreateView();
    for (int i = 0; i < 300; i++)
        styled.SetStyledText(new StyledText(new StyledChunk("a界", new TextStyle(Color.Rgb(255, 0, 0), Attributes: TextAttributes.Bold)),
            new StyledChunk("e\u0301👩‍💻", new TextStyle(Link: "https://opentui.com"))));
    if (styled.DisplayLength != 6 || styled.Utf16ToDisplayOffset(2) != 3 || styled.DisplayOffsetToUtf16(2) != 2)
        throw new Exception("styled native coordinates");
    styledView.SetViewport(0, 0, 8, 2);
    if (styledView.GetLogicalLineInfo()[0].Width != 6) throw new Exception("styled native line info");
    TextHighlightStyle accent = styled.RegisterStyle("accent", new TextStyle(Color.Rgb(0, 255, 0)));
    styled.AddHighlight(0, 1, accent, reference: 7);
    using OptimizedBuffer styledFrame = new(8, 2);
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
    using RenderContext inline = new();
    TextRenderable flow = new(inline) { Attributes = TextAttributes.Bold };
    TextNode sentence = flow.Add("hello ", new TextStyle(Color.Rgb(255, 0, 0)));
    TextNode leaf = sentence.Add("界", new TextStyle(Attributes: TextAttributes.Italic));
    inline.Root.Add(flow);
    renderer.Resize(8, 3);
    inline.Render(renderer, Color.Black);
    if (flow.Children.Count != 0 || renderer.CaptureFrame()[6, 0].Attributes != (TextAttributes.Bold | TextAttributes.Italic))
        throw new Exception("inline inherited styles");
    leaf.Text = "world";
    inline.Render(renderer, Color.Black);
    if (flow.MeasureText(8).LineCount != 2) throw new Exception("inline mutation reflow");
    using RenderContext selection = new();
    TextRenderable firstText = new(selection) { Content = "a界e\u0301👩‍💻", Layout = new() { Width = 4 } };
    TextRenderable lastText = new(selection) { Content = "tail" };
    selection.Root.Add(firstText);
    selection.Root.Add(lastText);
    selection.Render(renderer, Color.Black);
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
Console.WriteLine("OK");
return 0;
""");

string feed = Path.Combine(root, ".build_output/packages");
string cache = Path.Combine(workspace, "nuget-cache");
File.WriteAllText(Path.Combine(workspace, "NuGet.Config"), $"<configuration><packageSources><clear/><add key=\"local\" value=\"{System.Security.SecurityElement.Escape(feed)}\"/><add key=\"nuget\" value=\"https://api.nuget.org/v3/index.json\"/></packageSources></configuration>");

await Run("dotnet", ["build", "-c", "Release"]);
await Smoke("dotnet", [Path.Combine(workspace, "bin/Release/net10.0/Consumer.dll")]);

foreach (string mode in new[] { "self-contained", "single-file", "aot" })
{
    Console.WriteLine($"[Package {mode}]");
    string destination = Path.Combine(workspace, mode);
    List<string> publish = new() { "publish", "-c", "Release", "-r", "linux-x64", "--self-contained", "true", "-o", destination };

    if (mode == "aot") publish.Add("-p:PublishAot=true");
    else publish.Add("-p:PublishTrimmed=true");

    if (mode == "single-file")
    {
        publish.Add("-p:PublishSingleFile=true");
        publish.Add("-p:IncludeNativeLibrariesForSelfExtract=true");
    }

    await Run("dotnet", publish);
    await Smoke(Path.Combine(destination, "Consumer"), []);

    if (mode == "aot")
        await Run("python3", [Path.Combine(root, "native/verify-headless.py"), Path.Combine(destination, "Consumer")]);

    if (mode == "self-contained")
    {
        string library = Path.Combine(destination, "libopentui.so");
        byte[] original = await File.ReadAllBytesAsync(library);
        await File.WriteAllBytesAsync(library, [0, 1, 2]);
        string corrupt = await Run(Path.Combine(destination, "Consumer"), ["--expect-load-failure"], quiet: true);
        if (!corrupt.Contains("checksum mismatch")) throw new Exception("Corrupt asset was not diagnosed: " + corrupt);
        File.Delete(library);
        string missing = await Run(Path.Combine(destination, "Consumer"), ["--expect-load-failure"], quiet: true);
        if (!missing.Contains("missing")) throw new Exception("Missing asset was not diagnosed: " + missing);
        await File.WriteAllBytesAsync(library, original);
    }
}

Console.WriteLine("Package verification passed: " + workspace);

async Task Smoke(string file, IEnumerable<string> arguments)
{
    string output = await Run(file, arguments, quiet: true);
    if (output.Replace("\r\n", "\n") != "OK\n")
        throw new Exception("Consumer leaked native output or failed: " + output);
}

async Task<string> Run(string file, IEnumerable<string> arguments, bool quiet = false)
{
    ProcessStartInfo info = new(file)
    {
        WorkingDirectory = workspace,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        RedirectStandardInput = true
    };

    foreach (string argument in arguments)
        info.ArgumentList.Add(argument);

    info.Environment["NUGET_PACKAGES"] = cache;
    info.Environment["TERM"] = "dumb";
    info.Environment["COLUMNS"] = "1";
    info.Environment["LINES"] = "1";
    info.Environment["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = Path.Combine(workspace, "extracted");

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
