#load "Acquisition.csx"
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

string Root([CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, ".."));
string root = Root();
await Acquisition.Verify(root);
// Only the context-free ABI-version query is called here. No legacy wrapper or
// new production Context binding is used; no Zig/Clang generator is required.
string rid = Acquisition.HostRid();
nint library = NativeLibrary.Load(Path.Combine(root, ".build_output", "native", Acquisition.Version, rid, "libopentui.so"));
try
{
    var query = Marshal.GetDelegateForFunctionPointer<AbiQuery>(NativeLibrary.GetExport(library, "ot_context_abi_version"));
    if (query() != 2) throw new InvalidDataException("Runtime ABI version mismatch");
    Console.WriteLine($"Native ABI-version smoke passed (2, {rid}); not legacy managed compatibility.");
}
finally { NativeLibrary.Free(library); }
[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
delegate uint AbiQuery();
