using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;

string root = Path.GetFullPath(args.Single());
string workspace = Path.Combine(root, ".build_output/consumers", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(workspace);
using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "native/opentui.lock.json")));
string nativeVersion = manifest.RootElement.GetProperty("version").GetString()!;
string nativeHash = manifest.RootElement.GetProperty("artifacts").GetProperty("linux-x64").GetProperty("sha256").GetString()!;
string package = Path.Combine(root, ".build_output/packages/Bbt.OpenTui.0.1.0.nupkg");
using (var archive = ZipFile.OpenRead(package))
{
    foreach (string entry in new[] { "lib/net10.0/Bbt.OpenTui.dll", "runtimes/linux-x64/native/libopentui.so", "native/opentui.lock.json", "native/LICENSE" })
        if (archive.GetEntry(entry) is null) throw new Exception("Package missing " + entry);
    using var native = archive.GetEntry("runtimes/linux-x64/native/libopentui.so")!.Open();
    if (Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(native)).ToLowerInvariant() != nativeHash) throw new Exception("Packaged native hash mismatch.");
}
File.WriteAllText(Path.Combine(workspace, "Directory.Build.props"), "<Project />");
File.WriteAllText(Path.Combine(workspace, "Directory.Packages.props"), "<Project />");
File.WriteAllText(Path.Combine(workspace, "Consumer.csproj"), """
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup>
  <ItemGroup><PackageReference Include="Bbt.OpenTui" Version="0.1.0" /></ItemGroup>
</Project>
""");
File.WriteAllText(Path.Combine(workspace, "Program.cs"), $$"""
using Bbt.OpenTui;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
if (args.Contains("--terminal-width-check"))
{
    bool compatible = args.Contains("--mosh");
    using var terminal = Renderer.CreateTerminal(24, 9, alternateScreen: true, moshCompatibility: compatible);
    if (terminal.Capabilities.ExplicitCursorPositioning != compatible || terminal.Capabilities.UnicodeWidthMethod != 1)
        throw new Exception("terminal profile");
    string[] samples = ["ASCII", "👋", "❤️", "👩‍💻", "👍🏽", "界", "e\u0301"];
    for (int index = 0; index < 4; index++)
    {
        int width = index < 3 ? 24 : 28;
        terminal.Resize(width, 9);
        using (var next = terminal.NextBuffer)
        {
            next.Clear(Color.Black);
            next.DrawBox(0, 0, width, 9, Color.White, Color.Black);
            for (int row = 0; row < samples.Length; row++)
                next.DrawText(samples[row] + (index == 1 ? "Y" : "X"), 1, row + 1, Color.White, Color.Black);
        }
        terminal.RenderOnce(force: index == 0 || index == 2);
        var frame = terminal.CaptureFrame();
        var anchors = new List<int[]>();
        for (int y = 1; y < 8; y++)
            for (int x = 0; x < width; x++)
                if (frame[x, y].Text is "│" or "X" or "Y")
                    anchors.Add([x, y, frame[x, y].Text[0]]);
        // Test-only OSC checkpoint: compare actual ANSI placement with native cell intent.
        Console.Write("\u001b]777;[" + string.Join(",", anchors.Select(a => "[" + string.Join(",", a) + "]")) + "]\u0007");
    }
    return 0;
}
if (args.Contains("--expect-load-failure"))
{
    try { using var bad = new OptimizedBuffer(1, 1); return 9; }
    catch (Exception ex) when (ex is InvalidDataException or DllNotFoundException) { Console.WriteLine("EXPECTED: " + ex.Message); return 0; }
}
using (var events = new NativeEventSink())
using (var edit = new EditBuffer(events))
using (var renderer = new Renderer(10, 2))
using (var layout = new LayoutTree())
{
    layout.Root.SetWidth(10); layout.Root.SetHeight(2); layout.Calculate(10, 2);
    if (layout.Root.Layout.Width != 10) throw new Exception("layout");
    edit.Insert("Hi界");
    if (events.Drain().Count == 0) throw new Exception("events");
    edit.SetStyle(Color.White, Color.Black);
    using var view = edit.CreateView(10, 2);
    using (var next = renderer.NextBuffer) { next.Clear(Color.Black); view.Draw(next); }
    renderer.RenderOnce();
    var frame = renderer.CaptureFrame();
    if (frame.GetText(0, 0, 4) != "Hi界" || !frame[3, 0].IsContinuation) throw new Exception("frame");
    using (var next = renderer.NextBuffer) { next.Clear(Color.Black); next.DrawText("two", 0, 1, Color.White); }
    renderer.RenderOnce();
    if (renderer.CaptureFrame().GetText(0, 1, 3) != "two") throw new Exception("commit");
    renderer.Resize(3, 1);
    using (var next = renderer.NextBuffer) { next.Clear(Color.Black); next.DrawText("end", 0, 0, Color.White); }
    renderer.RenderOnce();
    if (renderer.CaptureFrame().ToPlainText() != "end") throw new Exception("resize");
    if (NativeDiagnostics.Version != "{{nativeVersion}}" || NativeDiagnostics.Sha256 != "{{nativeHash}}") throw new Exception("identity");
    using var context = new RenderContext();
    var box = new BoxRenderable(context) { Border = BorderSides.All, Layout = new() { Width = LayoutValue.Percent(100) } };
    var text = new TextRenderable(context) { Content = "Hi界 world" };
    context.Root.Add(box); box.Add(text);
    renderer.Resize(8, 6); context.Render(renderer, Color.Black);
    if (text.Bounds.Height != 2 || renderer.CaptureFrame().GetText(1, 1, 4) != "Hi界") throw new Exception("renderable measurement");
    text.Content = "updated";
    renderer.Resize(12, 6); context.Render(renderer, Color.Black);
    if (text.Bounds.Height != 1 || renderer.CaptureFrame().GetText(1, 1, 7) != "updated") throw new Exception("renderable resize");
}
Console.WriteLine("OK");
return 0;
""");
string feed = Path.Combine(root, ".build_output/packages");
string cache = Path.Combine(workspace, "nuget-cache");
File.WriteAllText(Path.Combine(workspace, "NuGet.Config"), $"<configuration><packageSources><clear/><add key=\"local\" value=\"{System.Security.SecurityElement.Escape(feed)}\"/><add key=\"nuget\" value=\"https://api.nuget.org/v3/index.json\"/></packageSources></configuration>");

