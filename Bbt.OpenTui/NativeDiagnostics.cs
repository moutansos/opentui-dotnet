using Bbt.OpenTui.Interop;
using System.Text;

namespace Bbt.OpenTui;

public static class NativeDiagnostics
{
    public static string Version => NativeRuntime.EnsureLoaded().Version;
    public static string AssetPath => NativeRuntime.EnsureLoaded().AssetPath;
    public static string Sha256 => NativeRuntime.EnsureLoaded().Sha256;
}

/// <summary>An owned diagnostic, including the original (possibly truncated, invalid UTF-8) bytes.</summary>
public sealed class NativeDiagnostic
{
    private readonly byte[] bytes;
    public uint Level { get; }
    public uint Flags { get; }
    public ReadOnlyMemory<byte> Bytes => bytes;
    public string Text { get; }
    internal NativeDiagnostic(uint level, uint flags, byte[] bytes)
    {
        Level = level; Flags = flags; this.bytes = bytes;
        Text = Encoding.UTF8.GetString(bytes); // Replacement fallback is intentional.
    }
    internal static unsafe NativeDiagnostic Copy(ot_diagnostic record)
    {
        if (record.message_len > NativeConstants.OT_DIAGNOSTIC_MESSAGE_BYTES)
            throw new InvalidDataException("Native diagnostic exceeds its fixed record storage.");
        return new(record.level, record.flags, new ReadOnlySpan<byte>(record.message, (int)record.message_len).ToArray());
    }
}

/// <summary>Independent of the Context's lifetime. Dropped is a cumulative lifetime count.</summary>
public sealed record NativeDiagnosticBatch(IReadOnlyList<NativeDiagnostic> Records, uint Remaining, ulong Dropped);
