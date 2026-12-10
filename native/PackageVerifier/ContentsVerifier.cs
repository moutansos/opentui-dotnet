using System.Diagnostics;
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

internal static class ContentsVerifier
{
    private const string RepositoryUrl = "https://github.com/moutansos/opentui-dotnet";
    private const string NuspecPath = "Bbt.OpenTui.nuspec";
    private const string AssemblyPath = "lib/net10.0/Bbt.OpenTui.dll";
    internal const string CFontsId = "Bbt.OpenTui.Fonts.CFonts";
    internal const string KeymapId = "Bbt.OpenTui.Keymap";
    internal const string KeymapHostingId = "Bbt.OpenTui.Keymap.Hosting";
    internal const string QrCodeId = "Bbt.OpenTui.QrCode";
    internal const string SshId = "Bbt.OpenTui.Ssh";
    private const string SshDependencyId = "Microsoft.DevTunnels.Ssh";
    internal static string NativeAssetPath(string rid, JsonElement asset) => $"runtimes/{rid}/native/{asset.GetProperty("filename").GetString()}";
    private const string RelationshipsPath = "_rels/.rels";
    private const string CorePropertiesPrefix = "package/services/metadata/core-properties/";
    private const string CorePropertiesExtension = ".psmdcp";
    private const string DeterministicCoreProperties = CorePropertiesPrefix + "nuget.psmdcp";
    private const string ManifestRelationship = "http://schemas.microsoft.com/packaging/2010/07/manifest";
    private const string CorePropertiesRelationship = "http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties";
    private static readonly XNamespace RelationshipNamespace = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace CorePropertiesNamespace = "http://schemas.openxmlformats.org/package/2006/metadata/core-properties";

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
        JsonElement assets = manifest.GetProperty("artifacts");
        using ZipArchive archive = ZipFile.OpenRead(package);
        var names = archive.Entries.Select(e => e.FullName).ToArray();
        Require(names.Length == names.Distinct(StringComparer.OrdinalIgnoreCase).Count(), "Duplicate or case-conflicting package entry");
        foreach (string name in names)
            Require(!name.Contains('\\') && !name.Contains(':') && !name.Split('/').Any(p => p is "" or ".." or "."), "Unsafe package entry: " + name);
        var expected = new HashSet<string>(StringComparer.Ordinal)
        {
            NuspecPath, AssemblyPath, "README.md", "MIGRATION-0.2.md", RelationshipsPath, "[Content_Types].xml",
            "native/opentui.h", "native/opentui.lock.json", "native/api-coverage.md", "native/README.md",
            "native/GENERATED-ABI.md", "native/abi-policy.json", "native/yoga-policy.json", "native/yoga-abi.h", "native/SOURCE-RELINK.md", "native/SOURCE-BUNDLE.json"
        };
        foreach (JsonProperty asset in assets.EnumerateObject())
        {
            string path = NativeAssetPath(asset.Name, asset.Value);
            Require(expected.Add(path), "Duplicate locked native asset: " + path);
            byte[] library = Read(path);
            Check(library, asset.Value, "native library for " + asset.Name);
            if (asset.Name == "win-x64")
            {
                using PEReader image = new(new MemoryStream(library));
                Require(path == "runtimes/win-x64/native/opentui.dll" && image.PEHeaders.IsDll && !image.HasMetadata &&
                    image.PEHeaders.PEHeader?.Magic == PEMagic.PE32Plus && image.PEHeaders.CoffHeader.Machine == Machine.Amd64,
                    "The win-x64 runtime asset must be the native AMD64 PE32+ opentui.dll.");
            }
            Check(Read("native/opentui.h"), asset.Value.GetProperty("header"), "header for " + asset.Name);
        }
        using MemoryStream relations = new(Read(RelationshipsPath));
        XElement? relationships = XDocument.Load(relations).Root;
        Require(relationships?.Name == RelationshipNamespace + "Relationships", "Invalid NuGet package relationships root");
        string coreProperties = RelationshipTarget(relationships!, CorePropertiesRelationship);
        Require(coreProperties == DeterministicCoreProperties || HasGuidCorePropertiesName(coreProperties),
            $"Unexpected NuGet core-properties path: {coreProperties}");
        Require(RelationshipTarget(relationships!, ManifestRelationship) == NuspecPath, "NuGet manifest relationship must target " + NuspecPath);
        expected.Add(coreProperties);
        if (names.Contains(".signature.p7s", StringComparer.Ordinal)) expected.Add(".signature.p7s");
        foreach (JsonElement notice in manifest.GetProperty("notices").EnumerateArray())
        {
            string name = "native/" + notice.GetProperty("path").GetString()!;
            Require(expected.Add(name), "Duplicate locked notice: " + name);
            Check(Read(name), notice, name);
        }
        Require(expected.SetEquals(names), "Package asset set mismatch. Unexpected: " + string.Join(", ", names.Except(expected, StringComparer.Ordinal))
            + "; missing: " + string.Join(", ", expected.Except(names, StringComparer.Ordinal)));
        using MemoryStream core = new(Read(coreProperties));
        Require(XDocument.Load(core).Root?.Name == CorePropertiesNamespace + "coreProperties", "Invalid NuGet core-properties XML root");
        Require(Read("native/opentui.lock.json").SequenceEqual(locked), "Packaged lock mismatch");
        Check(Read("native/SOURCE-RELINK.md"), manifest.GetProperty("sourceBundle").GetProperty("guide"), "relink guide");
        Check(Read("native/SOURCE-BUNDLE.json"), manifest.GetProperty("sourceBundle").GetProperty("manifest"), "source bundle manifest");
        foreach (string name in new[] { "api-coverage.md", "README.md", "GENERATED-ABI.md", "abi-policy.json", "yoga-policy.json", "yoga-abi.h" })
            Require(Read("native/" + name).SequenceEqual(File.ReadAllBytes(Path.Combine(root, "native", name))), "Stale packaged " + name);
        foreach (string name in new[] { "README.md", "MIGRATION-0.2.md" })
            Require(Read(name).SequenceEqual(File.ReadAllBytes(Path.Combine(root, name))), "Stale packaged " + name);
        using MemoryStream nuspec = new(Read(NuspecPath));
        XElement metadata = XDocument.Load(nuspec).Root!.Elements().Single(e => e.Name.LocalName == "metadata");
        string version = PackageVersion(root);
        Require(metadata.Elements().Single(e => e.Name.LocalName == "id").Value == "Bbt.OpenTui"
            && metadata.Elements().Single(e => e.Name.LocalName == "version").Value == version, "Nuspec package identity/version mismatch");
        Require(metadata.Elements().Single(e => e.Name.LocalName == "license").Value == "MIT AND LGPL-2.1-or-later",
            "Nuspec license expression mismatch");
        Require(!metadata.Descendants().Any(e => e.Name.LocalName == "dependency" &&
            (string?)e.Attribute("id") is { } id && (id.StartsWith("Bbt.OpenTui.TreeSitter", StringComparison.OrdinalIgnoreCase) ||
                id.Equals(CFontsId, StringComparison.OrdinalIgnoreCase) || id.Equals(KeymapId, StringComparison.OrdinalIgnoreCase) ||
                 id.Equals(KeymapHostingId, StringComparison.OrdinalIgnoreCase) || id.Equals(QrCodeId, StringComparison.OrdinalIgnoreCase) ||
                 id.Equals(SshId, StringComparison.OrdinalIgnoreCase) || id.Equals(SshDependencyId, StringComparison.OrdinalIgnoreCase))),
            "The core package must not depend on the Tree-sitter, cfonts, Keymap, QR Code or SSH companions");
        XElement? repository = metadata.Elements().SingleOrDefault(e => e.Name.LocalName == "repository");
        Require((string?)repository?.Attribute("type") == "git" && (string?)repository.Attribute("url") == RepositoryUrl,
            $"Nuspec repository URL/type mismatch: expected git {RepositoryUrl}");
        Require((string?)repository?.Attribute("commit") == sourceCommit,
            $"Nuspec repository commit mismatch: expected {sourceCommit}, got {(string?)repository?.Attribute("commit") ?? "(missing)"}");

