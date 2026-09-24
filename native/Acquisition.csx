#nullable enable annotations
using System.Net.Http;
using System.IO.Compression;
using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;

static class Acquisition
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    public static string HostRid()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            return "linux" + (RuntimeInformation.RuntimeIdentifier.Contains("musl") ? "-musl" : "") + "-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        return (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "win-" : "osx-") + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
    }
    static string S(JsonNode node, string key) => node[key]!.GetValue<string>();
    static async Task<JsonNode> Metadata(string package, string version) => JsonNode.Parse(await Http.GetStringAsync($"https://registry.npmjs.org/{package}/{version}"))!;
    static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    static void Atomic(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllBytes(temp, bytes); File.Move(temp, path, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    internal static async Task<byte[]> Archive(string root, string url, string integrity)
    {
        if (!integrity.StartsWith("sha512-")) throw new InvalidDataException("Expected SHA-512 npm integrity.");
        byte[] expected = Convert.FromBase64String(integrity.Substring(7));
        string cache = Path.Combine(root, ".build_output/cache", Convert.ToHexString(expected).ToLowerInvariant() + ".tgz");
        byte[] bytes;
        if (File.Exists(cache)) bytes = await File.ReadAllBytesAsync(cache);
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
            string temporary = cache + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (Stream response = await Http.GetStreamAsync(url))
                using (FileStream destination = File.Create(temporary)) await response.CopyToAsync(destination);
                bytes = await File.ReadAllBytesAsync(temporary);
                if (!CryptographicOperations.FixedTimeEquals(expected, SHA512.HashData(bytes))) throw new InvalidDataException("Downloaded archive integrity mismatch: " + url);
                File.Move(temporary, cache, true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        if (!CryptographicOperations.FixedTimeEquals(expected, SHA512.HashData(bytes))) throw new InvalidDataException($"Archive integrity mismatch: {url}; remove corrupt cache {cache} and restore again.");
        return bytes;
    }
    internal static Dictionary<string, byte[]> Members(byte[] archive)
    {
        Dictionary<string, byte[]> files = new();
        using MemoryStream stream = new(archive);
        using GZipStream gzip = new(stream, CompressionMode.Decompress);
        using TarReader tar = new(gzip);
        TarEntry? entry;
        while ((entry = tar.GetNextEntry()) != null)
        {
            string name = entry.Name.Replace('\\', '/');
            if (name.StartsWith("/") || name.Split('/').Any(p => p == "..") || name.Contains(':')) throw new InvalidDataException("Unsafe archive member: " + name);
            if (entry.EntryType == TarEntryType.SymbolicLink || entry.EntryType == TarEntryType.HardLink) throw new InvalidDataException("Archive links are not supported.");
            if (entry.DataStream == null) continue;
            using MemoryStream data = new(); entry.DataStream.CopyTo(data);
            if (!files.TryAdd(name, data.ToArray())) throw new InvalidDataException("Duplicate archive member: " + name);
        }
        return files;
    }
    public static async Task Restore(string root, string rid, bool all)
    {
        JsonNode manifest = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(root, "native/opentui.lock.json")))!;
        if (manifest["schemaVersion"]!.GetValue<int>() != 1) throw new InvalidDataException("Unsupported native lock schema.");
        JsonObject assets = manifest["artifacts"]!.AsObject();
        if (assets.Count != 1 || !assets.ContainsKey("linux-x64")) throw new InvalidDataException("This package project declares only linux-x64. Update packaging and runner verification together before expanding the lock matrix.");
        if (!all && !assets.ContainsKey(rid)) throw new PlatformNotSupportedException($"RID {rid} is not verified. Supported: {string.Join(", ", assets.Select(a => a.Key))}");
        foreach (KeyValuePair<string, JsonNode?> pair in assets.Where(a => all || a.Key == rid))
        {
            JsonNode asset = pair.Value!;
            string destination = Path.Combine(root, ".build_output/native", S(manifest, "version"), pair.Key, S(asset, "filename"));
            if (File.Exists(destination))
            {
                if (Hash(await File.ReadAllBytesAsync(destination)) != S(asset, "sha256")) throw new InvalidDataException("Native library checksum mismatch: " + destination);
                Console.WriteLine("Verified " + destination); continue;
            }
            Dictionary<string, byte[]> files = Members(await Archive(root, S(asset, "url"), S(asset, "integrity")));
            byte[] library = files[S(asset, "member")];
            if (Hash(library) != S(asset, "sha256")) throw new InvalidDataException("Extracted native checksum mismatch.");
            Atomic(destination, library);
            Console.WriteLine("Installed " + destination);
        }
    }
    public static async Task Pin(string root, string version, string rid)
    {
        if (!Regex.IsMatch(version, @"^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$")) throw new ArgumentException("An exact published version is required.");
        if (rid != "linux-x64") throw new PlatformNotSupportedException("Only linux-x64 has a verified artifact recipe and runner.");
        JsonNode core = await Metadata("@opentui/core", version);
        JsonNode platform = await Metadata("@opentui/core-linux-x64", version);
        string commit = S(core, "gitHead");
        if (!Regex.IsMatch(commit, "^[0-9a-f]{40}$") || S(platform, "gitHead") != commit) throw new InvalidDataException("Source provenance mismatch.");
        if (S(core, "version") != version || S(platform, "version") != version) throw new InvalidDataException("Version mismatch.");
        JsonNode dist = platform["dist"]!;
        Dictionary<string, byte[]> files = Members(await Archive(root, S(dist, "tarball"), S(dist, "integrity")));
        string sourceUrl = $"https://codeload.github.com/anomalyco/opentui/tar.gz/{commit}";
        string sourceCache = Path.Combine(root, ".build_output/cache", commit + ".tgz");
        byte[] sourceBytes = File.Exists(sourceCache) ? await File.ReadAllBytesAsync(sourceCache) : await Http.GetByteArrayAsync(sourceUrl);
        string existingLock = Path.Combine(root, "native/opentui.lock.json");
        if (File.Exists(existingLock))
        {
            JsonNode existing = JsonNode.Parse(await File.ReadAllTextAsync(existingLock))!;
            if (S(existing, "sourceCommit") == commit && S(existing, "sourceSha256") != Hash(sourceBytes)) throw new InvalidDataException("Source archive checksum mismatch.");
        }
        if (!File.Exists(sourceCache)) Atomic(sourceCache, sourceBytes);
        // Source contains legitimate symlinks. Read only regular Zig source members, never extract paths.
        SortedSet<string> exports = new(StringComparer.Ordinal);
        string miniaudioNotice = null;
        byte[] dependencyArchive = null;
        string minimumZig = "unknown";
        using (MemoryStream memory = new(sourceBytes))
        using (GZipStream gzip = new(memory, CompressionMode.Decompress))
        using (TarReader tar = new(gzip))
        {
            TarEntry? entry;
            while ((entry = tar.GetNextEntry()) != null)
                if (entry.Name.EndsWith("/packages/native/build.zig.zon") && entry.DataStream != null)
                {
                    using StreamReader reader = new(entry.DataStream);
                    Match match = Regex.Match(reader.ReadToEnd(), "minimum_zig_version\\s*=\\s*\"([^\"]+)\"");
                    if (match.Success) minimumZig = match.Groups[1].Value;
                }
                else if (entry.Name.EndsWith("/src/vendor/zig-deps.tar.gz") && entry.DataStream != null)
                {
                    using MemoryStream data = new(); entry.DataStream.CopyTo(data); dependencyArchive = data.ToArray();
                }
                else if (entry.Name.EndsWith("/src/vendor/miniaudio/miniaudio.h") && entry.DataStream != null)
                {
                    using StreamReader reader = new(entry.DataStream);
                    string header = reader.ReadToEnd();
                    int license = header.LastIndexOf("ALTERNATIVE 1", StringComparison.Ordinal);
                    if (license >= 0) miniaudioNotice = header.Substring(license);
                }
                else
                if (entry.Name.EndsWith(".zig") && entry.DataStream != null)
                {
                    using StreamReader reader = new(entry.DataStream);
                    foreach (Match match in Regex.Matches(reader.ReadToEnd(), @"(?:pub\s+)?export\s+fn\s+(\w+)")) exports.Add(match.Groups[1].Value);
                }
        }
        byte[] library = files["package/libopentui.so"];
        SortedSet<string> bindings = new(StringComparer.Ordinal);
        Dictionary<string, string> counterparts = new();
        foreach (string file in Directory.GetFiles(Path.Combine(root, "Bbt.OpenTui/Interop"), "*.cs"))
            foreach (Match match in Regex.Matches(File.ReadAllText(file), "EntryPoint = \"([^\"]+)\"[^\\n]+partial \\S+ (\\w+)\\("))
            {
                string export = match.Groups[1].Value, method = match.Groups[2].Value;
                bindings.Add(export);
                counterparts[export] = string.Join(", ", Directory.GetFiles(Path.Combine(root, "Bbt.OpenTui"), "*.cs", SearchOption.AllDirectories)
                    .Where(f => !f.Contains("/Interop/") && !f.Contains("/obj/") && File.ReadAllText(f).Contains("Native." + method))
                    .Select(f => "`" + Path.GetRelativePath(Path.Combine(root, "Bbt.OpenTui"), f) + "`"));
            }
        JsonObject asset = new() { ["package"] = "@opentui/core-linux-x64", ["version"] = version, ["url"] = S(dist, "tarball"), ["integrity"] = S(dist, "integrity"), ["member"] = "package/libopentui.so", ["sha256"] = Hash(library), ["filename"] = "libopentui.so", ["companions"] = new JsonArray() };
        JsonObject manifest = new() { ["schemaVersion"] = 1, ["version"] = version, ["sourceCommit"] = commit, ["sourceUrl"] = sourceUrl, ["sourceSha256"] = Hash(sourceBytes), ["provenance"] = "npm core and platform gitHead agree; source archive at exact commit", ["artifacts"] = new JsonObject { [rid] = asset }, ["toolchain"] = $"Official npm prebuild; source build.zig.zon requires Zig >= {minimumZig}. Full build flags/compiler revision not attested in package metadata.", ["requiredExportsFile"] = "api-coverage.md" };
        string oldPath = Path.Combine(root, "native/opentui.lock.json");
        manifest["requiredExports"] = new JsonArray(bindings.Select(s => (JsonNode)JsonValue.Create(s)).ToArray());
        manifest["licenses"] = new JsonArray(files.Keys.Where(s => Regex.IsMatch(s, @"package/(LICENSE.*|AUTHORS.*|PATENTS.*)$")).Select(s => (JsonNode)JsonValue.Create(s)).ToArray());
        if (dependencyArchive != null) manifest["sourceDependencies"] = new JsonObject { ["member"] = "packages/native/src/vendor/zig-deps.tar.gz", ["sha256"] = Hash(dependencyArchive), ["pins"] = "packages/native/src/vendor/update-zig-deps.sh at sourceCommit" };
        Console.WriteLine($"Pin {version} ({commit}), {rid}: {Hash(library)}");
        Console.WriteLine($"Source declares {exports.Count} exports; review binary inventory and binding compatibility before release.");
        Atomic(Path.Combine(root, ".build_output/native", version, rid, "libopentui.so"), library);
        System.Diagnostics.ProcessStartInfo info = new("nm") { RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add("-D"); info.ArgumentList.Add("--defined-only"); info.ArgumentList.Add(Path.Combine(root, ".build_output/native", version, rid, "libopentui.so"));
        using System.Diagnostics.Process process = System.Diagnostics.Process.Start(info) ?? throw new Exception("Unable to start nm.");
        Task<string> outputTask = process.StandardOutput.ReadToEndAsync(); Task<string> errorTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        string output = await outputTask; string error = await errorTask;
        if (process.ExitCode != 0) throw new Exception("nm export inventory failed: " + error);
        System.Diagnostics.ProcessStartInfo elfInfo = new("readelf") { RedirectStandardOutput = true, RedirectStandardError = true };
        elfInfo.ArgumentList.Add("--version-info"); elfInfo.ArgumentList.Add("--dynamic"); elfInfo.ArgumentList.Add(Path.Combine(root, ".build_output/native", version, rid, "libopentui.so"));
        using System.Diagnostics.Process elf = System.Diagnostics.Process.Start(elfInfo) ?? throw new Exception("Unable to start readelf.");
        Task<string> elfOutput = elf.StandardOutput.ReadToEndAsync(); Task<string> elfError = elf.StandardError.ReadToEndAsync();
        await elf.WaitForExitAsync();
        string elfText = await elfOutput, elfErrors = await elfError;
        if (elf.ExitCode != 0) throw new Exception("readelf failed: " + elfErrors);
        Version? glibc = Regex.Matches(elfText, @"GLIBC_(\d+\.\d+(?:\.\d+)?)").Cast<Match>().Select(m => Version.Parse(m.Groups[1].Value)).OrderBy(v => v).LastOrDefault();
        manifest["minimumOs"] = $"Linux glibc {glibc} (ELF version requirements); runtime verified on repository runner only";
        string[] dependencies = Regex.Matches(elfText, @"\(NEEDED\).*\[([^\]]+)\]").Cast<Match>().Select(m => m.Groups[1].Value).ToArray();
        string[] systemLibraries = new[] { "libc.so.6", "libm.so.6", "ld-linux-x86-64.so.2", "libpthread.so.0", "libdl.so.2", "librt.so.1" };
        if (dependencies.Except(systemLibraries).Any()) throw new InvalidDataException("Unreviewed companion dependencies: " + string.Join(", ", dependencies.Except(systemLibraries)));
        manifest["systemDependencies"] = new JsonArray(dependencies.Select(s => (JsonNode)JsonValue.Create(s)).ToArray());
        string[] binaryExports = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Last()).OrderBy(s => s, StringComparer.Ordinal).ToArray();
        foreach (string binding in bindings) if (!binaryExports.Contains(binding)) throw new InvalidDataException("Binding export absent: " + binding);
        JsonNode? previous = File.Exists(oldPath) ? JsonNode.Parse(File.ReadAllText(oldPath)) : null;
        string[] oldExports = previous?["exports"]?.AsArray().Select(s => s.GetValue<string>()).ToArray() ?? Array.Empty<string>();
        Console.WriteLine(oldExports.Length == 0 ? $"Initial export inventory: {binaryExports.Length} symbols" : "Added exports: " + string.Join(", ", binaryExports.Except(oldExports)));
        Console.WriteLine("Removed exports: " + string.Join(", ", oldExports.Except(binaryExports)));
        manifest["exports"] = new JsonArray(binaryExports.Select(s => (JsonNode)JsonValue.Create(s)).ToArray());
        System.Text.StringBuilder inventory = new($"# Native API coverage\n\nOpenTUI {version}, commit `{commit}`. Generated by explicit pin from the actual ELF dynamic export table and LibraryImport declarations. Every exported symbol is listed below.\n\nImplemented rows use serialized production wrappers and SafeHandle ownership (u32 handles except Yoga pointers). Inspection pointers are copied while locked, never owned. Tests: `Bbt.OpenTui.Tests/Rendering`, `Text`, `Interop`, `Integration`. Deferred exports are scheduled after the core surface; see `native/README.md` for subsystem priorities and ABI notes.\n\n| Export | Status | Managed group / reason |\n| --- | --- | --- |\n");
        foreach (string name in binaryExports)
        {
            if (!exports.Contains(name))
            {
                inventory.AppendLine($"| `{name}` | internal | Transitive C/C++ dependency symbol; not an OpenTUI ABI operation |");
                continue;
            }
            string group = name.Contains("udio") ? "Audio: deferred device/mixer API" : name.Contains("lipboard") ? "Clipboard: deferred platform services" : name.Contains("mage") ? "Images: deferred codecs/terminal transport" : name.Contains("mbeddedTerminal") ? "Embedded terminal: deferred emulator integration" : name.Contains("oga") ? "Layout" : name.Contains("dit") ? "Editing" : name.Contains("ext") ? "Text" : name.Contains("uffer") || name.Contains("cissor") || name.Contains("Opacity") ? "Buffers" : "Renderer / native services";
            inventory.AppendLine($"| `{name}` | {(bindings.Contains(name) ? "implemented" : "deferred")} | {group}{(bindings.Contains(name) ? " — " + counterparts[name] : " — follow-on surface and behavior verification")} |");
        }
        Atomic(Path.Combine(root, "native/api-coverage.md"), System.Text.Encoding.UTF8.GetBytes(inventory.ToString()));
        foreach (KeyValuePair<string, byte[]> file in files.Where(f => Regex.IsMatch(f.Key, @"package/(LICENSE.*|AUTHORS.*|PATENTS.*)$"))) Atomic(Path.Combine(root, "native/notices", Path.GetFileName(file.Key)), file.Value);
        if (miniaudioNotice != null) Atomic(Path.Combine(root, "native/notices/LICENSE-MINIAUDIO"), System.Text.Encoding.UTF8.GetBytes(miniaudioNotice));
        if (dependencyArchive != null)
        {
            using MemoryStream memory = new(dependencyArchive);
            using GZipStream gzip = new(memory, CompressionMode.Decompress);
            using TarReader tar = new(gzip);
            TarEntry? entry;
            while ((entry = tar.GetNextEntry()) != null)
                if (new[] { "yoga/LICENSE", "uucode-opentui/LICENSE.md", "uucode-ghostty/LICENSE.md" }.Contains(entry.Name) && entry.DataStream != null)
                {
                    using MemoryStream data = new(); entry.DataStream.CopyTo(data);
                    Atomic(Path.Combine(root, "native/notices", "LICENSE-" + entry.Name.Split('/')[0].ToUpperInvariant()), data.ToArray());
                }
        }
        Atomic(Path.Combine(root, ".build_output/pin-source-exports.txt"), System.Text.Encoding.UTF8.GetBytes(string.Join("\n", exports) + "\n"));
        Atomic(oldPath, System.Text.Encoding.UTF8.GetBytes(manifest.ToJsonString(Json) + "\n"));
    }
}
