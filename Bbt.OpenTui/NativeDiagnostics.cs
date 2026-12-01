using Bbt.OpenTui.Interop;
using System.Runtime.InteropServices;
using System.Text;

namespace Bbt.OpenTui;

public static class NativeDiagnostics
{
    public static string Version => NativeRuntime.EnsureLoaded().Version;
    public static string AssetPath => NativeRuntime.EnsureLoaded().AssetPath;
    public static string Sha256 => NativeRuntime.EnsureLoaded().Sha256;
    public static uint AbiVersion => NativeRuntime.EnsureLoaded().AbiVersion;

    /// <summary>The limits accepted at Context creation, not a measurement of current use.</summary>
    public static NativeContextLimits GetContextLimits(ResourceContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ResourceContextOptions options = context.Native.State.Options;
        return new(options.ObjectCapacity, Math.Max(options.ObjectCapacity, 4_194_304u), options.RenderCellsMax);
    }

    /// <summary>Process-wide figures for OpenTUI's standalone allocator. These exclude all managed
    /// resources and checked Context allocations. Do not call concurrently with external users of
    /// the standalone native span feed; the pinned query does not synchronize with that allocator.</summary>
    public static unsafe NativeAllocatorStats GetAllocatorStats(ResourceContext owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return owner.Native.Invoke(NativeOperation.Diagnostic, _ =>
        {
            // Exact 0.8.4 runtime-abi.zig export, outside the checked C header.
            var query = (delegate* unmanaged[Cdecl]<AllocatorSnapshot*, void>)NativeLibrary.GetExport(
                NativeRuntime.EnsureLoaded().Module, "getAllocatorStats");
            AllocatorSnapshot native = default;
            query(&native);
            return new NativeAllocatorStats(native.RequestedBytesValid != 0 ? native.RequestedBytes : null,
                native.ActiveAllocations, native.SmallAllocations, native.LargeAllocations);
        });
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AllocatorSnapshot
    {
        public ulong RequestedBytes, ActiveAllocations, SmallAllocations, LargeAllocations;
        public byte RequestedBytesValid;
    }
}

public readonly record struct NativeContextLimits(uint InitialObjectCapacity, uint MaxObjectCapacity, uint MaxRenderCells);

/// <summary>Standalone native allocations. RequestedBytes is null if the binary does not track it.</summary>
public readonly record struct NativeAllocatorStats(ulong? RequestedBytes, ulong ActiveAllocations, ulong SmallAllocations, ulong LargeAllocations);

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
