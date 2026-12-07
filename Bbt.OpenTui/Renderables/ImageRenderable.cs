using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Renderables;

public enum ImageFit : uint { Fit = OT_IMAGE_FIT, Cover = OT_IMAGE_COVER, Fill = OT_IMAGE_FILL }

/// <summary>A native image node. Native code fits, clips, paints and hit-tests the image.</summary>
public sealed class ImageRenderable(RenderContext context, string? id = null) : Renderable(context, id, OT_SCENE_IMAGE)
{
    private NativeImage? source;
    private ImageFit fit;
    private ImageProtocol protocol;
    private ImageCrop? crop;

    public ImageFit Fit
    {
        get => Read(() => fit);
        set => Mutate(() =>
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (fit == value) return;
            Bind(source, value, protocol);
            fit = value;
            Context.Invalidate();
        });
    }

    public ImageProtocol Protocol
    {
        get => Read(() => protocol);
        set => Mutate(() =>
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (protocol == value) return;
            Bind(source, fit, value);
            protocol = value;
            Context.Invalidate();
        });
    }

    /// <summary>Source region before fitting. Null or a region outside the current image shows the whole image.</summary>
    public ImageCrop? Crop
    {
        get => Read(() => crop);
        set => Mutate(() => SetCrop(value));
    }

    /// <summary>Retains a same-Context image without copying pixels. The caller still owns its handle. Null clears.</summary>
    public void SetSource(NativeImage? image) => Mutate(() =>
    {
        if (image is not null && !ReferenceEquals(image.ResourceContext, Context.ResourceContext))
            throw new ArgumentException("The image must belong to the scene's ResourceContext.", nameof(image));
        Replace(image?.Retain());
    });

    /// <summary>Decodes into this scene's owner. A rejected decode or binding leaves the previous source visible.</summary>
    public void SetEncodedSource(ReadOnlyMemory<byte> encoded) => Mutate(() => Replace(NativeImage.Decode(Context.ResourceContext, encoded)));

    /// <summary>Returns a separately disposable reference to the current image, or null.</summary>
    public NativeImage? RetainSource() => Mutate(() => source?.Retain());

    private void Replace(NativeImage? replacement)
    {
        if (source is null && replacement is null) return;
        try { Bind(replacement, fit, protocol); }
        catch (Exception primary)
        {
            try { replacement?.Dispose(); }
            catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
        NativeImage? previous = source;
        source = replacement;
        try { previous?.Dispose(); }
        finally { Context.Invalidate(); }
    }

    private unsafe void Bind(NativeImage? image, ImageFit requestedFit, ImageProtocol requestedProtocol)
    {
        var owner = Context.ResourceContext.Native.State;
        ot_handle node = NodeHandle(owner), value = image?.BorrowHandle(owner) ?? default;
        Context.Session.SceneProperties.Flush();
        owner.Check(Native.ot_scene_set_image(owner.Pointer, &node, image is null ? null : &value,
            (uint)requestedFit, (uint)requestedProtocol, null), "ot_scene_set_image", node);
        GC.KeepAlive(image);
    }

    private void SetCrop(ImageCrop? value)
    {
        if (value == crop) return;
        SceneImage.SetCrop(this, value);
        crop = value;
        Context.Invalidate();
    }

    protected override void DisposeResources()
    {
        source?.Dispose();
        source = null;
    }
}

internal static class SceneImage
{
    internal static unsafe void SetCrop(Renderable renderable, ImageCrop? value)
    {
        value?.Validate();
        ImageCrop region = value.GetValueOrDefault();
        RenderContext context = renderable.Context;
        var owner = context.ResourceContext.Native.State;
        ot_handle node = renderable.NodeHandle(owner);
        context.Session.SceneProperties.Flush();
        owner.Check(Native.ot_scene_set_crop(owner.Pointer, &node, (uint)region.Left, (uint)region.Top,
            (uint)region.Width, (uint)region.Height), nameof(Native.ot_scene_set_crop), node);
    }
}
