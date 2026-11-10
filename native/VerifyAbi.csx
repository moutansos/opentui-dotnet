// Explicit upgrade-time probe. Requires Zig; ordinary build/test and consumers do not.
using System.Formats.Tar;
using System.IO.Compression;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

string Root([CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, ".."));
string root = Root();
JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "native/opentui.lock.json")));
string commit = manifest.RootElement.GetProperty("sourceCommit").GetString()!;
byte[] bytes = File.ReadAllBytes(Path.Combine(root, ".build_output/cache", commit + ".tgz"));
if (Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() != manifest.RootElement.GetProperty("sourceSha256").GetString()) throw new Exception("Source hash mismatch.");
JsonDocument expected = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "native/abi-layout.json")));
if (expected.RootElement.GetProperty("SourceCommit").GetString() != commit) throw new Exception("ABI layout SourceCommit must match opentui.lock.json; rerun the exact-source ABI probe after changing the pin.");
string? rid = expected.RootElement.GetProperty("Rid").GetString();
if (rid == null || !manifest.RootElement.GetProperty("artifacts").TryGetProperty(rid, out _)) throw new Exception($"ABI layout Rid '{rid}' must exist in opentui.lock.json artifacts.");
Dictionary<string, string> sources = new();
using (MemoryStream stream = new(bytes))
using (GZipStream gzip = new(stream, CompressionMode.Decompress))
using (TarReader tar = new(gzip))
{
    TarEntry? entry;
    while ((entry = tar.GetNextEntry()) != null)
        if (new[] { "lib.zig", "ansi.zig", "handles.zig", "yoga.zig", "text-buffer.zig" }.Any(name => entry.Name.EndsWith("/packages/native/src/" + name)))
        { using StreamReader reader = new(entry.DataStream!); sources[Path.GetFileName(entry.Name)] = reader.ReadToEnd(); }
}
StringBuilder code = new("const std = @import(\"std\");\n");
foreach ((string, string) pair in new[] { ("ansi.zig", "RGBA"), ("handles.zig", "Handle"), ("lib.zig", "ExternalCapabilities"), ("lib.zig", "ExternalMeasureResult"), ("lib.zig", "ExternalLogicalCursor"), ("lib.zig", "ExternalVisualCursor"), ("yoga.zig", "ExternalYogaLayout"), ("text-buffer.zig", "StyledChunk"), ("lib.zig", "ExternalHighlight"), ("lib.zig", "ExternalLineInfo") })
{
    string pattern = @"pub const " + pair.Item2 + @" = (?:extern struct \{[\s\S]*?\n\};|[^;]+;)";
    Match match = Regex.Match(sources[pair.Item1], pattern);
    if (!match.Success) throw new Exception("Could not extract exact ABI declaration " + pair.Item2);
    code.AppendLine(match.Value);
}
Dictionary<string, string> probes = new()
{
    ["ColorSize"] = "@sizeOf(RGBA)", ["ColorAlignment"] = "@alignOf(RGBA)", ["HandleSize"] = "@sizeOf(Handle)",
    ["CapabilitiesSize"] = "@sizeOf(ExternalCapabilities)", ["CapabilitiesNameOffset"] = "@offsetOf(ExternalCapabilities, \"term_name_ptr\")",
    ["CapabilitiesVersionOffset"] = "@offsetOf(ExternalCapabilities, \"term_version_ptr\")", ["CapabilitiesTailOffset"] = "@offsetOf(ExternalCapabilities, \"term_from_xtversion\")",
    ["MeasurementSize"] = "@sizeOf(ExternalMeasureResult)", ["LayoutSize"] = "@sizeOf(ExternalYogaLayout)",
    ["LogicalCursorSize"] = "@sizeOf(ExternalLogicalCursor)", ["VisualCursorSize"] = "@sizeOf(ExternalVisualCursor)",
    ["StyledChunkSize"] = "@sizeOf(StyledChunk)", ["StyledChunkAttributesOffset"] = "@offsetOf(StyledChunk, \"attributes\")",
    ["StyledChunkLinkOffset"] = "@offsetOf(StyledChunk, \"link_ptr\")", ["HighlightSize"] = "@sizeOf(ExternalHighlight)",
    ["HighlightReferenceOffset"] = "@offsetOf(ExternalHighlight, \"hl_ref\")", ["LineInfoSize"] = "@sizeOf(ExternalLineInfo)",
    ["LineInfoMaximumWidthOffset"] = "@offsetOf(ExternalLineInfo, \"width_cols_max\")"
};
code.AppendLine("pub fn main() void {");
foreach (KeyValuePair<string, string> pair in probes) code.AppendLine("std.debug.print(\"" + pair.Key + "={d}\\n\", .{" + pair.Value + "});");
code.AppendLine("}");
string probe = Path.Combine(root, ".build_output/abi-probe.zig");
File.WriteAllText(probe, code.ToString());
ProcessStartInfo info = new("zig") { RedirectStandardOutput = true, RedirectStandardError = true };
info.ArgumentList.Add("run"); info.ArgumentList.Add(probe);
Process process = Process.Start(info) ?? throw new Exception("Unable to start zig.");
Task<string> stdout = process.StandardOutput.ReadToEndAsync(); Task<string> stderr = process.StandardError.ReadToEndAsync();
process.WaitForExit(); Task.WaitAll(stdout, stderr);
if (process.ExitCode != 0) throw new Exception(stderr.Result);
foreach (string line in stderr.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries))
{
    string[] parts = line.Split('=');
    if (expected.RootElement.GetProperty(parts[0]).GetInt32() != int.Parse(parts[1])) throw new Exception("ABI layout changed: " + line);
    Console.WriteLine(line);
}
Console.WriteLine("Exact-source standalone ABI layout probe passed.");
process.Dispose(); expected.Dispose(); manifest.Dispose();
