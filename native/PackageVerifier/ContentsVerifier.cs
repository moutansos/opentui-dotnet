using System.Diagnostics;
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;

internal static class ContentsVerifier
{
    private const string RepositoryUrl = "https://github.com/moutansos/opentui-dotnet";
    private const string NuspecPath = "Bbt.OpenTui.nuspec";
    private const string AssemblyPath = "lib/net10.0/Bbt.OpenTui.dll";
    private const string LibraryPath = "runtimes/linux-x64/native/libopentui.so";
    private const string CorePropertiesPrefix = "package/services/metadata/core-properties/";

    internal static string PackageVersion(string root) => XDocument.Load(Path.Combine(root, "Bbt.OpenTui/Bbt.OpenTui.csproj"))
        .Descendants("Version").Single().Value;

    internal static string SourceCommit(string root)
    {
        string gitMarker = Path.Combine(root, ".git");
        Require(File.Exists(gitMarker) || Directory.Exists(gitMarker), $"Package provenance requires a Git checkout at {root}");
        ProcessStartInfo info = new("git") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in new[] { "rev-parse", "--verify", "HEAD^{commit}" }) info.ArgumentList.Add(arg);
        using Process git = Process.Start(info) ?? throw new InvalidOperationException("Could not run Git to identify the source checkout.");
        string commit = git.StandardOutput.ReadToEnd().Trim();
        string error = git.StandardError.ReadToEnd().Trim();
        git.WaitForExit();
        Require(git.ExitCode == 0 && commit.Length == 40 && commit.All(char.IsAsciiHexDigitLower),
            $"Package provenance requires a Git checkout and a full source commit at {root}: {error}");
        return commit;
    }

    internal static void Verify(string package, string root, string sourceCommit)
    {
        byte[] locked = File.ReadAllBytes(Path.Combine(root, "native/opentui.lock.json"));
        using JsonDocument document = JsonDocument.Parse(locked);
        JsonElement manifest = document.RootElement;
        JsonElement asset = manifest.GetProperty("artifacts").GetProperty("linux-x64");
        using ZipArchive archive = ZipFile.OpenRead(package);
        var names = archive.Entries.Select(e => e.FullName).ToArray();
        Require(names.Length == names.Distinct(StringComparer.OrdinalIgnoreCase).Count(), "Duplicate or case-conflicting package entry");
        foreach (string name in names)
            Require(!name.Contains('\\') && !name.Contains(':') && !name.Split('/').Any(p => p is "" or ".." or "."), "Unsafe package entry: " + name);
        var expected = new HashSet<string>(StringComparer.Ordinal)
        {
            NuspecPath, AssemblyPath, LibraryPath, "README.md", "MIGRATION-0.2.md", "_rels/.rels", "[Content_Types].xml",
            "native/opentui.h", "native/opentui.lock.json", "native/api-coverage.md", "native/README.md",
            "native/GENERATED-ABI.md", "native/abi-policy.json", "native/yoga-policy.json", "native/yoga-abi.h", "native/SOURCE-RELINK.md", "native/SOURCE-BUNDLE.json"
        };
        string[] coreProperties = names.Where(n => n.StartsWith(CorePropertiesPrefix, StringComparison.Ordinal)).ToArray();
        const string coreExtension = ".psmdcp";
        Require(coreProperties.Length == 1 && coreProperties[0].EndsWith(coreExtension, StringComparison.Ordinal) &&
            Guid.TryParseExact(coreProperties[0][CorePropertiesPrefix.Length..^coreExtension.Length], "N", out _),
            "Expected exactly one NuGet core-properties entry");
        expected.Add(coreProperties[0]);
        if (names.Contains(".signature.p7s", StringComparer.Ordinal)) expected.Add(".signature.p7s");
        foreach (JsonElement notice in manifest.GetProperty("notices").EnumerateArray())
        {
            string name = "native/" + notice.GetProperty("path").GetString()!;
            Require(expected.Add(name), "Duplicate locked notice: " + name);
            Check(Read(name), notice, name);
        }
        Require(expected.SetEquals(names), "Package asset set mismatch. Unexpected: " + string.Join(", ", names.Except(expected, StringComparer.Ordinal))
            + "; missing: " + string.Join(", ", expected.Except(names, StringComparer.Ordinal)));
        Check(Read(LibraryPath), asset, "library");
        Check(Read("native/opentui.h"), asset.GetProperty("header"), "header");
        Require(Read("native/opentui.lock.json").SequenceEqual(locked), "Packaged lock mismatch");
        Check(Read("native/SOURCE-RELINK.md"), manifest.GetProperty("sourceBundle").GetProperty("guide"), "relink guide");
        Check(Read("native/SOURCE-BUNDLE.json"), manifest.GetProperty("sourceBundle").GetProperty("manifest"), "source bundle manifest");
        foreach (string name in new[] { "api-coverage.md", "README.md", "GENERATED-ABI.md", "abi-policy.json", "yoga-policy.json", "yoga-abi.h" })
            Require(Read("native/" + name).SequenceEqual(File.ReadAllBytes(Path.Combine(root, "native", name))), "Stale packaged " + name);
        foreach (string name in new[] { "README.md", "MIGRATION-0.2.md" })
            Require(Read(name).SequenceEqual(File.ReadAllBytes(Path.Combine(root, name))), "Stale packaged " + name);
        using MemoryStream nuspec = new(Read(NuspecPath));
        XElement metadata = XDocument.Load(nuspec).Root!.Elements().Single(e => e.Name.LocalName == "metadata");
        Require(metadata.Elements().Single(e => e.Name.LocalName == "id").Value == "Bbt.OpenTui"
            && metadata.Elements().Single(e => e.Name.LocalName == "version").Value == PackageVersion(root), "Nuspec package identity/version mismatch");
        Require(metadata.Elements().Single(e => e.Name.LocalName == "license").Value == "MIT AND LGPL-2.1-or-later", "Nuspec native license expression mismatch");
        XElement? repository = metadata.Elements().SingleOrDefault(e => e.Name.LocalName == "repository");
        Require((string?)repository?.Attribute("type") == "git" && (string?)repository.Attribute("url") == RepositoryUrl,
            $"Nuspec repository URL/type mismatch: expected git {RepositoryUrl}");
        Require((string?)repository?.Attribute("commit") == sourceCommit,
            $"Nuspec repository commit mismatch: expected {sourceCommit}, got {(string?)repository?.Attribute("commit") ?? "(missing)"}");

        // Read the selected DLL's embedded lock without loading the assembly.
        using MemoryStream assembly = new(Read(AssemblyPath));
        using PEReader pe = new(assembly);
        MetadataReader reader = pe.GetMetadataReader();
        var resource = reader.ManifestResources.Select(h => reader.GetManifestResource(h))
            .Single(r => reader.GetString(r.Name) == "opentui.lock.json");
        var data = pe.GetSectionData(pe.PEHeaders.CorHeader!.ResourcesDirectory.RelativeVirtualAddress).GetContent();
        int offset = checked((int)resource.Offset);
        int length = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset, 4));
        Require(data.AsSpan(offset + 4, length).SequenceEqual(locked), "DLL embedded lock mismatch (stale build)");
        Console.WriteLine($"Package contents verified: {Path.GetFullPath(package)} (source commit {sourceCommit}; runtime checked separately)");

        byte[] Read(string name)
        {
            using Stream stream = archive.GetEntry(name)?.Open() ?? throw new InvalidDataException("Missing package entry: " + name);
            using MemoryStream memory = new(); stream.CopyTo(memory); return memory.ToArray();
        }
    }

    internal static void TamperingChecks(string package, string root, string sourceCommit, string workspace)
    {
        Directory.CreateDirectory(workspace);
        foreach (string entry in new[] { "native/opentui.h", "native/notices/LICENSE-FFMPEG", "native/opentui.lock.json", "native/SOURCE-BUNDLE.json", "native/SOURCE-RELINK.md", "lib/net10.0/Bbt.OpenTui.dll", "MIGRATION-0.2.md" })
            Reject(entry, archive => { archive.GetEntry(entry)!.Delete(); using var writer = new StreamWriter(archive.CreateEntry(entry).Open()); writer.Write("tampered"); });
        Reject("stale", archive => { using var stream = archive.CreateEntry("native/notices/STALE").Open(); });
        Reject("duplicate", archive => { using var stream = archive.CreateEntry("native/opentui.h").Open(); });
        Reject("case conflict", archive => CopyEntry(archive, "native/opentui.h", "Native/opentui.h"), "case-conflicting package entry");
        Reject("extra assembly", archive => CopyEntry(archive, AssemblyPath, "ref/net10.0/Bbt.OpenTui.dll"), "Package asset set mismatch");
        Reject("version", archive => ChangeMetadata(archive, m => Member(m, "version").Value = "99.0.0"), "Nuspec package identity/version mismatch");
        Reject("repository URL", archive => ChangeMetadata(archive, m => Member(m, "repository").SetAttributeValue("url", RepositoryUrl + ".git")),
            "Nuspec repository URL/type mismatch");
        Reject("repository commit", archive => ChangeMetadata(archive, m => Member(m, "repository").SetAttributeValue("commit", new string('0', 40))),
            "Nuspec repository commit mismatch");
        Console.WriteLine("Package header/notice/lock/manifest/guide/DLL/version/provenance/asset-set/case-conflict tampering checks passed");

        static XElement Member(XElement metadata, string name) => metadata.Elements().Single(e => e.Name.LocalName == name);
        static void ChangeMetadata(ZipArchive archive, Action<XElement> change)
        {
            ZipArchiveEntry entry = archive.GetEntry(NuspecPath)!;
            XDocument nuspec;
            using (Stream input = entry.Open()) nuspec = XDocument.Load(input);
            change(Member(nuspec.Root!, "metadata"));
            entry.Delete();
            using Stream output = archive.CreateEntry(NuspecPath).Open();
            nuspec.Save(output);
        }

        static void CopyEntry(ZipArchive archive, string source, string destination)
        {
            using MemoryStream bytes = new();
            using (Stream input = archive.GetEntry(source)!.Open()) input.CopyTo(bytes);
            using Stream output = archive.CreateEntry(destination).Open();
            bytes.Position = 0;
            bytes.CopyTo(output);
        }

        void Reject(string label, Action<ZipArchive> mutate, string? reason = null)
        {
            string copy = Path.Combine(workspace, Guid.NewGuid().ToString("N") + ".nupkg");
            File.Copy(package, copy);
            using (var archive = ZipFile.Open(copy, ZipArchiveMode.Update)) mutate(archive);
            try { Verify(copy, root, sourceCommit); }
            catch (Exception error) when ((error is InvalidDataException or BadImageFormatException or InvalidOperationException or JsonException)
                && (reason is null || error.Message.Contains(reason, StringComparison.Ordinal))) { File.Delete(copy); return; }
            throw new Exception("Tampered package accepted: " + label);
        }
    }
    private static void Check(byte[] bytes, JsonElement record, string name) => Require(
        bytes.LongLength == record.GetProperty("bytes").GetInt64()
        && Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() == record.GetProperty("sha256").GetString(), "Package checksum/length mismatch: " + name);
    private static void Require(bool valid, string message) { if (!valid) throw new InvalidDataException(message); }
}
