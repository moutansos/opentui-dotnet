#load "Acquisition.csx"
#nullable enable annotations
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net.Http;
using System.Threading;

string Root([CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, ".."));
string root = Root();
string runRoot = Path.Combine("/tmp/opencode", "issue83-acquisition-tests-" + Guid.NewGuid().ToString("N"));
string temp = Path.Combine(runRoot, "fixtures");
Directory.CreateDirectory(runRoot);
JsonNode manifest = JsonNode.Parse(File.ReadAllBytes(Path.Combine(root, "native/opentui.lock.json")))!;
JsonNode asset = manifest["artifacts"]!["linux-x64"]!;
RejectNetwork handler = new();
HttpClient client = new(handler);
int checks = 0;
bool succeeded = false;
string stage = Path.Combine(temp, ".build_output/native/0.8.4/linux-x64");
try
{
string cacheRoot = root;
if (Args.Contains("--cold-online"))
{
    // Bootstrap BEFORE touching the repository cache. A clean checkout has no
    // .build_output/cache; the subsequent fixtures use this isolated cold pin.
    string cold = Path.Combine(runRoot, "cold-pin");
    CopyInputs(cold);
    CountingNetwork network = new();
    using (HttpClient online = new(network) { Timeout = TimeSpan.FromMinutes(10) })
    {
        await Acquisition.Pin(cold, "0.8.4", "linux-x64", false, online);
        int calls = network.Calls;
        Check(calls == 16, "cold pin uses six metadata, six npm, one source and three build-source requests");
        await Acquisition.Restore(cold, "linux-x64", true, true, online);
        await Acquisition.Pin(cold, "0.8.4", "linux-x64", true, online);
        Check(network.Calls == calls, "warm offline restore/pin makes zero further HTTP requests");
        foreach (string file in new[] { "opentui.lock.json", "api-coverage.md", "SOURCE-BUNDLE.json", "NativeVersion.props" })
            Check(File.ReadAllBytes(Path.Combine(cold, "native", file)).SequenceEqual(File.ReadAllBytes(Path.Combine(root, "native", file))), "cold online versus committed/warm offline deterministic " + file);
        Console.WriteLine($"Cold online/warm offline proof passed: {calls} cold HTTP requests, zero warm requests; {cold}");
        string coldRestore = Path.Combine(runRoot, "cold-restore");
        Directory.CreateDirectory(Path.Combine(coldRestore, "native"));
        foreach (string file in new[] { "opentui.lock.json", "SOURCE-RELINK.md", "SOURCE-BUNDLE.json" })
            File.Copy(Path.Combine(root, "native", file), Path.Combine(coldRestore, "native", file));
        await Acquisition.Restore(coldRestore, "linux-x64", false, false, online);
        Check(network.Calls == calls + 2, "cold ordinary restore fetches only locked platform/source archives, never metadata");
        await Acquisition.Restore(coldRestore, "linux-x64", false, true, online);
        Check(network.Calls == calls + 2, "warm ordinary restore makes zero additional HTTP requests");
        Console.WriteLine("Cold locked restore / warm offline proof passed: 2 archive requests, no metadata, zero warm requests; " + coldRestore);
    }
    cacheRoot = cold;
}
CopyInputs(temp);
CopyCache(cacheRoot, temp);
await Acquisition.Restore(temp, "linux-x64", false, true, client);
await Acquisition.Restore(temp, "linux-x64", false, true, client);
Check(handler.Calls == 0, "offline restore must not request metadata or HTTP");
foreach (var item in manifest["artifacts"]!.AsObject().Where(p => p.Key != "linux-x64"))
{
    string rid = item.Key;
    JsonNode artifact = item.Value!;
    string filename = Acquisition.S(artifact, "filename");
    string libraryPath = Path.Combine(temp, ".build_output/native/0.8.4", rid, filename);
    string canonicalHeader = Path.Combine(stage, "opentui.h");
    File.Delete(canonicalHeader);
    await Acquisition.Restore(temp, rid, false, true, client);
    byte[] image = File.ReadAllBytes(libraryPath);
    Check(Acquisition.Hash(image) == Acquisition.S(artifact, "sha256"), "offline exact RID restore: " + rid);
    Check(Acquisition.Hash(File.ReadAllBytes(canonicalHeader)) == Acquisition.HeaderHash, "alternate RID restore also stages the canonical header: " + rid);
    string[] required = manifest["requiredExports"]!.AsArray().Select(node => node!.GetValue<string>()).ToArray();
    if (rid == "win-x64")
    {
        Check(filename == "opentui.dll" && !File.Exists(Path.Combine(Path.GetDirectoryName(libraryPath)!, "libopentui.so")), "Windows restore stages only the locked DLL filename");
        JsonObject inspection = await Acquisition.Inspect(image, rid, required);
        string[] exports = inspection["exports"]!.AsArray().Select(node => node!.GetValue<string>()).ToArray();
        Check(exports.Length == 426, "reviewed Windows named export count");
        Acquisition.CheckRequiredExports(rid, exports, required);
        Reject(() => Acquisition.CheckRequiredExports(rid, exports.Where(name => name != "ot_context_create"), required),
            "Required export mismatch", "Windows may not omit a checked export");
        Reject(() => Acquisition.CheckRequiredExports("linux-x64", exports, required), "Required export mismatch", "Linux requires the standalone Yoga setter");
        byte[] wrongMachine = (byte[])image.Clone();
        int coff = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(wrongMachine.AsSpan(0x3c)) + 4;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(wrongMachine.AsSpan(coff), 0xaa64);
        await Fail(() => Acquisition.Inspect(wrongMachine, rid, required), "DLL/machine mismatch", "reject PE arm64 header for Windows x64");
    }
    File.Copy(Path.Combine(stage, "libopentui.so"), libraryPath, overwrite: true);
    await Fail(() => Acquisition.Restore(temp, rid, false, true, client), "Checksum/length mismatch", "reject glibc x64 image substituted for " + rid);
    string expectedError = rid switch
    {
        "win-x64" => "Invalid PE image",
        "linux-musl-x64" => "ELF dependencies",
        _ => "ELF class/data/type/machine mismatch"
    };
    await Fail(() => Acquisition.Inspect(File.ReadAllBytes(libraryPath), rid, required), expectedError, "image inspection rejects a wrong image for " + rid);
    File.Delete(libraryPath);
}
await Acquisition.Restore(temp, "linux-x64", true, true, client);
byte[] library = File.ReadAllBytes(Path.Combine(stage, "libopentui.so")), header = File.ReadAllBytes(Path.Combine(stage, "opentui.h"));
File.Delete(Path.Combine(stage, "opentui.h"));
await Acquisition.Restore(temp, "linux-x64", false, true, client);
Check(File.ReadAllBytes(Path.Combine(stage, "opentui.h")).SequenceEqual(header), "valid so must not bypass missing header");
foreach (string name in new[] { "libopentui.so", "opentui.h" })
{
    File.WriteAllBytes(Path.Combine(stage, name), new byte[] { 1 });
    await Fail(() => Acquisition.Restore(temp, "linux-x64", false, true, client), "Checksum/length mismatch", "corrupt staged " + name);
    File.WriteAllBytes(Path.Combine(stage, name), name.EndsWith(".so") ? library : header);
}
foreach (JsonNode? notice in manifest["notices"]!.AsArray())
{
    string path = Path.Combine(temp, "native", Acquisition.S(notice!, "path"));
    byte[] original = File.ReadAllBytes(path);
    File.WriteAllBytes(path, new byte[] { 7 });
    await Fail(() => Acquisition.Restore(temp, "linux-x64", false, true, client), "Checksum/length mismatch", "corrupt notice " + path);
    File.Delete(path);
    await Acquisition.Restore(temp, "linux-x64", false, true, client);
    Check(File.ReadAllBytes(path).SequenceEqual(original), "notice reconstruction: " + path);
    Check(notice!["originSha256"] != null && notice["originBytes"] != null, "locked notice source provenance");
}
Check(manifest["notices"]!.AsArray().Count == 15, "all 15 notices are locked");
string unexpected = Path.Combine(temp, "native/notices/STALE"); File.WriteAllText(unexpected, "stale");
await Fail(() => Acquisition.Restore(temp, "linux-x64", true, true, client), "Unexpected notice", "stale notices rejected"); File.Delete(unexpected);

// Malformed archives are synthetic: never extract archive-controlled paths.
foreach (string name in new[] { "../escape", "/absolute", "package/../../escape", "package\\escape", "C:escape", "package/./escape", "package/file/" })
    Reject(() => Acquisition.Members(Tar(new[] { (name, TarEntryType.RegularFile, new byte[] { 1 }) })), "Unsafe", "archive path " + name);
foreach (TarEntryType kind in new[] { TarEntryType.SymbolicLink, TarEntryType.HardLink, TarEntryType.Fifo })
{
    byte[] archive = Tar(new[] { ("package/file", kind, Array.Empty<byte>()) });
    Reject(() => Acquisition.Members(archive), "Nonregular", "platform archive " + kind);
    Reject(() => Acquisition.Members(archive, _ => true, true), "Nonregular", "selected source member " + kind);
}
byte[] linkedSource = Tar(new[] { ("unselected/link", TarEntryType.SymbolicLink, Array.Empty<byte>()) });
Check(Acquisition.Members(linkedSource, _ => false, true).Count == 0, "unselected legitimate source links never followed");
Reject(() => Acquisition.Members(Tar(new[] { ("package/file", TarEntryType.RegularFile, new byte[] { 1 }), ("package/file", TarEntryType.RegularFile, new byte[] { 2 }) })), "Duplicate", "duplicate members");
Reject(() => Acquisition.SafePath(temp, "../escape"), "Unsafe", "destination traversal");
string link = Path.Combine(temp, "linked"); File.CreateSymbolicLink(link, Path.Combine(temp, "native/opentui.lock.json"));
Reject(() => Acquisition.SafePath(temp, "linked"), "Linked", "linked destination"); File.Delete(link);
Directory.CreateDirectory(Path.Combine(temp, "directory-output"));
Reject(() => Acquisition.ValidateOutputPaths(temp, new[] { "directory-output" }), "is a directory", "non-file output rejected before publication");

JsonNode receipt = JsonNode.Parse(File.ReadAllBytes(Path.Combine(temp, ".build_output/cache/metadata-0.8.4.json")))!;
Check(Acquisition.Hash(File.ReadAllBytes(Path.Combine(temp, ".build_output/cache/metadata-0.8.4.json"))) == Acquisition.ReceiptHash,
    "canonical receipt matches the reviewed recipe, independently of prior locks");
foreach (string side in new[] { "core", "platform" })
    foreach (string field in new[] { "name", "version", "gitHead" })
    {
        var invalid = receipt.DeepClone(); invalid[side]![field] = "wrong";
        Reject(() => Acquisition.ValidatePair(invalid["core"]!, invalid["platform"]!, "0.8.4", Acquisition.Commit), "mismatch", side + " " + field);
    }
// Regression: a poisoned self-consistent receipt/archive must not become a new
// trust root when no 0.8 lock exists. Platform poison keeps the official .so/.h.
foreach (string side in new[] { "core", "platform" })
{
    string officialIntegrity = side == "core" ? Acquisition.CoreIntegrity : Acquisition.PlatformIntegrity;
    var files = Acquisition.Members(File.ReadAllBytes(Path.Combine(temp, ".build_output/cache", NpmCache(officialIntegrity))));
    if (side == "core") files["package/review-poison.js"] = Acquisition.Bytes("export const poisoned = true;\n");
    else files["package/LICENSE"] = Acquisition.Bytes("Poisoned notice with official library and header unchanged.\n");
    Acquisition.PackageIdentity(files, side == "core" ? "@opentui/core" : "@opentui/core-linux-x64", "0.8.4");
    if (side == "platform") Check(Acquisition.Hash(files["package/libopentui.so"]) == Acquisition.LibraryHash
        && Acquisition.Hash(files["package/opentui.h"]) == Acquisition.HeaderHash, "notice poison preserves official .so/header");
    byte[] poisonedArchive = Tar(files.Select(p => (p.Key, TarEntryType.RegularFile, p.Value)));
    string poisonedIntegrity = "sha512-" + Convert.ToBase64String(System.Security.Cryptography.SHA512.HashData(poisonedArchive));
    JsonNode poisonedReceipt = receipt.DeepClone(); poisonedReceipt[side]!["dist"]!["integrity"] = poisonedIntegrity;
    Reject(() => Acquisition.ValidatePair(poisonedReceipt["core"]!, poisonedReceipt["platform"]!, "0.8.4", Acquisition.Commit),
        "Unreviewed npm archive integrity", "reviewed " + side + " archive integrity is an independent anchor");
    foreach (bool legacy in new[] { false, true })
    {
        foreach (bool offline in new[] { false, true })
        {
            string poisoned = Path.Combine(runRoot, $"poison-cache-{side}-{legacy}-{offline}");
            CopyInputs(poisoned); CopyCache(temp, poisoned); SetPriorLock(poisoned, legacy);
            File.WriteAllBytes(Path.Combine(poisoned, ".build_output/cache/metadata-0.8.4.json"), Acquisition.Serialize(poisonedReceipt));
            File.WriteAllBytes(Path.Combine(poisoned, ".build_output/cache", NpmCache(poisonedIntegrity)), poisonedArchive);
            var before = PublishedSnapshot(poisoned);
            await Fail(() => Acquisition.Pin(poisoned, "0.8.4", "linux-x64", offline, client), "Reviewed metadata receipt checksum mismatch",
                "poisoned " + side + " receipt/archive rejected with " + (legacy ? "legacy" : "absent") + " prior lock");
            Check(Same(before, PublishedSnapshot(poisoned)), "poisoned cache publishes no lock/notices/inventory/staged outputs");
            Check(handler.Calls == 0, "poisoned cache never falls back to HTTP, even without --offline");
            Directory.Delete(poisoned, recursive: true);
        }
        string firstOnline = Path.Combine(runRoot, $"poison-online-{side}-{legacy}");
        CopyInputs(firstOnline); CopyCache(temp, firstOnline); SetPriorLock(firstOnline, legacy);
        File.Delete(Path.Combine(firstOnline, ".build_output/cache/metadata-0.8.4.json"));
        File.WriteAllBytes(Path.Combine(firstOnline, ".build_output/cache", NpmCache(poisonedIntegrity)), poisonedArchive);
        var initial = PublishedSnapshot(firstOnline);
        MetadataNetwork discovery = new(poisonedReceipt);
        using (HttpClient online = new(discovery))
            await Fail(() => Acquisition.Pin(firstOnline, "0.8.4", "linux-x64", false, online), "Reviewed metadata receipt checksum mismatch",
                "first online discovery is not TOFU for " + side);
        Check(discovery.Calls == 2, "unreviewed online discovery rejected before any archive fetch");
        Check(Same(initial, PublishedSnapshot(firstOnline)), "unreviewed online discovery publishes no outputs");
        Check(!File.Exists(Path.Combine(firstOnline, ".build_output/cache/metadata-0.8.4.json")), "unreviewed online receipt is not cached");
        Directory.Delete(firstOnline, recursive: true);
    }
}
Console.WriteLine("Receipt/archive poison regression passed: both package archives, absent/legacy locks, cached online/offline and first-online discovery");

// Deterministic review diagnostics include historical locks without a header.
JsonNode reportCurrent = JsonNode.Parse("{\"exports\":[\"z\",\"c\",\"B\"],\"artifacts\":{\"linux-x64\":{\"header\":{\"sha256\":\"new-header\"}}}}")!;
JsonNode reportPrevious = JsonNode.Parse("{\"exports\":[\"b\",\"z\",\"A\"],\"artifacts\":{\"linux-x64\":{\"header\":{\"sha256\":\"old-header\"}}}}")!;
Check(Acquisition.ChangeReport(reportPrevious, reportCurrent) == "Header SHA-256: old-header -> new-header\nAdded exports (2): B, c\nRemoved exports (2): A, b", "sorted ordinal export/header diff report");
JsonNode reordered = JsonNode.Parse("{\"exports\":[\"A\",\"z\",\"b\"],\"artifacts\":{\"linux-x64\":{\"header\":{\"sha256\":\"old-header\"}}}}")!;
Check(Acquisition.ChangeReport(reordered, reportCurrent) == Acquisition.ChangeReport(reportPrevious, reportCurrent), "report independent of previous array order");
Check(Acquisition.ChangeReport(JsonNode.Parse("{\"exports\":[\"legacy\"]}"), reportCurrent)
    == "Header SHA-256: (not recorded in prior lock) -> new-header\nAdded exports (3): B, c, z\nRemoved exports (1): legacy", "historical lock without header is reported explicitly");
Check(Acquisition.ChangeReport(null, reportCurrent) == "Header SHA-256: (no prior lock) -> new-header\nAdded exports (3): B, c, z\nRemoved exports (0): (none)", "initial pin review report");
Check(Acquisition.ChangeReport(reportCurrent, reportCurrent) == "Header SHA-256: new-header -> new-header\nAdded exports (0): (none)\nRemoved exports (0): (none)", "unchanged pin review report");
foreach (string package in new[] { "@opentui/core", "@opentui/core-linux-x64" })
    foreach (string field in new[] { "name", "version" })
    {
        JsonObject identity = new() { ["name"] = package, ["version"] = "0.8.4" }; identity[field] = "wrong";
        Reject(() => Acquisition.PackageIdentity(new() { ["package/package.json"] = Acquisition.Serialize(identity) }, package, "0.8.4"), "mismatch", "archive identity/version");
    }
Reject(() => Acquisition.CheckHeaders(header, new byte[] { 1 }), "header mismatch", "source/published header equality");
var functions = Acquisition.HeaderFunctions(header);
Check(functions.Count == 270 && functions["ot_context_abi_version"] == "uint32_t" && functions["ot_clipboard_service_create"] == "int32_t"
    && functions["ot_clipboard_operation_poll"] == "uint8_t" && functions["ot_context_create"] == "ot_status", "mixed header return types retained");
Reject(() => Acquisition.MatchChecked(functions.Keys.Skip(1), functions.Keys), "inventory mismatch", "missing checked export");
Reject(() => Acquisition.MatchChecked(functions.Keys.Append("ot_invented"), functions.Keys), "inventory mismatch", "extra checked export");
Check(manifest["survivingLegacyImports"]!.AsArray().Count == 14 && manifest["removedLegacyImports"]!.AsArray().Count > 0, "legacy import removal is reported, not a pin compatibility gate");

// Full immutable replay uses the actual reviewed archives; injected transport
// throws on ANY attempt, independently of the offline flag.
await Acquisition.Pin(temp, "0.8.4", "linux-x64", false, client);
var snapshot = Snapshot();
await Acquisition.Pin(temp, "0.8.4", "linux-x64", true, client);
Check(Same(snapshot, Snapshot()), "online/cache-first and offline repins byte-identical");
await Acquisition.Pin(temp, "0.8.4", "linux-x64", true, client);
Check(Same(snapshot, Snapshot()), "repeated deterministic pin including source bundle");
// Generation is part of the candidate, not an after-publication best effort.
string policyPath = Path.Combine(temp, "native/abi-policy.json");
byte[] goodPolicy = File.ReadAllBytes(policyPath);
JsonNode badPolicy = JsonNode.Parse(goodPolicy)!;
badPolicy["pointers"]!.AsObject().Remove("ot_context_create:0");
File.WriteAllBytes(policyPath, Acquisition.Serialize(badPolicy));
var beforeBadGeneration = Snapshot();
await Fail(() => Acquisition.Pin(temp, "0.8.4", "linux-x64", true, client), "Missing/unused pointer policy", "failed candidate ABI generation");
Check(Same(beforeBadGeneration, Snapshot()), "failed generation publishes no bindings, lock, inventory, notices or staged assets");
File.WriteAllBytes(policyPath, goodPolicy);
foreach (bool legacy in new[] { false, true })
{
    string trusted = Path.Combine(runRoot, "trusted-prior-" + legacy);
    CopyInputs(trusted); CopyCache(temp, trusted); SetPriorLock(trusted, legacy);
    string diagnostics;
    using (StringWriter capture = new())
    {
        TextWriter original = Console.Out;
        try { Console.SetOut(capture); await Acquisition.Pin(trusted, "0.8.4", "linux-x64", true, client); }
        finally { Console.SetOut(original); }
        diagnostics = capture.ToString();
    }
    Check(Same(snapshot, PublishedSnapshot(trusted)), "prior lock/header/export diagnostics never affect generated files");
    Check(diagnostics.Contains(legacy ? "(not recorded in prior lock)" : "(no prior lock)", StringComparison.Ordinal)
        && diagnostics.Contains("Added exports (1939):", StringComparison.Ordinal)
        && diagnostics.Contains(legacy ? "Removed exports (1): historicalExport" : "Removed exports (0): (none)", StringComparison.Ordinal), "Pin emits the actual initial/historical change report");
    Directory.Delete(trusted, recursive: true);
}
foreach (string path in new[] {
    Path.Combine(temp, ".build_output/cache/metadata-0.8.4.json"),
    Path.Combine(temp, ".build_output/cache/" + Acquisition.SourceHash + ".source"),
    Path.Combine(temp, ".build_output/cache/" + Convert.ToHexString(Convert.FromBase64String(Acquisition.S(asset, "integrity").Substring(7))).ToLowerInvariant() + ".tgz"),
    Path.Combine(stage, "libopentui.so"), Path.Combine(stage, "opentui.h"), Path.Combine(temp, "native/SOURCE-BUNDLE.json") })
{
    byte[] original = File.ReadAllBytes(path); File.WriteAllBytes(path, new byte[] { 1 });
    var failedSnapshot = Snapshot();
    await Fail(() => Acquisition.Pin(temp, "0.8.4", "linux-x64", true, client), "mismatch", "corrupt receipt/source/platform cache or pinned output");
    Check(Same(failedSnapshot, Snapshot()), "failed pin leaves lock/notices/inventory/staged outputs unchanged");
    File.WriteAllBytes(path, original);
}
string platformCache = Path.Combine(temp, ".build_output/cache/" + Convert.ToHexString(Convert.FromBase64String(Acquisition.S(asset, "integrity").Substring(7))).ToLowerInvariant() + ".tgz");
byte[] cacheBytes = File.ReadAllBytes(platformCache); File.Delete(platformCache); File.Delete(Path.Combine(stage, "opentui.h"));
await Fail(() => Acquisition.Restore(temp, "linux-x64", false, true, client), "Offline cache missing: " + platformCache, "precise missing-cache diagnosis");
File.WriteAllBytes(platformCache, cacheBytes); await Acquisition.Restore(temp, "linux-x64", true, true, client);
Check(handler.Calls == 0, "all warm online/offline operations used zero HTTP calls");
Console.WriteLine($"Acquisition checks passed: {checks} assertions; {handler.Calls} fixture HTTP requests; fixtures at {temp}");
succeeded = true;
}
finally
{
    client.Dispose();
    if (succeeded && !Args.Contains("--keep-scratch"))
    {
        Directory.Delete(runRoot, recursive: true); // Only the unique tree created by this run.
        Console.WriteLine("Removed owned acquisition test scratch: " + runRoot);
    }
    else Console.WriteLine("Retained acquisition test scratch for diagnostics: " + runRoot);
}

