// Explicit upgrade-time probe. Requires Zig; ordinary build/test and consumers do not.
using System.Formats.Tar;
using System.IO.Compression;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

string Root([CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file), ".."));
var root = Root();
var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "native/opentui.lock.json")));
string commit = manifest.RootElement.GetProperty("sourceCommit").GetString();
var bytes = File.ReadAllBytes(Path.Combine(root, ".build_output/cache", commit + ".tgz"));
if (Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() != manifest.RootElement.GetProperty("sourceSha256").GetString()) throw new Exception("Source hash mismatch.");
var expected = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "native/abi-layout.json")));
if (expected.RootElement.GetProperty("SourceCommit").GetString() != commit) throw new Exception("ABI layout SourceCommit must match opentui.lock.json; rerun the exact-source ABI probe after changing the pin.");
string rid = expected.RootElement.GetProperty("Rid").GetString();
if (rid == null || !manifest.RootElement.GetProperty("artifacts").TryGetProperty(rid, out _)) throw new Exception($"ABI layout Rid '{rid}' must exist in opentui.lock.json artifacts.");
var sources = new Dictionary<string, string>();
using (var stream = new MemoryStream(bytes))
using (var gzip = new GZipStream(stream, CompressionMode.Decompress))
using (var tar = new TarReader(gzip))
{
    TarEntry entry;
    while ((entry = tar.GetNextEntry()) != null)
        if (new[] { "lib.zig", "ansi.zig", "handles.zig", "yoga.zig" }.Any(name => entry.Name.EndsWith("/packages/native/src/" + name)))
        { using var reader = new StreamReader(entry.DataStream); sources[Path.GetFileName(entry.Name)] = reader.ReadToEnd(); }
}
var code = new StringBuilder("const std = @import(\"std\");\n");
foreach (var pair in new[] { ("ansi.zig", "RGBA"), ("handles.zig", "Handle"), ("lib.zig", "ExternalCapabilities"), ("lib.zig", "ExternalMeasureResult"), ("yoga.zig", "ExternalYogaLayout") })
{
    string pattern = @"pub const " + pair.Item2 + @" = (?:extern struct \{[\s\S]*?\n\};|[^;]+;)";
    var match = Regex.Match(sources[pair.Item1], pattern);
    if (!match.Success) throw new Exception("Could not extract exact ABI declaration " + pair.Item2);
    code.AppendLine(match.Value);
}
var probes = new Dictionary<string, string>
{
    ["ColorSize"] = "@sizeOf(RGBA)", ["ColorAlignment"] = "@alignOf(RGBA)", ["HandleSize"] = "@sizeOf(Handle)",
    ["CapabilitiesSize"] = "@sizeOf(ExternalCapabilities)", ["CapabilitiesNameOffset"] = "@offsetOf(ExternalCapabilities, \"term_name_ptr\")",
    ["CapabilitiesVersionOffset"] = "@offsetOf(ExternalCapabilities, \"term_version_ptr\")", ["CapabilitiesTailOffset"] = "@offsetOf(ExternalCapabilities, \"term_from_xtversion\")",
    ["MeasurementSize"] = "@sizeOf(ExternalMeasureResult)", ["LayoutSize"] = "@sizeOf(ExternalYogaLayout)"
};
code.AppendLine("pub fn main() void {");
foreach (var pair in probes) code.AppendLine("std.debug.print(\"" + pair.Key + "={d}\\n\", .{" + pair.Value + "});");
code.AppendLine("}");
string probe = Path.Combine(root, ".build_output/abi-probe.zig");
File.WriteAllText(probe, code.ToString());
var info = new ProcessStartInfo("zig") { RedirectStandardOutput = true, RedirectStandardError = true };
info.ArgumentList.Add("run"); info.ArgumentList.Add(probe);
var process = Process.Start(info);
var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
process.WaitForExit(); Task.WaitAll(stdout, stderr);
if (process.ExitCode != 0) throw new Exception(stderr.Result);
foreach (var line in stderr.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries))
{
    var parts = line.Split('=');
    if (expected.RootElement.GetProperty(parts[0]).GetInt32() != int.Parse(parts[1])) throw new Exception("ABI layout changed: " + line);
    Console.WriteLine(line);
}
Console.WriteLine("Exact-source standalone ABI layout probe passed.");
process.Dispose(); expected.Dispose(); manifest.Dispose();
