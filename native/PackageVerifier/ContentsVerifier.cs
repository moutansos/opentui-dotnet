using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;

internal static class ContentsVerifier
{
    internal static string PackageVersion(string root) => XDocument.Load(Path.Combine(root, "Bbt.OpenTui/Bbt.OpenTui.csproj"))
        .Descendants("Version").Single().Value;

    internal static void Verify(string package, string root)
    {
        byte[] locked = File.ReadAllBytes(Path.Combine(root, "native/opentui.lock.json"));
        using JsonDocument document = JsonDocument.Parse(locked);
        JsonElement manifest = document.RootElement;
        JsonElement asset = manifest.GetProperty("artifacts").GetProperty("linux-x64");
        using ZipArchive archive = ZipFile.OpenRead(package);
        var names = archive.Entries.Select(e => e.FullName).ToArray();
        Require(names.Length == names.Distinct(StringComparer.Ordinal).Count(), "Duplicate package entry");
        foreach (string name in names)
            Require(!name.StartsWith('/') && !name.Contains('\\') && !name.Contains(':') && !name.Split('/').Any(p => p == ".." || p == "."), "Unsafe package entry: " + name);
        var nativeNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "native/opentui.h", "native/opentui.lock.json", "native/api-coverage.md", "native/README.md",
            "native/GENERATED-ABI.md", "native/abi-policy.json", "native/yoga-policy.json", "native/yoga-abi.h", "native/SOURCE-RELINK.md", "native/SOURCE-BUNDLE.json"
        };
        foreach (JsonElement notice in manifest.GetProperty("notices").EnumerateArray())
        {
            string name = "native/" + notice.GetProperty("path").GetString()!;
            Require(nativeNames.Add(name), "Duplicate locked notice: " + name);
            Check(Read(name), notice, name);
        }
        Require(names.Where(n => n.StartsWith("native/", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal).SetEquals(nativeNames), "Missing/stale native package files");
        Require(names.Where(n => n.StartsWith("runtimes/", StringComparison.Ordinal)).SequenceEqual(["runtimes/linux-x64/native/libopentui.so"]), "Unexpected runtime assets");
        Check(Read("runtimes/linux-x64/native/libopentui.so"), asset, "library");
        Check(Read("native/opentui.h"), asset.GetProperty("header"), "header");
        Require(Read("native/opentui.lock.json").SequenceEqual(locked), "Packaged lock mismatch");
        Check(Read("native/SOURCE-RELINK.md"), manifest.GetProperty("sourceBundle").GetProperty("guide"), "relink guide");
        Check(Read("native/SOURCE-BUNDLE.json"), manifest.GetProperty("sourceBundle").GetProperty("manifest"), "source bundle manifest");
        foreach (string name in new[] { "api-coverage.md", "README.md", "GENERATED-ABI.md", "abi-policy.json", "yoga-policy.json", "yoga-abi.h" })
            Require(Read("native/" + name).SequenceEqual(File.ReadAllBytes(Path.Combine(root, "native", name))), "Stale packaged " + name);
        foreach (string name in new[] { "README.md", "MIGRATION-0.2.md" })
            Require(Read(name).SequenceEqual(File.ReadAllBytes(Path.Combine(root, name))), "Stale packaged " + name);
        string nuspecName = names.Single(n => n.EndsWith(".nuspec", StringComparison.Ordinal));
        using MemoryStream nuspec = new(Read(nuspecName));
        XElement metadata = XDocument.Load(nuspec).Root!.Elements().Single(e => e.Name.LocalName == "metadata");
        Require(metadata.Elements().Single(e => e.Name.LocalName == "id").Value == "Bbt.OpenTui"
            && metadata.Elements().Single(e => e.Name.LocalName == "version").Value == PackageVersion(root), "Nuspec package identity/version mismatch");
        Require(metadata.Elements().Single(e => e.Name.LocalName == "license").Value == "MIT AND LGPL-2.1-or-later", "Nuspec native license expression mismatch");

        // Read the selected DLL's embedded lock without loading the assembly.
        using MemoryStream assembly = new(Read("lib/net10.0/Bbt.OpenTui.dll"));
        using PEReader pe = new(assembly);
        MetadataReader reader = pe.GetMetadataReader();
        var resource = reader.ManifestResources.Select(h => reader.GetManifestResource(h))
            .Single(r => reader.GetString(r.Name) == "opentui.lock.json");
        var data = pe.GetSectionData(pe.PEHeaders.CorHeader!.ResourcesDirectory.RelativeVirtualAddress).GetContent();
        int offset = checked((int)resource.Offset);
        int length = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset, 4));
        Require(data.AsSpan(offset + 4, length).SequenceEqual(locked), "DLL embedded lock mismatch (stale build)");
        Console.WriteLine("Package contents verified: " + Path.GetFullPath(package) + " (not runtime compatibility)");

        byte[] Read(string name)
        {
            using Stream stream = archive.GetEntry(name)?.Open() ?? throw new InvalidDataException("Missing package entry: " + name);
            using MemoryStream memory = new(); stream.CopyTo(memory); return memory.ToArray();
        }
    }

    internal static void TamperingChecks(string package, string root, string workspace)
    {
        Directory.CreateDirectory(workspace);
        foreach (string entry in new[] { "native/opentui.h", "native/notices/LICENSE-FFMPEG", "native/opentui.lock.json", "native/SOURCE-BUNDLE.json", "native/SOURCE-RELINK.md", "lib/net10.0/Bbt.OpenTui.dll", "MIGRATION-0.2.md" })
            Reject(entry, archive => { archive.GetEntry(entry)!.Delete(); using var writer = new StreamWriter(archive.CreateEntry(entry).Open()); writer.Write("tampered"); });
        Reject("stale", archive => { using var stream = archive.CreateEntry("native/notices/STALE").Open(); });
        Reject("duplicate", archive => { using var stream = archive.CreateEntry("native/opentui.h").Open(); });
        Reject("version", archive =>
        {
            var entry = archive.Entries.Single(e => e.FullName.EndsWith(".nuspec", StringComparison.Ordinal));
            string name = entry.FullName; string text;
            using (var reader = new StreamReader(entry.Open())) text = reader.ReadToEnd();
            entry.Delete(); using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write(text.Replace("<version>" + PackageVersion(root) + "</version>", "<version>99.0.0</version>", StringComparison.Ordinal));
        });
        Console.WriteLine("Package header/notice/lock/manifest/guide/DLL/version/stale/duplicate tampering checks passed");
        void Reject(string label, Action<ZipArchive> mutate)
        {
            string copy = Path.Combine(workspace, Guid.NewGuid().ToString("N") + ".nupkg");
            File.Copy(package, copy);
            using (var archive = ZipFile.Open(copy, ZipArchiveMode.Update)) mutate(archive);
            try { Verify(copy, root); }
            catch (Exception error) when (error is InvalidDataException or BadImageFormatException or InvalidOperationException or JsonException) { File.Delete(copy); return; }
            throw new Exception("Tampered package accepted: " + label);
        }
    }
    private static void Check(byte[] bytes, JsonElement record, string name) => Require(
        bytes.LongLength == record.GetProperty("bytes").GetInt64()
        && Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() == record.GetProperty("sha256").GetString(), "Package checksum/length mismatch: " + name);
    private static void Require(bool valid, string message) { if (!valid) throw new InvalidDataException(message); }
}
