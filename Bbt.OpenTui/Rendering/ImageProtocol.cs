using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Rendering;

public enum ImageProtocol : uint
{
    Auto = OT_IMAGE_PROTOCOL_AUTO, Kitty = OT_IMAGE_PROTOCOL_KITTY, Sixel = OT_IMAGE_PROTOCOL_SIXEL, Blocks = OT_IMAGE_PROTOCOL_BLOCKS,
}

public enum KittyImageTransport : uint { Raw, Zlib, File }
public enum KittyImageEncoding : uint { Raw, Zlib, Png, File }
public enum KittyFileState : uint { Disabled, Probing, Ready, Unsupported, Timeout, IoError, Cancelled }
public enum KittyImageFallback : uint { None, NotReady, Unavailable, Budget, Busy, Preparation, Compression }
public enum KittyImageReply : uint { Ignored, Consumed, Retransmit }

/// <summary>The requested transport, the last native encoding decision, and current temporary-file ownership.</summary>
public readonly record struct KittyImageTransportStatus(KittyImageTransport Requested, KittyImageEncoding Effective,
    KittyFileState FileState, KittyImageFallback Fallback, uint PendingFiles, uint PendingBytes);
