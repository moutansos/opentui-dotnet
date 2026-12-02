using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Bbt.OpenTui.TreeSitter;

/// <summary>A caller-trusted, immutable local asset identified by a SHA-256 digest and source version.</summary>
public sealed class TreeSitterAsset
{
    public TreeSitterAsset(string path, string sha256, string provenance)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(sha256);
        ArgumentException.ThrowIfNullOrWhiteSpace(provenance);
        if (!System.IO.Path.IsPathFullyQualified(path)) throw new ArgumentException("Use an absolute local asset path.", nameof(path));
        if (sha256.Length != 64 || !sha256.All(Uri.IsHexDigit)) throw new ArgumentException("Expected 64 SHA-256 hex digits.", nameof(sha256));
        Path = System.IO.Path.GetFullPath(path);
        Sha256 = sha256;
        Provenance = provenance;
    }

    public string Path { get; }
    public string Sha256 { get; }
    public string Provenance { get; }

    internal byte[] ReadQuery()
    {
        using FileStream stream = File.OpenRead(Path);
        long length = stream.Length;
        if (length > 1_048_576) throw new InvalidDataException($"Tree-sitter query '{Path}' exceeds the 1 MiB asset limit.");
        byte[] bytes = new byte[length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException($"Tree-sitter query '{Path}' changed while reading it.");
        Native.VerifyHash(Path, Sha256, SHA256.HashData(bytes));
        return bytes;
    }
}

/// <summary>Registers an explicitly trusted native grammar and its pinned UTF-8 query assets.</summary>
public sealed record TreeSitterParser(string FileType, TreeSitterAsset Library, string LanguageExport, TreeSitterAsset Highlights)
{
    public TreeSitterAsset? Injections { get; init; }
    public ImmutableArray<string> Aliases { get; init; } = [];
    public ImmutableArray<string> Extensions { get; init; } = [];
    public ImmutableArray<string> FileNames { get; init; } = [];
    public ImmutableDictionary<string, string> InjectionNodeTypes { get; init; } = ImmutableDictionary<string, string>.Empty;
    public ImmutableDictionary<string, string> InjectionInfoStrings { get; init; } = ImmutableDictionary<string, string>.Empty;
}