await Run("dotnet", ["build", "-c", "Release"]);
await Smoke("dotnet", [Path.Combine(workspace, "bin/Release/net10.0/Consumer.dll")]);
await Run("python3", [Path.Combine(root, "native/verify-terminal-width.py"), "dotnet", Path.Combine(workspace, "bin/Release/net10.0/Consumer.dll")]);
foreach (string mode in new[] { "self-contained", "single-file", "aot" })
{
    Console.WriteLine($"[Package {mode}]");
    string destination = Path.Combine(workspace, mode);
    var publish = new List<string> { "publish", "-c", "Release", "-r", "linux-x64", "--self-contained", "true", "-o", destination };
    if (mode == "aot") publish.Add("-p:PublishAot=true");
    else publish.Add("-p:PublishTrimmed=true");
    if (mode == "single-file") { publish.Add("-p:PublishSingleFile=true"); publish.Add("-p:IncludeNativeLibrariesForSelfExtract=true"); }
    await Run("dotnet", publish);
    await Smoke(Path.Combine(destination, "Consumer"), []);
    if (mode == "aot")
    {
        await Run("python3", [Path.Combine(root, "native/verify-headless.py"), Path.Combine(destination, "Consumer")]);
        await Run("python3", [Path.Combine(root, "native/verify-terminal-width.py"), Path.Combine(destination, "Consumer")]);
    }
    if (mode == "self-contained")
    {
        string library = Path.Combine(destination, "libopentui.so");
        byte[] original = await File.ReadAllBytesAsync(library);
        await File.WriteAllBytesAsync(library, [0, 1, 2]);
        var corrupt = await Run(Path.Combine(destination, "Consumer"), ["--expect-load-failure"], quiet: true);
        if (!corrupt.Contains("checksum mismatch")) throw new Exception("Corrupt asset was not diagnosed: " + corrupt);
        File.Delete(library);
        var missing = await Run(Path.Combine(destination, "Consumer"), ["--expect-load-failure"], quiet: true);
        if (!missing.Contains("missing")) throw new Exception("Missing asset was not diagnosed: " + missing);
        await File.WriteAllBytesAsync(library, original);
    }
}
Console.WriteLine("Package verification passed: " + workspace);

async Task Smoke(string file, IEnumerable<string> arguments)
{
    string output = await Run(file, arguments, quiet: true);
    if (output.Replace("\r\n", "\n") != "OK\n") throw new Exception("Consumer leaked native output or failed: " + output);
}
async Task<string> Run(string file, IEnumerable<string> arguments, bool quiet = false)
{
    var info = new ProcessStartInfo(file) { WorkingDirectory = workspace, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
    foreach (var argument in arguments) info.ArgumentList.Add(argument);
    info.Environment["NUGET_PACKAGES"] = cache;
    info.Environment["TERM"] = "dumb";
    info.Environment["COLUMNS"] = "1"; info.Environment["LINES"] = "1";
    info.Environment["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = Path.Combine(workspace, "extracted");
    using var process = Process.Start(info) ?? throw new Exception("Unable to start " + file);
    process.StandardInput.Close();
    var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
    using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8));
    try { await process.WaitForExitAsync(deadline.Token); }
    catch { process.Kill(entireProcessTree: true); throw; }
    string output = await stdout, error = await stderr;
    if (!quiet) { Console.Write(output); Console.Error.Write(error); }
    if (process.ExitCode != 0) throw new Exception($"{file} exited {process.ExitCode}\n{output}\n{error}");
    if (quiet && error.Length != 0) throw new Exception("Consumer wrote stderr: " + error);
    return output;
}
