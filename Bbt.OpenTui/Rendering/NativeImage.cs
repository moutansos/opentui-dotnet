using Bbt.OpenTui.Interop;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Rendering;

public enum ImageFormat : uint
{
    Unknown = OT_IMAGE_FORMAT_UNKNOWN, Png = OT_IMAGE_FORMAT_PNG, RawRgba = OT_IMAGE_FORMAT_RGBA,
    Jpeg = OT_IMAGE_FORMAT_JPEG, WebP = OT_IMAGE_FORMAT_WEBP, Gif = OT_IMAGE_FORMAT_GIF,
}

public enum ImageColorStatus : uint { AssumedSrgb = OT_IMAGE_ASSUMED_SRGB, ExplicitSrgb = OT_IMAGE_EXPLICIT_SRGB }
public enum ImagePixelFormat : uint { Rgba8 = OT_IMAGE_RGBA8, Bgra8 = OT_IMAGE_BGRA8 }
public enum ImageAlpha : uint { Straight = OT_IMAGE_ALPHA_STRAIGHT, Opaque = OT_IMAGE_ALPHA_OPAQUE }

public enum ImageResizeFilter : uint
{
    Default = OT_IMAGE_FILTER_DEFAULT, Area = OT_IMAGE_FILTER_AREA, Triangle = OT_IMAGE_FILTER_TRIANGLE,
    CubicBSpline = OT_IMAGE_FILTER_CUBIC_BSPLINE, CatmullRom = OT_IMAGE_FILTER_CATMULL_ROM,
    Mitchell = OT_IMAGE_FILTER_MITCHELL, Nearest = OT_IMAGE_FILTER_NEAREST,
}

public enum ImageTransform : uint
{
    Rotate90 = OT_IMAGE_ROTATE_90, Rotate180 = OT_IMAGE_ROTATE_180, Rotate270 = OT_IMAGE_ROTATE_270,
    FlipVertical = OT_IMAGE_FLIP, FlipHorizontal = OT_IMAGE_FLOP,
}

public enum ImageBlend : uint
{
    SourceOver = OT_IMAGE_BLEND_SOURCE_OVER, Source = OT_IMAGE_BLEND_SOURCE, DestinationOver = OT_IMAGE_BLEND_DESTINATION_OVER,
}

/// <summary>Native metadata. Width and height reflect orientation; source dimensions are those of the original input.
/// Inspect reports the encoded orientation, while a materialized image reports 1.</summary>
public readonly record struct ImageInfo(int Width, int Height, int SourceWidth, int SourceHeight,
    ImageFormat Format, ImageColorStatus ColorStatus, uint Orientation, bool HasAlpha);

/// <summary>A rectangle in image pixels, measured from the top left.</summary>
public readonly record struct ImageCrop(int Left, int Top, int Width, int Height)
{
    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(Left);
        ArgumentOutOfRangeException.ThrowIfNegative(Top);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Height);
    }
}

/// <summary>A checked Context-owned image. Native storage uses packed, straight-alpha sRGB RGBA8.</summary>
public sealed unsafe class NativeImage : NativeResource
{
    public const int MaxEncodedBytes = 64 * 1024 * 1024;
    public const int MaxDimension = 16_384;
    public const int MaxPixels = 25_000_000;

    private NativeImage(ResourceContext owner, NativeRegistration registration) : base(owner, registration) { }

