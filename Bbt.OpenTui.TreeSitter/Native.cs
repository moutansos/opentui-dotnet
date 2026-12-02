using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Bbt.OpenTui.TreeSitter;

// tree-sitter v0.25.10 lib/include/tree_sitter/api.h. This is a separate parsing
// ABI: none of its pointers belong to an OpenTUI Context or touch the scene.
internal static unsafe partial class Native
{
    private const string Library = "bbt-opentui-tree-sitter";
    internal const uint MaxLanguageAbi = 15;
    internal const uint MinLanguageAbi = 13;
    private static readonly object LoadGate = new();
    private static nint loadedModule;

    internal static nint DefaultModule
    {
        get
        {
            lock (LoadGate)
            {
                if (loadedModule == 0) loadedModule = Load();
                return loadedModule;
            }
        }
    }

    private static nint Load()
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
            RuntimeInformation.RuntimeIdentifier.Contains("musl", StringComparison.Ordinal))
            throw new PlatformNotSupportedException("The packaged Tree-sitter runtime supports linux-x64/glibc.");

        const string fileName = "libbbt-opentui-tree-sitter.so";
        Assembly assembly = typeof(Native).Assembly;
        using StreamReader resource = new(assembly.GetManifestResourceStream("tree-sitter-native.sha256")
            ?? throw new InvalidDataException("Tree-sitter runtime checksum is missing from the managed package."));
        string expected = resource.ReadToEnd();
        List<string> search = [AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "runtimes/linux-x64/native")];
        if (AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") is string paths)
            search.AddRange(paths.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
        string path = search.Where(Path.IsPathFullyQualified).Select(dir => Path.Combine(dir, fileName)).FirstOrDefault(File.Exists)
            ?? throw new DllNotFoundException($"Pinned Tree-sitter runtime missing: {fileName}. Reinstall Bbt.OpenTui.TreeSitter runtime assets.");
        VerifyFile(path, expected);
        nint module = NativeLibrary.Load(path);
        try
        {
            NativeLibrary.SetDllImportResolver(assembly, (name, _, _) => name == Library ? module : 0);
            return module; // Package runtime stays loaded for its generated P/Invokes and bundled grammar addresses.
        }
        catch
        {
            NativeLibrary.Free(module);
            throw;
        }
    }

    internal static void VerifyHash(string path, string expected, ReadOnlySpan<byte> hash)
    {
        if (!string.Equals(Convert.ToHexString(hash), expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Tree-sitter checksum mismatch at '{path}'.");
    }

    internal static void VerifyFile(string path, string expected)
    {
        using FileStream input = File.OpenRead(path);
        VerifyHash(path, expected, SHA256.HashData(input));
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Point(uint Row, uint Column);

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Edit(uint StartByte, uint OldEndByte, uint NewEndByte, Point StartPoint, Point OldEndPoint, Point NewEndPoint);

    [StructLayout(LayoutKind.Sequential)]
    internal struct Node
    {
        private fixed uint context[4];
        private nint id;
        private nint tree;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Capture
    {
        internal Node Node;
        internal uint Index;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Match
    {
        internal uint Id;
        internal ushort PatternIndex;
        internal ushort CaptureCount;
        internal Capture* Captures;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct PredicateStep(int Type, uint ValueId);

    [StructLayout(LayoutKind.Sequential)]
    internal struct Input
    {
        internal void* Payload;
        internal delegate* unmanaged[Cdecl]<void*, uint, Point, uint*, char*> Read;
        internal int Encoding;
        internal nint Decode;
    }

    // Both TSParseState and TSQueryCursorState start with the caller's payload pointer.
    [StructLayout(LayoutKind.Sequential)]
    internal struct Options
    {
        internal nint Payload;
        internal delegate* unmanaged[Cdecl]<nint*, byte> Progress;
    }

    internal static Options Cancellation(GCHandle token) => new() { Payload = GCHandle.ToIntPtr(token), Progress = &IsCanceled };

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte IsCanceled(nint* state) => ((CancellationToken)GCHandle.FromIntPtr(*state).Target!).IsCancellationRequested ? (byte)1 : (byte)0;

    [LibraryImport(Library)] internal static partial uint ts_language_abi_version(nint language);
    [LibraryImport(Library)] internal static partial nint ts_parser_new();
    [LibraryImport(Library)] internal static partial void ts_parser_delete(nint parser);
    [LibraryImport(Library)] internal static partial byte ts_parser_set_language(nint parser, nint language);
    [LibraryImport(Library)] internal static partial nint ts_parser_parse_with_options(nint parser, nint oldTree, Input input, Options options);
    [LibraryImport(Library)] internal static partial void ts_parser_reset(nint parser);
    [LibraryImport(Library)] internal static partial void ts_tree_delete(nint tree);
    [LibraryImport(Library)] internal static partial nint ts_tree_copy(nint tree);
    [LibraryImport(Library)] internal static partial void ts_tree_edit(nint tree, in Edit edit);
    [LibraryImport(Library)] internal static partial Node ts_tree_root_node(nint tree);
    [LibraryImport(Library)] internal static partial uint ts_node_start_byte(Node node);
    [LibraryImport(Library)] internal static partial uint ts_node_end_byte(Node node);
    [LibraryImport(Library)] internal static partial nint ts_node_type(Node node);
    [LibraryImport(Library)] internal static partial nint ts_query_new(nint language, byte* source, uint length, out uint errorOffset, out int errorType);
    [LibraryImport(Library)] internal static partial void ts_query_delete(nint query);
    [LibraryImport(Library)] internal static partial uint ts_query_pattern_count(nint query);
    [LibraryImport(Library)] internal static partial uint ts_query_capture_count(nint query);
    [LibraryImport(Library)] internal static partial byte* ts_query_capture_name_for_id(nint query, uint id, out int length);
    [LibraryImport(Library)] internal static partial byte* ts_query_string_value_for_id(nint query, uint id, out int length);
    [LibraryImport(Library)] internal static partial PredicateStep* ts_query_predicates_for_pattern(nint query, uint patternIndex, out uint length);
    [LibraryImport(Library)] internal static partial nint ts_query_cursor_new();
    [LibraryImport(Library)] internal static partial void ts_query_cursor_delete(nint cursor);
    [LibraryImport(Library)] internal static partial void ts_query_cursor_exec_with_options(nint cursor, nint query, Node node, Options* options);
    [LibraryImport(Library)] internal static partial byte ts_query_cursor_next_capture(nint cursor, out Match match, out uint index);
    [LibraryImport(Library)] internal static partial byte ts_query_cursor_next_match(nint cursor, out Match match);
    [LibraryImport(Library)] internal static partial byte ts_query_cursor_did_exceed_match_limit(nint cursor);
}
