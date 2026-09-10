using Bbt.OpenTui.Interop;

namespace Bbt.OpenTui;

public static class NativeDiagnostics
{
    public static string Version { get { NativeRuntime.EnsureLoaded(); return NativeRuntime.Version; } }
    public static string AssetPath { get { NativeRuntime.EnsureLoaded(); return NativeRuntime.AssetPath; } }
    public static string Sha256 { get { NativeRuntime.EnsureLoaded(); return NativeRuntime.Sha256; } }
}