    /// <summary>Inspects PNG, JPEG, WebP or GIF bytes without publishing an image handle.</summary>
    public static ImageInfo Inspect(ResourceContext owner, ReadOnlyMemory<byte> encoded)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(encoded.Length, MaxEncodedBytes, nameof(encoded));
        return owner.Native.Invoke(NativeOperation.Read, state =>
        {
            ot_image_info result = default;
            fixed (byte* bytes = encoded.Span)
                state.Check(Native.ot_image_inspect(state.Pointer, bytes, (ulong)encoded.Length, &result), "ot_image_inspect");
            return CopyInfo(result);
        });
    }

    /// <summary>Decodes or retains a copy of encoded PNG, JPEG, WebP or GIF bytes. Keep the input stable until return.</summary>
    public static NativeImage Decode(ResourceContext owner, ReadOnlyMemory<byte> encoded)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(encoded.Length, MaxEncodedBytes, nameof(encoded));
        return Create(owner, (context, result) =>
        {
            fixed (byte* bytes = encoded.Span)
                return Native.ot_image_decode(context, bytes, (ulong)encoded.Length, result);
        });
    }

    /// <summary>Copies pixels with optional row padding. Zero stride means width × 4; final row padding is optional.</summary>
    public static NativeImage FromPixels(ResourceContext owner, ReadOnlyMemory<byte> pixels, int width, int height,
        int stride = 0, ImagePixelFormat format = ImagePixelFormat.Rgba8, ImageAlpha alpha = ImageAlpha.Straight)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ValidateDimensions(width, height);
        ValidatePixels(stride, format, alpha);
        int rowStride = stride == 0 ? width * 4 : stride;
        return Create(owner, (context, result) =>
        {
            fixed (byte* bytes = pixels.Span)
                return Native.ot_image_create_pixels(context, bytes, (ulong)pixels.Length, (uint)width, (uint)height,
                    (uint)rowStride, (uint)format, (uint)alpha, result);
        });
    }

    public ImageInfo Info => Use(NativeOperation.Read, ReadInfo);
    public int Width => Info.Width;
    public int Height => Info.Height;

    /// <summary>Replaces same-sized raw pixels. Native rejects updates to decoded images or shared storage.</summary>
    public void UpdatePixels(ReadOnlyMemory<byte> pixels, int stride = 0, ImagePixelFormat format = ImagePixelFormat.Rgba8,
        ImageAlpha alpha = ImageAlpha.Straight)
    {
        ValidatePixels(stride, format, alpha);
        Use(NativeOperation.Mutation, (state, image) =>
        {
            int rowStride = stride == 0 ? ReadInfo(state, image).Width * 4 : stride;
            fixed (byte* bytes = pixels.Span)
                state.Check(Native.ot_image_update_pixels(state.Pointer, &image, bytes, (ulong)pixels.Length,
                    (uint)rowStride, (uint)format, (uint)alpha), "ot_image_update_pixels", image);
            return 0;
        });
    }

    /// <summary>Creates an independently disposable handle sharing this Context's image storage.</summary>
    public NativeImage Retain() => Derive(Native.ot_image_retain);

    /// <summary>Copies this image within its Context.</summary>
    public NativeImage Clone() => Derive((context, image, result) => Native.ot_image_clone(context, context, image, result));

    /// <summary>Returns a resized image. Omitting one dimension preserves the aspect ratio.</summary>
    public NativeImage Resize(int? width = null, int? height = null, ImageResizeFilter filter = ImageResizeFilter.Area)
    {
        if (width is null && height is null) throw new ArgumentException("Specify a width, a height, or both.");
        if (!Enum.IsDefined(filter)) throw new ArgumentOutOfRangeException(nameof(filter));
        if (width is null || height is null)
        {
            ImageInfo info = Info;
            width ??= AspectDimension(height!.Value, info.Width, info.Height);
            height ??= AspectDimension(width.Value, info.Height, info.Width);
        }
        ValidateDimensions(width.Value, height.Value);
        return Derive((context, image, result) => Native.ot_image_resize(context, image, (uint)width.Value,
            (uint)height.Value, (uint)filter, result));
    }

    public NativeImage Extract(ImageCrop crop)
    {
        crop.Validate();
        return Derive((context, image, result) => Native.ot_image_extract(context, image, (uint)crop.Left, (uint)crop.Top,
            (uint)crop.Width, (uint)crop.Height, result));
    }

    /// <summary>Adds padding filled with the given literal RGBA channels, or transparent black.</summary>
    public NativeImage Extend(int top = 0, int right = 0, int bottom = 0, int left = 0, Color background = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(top);
        ArgumentOutOfRangeException.ThrowIfNegative(right);
        ArgumentOutOfRangeException.ThrowIfNegative(bottom);
        ArgumentOutOfRangeException.ThrowIfNegative(left);
        return Derive((context, image, result) =>
        {
            byte* rgba = stackalloc byte[4] { background.Red, background.Green, background.Blue, background.Alpha };
            return Native.ot_image_extend(context, image, (uint)top, (uint)right, (uint)bottom, (uint)left, rgba, result);
        });
    }

    /// <summary>Returns a new image rotated clockwise, flipped top-to-bottom, or flipped left-to-right.</summary>
    public NativeImage Transform(ImageTransform operation)
    {
        if (!Enum.IsDefined(operation)) throw new ArgumentOutOfRangeException(nameof(operation));
        return Derive((context, image, result) => Native.ot_image_transform(context, image, (uint)operation, result));
    }

    /// <summary>Composites a same-Context image in linear light; negative offsets clip to this image's bounds.</summary>
    public NativeImage Composite(NativeImage overlay, int left = 0, int top = 0,
        ImageBlend blend = ImageBlend.SourceOver, byte opacity = 255)
    {
        RequireSameContext(overlay);
        if (!Enum.IsDefined(blend)) throw new ArgumentOutOfRangeException(nameof(blend));
        return Derive((context, image, result) =>
        {
            ot_handle source = overlay.BorrowHandle(ResourceContext.Native.State);
            try { return Native.ot_image_composite(context, image, &source, left, top, (uint)blend, opacity, result); }
            finally { GC.KeepAlive(overlay); }
        });
    }

    /// <summary>Returns an owned, tightly packed copy of the image pixels.</summary>
    public byte[] CopyPixels(ImagePixelFormat format = ImagePixelFormat.Rgba8)
    {
        ValidatePixels(0, format, ImageAlpha.Straight);
        return Use(NativeOperation.Mutation, (state, image) =>
        {
            ImageInfo info = ReadInfo(state, image);
            var result = new byte[checked(info.Width * info.Height * 4)];
            CopyPixelsCore(state, image, result, info.Width * 4, format);
            return result;
        });
    }

    public void CopyPixelsTo(Memory<byte> destination, int stride = 0, ImagePixelFormat format = ImagePixelFormat.Rgba8)
    {
        ValidatePixels(stride, format, ImageAlpha.Straight);
        Use(NativeOperation.Mutation, (state, image) =>
        {
            int rowStride = stride == 0 ? ReadInfo(state, image).Width * 4 : stride;
            CopyPixelsCore(state, image, destination.Span, rowStride, format);
            return 0;
        });
    }

    /// <summary>Returns owned PNG bytes; native may cache or reuse the encoding.</summary>
    public byte[] ToPng() => Use(NativeOperation.Mutation, (state, image) =>
    {
        ulong count = 0, written = 0;
        state.Check(Native.ot_image_copy_png(state.Pointer, &image, null, 0, &count), "ot_image_copy_png size", image);
        var result = new byte[checked((int)count)];
        fixed (byte* bytes = result)
            state.Check(Native.ot_image_copy_png(state.Pointer, &image, bytes, count, &written), "ot_image_copy_png", image);
        if (written != count) throw new InvalidDataException("Native PNG size/write mismatch.");
        return result;
    });

    /// <summary>Transfers exclusive storage into a read-only pixel lease. Success consumes this image.
    /// If the storage is shared, release the other references, read a copy, or take pixels from a clone.</summary>
    public ImagePixelLease TakePixels() => Use(NativeOperation.Mutation, (state, image) =>
    {
        ImageInfo info = ReadInfo(state, image);
        ot_image_pixels pixels = default;
        return ResourceContext.Native.CreateResource(NativeResourceKind.ImageLease, (context, result) =>
        {
            ot_handle source = image;
            ot_image_pixels transfer = default;
            int status = Native.ot_image_take_pixels(context, &source, &transfer);
            if (status == OT_OK)
            {
                *result = transfer.lease;
                pixels = transfer;
                state.RetireTransferredImage(image);
            }
            return status;
        }, registration => new ImagePixelLease(ResourceContext, registration, info, pixels));
    });

    private static NativeImage Create(ResourceContext owner, NativeCreate create) =>
        owner.Native.CreateResource(NativeResourceKind.Image, create, registration => new NativeImage(owner, registration));

    private unsafe delegate int DeriveImage(ot_context* context, ot_handle* image, ot_handle* result);

    private NativeImage Derive(DeriveImage derive) => Use(NativeOperation.Mutation, (_, image) =>
        Create(ResourceContext, (context, result) =>
        {
            ot_handle source = image;
            return derive(context, &source, result);
        }));

    private static ImageInfo ReadInfo(NativeOwnerState state, ot_handle image)
    {
        ot_image_info info = default;
        state.Check(Native.ot_image_get_info(state.Pointer, &image, &info), "ot_image_get_info", image);
        return CopyInfo(info);
    }

    private static ImageInfo CopyInfo(ot_image_info info) => new(checked((int)info.width), checked((int)info.height),
        checked((int)info.source_width), checked((int)info.source_height), (ImageFormat)info.format,
        (ImageColorStatus)info.color_status, info.orientation, info.has_alpha != 0);

    private static void CopyPixelsCore(NativeOwnerState state, ot_handle image, Span<byte> destination, int stride, ImagePixelFormat format)
    {
        fixed (byte* bytes = destination)
            state.Check(Native.ot_image_copy_pixels(state.Pointer, &image, bytes, (ulong)destination.Length,
                (uint)stride, (uint)format), "ot_image_copy_pixels", image);
    }

    private static void ValidateDimensions(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, MaxDimension);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, MaxDimension);
        if (width * height > MaxPixels) throw new ArgumentOutOfRangeException(nameof(width), "An image may contain at most 25 million pixels.");
    }

    private static int AspectDimension(int specified, int target, int basis)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(specified);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(specified, MaxDimension);
        return Math.Max(1, (int)Math.Round((double)specified * target / basis, MidpointRounding.AwayFromZero));
    }

    private static void ValidatePixels(int stride, ImagePixelFormat format, ImageAlpha alpha)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(stride);
        if (!Enum.IsDefined(format)) throw new ArgumentOutOfRangeException(nameof(format));
        if (!Enum.IsDefined(alpha)) throw new ArgumentOutOfRangeException(nameof(alpha));
    }
}
