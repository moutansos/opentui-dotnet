#load "AcquisitionPe.csx"
#nullable enable annotations
using System.Net.Http;
using System.IO.Compression;
using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Diagnostics;

static class Acquisition
{
    internal const string Version = "0.8.4";
    internal const string Commit = "d4a2af24ba50636da5f222367f91746a1bf89644";
    internal const string SourceHash = "58226a31d3ef1efaf2ad1319bc6843a64a6d7d7ce1c91c734aa448084dbc8917";
    internal const string LibraryHash = "11236ed3b21d3e7ea3d3f41d84ffdfc6b1082c41f8cb413438b15b9ed8af683f";
    internal const string HeaderHash = "fc4890b313b4dc16a964e48688f60582fd74ddb74c760bcbba88b8c070132edb";
    internal const string DependenciesHash = "3c8e264a56157afdaca85c70e27af3838e6be77f38f9b926e10b3e5be03e6385";
    // Reviewed trust roots, not values learned from a cache or a previous lock.
    internal const string CoreIntegrity = "sha512-s2z2FFEWxsQ6IPVEiAjlHHY5yssnCI+dIltL54+ZhVz1EWxylaB0HER+ypPL2goot0DKwKqrM57rnomh19/2rQ==";
    internal const string PlatformIntegrity = "sha512-N/uxyaPpWkCZlDXz3fgHMfMuj1L3IVZ/xZ4JifUc4NW9bwa/CYWFJ5J5jBoy2QsAIqoqo8/OD3iFpXR4o12mNQ==";
    internal const string ReceiptHash = "da5a10bdbc348efac82c2b445fb9a412ff0779d9d7faa3ae2affed74883269e6";
    const string BaselineRid = "linux-x64";
    const string WindowsRid = "win-x64";
    const string YogaAbsoluteEdgeSetter = "otYogaConfigSetRoundsPositionsFromAbsoluteEdges";
    const string ElfFilename = "libopentui.so";
    const string PeFilename = "opentui.dll";
    sealed record Recipe(string Package, string Integrity, string LibraryHash, string ReceiptHash, string Machine, string? MinimumGlibc,
        string[] Dependencies, string Filename = ElfFilename);
    static readonly SortedDictionary<string, Recipe> Recipes = new(StringComparer.Ordinal)
    {
        [BaselineRid] = new("@opentui/core-linux-x64", PlatformIntegrity, LibraryHash, ReceiptHash, "Advanced Micro Devices X86-64", "2.17",
            new[] { "libc.so.6", "libm.so.6", "libpthread.so.0", "libdl.so.2", "ld-linux-x86-64.so.2" }),
        ["linux-arm64"] = new("@opentui/core-linux-arm64", "sha512-VGnBN3ItBwZog109wtPIou8pn93TseZwA5OZ05X2PYIYPw+IC6mVeO2Dn0qwwozLBDxeyH3ydbHMFlwzS4/fLg==",
            "faeb3b8e15faabda765e4bb69545220e7446e15513bbab0cc36e708208f6f785", "df07fa086c1cb9e96b33999d016250de2dd42b8cf3c1fefedc8edaa33b23f3f3", "AArch64", "2.17",
            new[] { "libc.so.6", "libm.so.6", "libpthread.so.0", "libdl.so.2" }),
        ["linux-musl-arm64"] = new("@opentui/core-linux-arm64-musl", "sha512-IG887NHjPJEw5D1dvNl9jPbcwNFREFKj2fnqEjdrwCnDRywtjNL7k7GgTo24NNlyMAZAq0OkoM0M0Sn6ex/Adg==",
            "f0c510a7028ac3204f4c0c6158d1c73724325921645fac4f63ff7b1355d7d687", "e8e6e0e0f428151d487f95a6c7147fe0c486edb198b9e5b8456d467056553413", "AArch64", null, new[] { "libc.so" }),
        ["linux-musl-x64"] = new("@opentui/core-linux-x64-musl", "sha512-FAiH7wMt/ZbpP2w6TL62deNExTg5w6mujKUBSK89+gJV8FN4jk/K2xz9f522aYhC6SdbpyIKwS0oGIJldYLkcg==",
            "5e945171c6a139f135eef7312b8994e7a04a1a72fcf516224b78a718960479cc", "cd2b6e1c8565340bb762add9a9e00fc81051702b0f2d354b3dc212d74b6868ae", "Advanced Micro Devices X86-64", null, new[] { "libc.so" }),
        [WindowsRid] = new("@opentui/core-win32-x64", "sha512-I4XnzUmyKCb8cRD1UntQXRkIEl0fxfQnzS3bTODWbENAOdRsK2c7Ff07DG2qTAqNijyTuk63C+uLmAT9ObOQ1Q==",
            "ad031f3b9fb61cd9d514f7ee8befb9f7d93d808faa8ac28936b083c778cb2b47", "90adbcc32a4a81f977b1f88242b712c05f44f561b0289b70aba9cfd65deef4fd", "0x8664", null,
            new[] { "bcrypt.dll", "KERNEL32.dll", "ntdll.dll", "USER32.dll",
                "api-ms-win-crt-convert-l1-1-0.dll", "api-ms-win-crt-environment-l1-1-0.dll", "api-ms-win-crt-filesystem-l1-1-0.dll",
                "api-ms-win-crt-heap-l1-1-0.dll", "api-ms-win-crt-locale-l1-1-0.dll", "api-ms-win-crt-math-l1-1-0.dll",
                "api-ms-win-crt-private-l1-1-0.dll", "api-ms-win-crt-runtime-l1-1-0.dll", "api-ms-win-crt-stdio-l1-1-0.dll",
                "api-ms-win-crt-string-l1-1-0.dll", "api-ms-win-crt-time-l1-1-0.dll", "api-ms-win-crt-utility-l1-1-0.dll" }, PeFilename)
    };
    internal static readonly string[] PlatformNotices = { "AUTHORS-LIBWEBP", "FFMPEG-SOURCE.md", "LICENSE", "LICENSE-FFMPEG", "LICENSE-GHOSTTY", "LICENSE-LCMS2", "LICENSE-LIBWEBP", "LICENSE-STB", "LICENSE-WUFFS", "LICENSE-ZLIB", "PATENTS-LIBWEBP" };
    internal static readonly string[] BuildInputs = { ".zig-version", "bun.lock", "package.json", "packages/native/build.zig", "packages/native/build.zig.zon", "packages/native/package.json", "packages/native/scripts/build-ffmpeg.ts", "packages/native/scripts/prepare-zig-deps.sh", "packages/native/src/video-shim.c", "packages/native/src/vendor/ffmpeg/README.md", "packages/native/src/vendor/update-zig-deps.sh" };
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    internal static string S(JsonNode node, string key) => node[key]!.GetValue<string>();
    internal static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);
    internal static byte[] Serialize(JsonNode node) => Bytes(node.ToJsonString(Json) + "\n");
    internal static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    static JsonArray Strings(IEnumerable<string> names) => new(names.OrderBy(n => n, StringComparer.Ordinal).Select(n => (JsonNode)JsonValue.Create(n)).ToArray());
    internal static void Require(bool valid, string message) { if (!valid) throw new InvalidDataException(message); }
    static string Stage(string rid) => ".build_output/native/" + Version + "/" + rid + "/";
    static string PackageUrl(string name) => $"https://registry.npmjs.org/{name}/-/{name.Split('/').Last()}-{Version}.tgz";
    static string ReceiptPath(string rid) => ".build_output/cache/metadata-" + Version + (rid == BaselineRid ? "" : "-" + rid) + ".json";
    static string VersionPropsHeader(string version) => "<Project>\n  <!-- Generated from opentui.lock.json by the reviewed pin recipe. -->\n  <PropertyGroup><NativeVersion>" + version + "</NativeVersion></PropertyGroup>\n";
    static byte[] VersionProps(string version, JsonObject assets) => Bytes(VersionPropsHeader(version) + "  <ItemGroup>\n"
        + string.Concat(assets.GroupBy(p => S(p.Value!, "filename"), StringComparer.Ordinal).Select(group =>
            "    <OpenTuiNativeRid Include=\"" + string.Join(";", group.Select(p => p.Key)) + "\" LibraryName=\"" + group.Key + "\" />\n"))
        + "  </ItemGroup>\n</Project>\n");
    public static string HostRid()
    {
        string architecture = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        if (OperatingSystem.IsWindows()) return "win-" + architecture;
        if (OperatingSystem.IsLinux())
            return (RuntimeInformation.RuntimeIdentifier.Contains("musl", StringComparison.Ordinal) ? "linux-musl-" : "linux-") + architecture;
        return RuntimeInformation.RuntimeIdentifier;
    }

    internal static string LibraryFilename(string rid) => Recipes[rid].Filename;

    // All archive/manifest paths are relative, canonical POSIX paths. Never follow a link on disk.
    static void RelativePath(string relative)
    {
        Require(relative.Length > 0 && !relative.Contains('\\') && !relative.Contains(':') && !relative.StartsWith('/')
            && relative.Split('/').All(p => p.Length > 0 && p != "." && p != ".."), "Unsafe destination/member: " + relative);
    }
    internal static string SafePath(string root, string relative)
    {
        RelativePath(relative);
        string path = Path.GetFullPath(root);
        Require(!File.Exists(path), "Destination root is not a directory: " + path);
        Require(!new DirectoryInfo(path).Exists || new DirectoryInfo(path).LinkTarget == null, "Linked destination: " + path);
        string[] parts = relative.Split('/');
        for (int i = 0; i < parts.Length; i++)
        {
            path = Path.Combine(path, parts[i]);
            Require(new FileInfo(path).LinkTarget == null && new DirectoryInfo(path).LinkTarget == null, "Linked destination: " + path);
            if (i + 1 < parts.Length) Require(!File.Exists(path), "Destination parent is not a directory: " + path);
        }
        return path;
    }
    internal static void Atomic(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllBytes(temp, bytes); File.Move(temp, path, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    internal static async Task<byte[]> Download(string root, string url, string digest, bool sha512, bool offline, HttpClient? client = null)
    {
        byte[] expected = sha512 ? Convert.FromBase64String(digest.StartsWith("sha512-") ? digest.Substring(7) : throw new InvalidDataException("Expected SHA-512 integrity")) : Convert.FromHexString(digest);
        string cache = SafePath(root, ".build_output/cache/" + Convert.ToHexString(expected).ToLowerInvariant() + (sha512 ? ".tgz" : ".source"));
        byte[] bytes;
        if (File.Exists(cache)) bytes = await File.ReadAllBytesAsync(cache);
        else
        {
            if (offline) throw new InvalidDataException("Offline cache missing: " + cache + " (" + url + ")");
            bytes = await (client ?? Http).GetByteArrayAsync(url);
        }
        Require(CryptographicOperations.FixedTimeEquals(expected, sha512 ? SHA512.HashData(bytes) : SHA256.HashData(bytes)), "Archive checksum mismatch: " + cache + " (" + url + "); remove only the named corrupt cache and retry.");
        if (!File.Exists(cache)) Atomic(cache, bytes);
        return bytes;
    }
    internal static Task<byte[]> Archive(string root, string url, string integrity, bool offline = false, HttpClient? client = null) => Download(root, url, integrity, true, offline, client);
    internal static Dictionary<string, byte[]> Members(byte[] archive, Func<string, bool>? select = null, bool source = false)
    {
        Dictionary<string, byte[]> files = new(StringComparer.Ordinal);
        HashSet<string> seen = new(StringComparer.Ordinal);
        using MemoryStream memory = new(archive);
        using GZipStream gzip = new(memory, CompressionMode.Decompress);
        using TarReader tar = new(gzip);
        TarEntry? entry;
        while ((entry = tar.GetNextEntry()) != null)
        {
            if (entry.EntryType == TarEntryType.GlobalExtendedAttributes) continue;
            string name = entry.EntryType == TarEntryType.Directory ? entry.Name.TrimEnd('/') : entry.Name;
            RelativePath(name); // Lexical checks only; nothing is extracted.
            Require(seen.Add(name), "Duplicate archive member: " + name);
            bool selected = select == null || select(name);
            bool regular = entry.EntryType == TarEntryType.RegularFile || entry.EntryType == TarEntryType.V7RegularFile;
            if (entry.EntryType == TarEntryType.Directory) continue;
            if (!regular)
            {
                Require(source && !selected && (entry.EntryType == TarEntryType.SymbolicLink || entry.EntryType == TarEntryType.HardLink), "Nonregular archive member: " + name);
                continue;
            }
            if (!selected) continue;
            Require(entry.DataStream != null, "Missing member data: " + name);
            using MemoryStream data = new(); entry.DataStream!.CopyTo(data); files.Add(name, data.ToArray());
        }
        return files;
    }
    internal static void CheckBytes(byte[] bytes, JsonNode description, string name)
    {
        Require(Hash(bytes) == S(description, "sha256") && bytes.LongLength == description["bytes"]!.GetValue<long>(), "Checksum/length mismatch: " + name);
    }
    static JsonObject FileRecord(byte[] bytes) => new() { ["sha256"] = Hash(bytes), ["bytes"] = bytes.LongLength };
    internal static void ValidatePair(JsonNode core, JsonNode platform, string version, string commit, string rid = BaselineRid)
    {
        Recipe recipe = Recipes[rid];
        Require(S(core, "name") == "@opentui/core" && S(platform, "name") == recipe.Package, "Package identity mismatch");
        Require(S(core, "version") == version && S(platform, "version") == version, "Package version mismatch");
        Require(S(core, "gitHead") == commit && S(platform, "gitHead") == commit, "Package source commit mismatch");
        foreach (JsonNode item in new[] { core, platform })
        {
            string name = S(item, "name");
            Require(S(item["dist"]!, "tarball") == PackageUrl(name), "Package URL identity mismatch");
            Require(S(item["dist"]!, "integrity") == (name == "@opentui/core" ? CoreIntegrity : recipe.Integrity), "Unreviewed npm archive integrity: " + name);
        }
    }
    static JsonNode CompactMetadata(JsonNode metadata) => new JsonObject { ["name"] = S(metadata, "name"), ["version"] = S(metadata, "version"), ["gitHead"] = S(metadata, "gitHead"), ["dist"] = new JsonObject { ["tarball"] = S(metadata["dist"]!, "tarball"), ["integrity"] = S(metadata["dist"]!, "integrity") } };
    internal static void PackageIdentity(Dictionary<string, byte[]> files, string package, string version)
    {
        JsonNode json = JsonNode.Parse(files["package/package.json"])!;
        Require(S(json, "name") == package && S(json, "version") == version, "Archive package identity/version mismatch: " + package);
    }
    internal static SortedDictionary<string, string> HeaderFunctions(byte[] header)
    {
        string text = Regex.Replace(Encoding.UTF8.GetString(header), @"/\*.*?\*/", "", RegexOptions.Singleline);
        SortedDictionary<string, string> functions = new(StringComparer.Ordinal);
        foreach (Match match in Regex.Matches(text, @"(?m)^\s*(\w+)\s+(ot_\w+)\s*\([^;{}]*\)\s*;"))
            Require(functions.TryAdd(match.Groups[2].Value, match.Groups[1].Value), "Duplicate header function");
        Require(functions.Count > 0, "Empty checked header inventory");
        return functions;
    }
    internal static void MatchChecked(IEnumerable<string> symbols, IEnumerable<string> declarations) => Require(
        symbols.Where(n => n.StartsWith("ot_", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal).SetEquals(declarations), "Checked header/export inventory mismatch");
    internal static async Task<string> Tool(string command, params string[] arguments)
    {
        ProcessStartInfo info = new(command) { RedirectStandardOutput = true, RedirectStandardError = true };
        info.Environment["LC_ALL"] = "C";
        foreach (string arg in arguments) info.ArgumentList.Add(arg);
        using Process process = Process.Start(info) ?? throw new Exception("Could not start " + command);
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(), stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(); string output = await stdout, errors = await stderr;
        if (process.ExitCode != 0) throw new InvalidDataException(command + " failed: " + errors);
        return output;
    }
    internal static async Task<JsonObject> Inspect(byte[] library, string rid, IEnumerable<string> requiredExports)
    {
        Recipe recipe = Recipes[rid];
        if (recipe.Filename == PeFilename)
        {
            (string[] exports, string[] dependencies) inventory;
            try { inventory = AcquisitionPe.Inspect(library, recipe.Machine, requiredExports.ToHashSet(StringComparer.Ordinal)); }
            catch (BadImageFormatException error) { throw new InvalidDataException("Invalid PE image for " + rid, error); }
            var (exports, dependencies) = inventory;
            Require(dependencies.Length == recipe.Dependencies.Length && dependencies.ToHashSet(StringComparer.Ordinal).SetEquals(recipe.Dependencies),
                "Unreviewed PE dependencies for " + rid + ": " + string.Join(", ", dependencies));
            return new() { ["exports"] = Strings(exports), ["systemDependencies"] = Strings(dependencies) };
        }
        Directory.CreateDirectory("/tmp/opencode");
        string temporary = SafePath("/tmp/opencode", "opentui-inspect-" + Guid.NewGuid().ToString("N") + ".so");
        try
        {
            await File.WriteAllBytesAsync(temporary, library);
            string nm = await Tool("nm", "-D", "--defined-only", temporary);
            string elf = await Tool("readelf", "--file-header", "--version-info", "--dynamic", temporary);
            Require(Regex.IsMatch(elf, @"(?m)^\s*Class:\s*ELF64\s*$") &&
                Regex.IsMatch(elf, @"(?m)^\s*Data:\s*2's complement, little endian\s*$") &&
                Regex.IsMatch(elf, @"(?m)^\s*Type:\s*DYN\b") &&
                Regex.Match(elf, @"(?m)^\s*Machine:[ \t]*(.+)$").Groups[1].Value.Trim() == recipe.Machine,
                "ELF class/data/type/machine mismatch: " + rid);
            string[] symbols = nm.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Last()).ToArray();
            string[] needed = Regex.Matches(elf, @"\(NEEDED\).*\[([^\]]+)\]").Cast<Match>().Select(m => m.Groups[1].Value).ToArray();
            Require(needed.Length == recipe.Dependencies.Length && needed.ToHashSet().SetEquals(recipe.Dependencies), "Unreviewed ELF dependencies for " + rid + ": " + string.Join(", ", needed));
            string? glibc = Regex.Matches(elf, @"GLIBC_(\d+\.\d+(?:\.\d+)?)").Cast<Match>().Select(m => System.Version.Parse(m.Groups[1].Value)).Max()?.ToString();
            Require(glibc == recipe.MinimumGlibc && (glibc != null || !elf.Contains("GLIBC_", StringComparison.Ordinal)), "Unreviewed glibc requirement for " + rid + ": " + glibc);
            return new() { ["exports"] = Strings(symbols), ["systemDependencies"] = Strings(needed), ["minimumGlibc"] = glibc };
        }
        finally { File.Delete(temporary); }
    }
    static JsonObject ImageRecord(string rid, JsonObject inspection)
    {
        Recipe recipe = Recipes[rid];
        JsonObject record = new() { ["machine"] = recipe.Machine };
        if (recipe.Filename == ElfFilename) record["minimumGlibc"] = inspection["minimumGlibc"]?.DeepClone();
        record["systemDependencies"] = inspection["systemDependencies"]!.DeepClone();
        record["exportCount"] = inspection["exports"]!.AsArray().Count;
        record["exportsSha256"] = Hash(Serialize(inspection["exports"]!));
        return record;
    }
    static string ImageFormat(string rid) => Recipes[rid].Filename == PeFilename ? "pe" : "elf";
    static JsonArray MissingStandaloneExports() => Strings(new[] { YogaAbsoluteEdgeSetter });
    internal static void CheckRequiredExports(string rid, IEnumerable<string> exports, IEnumerable<string> required)
    {
        string[] missing = required.Except(exports, StringComparer.Ordinal).ToArray();
        string[] expected = rid == WindowsRid ? new[] { YogaAbsoluteEdgeSetter } : Array.Empty<string>();
        Require(missing.SequenceEqual(expected), "Required export mismatch for " + rid + "; missing: " + string.Join(", ", missing));
    }
    static Dictionary<string, byte[]> ReadSource(byte[] archive)
    {
        string prefix = "opentui-" + Commit + "/";
        var members = Members(archive, name => name.StartsWith(prefix, StringComparison.Ordinal) &&
            (BuildInputs.Contains(name.Substring(prefix.Length)) || name.EndsWith(".zig", StringComparison.Ordinal) || name.EndsWith("/yoga-bridge.h", StringComparison.Ordinal)
            || name.EndsWith("/include/opentui.h", StringComparison.Ordinal) || name.EndsWith("/src/vendor/miniaudio/miniaudio.h", StringComparison.Ordinal)
            || name.EndsWith("/src/vendor/zig-deps.tar.gz", StringComparison.Ordinal) || name == prefix + "packages/core/package.json"), true);
        return members.ToDictionary(p => p.Key.Substring(prefix.Length), p => p.Value, StringComparer.Ordinal);
    }
    static byte[] NoticeBytes(byte[] origin, string? transform)
    {
        if (transform == null) return origin;
        Require(transform == "miniaudio-license-tail", "Unknown notice transformation");
        string text = Encoding.UTF8.GetString(origin); int start = text.LastIndexOf("ALTERNATIVE 1", StringComparison.Ordinal);
        Require(start >= 0, "Miniaudio license missing"); return Bytes(text.Substring(start));
    }
    internal static async Task Pin(string root, string version, string rid, bool offline = false, HttpClient? client = null, bool verifyOnly = false)
    {
        if (version != Version || !Recipes.ContainsKey(rid)) throw new ArgumentException("Only the reviewed exact 0.8.4 recipes are supported: " + string.Join(", ", Recipes.Keys));
        string lockPath = SafePath(root, "native/opentui.lock.json");
        ValidateOutputPaths(root, new[] { "native/opentui.lock.json" });
        JsonNode? previous = File.Exists(lockPath) ? JsonNode.Parse(File.ReadAllBytes(lockPath)) : null;
        async Task<JsonNode> Metadata(string package) => CompactMetadata(JsonNode.Parse(await (client ?? Http).GetStringAsync($"https://registry.npmjs.org/{package}/{version}"))!);
        async Task<byte[]> Receipt(string target, JsonNode? trustedCore = null)
        {
            string path = SafePath(root, ReceiptPath(target));
            byte[] bytes;
            if (File.Exists(path)) bytes = await File.ReadAllBytesAsync(path);
            else
            {
                if (offline) throw new InvalidDataException("Offline cache missing: " + path);
                bytes = Serialize(new JsonObject { ["core"] = trustedCore?.DeepClone() ?? await Metadata("@opentui/core"), ["platform"] = await Metadata(Recipes[target].Package) });
            }
            // A legacy or absent lock must never turn discovery into TOFU.
            Require(Hash(bytes) == Recipes[target].ReceiptHash, "Reviewed metadata receipt checksum mismatch: " + target);
            JsonNode? priorReceipt = target == BaselineRid ? previous?["metadataReceiptSha256"] : previous?["artifacts"]?[target]?["metadataReceiptSha256"];
            if (previous?["version"]?.GetValue<string>() == version && priorReceipt != null)
                Require(Hash(bytes) == priorReceipt.GetValue<string>(), "Cached exact-version metadata receipt checksum mismatch: " + target);
            return bytes;
        }
        byte[] receipt = await Receipt(BaselineRid);
        JsonNode discovery = JsonNode.Parse(receipt)!;
        JsonNode core = discovery["core"]!, platform = discovery["platform"]!;
        ValidatePair(core, platform, version, Commit);
        Dictionary<string, byte[]> platformFiles = Members(await Archive(root, S(platform["dist"]!, "tarball"), S(platform["dist"]!, "integrity"), offline, client));
        Dictionary<string, byte[]> coreFiles = Members(await Archive(root, S(core["dist"]!, "tarball"), S(core["dist"]!, "integrity"), offline, client));
        PackageIdentity(platformFiles, "@opentui/core-linux-x64", version); PackageIdentity(coreFiles, "@opentui/core", version);
        string sourceUrl = "https://codeload.github.com/anomalyco/opentui/tar.gz/" + Commit;
        byte[] sourceArchive = await Download(root, sourceUrl, SourceHash, false, offline, client);
        Dictionary<string, byte[]> source = ReadSource(sourceArchive);
        JsonNode sourcePackage = JsonNode.Parse(source["packages/core/package.json"])!;
        Require(S(sourcePackage, "name") == "@opentui/core" && S(sourcePackage, "version") == version, "Source package identity/version mismatch");
        byte[] header = platformFiles["package/opentui.h"], library = platformFiles["package/" + ElfFilename];
        Require(Hash(header) == HeaderHash && Hash(library) == LibraryHash, "Unreviewed library/header hash");
        CheckHeaders(header, source["packages/native/include/opentui.h"]);
        byte[] dependencyArchive = source["packages/native/src/vendor/zig-deps.tar.gz"];
        Require(Hash(dependencyArchive) == DependenciesHash, "Source dependency archive mismatch");
        var dependencies = Members(dependencyArchive, n => new[] { "yoga/LICENSE", "uucode-opentui/LICENSE.md", "uucode-ghostty/LICENSE.md" }.Contains(n), true);
        JsonObject inspection = await Inspect(library, BaselineRid, Array.Empty<string>());
        string[] binaryExports = inspection["exports"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray();
        var functions = HeaderFunctions(header); Require(functions.Count == 270, "Unreviewed header inventory"); MatchChecked(binaryExports, functions.Keys);
        SortedSet<string> sourceExports = new(StringComparer.Ordinal);
        foreach (var entry in source.Where(p => p.Key.EndsWith(".zig", StringComparison.Ordinal)))
            foreach (Match match in Regex.Matches(Encoding.UTF8.GetString(entry.Value), @"(?:pub\s+)?export\s+fn\s+(\w+)")) sourceExports.Add(match.Groups[1].Value);
        foreach (Match match in Regex.Matches(Encoding.UTF8.GetString(source["packages/native/src/yoga-bridge.h"]), @"\b(otYoga\w+)\s*\(")) sourceExports.Add(match.Groups[1].Value);
        // Unlike export fn, the standalone span-feed ABI exports an explicit
        // comptime name table through @export(&@field(...), .{ .name = name }).
        foreach (Match match in Regex.Matches(Encoding.UTF8.GetString(source["packages/native/src/native-span-feed-abi.zig"]), "\"(\\w+)\"")) sourceExports.Add(match.Groups[1].Value);
        string[] legacy = binaryExports.Where(n => !n.StartsWith("ot_", StringComparison.Ordinal) && (sourceExports.Contains(n) || n.StartsWith("YG", StringComparison.Ordinal))).ToArray();
        // Historical comparison stays reproducible after #84 deletes the old
        // declarations. It is NOT a signature inventory for current bindings.
        SortedSet<string> oldImports = new(JsonNode.Parse(File.ReadAllBytes(SafePath(root, "native/legacy-imports-0.5.11.json")))!.AsArray().Select(n => n!.GetValue<string>()), StringComparer.Ordinal);

        // Prepare every output in memory. No committed/staged output is changed until all validation succeeds.
        SortedDictionary<string, byte[]> outputs = new(StringComparer.Ordinal);
        var bindings = await GenerateBindings(root, header, sourceArchive);
        string generatedDirectory = SafePath(root, "Bbt.OpenTui/Interop/Generated");
        if (Directory.Exists(generatedDirectory))
            foreach (string file in Directory.EnumerateFileSystemEntries(generatedDirectory))
                Require(File.Exists(file) && bindings.ContainsKey(Path.GetFileName(file)), "Unexpected generated ABI output: " + file);
        foreach (var binding in bindings) outputs.Add("Bbt.OpenTui/Interop/Generated/" + binding.Key, binding.Value);
        JsonNode abiModel = JsonNode.Parse(bindings["abi-model.json"])!;
        Require(abiModel["functions"]!.AsObject().Select(p => p.Key).ToHashSet(StringComparer.Ordinal).SetEquals(functions.Keys), "Compiler/header function inventory mismatch");
        string[] yogaFunctions = abiModel["yoga"]!["functions"]!.AsObject().Select(p => p.Key).ToArray();
        string[] requiredExports = functions.Keys.Concat(yogaFunctions).ToArray();
        CheckRequiredExports(BaselineRid, binaryExports, requiredExports);
        JsonArray notices = new();
        void Notice(string filename, string origin, string member, byte[] original, string? transform = null)
        {
            byte[] bytes = NoticeBytes(original, transform); string path = "notices/" + filename;
            JsonObject record = FileRecord(bytes); record["path"] = path; record["origin"] = origin; record["member"] = member;
            record["originSha256"] = Hash(original); record["originBytes"] = original.LongLength;
            if (transform != null) record["transform"] = transform;
            notices.Add(record); outputs.Add("native/" + path, bytes);
        }
        foreach (string name in PlatformNotices) Notice(name, "platform", "package/" + name, platformFiles["package/" + name]);
        Notice("LICENSE-MINIAUDIO", "source", "packages/native/src/vendor/miniaudio/miniaudio.h", source["packages/native/src/vendor/miniaudio/miniaudio.h"], "miniaudio-license-tail");
        foreach (string name in new[] { "uucode-ghostty", "uucode-opentui", "yoga" })
        {
            string member = name + (name == "yoga" ? "/LICENSE" : "/LICENSE.md");
            Notice("LICENSE-" + name.ToUpperInvariant(), "sourceDependencies", member, dependencies[member]);
        }
        notices = new JsonArray(notices.OrderBy(n => S(n!, "path"), StringComparer.Ordinal).Select(n => n!.DeepClone()).ToArray());
        byte[] guide = await File.ReadAllBytesAsync(SafePath(root, "native/SOURCE-RELINK.md"));
        var bundle = new SortedDictionary<string, byte[]>(StringComparer.Ordinal) { ["opentui-" + Commit + ".tar.gz"] = sourceArchive, ["SOURCE-RELINK.md"] = guide };
        JsonArray external = new();
        string ffmpegScript = Encoding.UTF8.GetString(source["packages/native/scripts/build-ffmpeg.ts"]);
        foreach (var item in new[] {
            new[] { "ffmpeg-9.0.2.tar.xz", "https://ffmpeg.org/releases/ffmpeg-9.0.2.tar.xz", "8c3850283eb25fa026482078a04051e0be17347b09ef81a0849bec15a96e002e" },
            // The fossils URL returned bytes that failed CI checksum checks; the official release asset matches the same pin.
            new[] { "zlib-1.3.2.tar.gz", "https://github.com/madler/zlib/releases/download/v1.3.2/zlib-1.3.2.tar.gz", "bb329a0a2cd0274d05519d61c667c062e06990d72e125ee2dfa8de64f0119d16" },
            new[] { "nasm-3.02.tar.xz", "https://www.nasm.us/pub/nasm/releasebuilds/3.02/nasm-3.02.tar.xz", "87336eba53b4acfe917424ab5d500d2b0054d9f5148d35c2273ccf2cfb712f0d" } })
        {
            Require(ffmpegScript.Contains(item[2], StringComparison.Ordinal), "Source builder dependency pin mismatch");
            byte[] bytes = await Download(root, item[1], item[2], false, offline, client); bundle.Add(item[0], bytes);
            JsonObject record = FileRecord(bytes); record["filename"] = item[0]; record["url"] = item[1]; external.Add(record);
        }
        JsonArray entries = new();
        foreach (var entry in bundle) { JsonObject record = FileRecord(entry.Value); record["filename"] = entry.Key; entries.Add(record); }
        JsonArray inputs = new();
        foreach (string member in BuildInputs.OrderBy(n => n, StringComparer.Ordinal)) { JsonObject record = FileRecord(source[member]); record["member"] = member; inputs.Add(record); }
        string bundleName = "opentui-" + version + "-corresponding-source.tar";
        JsonObject bundleManifest = new() { ["schemaVersion"] = 1, ["sourceCommit"] = Commit, ["bundleFilename"] = bundleName, ["entries"] = entries, ["buildInputs"] = inputs };
        byte[] bundleManifestBytes = Serialize(bundleManifest); bundle.Add("SOURCE-BUNDLE.json", bundleManifestBytes);
        byte[] bundleBytes = MakeBundle(bundle);
        outputs.Add("native/SOURCE-BUNDLE.json", bundleManifestBytes);
        outputs.Add(".build_output/source/" + bundleName, bundleBytes);
        JsonObject headerRecord = FileRecord(header); headerRecord["member"] = "package/opentui.h"; headerRecord["filename"] = "opentui.h"; headerRecord["sourceMember"] = "packages/native/include/opentui.h";
        JsonObject assets = new();
        void AddAsset(string target, JsonNode metadata, byte[] image, byte[] publicHeader, byte[] metadataReceipt, JsonObject inventory)
        {
            string filename = LibraryFilename(target);
            JsonObject asset = FileRecord(image);
            asset["package"] = S(metadata, "name"); asset["version"] = version; asset["gitHead"] = Commit;
            asset["url"] = S(metadata["dist"]!, "tarball"); asset["integrity"] = S(metadata["dist"]!, "integrity");
            asset["member"] = "package/" + filename; asset["filename"] = filename; asset["companions"] = new JsonArray(); asset["header"] = headerRecord.DeepClone();
            if (target != BaselineRid)
            {
                asset["metadataReceiptSha256"] = Hash(metadataReceipt);
                asset[ImageFormat(target)] = ImageRecord(target, inventory);
            }
            if (target == WindowsRid) asset["missingStandaloneExports"] = MissingStandaloneExports();
            assets.Add(target, asset);
            outputs.Add(Stage(target) + filename, image);
            outputs.Add(Stage(target) + "opentui.h", publicHeader);
            outputs.Add(ReceiptPath(target), metadataReceipt);
        }
        AddAsset(BaselineRid, platform, library, header, receipt, inspection);
        foreach (var item in Recipes.Where(p => p.Key != BaselineRid))
        {
            string target = item.Key;
            byte[] metadataReceipt = await Receipt(target, core);
            JsonNode metadata = JsonNode.Parse(metadataReceipt)!;
            JsonNode targetPlatform = metadata["platform"]!;
            ValidatePair(metadata["core"]!, targetPlatform, version, Commit, target);
            var files = Members(await Archive(root, S(targetPlatform["dist"]!, "tarball"), item.Value.Integrity, offline, client));
            PackageIdentity(files, item.Value.Package, version);
            byte[] image = files["package/" + item.Value.Filename], publicHeader = files["package/opentui.h"];
            Require(Hash(image) == item.Value.LibraryHash, "Unreviewed library hash: " + target);
            CheckHeaders(publicHeader, header);
            foreach (string name in PlatformNotices)
                Require(files["package/" + name].SequenceEqual(platformFiles["package/" + name]), "Package notice mismatch for " + target + ": " + name);
            JsonObject inventory = await Inspect(image, target, requiredExports);
            string[] exports = inventory["exports"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray();
            MatchChecked(exports, functions.Keys);
            CheckRequiredExports(target, exports, requiredExports);
            AddAsset(target, targetPlatform, image, publicHeader, metadataReceipt, inventory);
        }
        JsonObject bundleRecord = FileRecord(bundleBytes); bundleRecord["filename"] = bundleName; bundleRecord["manifest"] = FileRecord(bundleManifestBytes); bundleRecord["guide"] = FileRecord(guide);
        JsonObject manifest = new() {
            ["schemaVersion"] = 2, ["version"] = version, ["abiVersion"] = 2, ["sourceCommit"] = Commit,
            ["sourceUrl"] = sourceUrl, ["sourceSha256"] = SourceHash, ["sourceBytes"] = sourceArchive.LongLength,
            ["metadataReceiptSha256"] = Hash(receipt), ["core"] = core.DeepClone(),
            ["artifacts"] = assets,
            ["toolchain"] = "Official npm prebuild; pinned source .zig-version and build.zig.zon require Zig 0.17.0. Build flags/scripts are in the corresponding-source bundle; bit-identical rebuild not attested.",
            ["minimumGlibc"] = S(inspection, "minimumGlibc"), ["systemDependencies"] = inspection["systemDependencies"]!.DeepClone(),
            ["exports"] = Strings(binaryExports), ["checkedFunctions"] = new JsonObject(functions.Select(p => new KeyValuePair<string, JsonNode?>(p.Key, JsonValue.Create(p.Value)))),
            ["legacyExports"] = Strings(legacy), ["requiredExports"] = Strings(requiredExports), ["requiredExportsFile"] = "api-coverage.md",
            ["generatedAbi"] = new JsonObject { ["fingerprint"] = S(abiModel, "fingerprint"), ["target"] = S(abiModel, "target"), ["headerFunctions"] = functions.Count, ["headerRecords"] = abiModel["records"]!.AsObject().Count, ["standaloneYogaFunctions"] = Strings(yogaFunctions) },
            ["survivingLegacyImports"] = Strings(oldImports.Intersect(binaryExports)), ["removedLegacyImports"] = Strings(oldImports.Except(binaryExports)),
            ["sourceDependencies"] = new JsonObject { ["member"] = "packages/native/src/vendor/zig-deps.tar.gz", ["sha256"] = DependenciesHash, ["bytes"] = dependencyArchive.LongLength },
            ["notices"] = notices, ["externalSources"] = external, ["sourceBundle"] = bundleRecord };
        outputs.Add("native/api-coverage.md", Inventory(manifest));
        outputs.Add("native/NativeVersion.props", VersionProps(version, assets));
        ValidateOutputPaths(root, outputs.Keys);
        ValidateNoticeSet(root, notices, allowMissing: true);
        if (verifyOnly)
        {
            Require(Serialize(manifest).SequenceEqual(File.ReadAllBytes(lockPath)), "Committed native lock differs from reviewed acquisition inputs; explicit pin/review required");
            foreach (var output in outputs)
            {
                string path = SafePath(root, output.Key);
                if (output.Key.StartsWith("native/", StringComparison.Ordinal) || output.Key.StartsWith("Bbt.OpenTui/", StringComparison.Ordinal)) Require(File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(output.Value), "Committed acquisition output differs: " + path);
                else if (File.Exists(path)) Require(File.ReadAllBytes(path).SequenceEqual(output.Value), "Cached/staged output differs: " + path);
            }
            foreach (var output in outputs.Where(p => p.Key.StartsWith(".build_output/", StringComparison.Ordinal)))
                if (!File.Exists(SafePath(root, output.Key))) Atomic(SafePath(root, output.Key), output.Value);
            Console.WriteLine("Verified immutable acquisition inputs and source bundle without changing committed outputs");
            return;
        }
        if (previous?["version"]?.GetValue<string>() == version)
            foreach (var output in outputs.Where(p => p.Key != "native/api-coverage.md" && !p.Key.StartsWith(".build_output/cache/", StringComparison.Ordinal) && !p.Key.StartsWith("Bbt.OpenTui/Interop/Generated/", StringComparison.Ordinal)))
            {
                string path = SafePath(root, output.Key);
                if (!File.Exists(path)) continue;
                if (output.Key == "native/SOURCE-BUNDLE.json") CheckBytes(File.ReadAllBytes(path), previous!["sourceBundle"]!["manifest"]!, path);
                else if (output.Key.StartsWith(".build_output/source/", StringComparison.Ordinal)) CheckBytes(File.ReadAllBytes(path), previous!["sourceBundle"]!, path);
                else if (output.Key == "native/NativeVersion.props")
                {
                    byte[] existing = File.ReadAllBytes(path);
                    JsonObject oldAssets = previous!["artifacts"]!.AsObject();
                    string oldProps = VersionPropsHeader(version) + (oldAssets.Count == 1 ? "" :
                        "  <ItemGroup><OpenTuiNativeRid Include=\"" + string.Join(";", oldAssets.Select(p => p.Key)) + "\" /></ItemGroup>\n") + "</Project>\n";
                    Require(existing.SequenceEqual(Bytes(oldProps)) || existing.SequenceEqual(output.Value), "Existing pinned output checksum mismatch: " + path);
                }
                else Require(File.ReadAllBytes(path).SequenceEqual(output.Value), "Existing pinned output checksum mismatch: " + path);
            }
        string report = ChangeReport(previous, manifest);
        foreach (var output in outputs) Atomic(SafePath(root, output.Key), output.Value);
        Atomic(lockPath, Serialize(manifest)); // Publish the committed manifest last.
        Console.WriteLine(report);
        Console.WriteLine($"Pinned {version} / {Commit}: {binaryExports.Length} binary, {functions.Count} checked, {legacy.Length} legacy exports; {oldImports.Intersect(binaryExports).Count()} old imports survive (not compatibility proof).");
        Console.WriteLine("Pinned native assets: " + string.Join(", ", assets.Select(p => p.Key)));
    }
    static async Task<SortedDictionary<string, byte[]>> GenerateBindings(string root, byte[] header, byte[] sourceArchive)
    {
        string candidate = Path.Combine("/tmp/opencode", "opentui-pin-abi-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(candidate);
        try
        {
            string headerPath = Path.Combine(candidate, "opentui.h"), sourcePath = Path.Combine(candidate, "source.tar.gz"), output = Path.Combine(candidate, "generated");
            await File.WriteAllBytesAsync(headerPath, header); await File.WriteAllBytesAsync(sourcePath, sourceArchive);
            Console.Write(await Tool("python3", SafePath(root, "native/AbiGenerator/generate.py"), "--header", headerPath, "--source-archive", sourcePath, "--policy", SafePath(root, "native/abi-policy.json"), "--output", output));
            return new SortedDictionary<string, byte[]>(Directory.GetFiles(output).ToDictionary(p => Path.GetFileName(p), File.ReadAllBytes), StringComparer.Ordinal);
        }
        finally { Directory.Delete(candidate, recursive: true); } // Only this run's owned candidate.
    }
    internal static string ChangeReport(JsonNode? previous, JsonNode current)
    {
        string[] Before(JsonNode? value) => value?["exports"]?.AsArray().Select(n => n!.GetValue<string>()).ToArray() ?? Array.Empty<string>();
        string[] oldExports = Before(previous), newExports = Before(current);
        string oldHeader = previous == null ? "(no prior lock)"
            : previous["artifacts"]?["linux-x64"]?["header"]?["sha256"]?.GetValue<string>() ?? "(not recorded in prior lock)";
        string newHeader = S(current["artifacts"]!["linux-x64"]!["header"]!, "sha256");
        string[] added = newExports.Except(oldExports, StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        string[] removed = oldExports.Except(newExports, StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        // Diagnostics only: never include prior-state diffs in generated files.
        return "Header SHA-256: " + oldHeader + " -> " + newHeader + "\n"
            + "Added exports (" + added.Length + "): " + (added.Length == 0 ? "(none)" : string.Join(", ", added)) + "\n"
            + "Removed exports (" + removed.Length + "): " + (removed.Length == 0 ? "(none)" : string.Join(", ", removed));
    }
    internal static void ValidateOutputPaths(string root, IEnumerable<string> paths)
    {
        foreach (string path in paths) Require(!Directory.Exists(SafePath(root, path)), "Output destination is a directory: " + path);
    }
    internal static void CheckHeaders(byte[] published, byte[] source) => Require(published.SequenceEqual(source), "Source/package header mismatch");
    internal static byte[] MakeBundle(SortedDictionary<string, byte[]> entries)
    {
        using MemoryStream memory = new();
        using (TarWriter writer = new(memory, TarEntryFormat.Ustar, true))
            foreach (var item in entries)
            {
                UstarTarEntry entry = new(TarEntryType.RegularFile, item.Key) { DataStream = new MemoryStream(item.Value), ModificationTime = DateTimeOffset.UnixEpoch, Uid = 0, Gid = 0, UserName = "", GroupName = "", Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead };
                writer.WriteEntry(entry);
            }
        return memory.ToArray();
    }
    internal static byte[] Inventory(JsonNode manifest)
    {
        HashSet<string> legacy = manifest["legacyExports"]!.AsArray().Select(n => n!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        var functions = manifest["checkedFunctions"]!.AsObject();
        StringBuilder text = new($"# Native export inventory — OpenTUI {S(manifest, "version")}\n\nExact commit `{S(manifest, "sourceCommit")}`; generated from the hashed ELF, matching header and source.\n\nThis is the binary/signature inventory. See [managed parity](../Bbt.OpenTui/Renderables/README.md#upstream-parity) for supported behavior and [generated ABI](GENERATED-ABI.md) for declaration coverage. A declared native function or surviving legacy name does not establish a supported managed operation.\n\nChecked functions are exported through header-driven `@export` in context-abi.zig, not necessarily `export fn`. Return types are recorded individually: clipboard domain codes and ABI-version queries are not ot_status. Standalone Yoga uses a separate reviewed bridge; neither YG nor yoga/otYoga exports are covered by Context ABI v2. Span feeds remain inventoried even though their wrapper is excluded by ADR004. Transitive linker symbols are not OpenTUI operations.\n\n| Export | Classification | Return / declaration provenance |\n| --- | --- | --- |\n");
        foreach (JsonNode? value in manifest["exports"]!.AsArray())
        {
            string name = value!.GetValue<string>();
            string kind = functions.ContainsKey(name) ? "checked ABI v2" : legacy.Contains(name) ? (name.StartsWith("YG", StringComparison.Ordinal) ? "upstream Yoga C API" : "OpenTUI legacy / standalone") : "transitive implementation";
            string status = functions.ContainsKey(name) ? functions[name]!.GetValue<string>() : legacy.Contains(name) ? "outside opentui.h; separate signature/ownership audit required" : "internal; not binding scope";
            text.Append($"| `{name}` | {kind} | {status} |\n");
        }
        return Bytes(text.ToString());
    }
    internal static void ValidateNoticeSet(string root, JsonArray notices, bool allowMissing = false)
    {
        string directory = SafePath(root, "native/notices");
        var expected = notices.Select(n => SafePath(root, "native/" + S(n!, "path"))).ToHashSet(StringComparer.Ordinal);
        if (Directory.Exists(directory))
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(directory)) Require(expected.Contains(path) && File.Exists(path), "Unexpected notice: " + path);
        }
        if (!allowMissing) foreach (string path in expected) Require(File.Exists(path), "Missing notice: " + path);
    }
    internal static async Task Restore(string root, string rid, bool all, bool offline = false, HttpClient? client = null, bool verifyOnly = false)
    {
        JsonNode manifest = JsonNode.Parse(await File.ReadAllBytesAsync(SafePath(root, "native/opentui.lock.json")))!;
        Require(manifest["schemaVersion"]!.GetValue<int>() == 2 && S(manifest, "version") == Version && S(manifest, "sourceCommit") == Commit && S(manifest, "sourceSha256") == SourceHash
            && S(manifest, "sourceUrl") == "https://codeload.github.com/anomalyco/opentui/tar.gz/" + Commit && S(manifest, "metadataReceiptSha256") == ReceiptHash,
            "Unsupported/unreviewed native lock recipe");
        JsonObject assets = manifest["artifacts"]!.AsObject();
        Require(assets.Select(p => p.Key).ToHashSet(StringComparer.Ordinal).SetEquals(Recipes.Keys),
            "Unreviewed locked RID set");
        if (!all && !assets.ContainsKey(rid)) throw new PlatformNotSupportedException("RID " + rid + " has no locked OpenTUI asset; available: " + string.Join(", ", assets.Select(p => p.Key)));
        JsonNode core = manifest["core"]!;
        Require(S(core, "name") == "@opentui/core" && S(core, "version") == Version && S(core, "gitHead") == Commit
            && S(core["dist"]!, "integrity") == CoreIntegrity && S(core["dist"]!, "tarball") == PackageUrl("@opentui/core"), "Unreviewed locked Core npm archive");
        foreach (var item in assets)
        {
            Recipe recipe = Recipes[item.Key];
            JsonNode asset = item.Value!, header = asset["header"]!;
            Require(S(asset, "integrity") == recipe.Integrity && S(asset, "package") == recipe.Package && S(asset, "url") == PackageUrl(recipe.Package)
                && S(asset, "gitHead") == Commit && S(asset, "version") == Version, "Unreviewed locked npm archive for " + item.Key);
            Require(S(asset, "sha256") == recipe.LibraryHash && S(asset, "filename") == recipe.Filename && S(asset, "member") == "package/" + recipe.Filename
                && asset["companions"]!.AsArray().Count == 0 && S(header, "sha256") == HeaderHash && S(header, "filename") == "opentui.h"
                && S(header, "member") == "package/opentui.h" && S(header, "sourceMember") == "packages/native/include/opentui.h", "Unreviewed locked artifact for " + item.Key);
            if (item.Key != BaselineRid)
                Require(S(asset, "metadataReceiptSha256") == recipe.ReceiptHash, "Unreviewed locked receipt for " + item.Key);
            Require(JsonNode.DeepEquals(asset["missingStandaloneExports"], item.Key == WindowsRid ? MissingStandaloneExports() : null),
                "Unreviewed standalone export policy for " + item.Key);
        }
        var expected = new SortedDictionary<string, JsonNode>(StringComparer.Ordinal);
        var stagedFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in assets.Where(p => all || p.Key == rid || p.Key == BaselineRid))
        {
            // The checked binding generator consumes the canonical header even when only
            // another RID's library is requested. The pin requires all headers to match.
            JsonNode header = item.Value!["header"]!;
            JsonNode[] records = all || item.Key == rid ? new[] { item.Value!, header } : new[] { header };
            foreach (JsonNode record in records)
            {
                string path = Stage(item.Key) + S(record, "filename");
                expected.Add(path, record);
                stagedFiles.Add(path, item.Key);
            }
        }
        foreach (JsonNode? notice in manifest["notices"]!.AsArray()) expected.Add("native/" + S(notice!, "path"), notice!);
        expected.Add("native/SOURCE-RELINK.md", manifest["sourceBundle"]!["guide"]!); expected.Add("native/SOURCE-BUNDLE.json", manifest["sourceBundle"]!["manifest"]!);
        ValidateNoticeSet(root, manifest["notices"]!.AsArray(), allowMissing: true);
        // Validate every existing member first. A valid library never bypasses other checks.
        List<string> missing = new();
        foreach (var item in expected)
        {
            string path = SafePath(root, item.Key);
            if (File.Exists(path)) CheckBytes(await File.ReadAllBytesAsync(path), item.Value, path); else missing.Add(item.Key);
        }
        if (missing.Count > 0)
        {
            Require(!verifyOnly, "Missing locked files: " + string.Join(", ", missing));
            Require(!missing.Contains("native/SOURCE-RELINK.md") && !missing.Contains("native/SOURCE-BUNDLE.json"), "Missing committed source/relink guide or manifest; restore from version control");
            var archives = new Dictionary<string, Dictionary<string, byte[]>>(StringComparer.Ordinal);
            foreach (string target in missing.Select(path => stagedFiles.GetValueOrDefault(path, BaselineRid)).Distinct(StringComparer.Ordinal))
            {
                JsonNode asset = assets[target]!;
                var files = Members(await Archive(root, S(asset, "url"), S(asset, "integrity"), offline, client));
                PackageIdentity(files, S(asset, "package"), Version);
                archives.Add(target, files);
            }
            var source = ReadSource(await Download(root, S(manifest, "sourceUrl"), S(manifest, "sourceSha256"), false, offline, client));
            foreach (var item in archives)
            {
                JsonNode header = assets[item.Key]!["header"]!;
                CheckHeaders(item.Value[S(header, "member")], source[S(header, "sourceMember")]);
            }
            var dependencies = Members(source[S(manifest["sourceDependencies"]!, "member")], n => new[] { "yoga/LICENSE", "uucode-opentui/LICENSE.md", "uucode-ghostty/LICENSE.md" }.Contains(n), true);
            SortedDictionary<string, byte[]> prepared = new(StringComparer.Ordinal);
            foreach (string name in missing)
            {
                JsonNode record = expected[name]; byte[] bytes;
                if (stagedFiles.TryGetValue(name, out string? target)) bytes = archives[target][S(record, "member")];
                else
                {
                    var origin = S(record, "origin") == "platform" ? archives[BaselineRid] : S(record, "origin") == "source" ? source : dependencies;
                    byte[] original = origin[S(record, "member")];
                    Require(Hash(original) == S(record, "originSha256") && original.LongLength == record["originBytes"]!.GetValue<long>(), "Notice source mismatch: " + name);
                    bytes = NoticeBytes(original, record["transform"]?.GetValue<string>());
                }
                CheckBytes(bytes, record, name); prepared.Add(name, bytes);
            }
            ValidateOutputPaths(root, prepared.Keys);
            foreach (var item in prepared) Atomic(SafePath(root, item.Key), item.Value);
        }
        ValidateNoticeSet(root, manifest["notices"]!.AsArray());
        Console.WriteLine("Verified complete native asset/header/notices/source-manifest set: " + Version);
    }
    internal static async Task Verify(string root, string? target = null)
    {
        await Restore(root, target ?? BaselineRid, target == null, true, verifyOnly: true);
        JsonNode manifest = JsonNode.Parse(File.ReadAllBytes(SafePath(root, "native/opentui.lock.json")))!;
        string[] required = manifest["requiredExports"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray();
        foreach (var item in manifest["artifacts"]!.AsObject().Where(p => target == null || p.Key == target))
        {
            string rid = item.Key;
            byte[] library = File.ReadAllBytes(SafePath(root, Stage(rid) + LibraryFilename(rid)));
            JsonObject inspection = await Inspect(library, rid, required);
            if (rid == BaselineRid)
                foreach (string key in new[] { "exports", "systemDependencies", "minimumGlibc" })
                    Require(JsonNode.DeepEquals(inspection[key], manifest[key]), "Locked ELF inventory mismatch: " + key);
            else Require(JsonNode.DeepEquals(ImageRecord(rid, inspection), item.Value![ImageFormat(rid)]), "Locked image inventory mismatch: " + rid);
            string[] exports = inspection["exports"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray();
            var functions = HeaderFunctions(File.ReadAllBytes(SafePath(root, Stage(rid) + "opentui.h")));
            Require(functions.Count == 270, "Checked function count mismatch");
            MatchChecked(exports, functions.Keys);
            CheckRequiredExports(rid, exports, required);
            Require(new JsonObject(functions.Select(p => new KeyValuePair<string, JsonNode?>(p.Key, JsonValue.Create(p.Value)))).ToJsonString() == manifest["checkedFunctions"]!.ToJsonString(), "Locked header inventory mismatch: " + rid);
        }
        Require(Inventory(manifest).SequenceEqual(File.ReadAllBytes(SafePath(root, "native/api-coverage.md"))), "Stale export inventory");
        if (target == null)
            CheckBytes(File.ReadAllBytes(SafePath(root, ".build_output/source/" + S(manifest["sourceBundle"]!, "filename"))), manifest["sourceBundle"]!, "corresponding-source bundle");
        Console.WriteLine(target == null ? "Verified all native export/header/dependency inventories and corresponding-source bundle."
            : "Verified native exports/header/dependencies for " + target + ".");
    }
}