        // Read the selected DLL's embedded lock without loading the assembly.
        using MemoryStream assembly = new(Read(AssemblyPath));
        using PEReader pe = new(assembly);
        MetadataReader reader = pe.GetMetadataReader();
        string expectedVersion = version + "+" + sourceCommit;
        string? assemblyVersion = ReadAssemblyInformationalVersion(reader);
        Require(assemblyVersion == expectedVersion,
            $"Packaged DLL source revision mismatch: expected {expectedVersion}, got {assemblyVersion ?? "(missing)"}");
        Require(EmbeddedResource(pe, "opentui.lock.json").AsSpan().SequenceEqual(locked), "DLL embedded lock mismatch (stale build)");
        Require(reader.ManifestResources.Count == 1, "The core DLL must embed only the native lock");
        Require(!reader.AssemblyReferences.Any(handle => reader.StringComparer.Equals(reader.GetAssemblyReference(handle).Name, CFontsId)),
            "The core DLL must not reference the cfonts companion");
        Require(!reader.AssemblyReferences.Any(handle => reader.GetString(reader.GetAssemblyReference(handle).Name).StartsWith(KeymapId, StringComparison.Ordinal)),
            "The core DLL must not reference the Keymap companion");
        Require(!reader.AssemblyReferences.Any(handle => reader.StringComparer.Equals(reader.GetAssemblyReference(handle).Name, QrCodeId)),
            "The core DLL must not reference the QR Code companion");
        Require(!reader.AssemblyReferences.Any(handle => reader.GetString(reader.GetAssemblyReference(handle).Name) is SshId or SshDependencyId),
            "The core DLL must not reference the SSH companion or server library");
        Console.WriteLine($"Package contents verified: {Path.GetFullPath(package)} (source commit {sourceCommit}; runtime checked separately)");