void Check(bool valid, string label) { if (!valid) throw new Exception(label); checks++; }
void Reject(Action action, string expected, string label)
{
    try { action(); } catch (InvalidDataException error) when (error.Message.Contains(expected, StringComparison.OrdinalIgnoreCase)) { checks++; return; }
    throw new Exception("Expected rejection: " + label);
}
async Task Fail(Func<Task> action, string expected, string label)
{
    try { await action(); } catch (InvalidDataException error) when (error.Message.Contains(expected, StringComparison.OrdinalIgnoreCase)) { checks++; return; }
    throw new Exception("Expected rejection: " + label);
}
Dictionary<string, string> Snapshot() => PublishedSnapshot(temp);
Dictionary<string, string> PublishedSnapshot(string directory) => new[] { "native", "Bbt.OpenTui/Interop/Generated", ".build_output/native", ".build_output/source" }
    .Where(d => Directory.Exists(Path.Combine(directory, d))).SelectMany(d => Directory.GetFiles(Path.Combine(directory, d), "*", SearchOption.AllDirectories))
    .ToDictionary(p => Path.GetRelativePath(directory, p), p => Acquisition.Hash(File.ReadAllBytes(p)), StringComparer.Ordinal);
bool Same(Dictionary<string, string> a, Dictionary<string, string> b) => a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out string value) && p.Value == value);
void CopyInputs(string destination)
{
    foreach (string directory in new[] { "native", "Bbt.OpenTui/Interop" })
    {
        Directory.CreateDirectory(Path.Combine(destination, directory));
        foreach (string path in Directory.GetFiles(Path.Combine(root, directory), "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (relative.Contains("/bin/") || relative.Contains("/obj/") || relative.Contains("/__pycache__/")) continue;
            string target = Path.Combine(destination, relative); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(path, target);
        }
    }
}
string NpmCache(string integrity) => Convert.ToHexString(Convert.FromBase64String(integrity.Substring(7))).ToLowerInvariant() + ".tgz";
void SetPriorLock(string destination, bool legacy)
{
    string path = Path.Combine(destination, "native/opentui.lock.json");
    if (legacy) File.WriteAllText(path, "{\"schemaVersion\":1,\"version\":\"0.5.11\",\"exports\":[\"historicalExport\"]}");
    else File.Delete(path);
}
void CopyCache(string source, string destination)
{
    string[] names = new[] { "metadata-0.8.4.json", NpmCache(Acquisition.CoreIntegrity), Acquisition.SourceHash + ".source" }
        .Concat(manifest["artifacts"]!.AsObject().Select(p => NpmCache(Acquisition.S(p.Value!, "integrity"))))
        .Concat(manifest["artifacts"]!.AsObject().Where(p => p.Key != "linux-x64").Select(p => "metadata-0.8.4-" + p.Key + ".json"))
        .Concat(manifest["externalSources"]!.AsArray().Select(n => Acquisition.S(n!, "sha256") + ".source")).ToArray();
    Directory.CreateDirectory(Path.Combine(destination, ".build_output/cache"));
    foreach (string name in names)
    {
        string original = Path.Combine(source, ".build_output/cache", name);
        if (!File.Exists(original)) throw new InvalidDataException("Fixture cache missing: " + original + "; run AcquisitionTests.csx -- --cold-online to bootstrap independently of the repository cache.");
        File.Copy(original, Path.Combine(destination, ".build_output/cache", name));
    }
}
byte[] Tar(IEnumerable<(string Name, TarEntryType Kind, byte[] Data)> members)
{
    using MemoryStream memory = new();
    using (GZipStream gzip = new(memory, CompressionMode.Compress, true))
    using (TarWriter writer = new(gzip, true))
        foreach (var item in members)
        {
            PaxTarEntry entry = new(item.Kind, item.Name);
            if (item.Kind == TarEntryType.RegularFile) entry.DataStream = new MemoryStream(item.Data);
            if (item.Kind is TarEntryType.SymbolicLink or TarEntryType.HardLink) entry.LinkName = "other";
            writer.WriteEntry(entry);
        }
    return memory.ToArray();
}
sealed class RejectNetwork : HttpMessageHandler
{
    public int Calls { get; private set; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Calls++; throw new InvalidOperationException("Unexpected HTTP request: " + request.RequestUri);
    }
}
sealed class CountingNetwork : DelegatingHandler
{
    public CountingNetwork() : base(new HttpClientHandler()) { }
    public int Calls { get; private set; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Calls++; return base.SendAsync(request, token);
    }
}
sealed class MetadataNetwork : HttpMessageHandler
{
    readonly JsonNode receipt;
    public MetadataNetwork(JsonNode receipt) { this.receipt = receipt; }
    public int Calls { get; private set; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Calls++;
        string side = request.RequestUri!.AbsoluteUri switch
        {
            "https://registry.npmjs.org/@opentui/core/0.8.4" => "core",
            "https://registry.npmjs.org/@opentui/core-linux-x64/0.8.4" => "platform",
            _ => throw new InvalidOperationException("Unexpected archive HTTP fallback: " + request.RequestUri)
        };
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(receipt[side]!.ToJsonString()) });
    }
}
