using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Bbt.OpenTui.Interop;

internal sealed record NativeLoad(nint Module, string Version, string AssetPath, string Sha256);

internal static class NativeRuntime
{
    // All native entry points, including finalizers and snapshot copies, use this gate.
    internal static readonly object Gate = new();
    private static NativeLoad? loaded;

    internal static NativeLoad EnsureLoaded()
    {
        lock (Gate)
        {
            if (loaded is not null) return loaded;

            string rid = OperatingSystem.IsLinux() ?
                "linux" + (RuntimeInformation.RuntimeIdentifier.Contains("musl") ? "-musl" : "") + "-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant() :
                RuntimeInformation.RuntimeIdentifier;

            using Stream stream = typeof(NativeRuntime).Assembly.GetManifestResourceStream("opentui.lock.json")!;
            using JsonDocument manifest = JsonDocument.Parse(stream);

            if (!manifest.RootElement.GetProperty("artifacts").TryGetProperty(rid, out JsonElement asset))
                throw new PlatformNotSupportedException($"OpenTUI package does not support {rid}. Verified RID: linux-x64.");

            string version = manifest.RootElement.GetProperty("version").GetString()!;
            string sha256 = asset.GetProperty("sha256").GetString()!;
            string filename = asset.GetProperty("filename").GetString()!;

            // Native search directories include NuGet RID assets and single-file extraction.
            List<string> directories = new() { AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native") };
            if (AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") is string paths)
                directories.AddRange(paths.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));

            string? selected = directories.Select(d => Path.GetFullPath(Path.Combine(d, filename))).FirstOrDefault(File.Exists);
            if (selected is null) throw new DllNotFoundException($"Pinned OpenTUI {version} ({rid}) missing. Restore the repository's locked assets or reinstall Bbt.OpenTui runtime assets.");

            using FileStream file = File.OpenRead(selected);
            string actual = Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();

            if (actual != sha256) throw new InvalidDataException($"OpenTUI checksum mismatch at {selected}: expected {sha256}, got {actual}.");
            nint module = NativeLibrary.Load(selected);

            try
            {
                foreach (JsonElement export in manifest.RootElement.GetProperty("requiredExports").EnumerateArray())
                    if (!NativeLibrary.TryGetExport(module, export.GetString()!, out _))
                        throw new EntryPointNotFoundException($"Pinned native asset lacks {export.GetString()}.");

                NativeLoad result = new(module, version, selected, sha256);
                // Prepare all state before registering the resolver, then publish exactly once under Gate.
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
