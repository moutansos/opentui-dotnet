using System.Runtime.CompilerServices;
using Microsoft.DevTunnels.Ssh;

namespace Bbt.OpenTui.Ssh;

// 3.12.42 only answers a peer's KEXINIT after starting its own exchange, and exposes no way to
// start one. These accessors name private members of that exact version: recheck them whenever
// the package pin changes, and delete this file once the library joins a peer's exchange itself.
internal static class PeerKeyExchange
{
    internal const byte InitMessageType = 20; // SSH_MSG_KEXINIT
    internal const byte NewKeysMessageType = 21; // SSH_MSG_NEWKEYS

    private const string ProtocolType = "Microsoft.DevTunnels.Ssh.IO.SshProtocol, Microsoft.DevTunnels.Ssh";

    // Above every possible (int) rotation threshold, without overflowing when outbound flow is added.
    private const uint RotationDue = 1u << 31;

    /// <summary>Starts this side's half of a key exchange unless one is already running. Call on the receive loop.</summary>
    internal static async Task StartAsync(SshSession session, CancellationToken token)
    {
        if (GetProtocol(session) is not { } protocol) return;

        // The library's senders check for an exchange and write under this gate. Holding it keeps
        // channel data from following our KEXINIT.
        SemaphoreSlim sendGate = SendGate(session);
        await sendGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            // Only the receive loop updates the inbound count, and completing the exchange resets it.
            InboundFlow(protocol) = RotationDue;
            await ConsiderReExchangeAsync(protocol, initial: false, token).ConfigureAwait(false);
        }
        finally { sendGate.Release(); }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Protocol")]
    [return: UnsafeAccessorType(ProtocolType)]
    private static extern object? GetProtocol(SshSession session);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "blockedMessagesSemaphore")]
    private static extern ref SemaphoreSlim SendGate(SshSession session);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "inboundFlow")]
    private static extern ref uint InboundFlow([UnsafeAccessorType(ProtocolType)] object protocol);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ConsiderReExchangeAsync")]
    private static extern Task ConsiderReExchangeAsync([UnsafeAccessorType(ProtocolType)] object protocol, bool initial, CancellationToken token);
}
