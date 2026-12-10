using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using static Bbt.OpenTui.TreeSitter.Native;

namespace Bbt.OpenTui.TreeSitter;

internal sealed unsafe class Grammar : IDisposable
{
    private static long nextLocalLoad;
    private readonly nint ownedLibrary;
    private readonly string? ownedSnapshot;
    private readonly nint parser;
    internal Query Highlights { get; }
    internal Query? Injections { get; }

    private Grammar(nint module, string export, string label, byte[] highlights, byte[]? injections,
        bool ownsModule = false, string? snapshot = null)
    {
        if (ownsModule) ownedLibrary = module;
        ownedSnapshot = snapshot;
        nint language = ((delegate* unmanaged[Cdecl]<nint>)NativeLibrary.GetExport(module, export))();
        if (language == 0) throw new InvalidDataException($"Tree-sitter grammar '{label}' returned no language.");
        uint abi = ts_language_abi_version(language);
        if (abi is < MinLanguageAbi or > MaxLanguageAbi)
            throw new InvalidDataException($"Tree-sitter grammar '{label}' uses ABI {abi}; expected {MinLanguageAbi}–{MaxLanguageAbi}.");

        parser = ts_parser_new();
        try
        {
            if (ts_parser_set_language(parser, language) == 0)
                throw new InvalidDataException($"Tree-sitter could not set language '{label}'.");
            Highlights = new(language, label + " highlights", highlights);
            if (injections is not null) Injections = new(language, label + " injections", injections);
        }
        catch
        {
            Highlights?.Dispose();
            ts_parser_delete(parser);
            throw;
        }
    }

    internal static Grammar Bundled(string fileType, string languageExport)
    {
        byte[] Read(string name)
        {
            using Stream stream = typeof(Grammar).Assembly.GetManifestResourceStream(name)
                ?? throw new InvalidDataException($"Tree-sitter query '{name}' is missing from the managed package.");
            byte[] data = new byte[stream.Length];
            stream.ReadExactly(data);
            return data;
        }

        return new(DefaultModule, languageExport, fileType, Read(fileType + ".highlights.scm"),
            fileType == "markdown" ? Read("markdown.injections.scm") : null);
    }

    internal static Grammar Local(TreeSitterParser description, CancellationToken token)
    {
        _ = DefaultModule;
        byte[] highlights = description.Highlights.ReadQuery();
        byte[]? injections = description.Injections?.ReadQuery();
        token.ThrowIfCancellationRequested();
        TreeSitterAsset asset = description.Library;
        // glibc may retain a module after dlclose (for example, DF_1_NODELETE).
        // Give every load a fresh absolute name; /proc/self/fd numbers can be reused.
        long load = Interlocked.Increment(ref nextLocalLoad);
        DirectoryInfo directory = Directory.CreateTempSubdirectory($"bbt-opentui-grammar-{Environment.ProcessId}-{load}-");
        bool keepSnapshot = OperatingSystem.IsWindows(); // A mapped DLL cannot be deleted before FreeLibrary.
        string? snapshot = Path.Combine(directory.FullName, keepSnapshot ? "grammar.dll" : "grammar.so");
        nint module = 0;
        try
        {
            CopyVerifiedLibrary(asset, snapshot, token);
            token.ThrowIfCancellationRequested();
            module = NativeLibrary.Load(snapshot);
            if (!keepSnapshot)
            {
                DeleteSnapshot(snapshot);
                snapshot = null;
            }
            return new(module, description.LanguageExport, asset.Path, highlights, injections, ownsModule: true, snapshot: snapshot);
        }
        catch
        {
            if (module != 0) NativeLibrary.Free(module);
            if (snapshot is not null) DeleteSnapshot(snapshot);
            throw;
        }
    }

    private static void DeleteSnapshot(string path)
    {
        try
        {
            File.Delete(path);
            Directory.Delete(Path.GetDirectoryName(path)!);
        }
        catch (Exception error) when (OperatingSystem.IsWindows() && (error is IOException or UnauthorizedAccessException))
        {
            // A trusted DLL can keep another loader reference. A blocked temp-file deletion
            // must not leave a disposed grammar registered or mask its load/validation error.
        }
    }

