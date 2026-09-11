using Bbt.OpenTui.Interop;

namespace Bbt.OpenTui;

public static class NativeDiagnostics
{
    public static string Version => NativeRuntime.EnsureLoaded().Version;
    public static string AssetPath => NativeRuntime.EnsureLoaded().AssetPath;
    public static string Sha256 => NativeRuntime.EnsureLoaded().Sha256;
}
