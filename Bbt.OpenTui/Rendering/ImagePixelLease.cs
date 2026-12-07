using Bbt.OpenTui.Interop;

namespace Bbt.OpenTui.Rendering;

public delegate void ImagePixelReader(ReadOnlySpan<byte> rgba);

/// <summary>Owns transferred straight-alpha sRGB RGBA8 pixels. Dispose before closing the ResourceContext.</summary>
public sealed unsafe class ImagePixelLease : NativeResource
{
    private readonly nuint pointer;
    private readonly int length;
    public ImageInfo Info { get; }
    public int Stride => Info.Width * 4;

    internal ImagePixelLease(ResourceContext owner, NativeRegistration registration, ImageInfo info, ot_image_pixels pixels)
        : base(owner, registration)
    {
        pointer = checked((nuint)pixels.pixels);
        length = checked((int)pixels.byte_count);
        Info = info;
        if (pointer == 0 || length != checked(Stride * info.Height))
            throw new InvalidDataException("Native image pixel lease has invalid storage.");
    }

    /// <summary>Reads pixels without copying during a synchronous owner-thread callback.
    /// Do not call Context operations or dispose the lease from inside the callback.</summary>
    public void Read(ImagePixelReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        Use(NativeOperation.Read, (owner, _) =>
        {
            using var scope = owner.EnterCallback(NativeCallbackPhase.ImagePixels);
            reader(new ReadOnlySpan<byte>((void*)pointer, length));
            return 0;
        });
    }
}