    private static void CopyVerifiedLibrary(TreeSitterAsset asset, string snapshot, CancellationToken token)
    {
        using FileStream source = File.OpenRead(asset.Path);
        using FileStream copy = new(snapshot, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> buffer = stackalloc byte[8192];
        int read;
        while ((read = source.Read(buffer)) > 0)
        {
            token.ThrowIfCancellationRequested();
            hash.AppendData(buffer[..read]);
            copy.Write(buffer[..read]);
        }
        VerifyHash(asset.Path, asset.Sha256, hash.GetHashAndReset());
    }

    internal nint Parse(ReadOnlySpan<char> text, nint previous, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        nint result;
        GCHandle cancellation = GCHandle.Alloc(token);
        fixed (char* chars = text)
        {
            try
            {
                Source source = new() { Chars = chars, Bytes = (uint)text.Length * sizeof(char) };
                Native.Input input = new() { Payload = &source, Read = &Read, Encoding = 1 /* TSInputEncodingUTF16LE */ };
                result = ts_parser_parse_with_options(parser, previous, input, Cancellation(cancellation));
            }
            finally
            {
                // After cancellation the parser may be resumable with an input payload
                // borrowed from this stack, so reset before releasing the pin and token.
                ts_parser_reset(parser);
                cancellation.Free();
            }
        }
        if (result != 0) return result;
        token.ThrowIfCancellationRequested();
        throw new InvalidDataException("Tree-sitter could not parse the supplied text.");
    }

    private struct Source
    {
        internal char* Chars;
        internal uint Bytes;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static char* Read(void* payload, uint offset, Point _, uint* length)
    {
        Source* source = (Source*)payload;
        *length = offset < source->Bytes ? source->Bytes - offset : 0;
        return *length == 0 ? null : source->Chars + (offset / sizeof(char));
    }

    internal static Edit EditBetween(string previous, string next, CancellationToken token)
    {
        int common = 0;
        int limit = Math.Min(previous.Length, next.Length);
        while (common < limit && previous[common] == next[common])
        {
            if ((common & 4095) == 0) token.ThrowIfCancellationRequested();
            common++;
        }
        if (SplitsPair(previous, common) || SplitsPair(next, common)) common--;

        int oldEnd = previous.Length;
        int newEnd = next.Length;
        while (oldEnd > common && newEnd > common && previous[oldEnd - 1] == next[newEnd - 1])
        {
            if ((oldEnd & 4095) == 0) token.ThrowIfCancellationRequested();
            oldEnd--;
            newEnd--;
        }
        if (SplitsPair(previous, oldEnd) || SplitsPair(next, newEnd)) { oldEnd++; newEnd++; }

        Point start = Advance(default, previous.AsSpan(0, common), token);
        Point oldEndPoint = Advance(start, previous.AsSpan(common, oldEnd - common), token);
        Point newEndPoint = Advance(start, next.AsSpan(common, newEnd - common), token);
        return new((uint)common * sizeof(char), (uint)oldEnd * sizeof(char), (uint)newEnd * sizeof(char), start, oldEndPoint, newEndPoint);
    }

    private static bool SplitsPair(string text, int index) =>
        index > 0 && index < text.Length && char.IsHighSurrogate(text[index - 1]) && char.IsLowSurrogate(text[index]);

    private static Point Advance(Point point, ReadOnlySpan<char> text, CancellationToken token)
    {
        uint row = point.Row, column = point.Column;
        for (int i = 0; i < text.Length; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            if (text[i] == '\n') { row++; column = 0; }
            else column += sizeof(char);
        }
        return new(row, column);
    }

    public void Dispose()
    {
        Injections?.Dispose();
        Highlights.Dispose();
        ts_parser_delete(parser);
        if (ownedLibrary != 0) NativeLibrary.Free(ownedLibrary);
        if (ownedSnapshot is not null) DeleteSnapshot(ownedSnapshot);
    }
}
