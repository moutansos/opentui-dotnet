#load "Acquisition.csx"
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Formats.Tar;
using System.IO.Compression;

string Root([CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, ".."));
string root = Root();
string temp = Path.Combine(root, ".build_output/acquisition-tests", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(Path.Combine(temp, "native"));
File.Copy(Path.Combine(root, "native/opentui.lock.json"), Path.Combine(temp, "native/opentui.lock.json"));
JsonNode manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(temp, "native/opentui.lock.json")))!;
JsonNode asset = manifest["artifacts"]!["linux-x64"]!;
string integrity = asset["integrity"].GetValue<string>();
string cacheName = Convert.ToHexString(Convert.FromBase64String(integrity.Substring(7))).ToLowerInvariant() + ".tgz";
Directory.CreateDirectory(Path.Combine(temp, ".build_output/cache"));
File.Copy(Path.Combine(root, ".build_output/cache", cacheName), Path.Combine(temp, ".build_output/cache", cacheName));
// Deliberately unusable URL proves valid cache and staged reuse need no network.
asset["url"] = "https://127.0.0.1:1/never-download";
File.WriteAllText(Path.Combine(temp, "native/opentui.lock.json"), manifest.ToJsonString());
await Acquisition.Restore(temp, "linux-x64", false);
await Acquisition.Restore(temp, "linux-x64", false);
string library = Path.Combine(temp, ".build_output/native", manifest["version"].GetValue<string>(), "linux-x64/libopentui.so");
File.WriteAllBytes(library, new byte[] { 1, 2, 3 });
await MustFail(() => Acquisition.Restore(temp, "linux-x64", false), "staged checksum");
File.Delete(library);
File.WriteAllBytes(Path.Combine(temp, ".build_output/cache", cacheName), new byte[] { 1 });
await MustFail(() => Acquisition.Restore(temp, "linux-x64", false), "archive integrity");
foreach (string name in new[] { "../escape", "/absolute", "package/../../escape", "package\\..\\escape" })
{
    using MemoryStream memory = new();
    using (GZipStream gzip = new(memory, CompressionMode.Compress, true))
    using (TarWriter tar = new(gzip, true))
    {
        PaxTarEntry entry = new(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(new byte[] { 1 }) };
        tar.WriteEntry(entry);
    }
    bool failed = false;
    try { Acquisition.Members(memory.ToArray()); } catch (InvalidDataException) { failed = true; }
    if (!failed) throw new Exception("Unsafe archive accepted: " + name);
}
Console.WriteLine("Acquisition checks passed (offline reuse, corruption, archive traversal).");
async Task MustFail(Func<Task> action, string name)
{
    try { await action(); } catch (InvalidDataException) { return; }
    throw new Exception("Expected failure: " + name);
}