        byte[] Read(string name)
        {
            using Stream stream = archive.GetEntry(name)?.Open() ?? throw new InvalidDataException("Missing package entry: " + name);
            using MemoryStream memory = new(); stream.CopyTo(memory); return memory.ToArray();
        }
    }

    internal static void VerifySsh(string package, string root, string sourceCommit, string version)
    {
        string nuspec = SshId + ".nuspec";
        string dll = "lib/net10.0/" + SshId + ".dll";
        using ZipArchive archive = ZipFile.OpenRead(package);
        using Stream relationships = Open(RelationshipsPath);
        XElement links = XDocument.Load(relationships).Root!;
        string properties = RelationshipTarget(links, CorePropertiesRelationship);
        Require(properties == DeterministicCoreProperties || HasGuidCorePropertiesName(properties), "Unexpected SSH package core-properties path");
        Require(RelationshipTarget(links, ManifestRelationship) == nuspec, "Wrong SSH package manifest relationship");
        HashSet<string> expected = [nuspec, dll, "README.md", "LICENSE", RelationshipsPath, "[Content_Types].xml", properties];
        if (archive.GetEntry(".signature.p7s") is not null) expected.Add(".signature.p7s");
        Require(archive.Entries.Count == expected.Count && expected.SetEquals(archive.Entries.Select(entry => entry.FullName)),
            "Unexpected SSH package assets; only the assembly, readme and license should ship.");

        foreach ((string name, string path) in new[] { ("README.md", SshId + "/README.md"), ("LICENSE", "LICENSE") })
        {
            using Stream entry = Open(name);
            using MemoryStream copy = new();
            entry.CopyTo(copy);
            Require(copy.ToArray().AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(root, path))), "Stale SSH package " + name);
        }

        using Stream manifest = Open(nuspec);
        XElement metadata = XDocument.Load(manifest).Root!.Elements().Single(element => element.Name.LocalName == "metadata");
        XNamespace ns = metadata.Name.Namespace;
        XElement? repository = metadata.Element(ns + "repository");
        Require((string?)metadata.Element(ns + "id") == SshId && (string?)metadata.Element(ns + "version") == version &&
            (string?)metadata.Element(ns + "license") == "MIT" && (string?)metadata.Element(ns + "readme") == "README.md" &&
            (string?)repository?.Attribute("type") == "git" && (string?)repository.Attribute("url") == RepositoryUrl &&
            (string?)repository.Attribute("commit") == sourceCommit, "SSH package metadata mismatch");
        XElement group = metadata.Element(ns + "dependencies")!.Elements(ns + "group").Single();
        Require((string?)group.Attribute("targetFramework") == "net10.0", "SSH package target framework mismatch");
        Dictionary<string, string> dependencies = group.Elements(ns + "dependency").ToDictionary(
            dependency => (string)dependency.Attribute("id")!, dependency => (string)dependency.Attribute("version")!);
        var pinned = XDocument.Load(Path.Combine(root, "Directory.Packages.props")).Descendants("PackageVersion");
        Require(dependencies.Count == 3 && dependencies.GetValueOrDefault("Bbt.OpenTui") == $"[{version}]" &&
            new[] { SshDependencyId, "Microsoft.Extensions.Logging.Abstractions" }.All(id =>
                dependencies.GetValueOrDefault(id) == (string?)pinned.Single(entry => (string?)entry.Attribute("Include") == id).Attribute("Version")),
            "SSH package dependencies do not match the project pins");

        using Stream assembly = Open(dll);
        using MemoryStream bytes = new();
        assembly.CopyTo(bytes);
        bytes.Position = 0;
        using PEReader pe = new(bytes);
        Require(ReadAssemblyInformationalVersion(pe.GetMetadataReader()) == version + "+" + sourceCommit, "SSH assembly source revision mismatch");

        Stream Open(string name) => archive.GetEntry(name)?.Open() ?? throw new InvalidDataException("Missing SSH package entry: " + name);
    }

    internal static void VerifyKeymap(string package, string root, string sourceCommit, string version, bool hosting = false)
    {
        string id = hosting ? KeymapHostingId : KeymapId;
        string nuspec = id + ".nuspec";
        string dll = "lib/net10.0/" + id + ".dll";
        using ZipArchive archive = ZipFile.OpenRead(package);
        using Stream relationships = Open(RelationshipsPath);
        XElement links = XDocument.Load(relationships).Root!;
        string properties = RelationshipTarget(links, CorePropertiesRelationship);
        Require(properties == DeterministicCoreProperties || HasGuidCorePropertiesName(properties), "Unexpected Keymap package core-properties path");
        Require(RelationshipTarget(links, ManifestRelationship) == nuspec, "Wrong Keymap package manifest relationship");
        HashSet<string> expected = [nuspec, dll, "README.md", "LICENSE", RelationshipsPath, "[Content_Types].xml", properties];
        if (archive.GetEntry(".signature.p7s") is not null) expected.Add(".signature.p7s");
        Require(archive.Entries.Count == expected.Count && expected.SetEquals(archive.Entries.Select(entry => entry.FullName)),
            "Unexpected Keymap package assets; only the assembly, readme and license should ship.");

        foreach ((string name, string path) in new[] { ("README.md", id + "/README.md"), ("LICENSE", "LICENSE") })
        {
            using Stream entry = Open(name);
            using MemoryStream copy = new();
            entry.CopyTo(copy);
            Require(copy.ToArray().AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(root, path))), "Stale Keymap package " + name);
        }

        using Stream manifest = Open(nuspec);
        XElement metadata = XDocument.Load(manifest).Root!.Elements().Single(element => element.Name.LocalName == "metadata");
        XNamespace ns = metadata.Name.Namespace;
        XElement? repository = metadata.Element(ns + "repository");
        Require((string?)metadata.Element(ns + "id") == id && (string?)metadata.Element(ns + "version") == version &&
            (string?)metadata.Element(ns + "license") == "MIT" && (string?)metadata.Element(ns + "readme") == "README.md" &&
            (string?)repository?.Attribute("type") == "git" && (string?)repository.Attribute("url") == RepositoryUrl &&
            (string?)repository.Attribute("commit") == sourceCommit, "Keymap package metadata mismatch");
        XElement[] dependencies = metadata.Descendants(ns + "dependency").ToArray();
        HashSet<string> expectedReferences = hosting ? ["Bbt.OpenTui", KeymapId] : [];
        Require(dependencies.Length == expectedReferences.Count && expectedReferences.SetEquals(dependencies.Select(dependency => (string?)dependency.Attribute("id") ?? "")) &&
            dependencies.All(dependency => (string?)dependency.Attribute("version") == $"[{version}]"),
            $"Wrong package dependencies for {id}");

        using Stream assembly = Open(dll);
        using MemoryStream bytes = new();
        assembly.CopyTo(bytes);
        bytes.Position = 0;
        using PEReader pe = new(bytes);
        MetadataReader reader = pe.GetMetadataReader();
        Require(ReadAssemblyInformationalVersion(reader) == version + "+" + sourceCommit, "Keymap assembly source revision mismatch");
        Require(expectedReferences.SetEquals(reader.AssemblyReferences.Select(handle => reader.GetString(reader.GetAssemblyReference(handle).Name))
            .Where(name => name.StartsWith("Bbt.OpenTui", StringComparison.Ordinal))), $"Wrong OpenTUI assembly references for {id}");
        Console.WriteLine($"{id} package contents verified: {package} (source commit {sourceCommit})");

        Stream Open(string name) => archive.GetEntry(name)?.Open() ?? throw new InvalidDataException("Missing Keymap package entry: " + name);
    }

    internal static void VerifyCFonts(string package, string root, string sourceCommit, string version)
    {
        const string nuspec = CFontsId + ".nuspec";
        const string dll = "lib/net10.0/" + CFontsId + ".dll";
        const string notice = "Fonts/NOTICE.md";
        string[] faces = ["tiny.json", "block.json", "shade.json", "slick.json", "huge.json", "grid.json", "pallet.json"];
        using ZipArchive archive = ZipFile.OpenRead(package);
        using Stream relationships = Open(RelationshipsPath);
        XElement links = XDocument.Load(relationships).Root!;
        string properties = RelationshipTarget(links, CorePropertiesRelationship);
        Require(properties == DeterministicCoreProperties || HasGuidCorePropertiesName(properties), "Unexpected cfonts package core-properties path");
        Require(RelationshipTarget(links, ManifestRelationship) == nuspec, "Wrong cfonts package manifest relationship");

        string[] sourceFiles = ["README.md", notice, "Fonts/LICENSE-CFONTS.txt", .. faces.Select(face => "Fonts/" + face)];
        HashSet<string> expected = new(sourceFiles, StringComparer.Ordinal) { nuspec, dll, "LICENSE", RelationshipsPath, "[Content_Types].xml", properties };
        if (archive.GetEntry(".signature.p7s") is not null) expected.Add(".signature.p7s");
        Require(archive.Entries.Count == expected.Count && expected.SetEquals(archive.Entries.Select(entry => entry.FullName)),
            "Unexpected cfonts package assets");
        foreach (string name in sourceFiles)
            Require(Read(name).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(root, CFontsId, name))), "Stale cfonts package " + name);
        Require(Read("LICENSE").AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(root, "LICENSE"))), "Missing companion code license");
        Require(Encoding.UTF8.GetString(Read(notice)).Contains("Copyright (c) Dominik Wilkowski.", StringComparison.Ordinal), "Missing cfonts copyright notice");

        using Stream manifestStream = Open(nuspec);
        XElement manifest = XDocument.Load(manifestStream).Root!;
        XNamespace ns = manifest.Name.Namespace;
        XElement metadata = manifest.Element(ns + "metadata")!;
        XElement? repository = metadata.Element(ns + "repository");
        Require((string?)metadata.Element(ns + "id") == CFontsId && (string?)metadata.Element(ns + "version") == version &&
            (string?)metadata.Element(ns + "license") == "MIT AND GPL-3.0-or-later" && (string?)metadata.Element(ns + "readme") == "README.md" &&
            (string?)repository?.Attribute("type") == "git" && (string?)repository.Attribute("url") == RepositoryUrl &&
            (string?)repository.Attribute("commit") == sourceCommit, "cfonts package metadata mismatch");
        XElement group = metadata.Element(ns + "dependencies")!.Elements().Single();
        XElement dependency = group.Elements().Single();
        Require(group.Name == ns + "group" && (string?)group.Attribute("targetFramework") == "net10.0" && dependency.Name == ns + "dependency" &&
            (string?)dependency.Attribute("id") == "Bbt.OpenTui" && (string?)dependency.Attribute("version") == $"[{version}]",
            "cfonts must depend only on the exact matched core package");

        using PEReader pe = new(new MemoryStream(Read(dll)));
        MetadataReader reader = pe.GetMetadataReader();
        Require(ReadAssemblyInformationalVersion(reader) == version + "+" + sourceCommit, "cfonts assembly source revision mismatch");
        Require(reader.ManifestResources.Count == faces.Length, "Unexpected cfonts resources");
        foreach (string face in faces)
            Require(EmbeddedResource(pe, $"{CFontsId}.{face}").AsSpan().SequenceEqual(Read("Fonts/" + face)),
                "cfonts embedded face differs from the editable JSON: " + face);
        Console.WriteLine($"cfonts package contents verified: {package} (source commit {sourceCommit})");

        Stream Open(string name) => archive.GetEntry(name)?.Open() ?? throw new InvalidDataException("Missing cfonts package entry: " + name);
        byte[] Read(string name)
        {
            using Stream item = Open(name);
            using MemoryStream copy = new();
            item.CopyTo(copy);
            return copy.ToArray();
        }
    }

    internal static void VerifyQrCode(string package, string root, string sourceCommit, string version)
    {
        const string nuspec = QrCodeId + ".nuspec";
        const string dll = "lib/net10.0/" + QrCodeId + ".dll";
        using ZipArchive archive = ZipFile.OpenRead(package);
        using Stream relationships = Open(RelationshipsPath);
        XElement links = XDocument.Load(relationships).Root!;
        string properties = RelationshipTarget(links, CorePropertiesRelationship);
        Require(properties == DeterministicCoreProperties || HasGuidCorePropertiesName(properties), "Unexpected QR Code package core-properties path");
        Require(RelationshipTarget(links, ManifestRelationship) == nuspec, "Wrong QR Code package manifest relationship");

        Dictionary<string, string> files = new(StringComparer.Ordinal)
        {
            ["README.md"] = QrCodeId + "/README.md",
            ["NOTICE.md"] = QrCodeId + "/NOTICE.md",
            ["LICENSE-OPENTUI.txt"] = QrCodeId + "/LICENSE-OPENTUI.txt",
            ["LICENSE"] = "LICENSE",
        };
        HashSet<string> expected = new(files.Keys, StringComparer.Ordinal) { nuspec, dll, RelationshipsPath, "[Content_Types].xml", properties };
        if (archive.GetEntry(".signature.p7s") is not null) expected.Add(".signature.p7s");
        Require(archive.Entries.Count == expected.Count && expected.SetEquals(archive.Entries.Select(entry => entry.FullName)),
            "Unexpected QR Code package assets");
        foreach ((string name, string path) in files)
            Require(Read(name).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(root, path))), "Stale QR Code package " + name);

        using Stream manifestStream = Open(nuspec);
        XElement manifest = XDocument.Load(manifestStream).Root!;
        XNamespace ns = manifest.Name.Namespace;
        XElement metadata = manifest.Element(ns + "metadata")!;
        XElement? repository = metadata.Element(ns + "repository");
        Require((string?)metadata.Element(ns + "id") == QrCodeId && (string?)metadata.Element(ns + "version") == version &&
            (string?)metadata.Element(ns + "license") == "MIT" && (string?)metadata.Element(ns + "readme") == "README.md" &&
            (string?)repository?.Attribute("type") == "git" && (string?)repository.Attribute("url") == RepositoryUrl &&
            (string?)repository.Attribute("commit") == sourceCommit, "QR Code package metadata mismatch");
        XElement group = metadata.Element(ns + "dependencies")!.Elements().Single();
        XElement dependency = group.Elements().Single();
        Require(group.Name == ns + "group" && (string?)group.Attribute("targetFramework") == "net10.0" && dependency.Name == ns + "dependency" &&
            (string?)dependency.Attribute("id") == "Bbt.OpenTui" && (string?)dependency.Attribute("version") == $"[{version}]",
            "QR Code must depend only on the exact matched core package");

        using PEReader pe = new(new MemoryStream(Read(dll)));
        MetadataReader reader = pe.GetMetadataReader();
        Require(ReadAssemblyInformationalVersion(reader) == version + "+" + sourceCommit, "QR Code assembly source revision mismatch");
        string[] references = reader.AssemblyReferences.Select(handle => reader.GetString(reader.GetAssemblyReference(handle).Name)).ToArray();
        Require(references.Where(name => name.StartsWith("Bbt.OpenTui", StringComparison.Ordinal)).SequenceEqual(["Bbt.OpenTui"]) &&
            !references.Any(name => name.Contains("zxing", StringComparison.OrdinalIgnoreCase)), "Unexpected QR Code assembly references");
        Require(reader.ManifestResources.Count == 1 && EmbeddedResource(pe, QrCodeId + ".ShiftJis.tsv").AsSpan()
            .SequenceEqual(File.ReadAllBytes(Path.Combine(root, QrCodeId, "ShiftJis.tsv"))), "QR Code Shift-JIS resource mismatch");
        Console.WriteLine($"{QrCodeId} package contents verified: {package} (source commit {sourceCommit})");

        Stream Open(string name) => archive.GetEntry(name)?.Open() ?? throw new InvalidDataException("Missing QR Code package entry: " + name);
        byte[] Read(string name)
        {
            using Stream item = Open(name);
            using MemoryStream copy = new();
            item.CopyTo(copy);
            return copy.ToArray();
        }
    }

    private const string TreeSitterChecksumPrefix = "tree-sitter-native.";
    private static readonly string[] TreeSitterSupportedRids = ["linux-x64", "linux-arm64", "linux-musl-x64", "linux-musl-arm64", "win-x64"];

    internal static string TreeSitterLibrary(string rid) => rid == "win-x64" ? "bbt-opentui-tree-sitter.dll" : "libbbt-opentui-tree-sitter.so";

    internal static string TreeSitterNativePath(string rid) => $"runtimes/{rid}/native/{TreeSitterLibrary(rid)}";

    internal static void VerifyTreeSitter(string package, string root, string sourceCommit, string version)
    {
        const string id = "Bbt.OpenTui.TreeSitter";
        const string nuspec = id + ".nuspec";
        const string dll = "lib/net10.0/" + id + ".dll";
        string[] rids = TreeSitterPackageRids();
        using ZipArchive archive = ZipFile.OpenRead(package);
        using Stream relationships = Open(RelationshipsPath);
        XElement links = XDocument.Load(relationships).Root!;
        string properties = RelationshipTarget(links, CorePropertiesRelationship);
        Require(properties == DeterministicCoreProperties || HasGuidCorePropertiesName(properties), "Unexpected Tree-sitter package core-properties path");
        Require(RelationshipTarget(links, ManifestRelationship) == nuspec, "Wrong Tree-sitter package manifest relationship");

        Dictionary<string, string> files = new(StringComparer.Ordinal)
        {
            ["README.md"] = id + "/README.md",
            ["LICENSE"] = "LICENSE",
            ["native/sources.lock.json"] = "native/tree-sitter/sources.lock.json",
            ["native/build.py"] = "native/tree-sitter/build.py",
        };
        foreach (string notice in Directory.EnumerateFiles(Path.Combine(root, "native/tree-sitter/notices"), "*.txt"))
            files.Add("native/notices/" + Path.GetFileName(notice), notice);
        HashSet<string> expected = new(files.Keys, StringComparer.Ordinal) { nuspec, dll, RelationshipsPath, "[Content_Types].xml", properties };
        expected.UnionWith(rids.Select(TreeSitterNativePath));
        if (archive.GetEntry(".signature.p7s") is not null) expected.Add(".signature.p7s");
        Require(archive.Entries.Count == expected.Count && expected.SetEquals(archive.Entries.Select(entry => entry.FullName)),
            "Unexpected Tree-sitter package assets");

        foreach ((string name, string path) in files)
            Require(Read(name).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(root, path))), "Stale Tree-sitter package " + name);

        using Stream manifestStream = Open(nuspec);
        XElement manifest = XDocument.Load(manifestStream).Root!;
        XNamespace ns = manifest.Name.Namespace;
        XElement metadata = manifest.Element(ns + "metadata")!;
        XElement? repository = metadata.Element(ns + "repository");
        Require((string?)metadata.Element(ns + "id") == id && (string?)metadata.Element(ns + "version") == version &&
            (string?)metadata.Element(ns + "license") == "MIT AND Apache-2.0" && (string?)metadata.Element(ns + "readme") == "README.md" &&
            (string?)repository?.Attribute("type") == "git" && (string?)repository.Attribute("url") == RepositoryUrl &&
            (string?)repository.Attribute("commit") == sourceCommit, "Tree-sitter package metadata mismatch");
        XElement group = metadata.Element(ns + "dependencies")!.Elements().Single();
        XElement dependency = group.Elements().Single();
        Require((string?)group.Attribute("targetFramework") == "net10.0" && dependency.Name == ns + "dependency" &&
            (string?)dependency.Attribute("id") == "Bbt.OpenTui" && (string?)dependency.Attribute("version") == $"[{version}]",
            "Tree-sitter must depend only on the exact matched main package");

        using MemoryStream assembly = new(Read(dll));
        using PEReader pe = new(assembly);
        Require(ReadAssemblyInformationalVersion(pe.GetMetadataReader()) == version + "+" + sourceCommit, "Tree-sitter assembly source revision mismatch");
        VerifyTreeSitterChecksums(pe, rids, rid => Open(TreeSitterNativePath(rid)));

        using JsonDocument pin = JsonDocument.Parse(Read("native/sources.lock.json"));
        foreach (JsonProperty query in pin.RootElement.GetProperty("queries").EnumerateObject())
            Require(Convert.ToHexStringLower(SHA256.HashData(EmbeddedResource(pe, query.Name))) == query.Value.GetString(), "Bundled query mismatch: " + query.Name);
        Console.WriteLine($"Tree-sitter package contents verified: {package} ({new FileInfo(package).Length:N0} bytes; {string.Join(", ", rids)})");

        Stream Open(string name) => archive.GetEntry(name)?.Open() ?? throw new InvalidDataException("Missing Tree-sitter package entry: " + name);
        byte[] Read(string name)
        {
            using Stream item = Open(name);
            using MemoryStream copy = new();
            item.CopyTo(copy);
            return copy.ToArray();
        }
    }

    internal static void SnapshotTreeSitterAssembly(string assembly, string snapshot)
    {
        byte[] bytes = File.ReadAllBytes(assembly);
        using PEReader pe = new(new MemoryStream(bytes));
        string[] rids = Directory.EnumerateDirectories(snapshot).Select(Path.GetFileName).OfType<string>().ToArray();
        ValidateTreeSitterRids(rids);
        VerifyTreeSitterChecksums(pe, rids, rid => File.OpenRead(Path.Combine(snapshot, rid, TreeSitterLibrary(rid))));
        // Copy the exact bytes checked above, not a second read of the mutable build output.
        using FileStream output = new(Path.Combine(snapshot, Path.GetFileName(assembly)), FileMode.CreateNew, FileAccess.Write);
        output.Write(bytes);
        Console.WriteLine("Tree-sitter package DLL checksum matches the private native snapshot.");
    }

    internal static string[] TreeSitterPackageRids()
    {
        string? configured = Environment.GetEnvironmentVariable("TreeSitterRids");
        string[] rids = string.IsNullOrEmpty(configured) ? ["linux-x64"] : configured.Split(';');
        ValidateTreeSitterRids(rids);
        return rids;
    }

    private static void ValidateTreeSitterRids(string[] rids) => Require(rids.Length > 0 &&
        rids.Distinct(StringComparer.Ordinal).Count() == rids.Length &&
        rids.All(rid => TreeSitterSupportedRids.Contains(rid, StringComparer.Ordinal)), "Invalid Tree-sitter RID set");

    private static void VerifyTreeSitterChecksums(PEReader pe, string[] rids, Func<string, Stream> open)
    {
        MetadataReader reader = pe.GetMetadataReader();
        string[] names = reader.ManifestResources.Select(handle => reader.GetString(reader.GetManifestResource(handle).Name))
            .Where(name => name.StartsWith(TreeSitterChecksumPrefix, StringComparison.Ordinal)).ToArray();
        string[] expected = rids.Select(rid => $"{TreeSitterChecksumPrefix}{rid}.sha256").ToArray();
        Require(names.Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal)),
            "Tree-sitter package DLL RID set does not match the verified native assets. Rebuild before packing.");
        foreach (string rid in rids)
        {
            using Stream native = open(rid);
            string embedded = Encoding.ASCII.GetString(EmbeddedResource(pe, $"{TreeSitterChecksumPrefix}{rid}.sha256"));
            string actual = Convert.ToHexStringLower(SHA256.HashData(native));
            Require(embedded == actual, $"Tree-sitter package DLL checksum does not match the verified native asset for {rid}. Rebuild before packing.");
        }
    }

    private static byte[] EmbeddedResource(PEReader pe, string name)
    {
        MetadataReader reader = pe.GetMetadataReader();
        var resource = reader.ManifestResources.Select(h => reader.GetManifestResource(h)).Single(r => reader.GetString(r.Name) == name);
        var data = pe.GetSectionData(pe.PEHeaders.CorHeader!.ResourcesDirectory.RelativeVirtualAddress).GetContent();
        int offset = checked((int)resource.Offset);
        int length = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset, 4));
        return data.AsSpan(offset + 4, length).ToArray();
    }

    private static string RelationshipTarget(XElement relationships, string type)
    {
        XElement[] matches = relationships.Elements(RelationshipNamespace + "Relationship")
            .Where(link => (string?)link.Attribute("Type") == type).ToArray();
        Require(matches.Length == 1, $"Expected exactly one NuGet package relationship of type {type}");
        XElement link = matches[0];
        string? target = (string?)link.Attribute("Target");
        Require(!string.IsNullOrEmpty(target) && (string?)link.Attribute("TargetMode") is null or "Internal",
            $"Expected an internal NuGet package relationship target for {type}");
        // Both root-relative forms identify the same ZIP name. Do not normalize aliases,
        // dot segments, encodings or case into an entry that would otherwise be rejected.
        return target![0] == '/' ? target[1..] : target;
    }

    internal static void VerifyTesting(string package, string root, string sourceCommit, string version)
    {
        const string id = "Bbt.OpenTui.Testing";
        const string nuspecPath = id + ".nuspec";
        const string assemblyPath = "lib/net10.0/" + id + ".dll";
        using ZipArchive archive = ZipFile.OpenRead(package);
        using Stream relationships = Open(RelationshipsPath);
        XElement links = XDocument.Load(relationships).Root!;
        string core = RelationshipTarget(links, CorePropertiesRelationship);
        Require(core == DeterministicCoreProperties || HasGuidCorePropertiesName(core), "Unexpected Testing package core-properties path");
        Require(RelationshipTarget(links, ManifestRelationship) == nuspecPath, "Wrong Testing package manifest relationship");
        Dictionary<string, string> files = new(StringComparer.Ordinal)
        {
            ["README.md"] = id + "/README.md",
            ["LICENSE"] = "LICENSE",
            ["notices/LICENSE"] = "native/notices/LICENSE",
        };
        HashSet<string> expected = new(files.Keys, StringComparer.Ordinal)
        {
            nuspecPath, assemblyPath, RelationshipsPath, "[Content_Types].xml", core,
        };
        if (archive.GetEntry(".signature.p7s") is not null) expected.Add(".signature.p7s");
        Require(archive.Entries.Count == expected.Count && expected.SetEquals(archive.Entries.Select(entry => entry.FullName)),
            "Unexpected Testing package asset set; only the Testing assembly, readme and notices should ship.");
        foreach ((string name, string path) in files)
        {
            using Stream entry = Open(name);
            using MemoryStream copy = new();
            entry.CopyTo(copy);
            Require(copy.ToArray().SequenceEqual(File.ReadAllBytes(Path.Combine(root, path))), "Stale Testing package " + name);
        }

        using Stream nuspec = Open(nuspecPath);
        XElement manifest = XDocument.Load(nuspec).Root!;
        XNamespace ns = manifest.Name.Namespace;
        XElement metadata = manifest.Element(ns + "metadata")!;
        Require((string?)metadata.Element(ns + "id") == id && (string?)metadata.Element(ns + "version") == version,
            "Testing package identity or version does not match the main package");
        Require((string?)metadata.Element(ns + "license") == "MIT" && (string?)metadata.Element(ns + "readme") == "README.md",
            "Testing package license or readme metadata is missing");
        XElement? repository = metadata.Element(ns + "repository");
        Require((string?)repository?.Attribute("type") == "git" && (string?)repository.Attribute("url") == RepositoryUrl &&
            (string?)repository.Attribute("commit") == sourceCommit, "Testing package repository provenance mismatch");
        XElement group = metadata.Element(ns + "dependencies")!.Elements().Single();
        XElement dependency = group.Elements().Single();
        Require(group.Name == ns + "group" && (string?)group.Attribute("targetFramework") == "net10.0" && dependency.Name == ns + "dependency" &&
            (string?)dependency.Attribute("id") == "Bbt.OpenTui" && (string?)dependency.Attribute("version") == $"[{version}]",
            "Testing must depend only on the exact matched main package");

        using Stream assembly = Open(assemblyPath);
        using MemoryStream dll = new();
        assembly.CopyTo(dll);
        dll.Position = 0;
        using PEReader pe = new(dll);
        Require(ReadAssemblyInformationalVersion(pe.GetMetadataReader()) == version + "+" + sourceCommit,
            "Testing assembly source revision mismatch");
        Console.WriteLine($"Testing package contents verified: {package} (source commit {sourceCommit})");

        Stream Open(string name) => archive.GetEntry(name)?.Open() ?? throw new InvalidDataException("Missing Testing package entry: " + name);
    }

    private static bool HasGuidCorePropertiesName(string path) => path.StartsWith(CorePropertiesPrefix, StringComparison.Ordinal)
        && path.Length == CorePropertiesPrefix.Length + 32 + CorePropertiesExtension.Length
        && path.EndsWith(CorePropertiesExtension, StringComparison.Ordinal)
        && Guid.TryParseExact(path.AsSpan(CorePropertiesPrefix.Length, 32), "N", out _);

    private static string? ReadAssemblyInformationalVersion(MetadataReader reader)
    {
        string? version = null;
        foreach (CustomAttributeHandle handle in reader.GetAssemblyDefinition().GetCustomAttributes())
        {
            CustomAttribute attribute = reader.GetCustomAttribute(handle);
            if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
            MemberReference constructor = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
            if (constructor.Parent.Kind != HandleKind.TypeReference || !reader.StringComparer.Equals(constructor.Name, ".ctor")) continue;
            TypeReference type = reader.GetTypeReference((TypeReferenceHandle)constructor.Parent);
            if (!reader.StringComparer.Equals(type.Namespace, "System.Reflection") ||
                !reader.StringComparer.Equals(type.Name, "AssemblyInformationalVersionAttribute")) continue;
            Require(version is null, "Duplicate packaged DLL informational version attribute");
            BlobReader value = reader.GetBlobReader(attribute.Value);
            Require(value.ReadUInt16() == 1, "Malformed packaged DLL informational version attribute");
            version = value.ReadSerializedString();
            Require(version is not null && value.ReadUInt16() == 0 && value.RemainingBytes == 0,
                "Malformed packaged DLL informational version attribute");
        }
        return version;
    }

    internal static void TamperingChecks(string package, string root, string sourceCommit, string workspace)
    {
        Directory.CreateDirectory(workspace);
        // CI's NuGet 7.9 writes the deterministic name; older SDK packs write a GUID.
        // Test both shapes on every SDK, with the matching root OPC relationship.
        foreach (string target in new[] { DeterministicCoreProperties, CorePropertiesPrefix + "00112233445566778899aabbccddeeff.psmdcp" })
        {
            string copy = ModifyCopy(archive => MoveCoreProperties(archive, target));
            Verify(copy, root, sourceCommit);
            File.Delete(copy);
        }
        Console.WriteLine("Deterministic and GUID NuGet core-properties entries passed");

        foreach (string entry in new[] { "native/opentui.h", "native/notices/LICENSE-FFMPEG", "native/opentui.lock.json", "native/SOURCE-BUNDLE.json", "native/SOURCE-RELINK.md", "lib/net10.0/Bbt.OpenTui.dll", "MIGRATION-0.2.md" })
            Reject(entry, archive => { archive.GetEntry(entry)!.Delete(); using var writer = new StreamWriter(archive.CreateEntry(entry).Open()); writer.Write("tampered"); });
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "native/opentui.lock.json")));
        JsonElement assets = manifest.RootElement.GetProperty("artifacts");
        string baseline = NativeAssetPath("linux-x64", assets.GetProperty("linux-x64"));
        foreach (JsonProperty asset in assets.EnumerateObject())
        {
            string path = NativeAssetPath(asset.Name, asset.Value);
            Reject("missing " + asset.Name, archive => archive.GetEntry(path)!.Delete(), "Missing package entry");
            if (path != baseline)
                Reject("misrouted " + asset.Name, archive => { archive.GetEntry(path)!.Delete(); CopyEntry(archive, baseline, path); }, "native library for " + asset.Name);
        }
        string windows = NativeAssetPath("win-x64", assets.GetProperty("win-x64"));
        Reject("Windows DLL named as a Unix library", archive =>
        {
            CopyEntry(archive, windows, "runtimes/win-x64/native/libopentui.so");
            archive.GetEntry(windows)!.Delete();
        }, "Missing package entry: " + windows);
        Reject("stale", archive => { using var stream = archive.CreateEntry("native/notices/STALE").Open(); });
        Reject("duplicate", archive => { using var stream = archive.CreateEntry("native/opentui.h").Open(); });
        Reject("case conflict", archive => CopyEntry(archive, "native/opentui.h", "Native/opentui.h"), "case-conflicting package entry");
        Reject("extra assembly", archive => CopyEntry(archive, AssemblyPath, "ref/net10.0/Bbt.OpenTui.dll"), "Package asset set mismatch");
        Reject("loose font", archive => { using var stream = archive.CreateEntry("Fonts/tiny.json").Open(); }, "Package asset set mismatch");
        foreach (string companion in new[] { CFontsId, QrCodeId, SshId })
            Reject(companion + " dependency", archive => ChangeMetadata(archive, metadata =>
            {
                XElement dependency = metadata.Descendants(metadata.Name.Namespace + "dependency").First();
                dependency.SetAttributeValue("id", companion);
            }), "The core package must not depend on");
        Reject("version", archive => ChangeMetadata(archive, m => Member(m, "version").Value = "99.0.0"), "Nuspec package identity/version mismatch");
        Reject("repository URL", archive => ChangeMetadata(archive, m => Member(m, "repository").SetAttributeValue("url", RepositoryUrl + ".git")),
            "Nuspec repository URL/type mismatch");
        Reject("repository commit", archive => ChangeMetadata(archive, m => Member(m, "repository").SetAttributeValue("commit", new string('0', 40))),
            "Nuspec repository commit mismatch");
        Reject("unrecognized core-properties name", archive => MoveCoreProperties(archive, CorePropertiesPrefix + "extra.psmdcp"), "Unexpected NuGet core-properties path");
        Reject("unlinked core-properties part", archive => EditXml(archive, RelationshipsPath,
            relationships => CoreLink(relationships).Remove()), "Expected exactly one NuGet package relationship");
        Reject("external core-properties relationship", archive => EditXml(archive, RelationshipsPath,
            relationships => CoreLink(relationships).SetAttributeValue("TargetMode", "External")), "Expected an internal NuGet package relationship");
        Reject("second core-properties part", archive =>
        {
            MoveCoreProperties(archive, DeterministicCoreProperties);
            CopyEntry(archive, DeterministicCoreProperties, CorePropertiesPrefix + "0123456789abcdef0123456789abcdef.psmdcp");
        }, "Package asset set mismatch");
        Reject("stale assembly with matching native lock and nuspec", archive =>
        {
            ZipArchiveEntry entry = archive.GetEntry(AssemblyPath)!;
            using MemoryStream copy = new();
            using (Stream input = entry.Open()) input.CopyTo(copy);
            byte[] bytes = copy.ToArray();
            byte[] version = Encoding.UTF8.GetBytes(PackageVersion(root) + "+" + sourceCommit);
            int offset = bytes.AsSpan().IndexOf(version);
            Require(offset >= 0 && bytes.AsSpan(offset + version.Length).IndexOf(version) < 0, "Expected one source revision in the test DLL");
            // Change only the managed revision to simulate substituting a DLL built from an
            // earlier commit at the same native pin. Its embedded lock and package metadata stay intact.
            bytes.AsSpan(offset + version.Length - 40, 40).Fill((byte)'0');
            entry.Delete();
            using Stream output = archive.CreateEntry(AssemblyPath).Open();
            output.Write(bytes);
        }, "Packaged DLL source revision mismatch");
        Console.WriteLine("Package header/notice/lock/manifest/guide/DLL provenance/version/asset-set/OPC tampering checks passed");

        static XElement Member(XElement metadata, string name) => metadata.Elements().Single(e => e.Name.LocalName == name);
        static void ChangeMetadata(ZipArchive archive, Action<XElement> change) =>
            EditXml(archive, NuspecPath, root => change(Member(root, "metadata")));

        static void EditXml(ZipArchive archive, string path, Action<XElement> change)
        {
            ZipArchiveEntry entry = archive.GetEntry(path)!;
            XDocument xml;
            using (Stream input = entry.Open()) xml = XDocument.Load(input);
            change(xml.Root!);
            entry.Delete();
            using Stream output = archive.CreateEntry(path).Open();
            xml.Save(output);
        }

        static XElement CoreLink(XElement root) => root.Elements(RelationshipNamespace + "Relationship")
            .Single(link => (string?)link.Attribute("Type") == CorePropertiesRelationship);

        static void MoveCoreProperties(ZipArchive archive, string target) => EditXml(archive, RelationshipsPath, root =>
        {
            string original = RelationshipTarget(root, CorePropertiesRelationship);
            if (original == target) return;
            CopyEntry(archive, original, target);
            archive.GetEntry(original)!.Delete();
            CoreLink(root).SetAttributeValue("Target", "/" + target);
        });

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
            string copy = ModifyCopy(mutate);
            try { Verify(copy, root, sourceCommit); }
            catch (Exception error) when ((error is InvalidDataException or BadImageFormatException or InvalidOperationException or JsonException)
                && (reason is null || error.Message.Contains(reason, StringComparison.Ordinal))) { File.Delete(copy); return; }
            throw new Exception("Tampered package accepted: " + label);
        }

        string ModifyCopy(Action<ZipArchive> mutate)
        {
            string copy = Path.Combine(workspace, Guid.NewGuid().ToString("N") + ".nupkg");
            File.Copy(package, copy);
            using (var archive = ZipFile.Open(copy, ZipArchiveMode.Update)) mutate(archive);
            return copy;
        }
    }
    private static void Check(byte[] bytes, JsonElement record, string name) => Require(
        bytes.LongLength == record.GetProperty("bytes").GetInt64()
        && Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() == record.GetProperty("sha256").GetString(), "Package checksum/length mismatch: " + name);
    private static void Require(bool valid, string message) { if (!valid) throw new InvalidDataException(message); }
}
