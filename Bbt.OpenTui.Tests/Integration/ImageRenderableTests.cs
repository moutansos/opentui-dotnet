using System.Text;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Rendering;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class ImageRenderableTests
{
    [TestMethod]
    [DataRow(ImageFormat.Png)]
    [DataRow(ImageFormat.Gif)]
    public async Task NativeBlocksRespectFitCropClippingAndPresentedHits(ImageFormat format)
    {
        await using HostedRuntimeDriver driver = new(width: 8, height: 4);
        RenderContext scene = driver.Host.Context;
        ImageRenderable image = new(scene) { Layout = new() { Width = 8, Height = 3, FlexShrink = 0 } };
        BoxRenderable viewport = new(scene) { Layout = new() { Width = 6, Height = 2, Overflow = Overflow.Hidden } };
        byte[] fixture = format == ImageFormat.Png ? NativeImageTests.RedBluePng() : NativeImageTests.RedBlueGif();
        using (NativeImage source = NativeImage.Decode(scene.ResourceContext, fixture))
        {
            Assert.AreEqual(format, source.Info.Format);
            image.SetSource(source);
        }
        viewport.Add(image);
        scene.Root.Add(viewport);
        await driver.StartAsync();
        FrameSnapshot fit = await driver.CaptureAsync();
        Assert.AreEqual(" ", fit[0, 0].Text, "Fit centers six columns in the eight-column node.");
        Assert.IsTrue(fit[1, 0].IsImage);
        Assert.IsTrue(fit[5, 1].IsImage);
        Assert.IsFalse(fit[6, 1].IsImage, "The viewport clips the image's last columns.");
        Assert.IsFalse(fit[3, 2].IsImage);
        Assert.AreEqual(image.NativeNumber, await driver.ReadAsync(() => driver.Backend!.CheckHit(5, 1)));
        Assert.AreNotEqual(image.NativeNumber, await driver.ReadAsync(() => driver.Backend!.CheckHit(6, 1)));
        string initialOutput = Encoding.UTF8.GetString(scene.Session.TakeMemoryOutput());
        StringAssert.Contains(initialOutput, "255;0;0");
        StringAssert.Contains(initialOutput, "0;0;255");
        StringAssert.Contains(initialOutput, "█");

        await driver.DispatchAsync(() =>
        {
            image.Fit = ImageFit.Cover;
            image.Crop = new(2, 0, 2, 4);
            Assert.ThrowsExactly<NativeException>(() => image.SetEncodedSource("bad image"u8.ToArray()));
        });
        await driver.AdvanceAsync();
        FrameSnapshot crop = await driver.CaptureAsync();
        Assert.IsTrue(crop.GetRegion(0, 0, 6, 2).All(cell => cell.IsImage));
        Assert.IsFalse(crop[6, 0].IsImage);
        string croppedOutput = Encoding.UTF8.GetString(scene.Session.TakeMemoryOutput());
        StringAssert.Contains(croppedOutput, "0;0;255");
        Assert.IsFalse(croppedOutput.Contains("255;0;0"));
        await driver.DispatchAsync(() =>
        {
            using NativeImage? retained = image.RetainSource();
            Assert.AreEqual(4, retained!.Width);
            image.SetSource(null);
        });
        await driver.AdvanceAsync();
        Assert.IsFalse((await driver.CaptureAsync()).Cells.Any(cell => cell.IsImage));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void DetachedImageReleasesSourceOnClearOrDispose(bool dispose)
    {
        using RenderContext scene = new(4, 2);
        using NativeImage source = NativeImage.FromPixels(scene.ResourceContext, new byte[4], 1, 1);
        using ImageRenderable image = new(scene);
        image.SetSource(source);
        Assert.AreEqual(OT_IMAGE_BUSY, Assert.ThrowsExactly<NativeException>(() => source.TakePixels()).Error.Status);

        if (dispose) image.Dispose();
        else image.SetSource(null);

        using ImagePixelLease lease = source.TakePixels();
        Assert.AreEqual(4, lease.Stride);
    }

    [TestMethod]
    public async Task GraphicsCaptureIsTheNativeFallbackProjectionAndRemainsAnOwnedSnapshot()
    {
        await using HostedRuntimeDriver driver = new();
        ImageRenderable image = AddImage(driver, ImageProtocol.Kitty);
        await driver.StartAsync();
        FrameSnapshot kitty = await driver.CaptureAsync();
        Assert.IsTrue(kitty[0, 0].IsImage);
        Assert.IsFalse(kitty[0, 0].IsContinuation);
        Assert.IsFalse(kitty[5, 0].IsImage);
        StringAssert.Contains(Encoding.UTF8.GetString(driver.Host.Context.Session.GetMemoryOutput()), "\x1b_Ga=t,");
        Assert.AreEqual(kitty[0, 0], FrameSnapshot.Deserialize(kitty.Serialize())[0, 0]);

        await driver.DispatchAsync(() => image.Protocol = ImageProtocol.Blocks);
        await driver.AdvanceAsync();
        FrameSnapshot blocks = await driver.CaptureAsync();
        Assert.IsTrue(blocks[0, 0].IsImage, "The pre-encoder placement can become blocks during encoding.");
        Assert.AreEqual(" ", blocks[0, 0].Text);
        Assert.IsTrue(kitty[0, 0].IsImage);
    }

    [TestMethod]
    public async Task DeferredNativeUploadsScheduleAnotherFrameWithoutApplicationInvalidation()
    {
        await using HostedRuntimeDriver driver = new(width: 20, height: 6,
            sessionOptions: new SessionOptions { MaxBytes = 8192 });
        RenderContext scene = driver.Host.Context;
        byte[] pixels = new byte[38 * 18 * 4];
        for (int i = 0; i < 2; i++)
        {
            Array.Fill(pixels, (byte)(100 + i));
            using NativeImage source = NativeImage.FromPixels(scene.ResourceContext, pixels, 38, 18, alpha: ImageAlpha.Opaque);
            ImageRenderable view = new(scene) { Protocol = ImageProtocol.Kitty, Fit = ImageFit.Fill,
                Layout = new() { Width = 10, Height = 2, FlexShrink = 0 } };
            view.SetSource(source);
            scene.Root.Add(view);
        }
        await driver.StartAsync();
        Assert.AreEqual(1u, scene.Session.RendererState.ImageUploadsPending);
        Assert.AreEqual(1, await driver.ReadAsync(() => driver.Frames.Count));
        await driver.AdvanceAsync();
        Assert.AreEqual(0u, scene.Session.RendererState.ImageUploadsPending);
        Assert.AreEqual(2, await driver.ReadAsync(() => driver.Frames.Count));
        await driver.AdvanceAsync(TimeSpan.FromSeconds(2));
        Assert.AreEqual(2, await driver.ReadAsync(() => driver.Frames.Count), "A settled static image needs no frame timer.");
    }

    internal static ImageRenderable AddImage(HostedRuntimeDriver driver, ImageProtocol protocol)
    {
        RenderContext scene = driver.Host.Context;
        ImageRenderable image = new(scene) { Protocol = protocol, Fit = ImageFit.Fill, Layout = new() { Width = 4, Height = 2 } };
        image.SetEncodedSource(NativeImageTests.RedBluePng());
        scene.Root.Add(image);
        return image;
    }
}
