using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Bbt.OpenTui.Interop;

internal sealed record NativeLoad(nint Module, string Version, string Rid, string AssetPath, string Sha256, uint AbiVersion,
    bool SupportsYogaAbsoluteEdgeRounding);

internal static unsafe class NativeRuntime
{
    [ThreadStatic] private static bool inStandaloneLayoutCallback;
    internal static bool InStandaloneLayoutCallback
    {
        get => inStandaloneLayoutCallback;
        set => inStandaloneLayoutCallback = value;
    }

    internal static void VerifyOutsideStandaloneLayoutCallback()
    {
        if (inStandaloneLayoutCallback)
            throw new InvalidOperationException("Context operations are forbidden during a standalone Yoga callback.");
    }
    // Serializes image initialization only; it does NOT satisfy Context thread affinity.
    // Resource operations and destruction must run on the creating OS thread.
    private static readonly object initializationGate = new();
    private static NativeLoad? loaded;
    internal static string HostRid
    {
        get
        {
            string architecture = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
            if (OperatingSystem.IsWindows()) return "win-" + architecture;
            if (OperatingSystem.IsLinux())
                return (RuntimeInformation.RuntimeIdentifier.Contains("musl", StringComparison.Ordinal) ? "linux-musl-" : "linux-") + architecture;
            return RuntimeInformation.RuntimeIdentifier;
        }
    }

    internal static NativeLoad EnsureLoaded()
    {
        lock (initializationGate)
        {
            if (loaded is not null) return loaded;

            string rid = HostRid;

            using Stream stream = typeof(NativeRuntime).Assembly.GetManifestResourceStream("opentui.lock.json")!;
            using JsonDocument manifest = JsonDocument.Parse(stream);

            JsonElement assets = manifest.RootElement.GetProperty("artifacts");
            if (!assets.TryGetProperty(rid, out JsonElement asset))
                throw new PlatformNotSupportedException($"OpenTUI has no locked native asset for {rid}. Package asset RIDs: {string.Join(", ", assets.EnumerateObject().Select(entry => entry.Name))}.");

            string version = manifest.RootElement.GetProperty("version").GetString()!;
            string sha256 = asset.GetProperty("sha256").GetString()!;
            string filename = asset.GetProperty("filename").GetString()!;
            const string absoluteEdgeSetter = nameof(Native.otYogaConfigSetRoundsPositionsFromAbsoluteEdges);
            // Only the reviewed win-x64 pin may omit this standalone Yoga extension.
            bool supportsYogaAbsoluteEdgeRounding = !asset.TryGetProperty("missingStandaloneExports", out JsonElement missing);
            if (!supportsYogaAbsoluteEdgeRounding && (rid != "win-x64" || missing.GetArrayLength() != 1 || missing[0].GetString() != absoluteEdgeSetter))
                throw new InvalidDataException($"Unreviewed standalone Yoga export policy for {rid}.");

            // Native search directories include NuGet RID assets and single-file extraction.
            List<string> directories = new() { AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native") };
            if (AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") is string paths)
                directories.AddRange(paths.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));

            string? selected = directories.Select(d => Path.GetFullPath(Path.Combine(d, filename))).FirstOrDefault(File.Exists);
            if (selected is null) throw new DllNotFoundException($"Pinned OpenTUI {version} ({rid}) missing. Restore the repository's locked assets or reinstall Bbt.OpenTui runtime assets.");

            using FileStream file = File.OpenRead(selected);
            string actual = Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();

            if (actual != sha256) throw new InvalidDataException($"OpenTUI checksum mismatch for {rid} at {selected}: expected {sha256}, got {actual}.");
            nint module = NativeLibrary.Load(selected);

            try
            {
                // Bootstrap from this exact hash-verified module, before installing
                // a resolver or publishing a module that any resource could use.
                if (!NativeLibrary.TryGetExport(module, "ot_context_abi_version", out nint query))
                    throw new EntryPointNotFoundException("Pinned native asset lacks ot_context_abi_version.");
                uint abi = ((delegate* unmanaged[Cdecl]<uint>)query)();
                if (abi != NativeConstants.OT_CONTEXT_ABI_VERSION)
                    throw new InvalidDataException($"OpenTUI ABI version mismatch at {selected}: generated bindings require {NativeConstants.OT_CONTEXT_ABI_VERSION}, native returned {abi}. Install the exact matching pinned header/library; ABI-only compatibility is not supported.");

                foreach (JsonElement export in manifest.RootElement.GetProperty("requiredExports").EnumerateArray())
                {
                    string name = export.GetString()!;
                    if (!NativeLibrary.TryGetExport(module, name, out _) && (supportsYogaAbsoluteEdgeRounding || name != absoluteEdgeSetter))
                        throw new EntryPointNotFoundException($"Pinned native asset lacks {name}.");
                }

                NativeLoad result = new(module, version, rid, selected, sha256, abi, supportsYogaAbsoluteEdgeRounding);
                // Prepare all state before registering the resolver, then publish exactly once.
                NativeLibrary.SetDllImportResolver(typeof(NativeRuntime).Assembly, Resolve);
                loaded = result; // Intentionally process-lifetime: global pools and resource finalizers depend on it.
                return result;
            }
            catch
            {
                NativeLibrary.Free(module);
                throw;
            }
        }
    }

    private static nint Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath) =>
        name == Native.Library ? loaded?.Module ?? 0 : 0;
}
