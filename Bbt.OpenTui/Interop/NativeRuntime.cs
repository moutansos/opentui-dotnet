using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Bbt.OpenTui.Interop;

internal static class NativeRuntime
{
    // All native entry points, including finalizers and snapshot copies, use this gate.
    internal static readonly object Gate = new();
    private static nint module;
    internal static string Version { get; private set; } = "";
    internal static string AssetPath { get; private set; } = "";
    internal static string Sha256 { get; private set; } = "";

    internal static void EnsureLoaded()
    {
        lock (Gate)
        {
            if (module != 0) return;
            string rid = OperatingSystem.IsLinux() ? "linux" + (RuntimeInformation.RuntimeIdentifier.Contains("musl") ? "-musl" : "") + "-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant() : RuntimeInformation.RuntimeIdentifier;
            using var stream = typeof(NativeRuntime).Assembly.GetManifestResourceStream("opentui.lock.json")!;
            using var manifest = JsonDocument.Parse(stream);
            if (!manifest.RootElement.GetProperty("artifacts").TryGetProperty(rid, out var asset))
                throw new PlatformNotSupportedException($"OpenTUI package does not support {rid}. Verified RID: linux-x64.");
            Version = manifest.RootElement.GetProperty("version").GetString()!;
            Sha256 = asset.GetProperty("sha256").GetString()!;
            var filename = asset.GetProperty("filename").GetString()!;
            // Native search directories include NuGet RID assets and single-file extraction.
            var directories = new List<string> { AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native") };
            if (AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") is string paths)
                directories.AddRange(paths.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
            string? selected = directories.Select(d => Path.GetFullPath(Path.Combine(d, filename))).FirstOrDefault(File.Exists);
            if (selected is null) throw new DllNotFoundException($"Pinned OpenTUI {Version} ({rid}) missing. Restore the repository's locked assets or reinstall Bbt.OpenTui runtime assets.");
            using var file = File.OpenRead(selected);
            string actual = Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();
            if (actual != Sha256) throw new InvalidDataException($"OpenTUI checksum mismatch at {selected}: expected {Sha256}, got {actual}.");
            var loaded = NativeLibrary.Load(selected);
            try
            {
                foreach (var export in manifest.RootElement.GetProperty("requiredExports").EnumerateArray())
                    if (!NativeLibrary.TryGetExport(loaded, export.GetString()!, out _)) throw new EntryPointNotFoundException($"Pinned native asset lacks {export.GetString()}.");
                NativeLibrary.SetDllImportResolver(typeof(NativeRuntime).Assembly, Resolve);
                AssetPath = selected;
                module = loaded; // Intentionally process-lifetime: global pools and resource finalizers depend on it.
            }
            catch { NativeLibrary.Free(loaded); throw; }
        }
    }

    private static nint Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath) => name == Native.Library ? module : 0;
}
