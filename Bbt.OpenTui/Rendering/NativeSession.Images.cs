using Bbt.OpenTui.Interop;

namespace Bbt.OpenTui.Rendering;

public sealed partial class NativeSession
{
    /// <summary>Requested Kitty transmission mode. File mode requires an active local terminal and successful probes.</summary>
    public KittyImageTransport KittyImageTransport
    {
        get => KittyImageTransportStatus.Requested;
        set
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            Invoke(core => { core.SetKittyImageTransport(value); return 0; });
        }
    }

    public KittyImageTransportStatus KittyImageTransportStatus => Invoke(core => core.GetKittyImageTransport());

    /// <summary>Disables file transmission for this Session and releases pending files. Later frames use inline output.</summary>
    public void CancelKittyImageTransport() => Invoke(core => { core.CancelKittyImageTransport(); return 0; });

    /// <summary>Passes one complete Kitty graphics reply to the native file transport. Hosted input does this automatically.</summary>
    public KittyImageReply ProcessKittyImageReply(ReadOnlySpan<byte> response)
    {
        if (response.Length > NativeConstants.OT_SESSION_CONTROL_PACKET_BYTES) return KittyImageReply.Ignored;
        return ProcessOwnedKittyImageReply(response.ToArray());
    }

    internal KittyImageReply ProcessOwnedKittyImageReply(byte[] response) => Invoke(core => core.ProcessKittyImageReply(response));
    internal ulong ImageDemandVersion => state.ImageDemandVersion;
    internal uint ImageUploadsPending => state.ImageUploadsPending;
    internal bool AwaitingKittyImageReply => state.AwaitingKittyImageReply;

    /// <summary>Provides full terminal cells and pixel geometry for native image fitting and Sixel; all zeros clear it.</summary>
    public unsafe void SetTerminalImageResolution(int columns, int rows, int width, int height)
    {
        if ((columns | rows | width | height) != 0)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rows);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        }
        WithHandle((owner, handle) =>
        {
            owner.Check(Native.ot_session_set_image_resolution(owner.Pointer, &handle, (uint)columns, (uint)rows,
                (uint)width, (uint)height), "ot_session_set_image_resolution", handle);
            return 0;
        });
    }
}
