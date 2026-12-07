using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Tests.Rendering;

[TestClass]
public sealed class NativeImageTests
{
    // An opaque 4x4 PNG, solid red on the left and solid blue on the right.
    internal static byte[] RedBluePng() => Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAQAAAAECAIAAAAmkwkpAAAAE0lEQVR4nGP4z8AARGDiPwNxHACeow/xfxmViwAAAABJRU5ErkJggg==");
    internal static byte[] RedBlueGif() => Convert.FromBase64String(
        "R0lGODlhBAAEAIAAAP8AAAAA/ywAAAAABAAEAAACDQTBMATBMATBMATBMAUAOw==");

    [TestMethod]
    public void InspectDecodeTransformCompositeAndExportPng()
    {
        using ResourceContext owner = new();
        byte[] encoded = RedBluePng();
        ImageInfo info = NativeImage.Inspect(owner, encoded);
        Assert.AreEqual(new ImageInfo(4, 4, 4, 4, ImageFormat.Png, ImageColorStatus.AssumedSrgb, 1, false), info);
        using NativeImage source = NativeImage.Decode(owner, encoded);
        Array.Clear(encoded);
        Assert.AreEqual(info, source.Info);
        CollectionAssert.AreEqual(new byte[] { 255, 0, 0, 255, 255, 0, 0, 255, 0, 0, 255, 255, 0, 0, 255, 255 }, source.CopyPixels()[..16]);

        using NativeImage blue = source.Extract(new(2, 0, 2, 4));
        using NativeImage rotated = blue.Transform(ImageTransform.Rotate90);
        Assert.AreEqual((4, 2), (rotated.Width, rotated.Height));
        Assert.AreEqual((4, 4), (rotated.Info.SourceWidth, rotated.Info.SourceHeight));
        using NativeImage scaled = rotated.Resize(width: 2, filter: ImageResizeFilter.Nearest);
        Assert.AreEqual((2, 1), (scaled.Width, scaled.Height));
        using NativeImage padded = scaled.Extend(top: 1, left: 1);
        Assert.IsTrue(padded.Info.HasAlpha);
        CollectionAssert.AreEqual(new byte[] { 0, 0, 0, 0, 0, 0, 255, 255, 0, 0, 255, 255 }, padded.CopyPixels()[12..]);
        using NativeImage composite = source.Composite(padded, left: -1, top: -1);
        CollectionAssert.AreEqual(new byte[] { 0, 0, 255, 255, 0, 0, 255, 255 }, composite.CopyPixels()[..8]);
        using NativeImage roundTrip = NativeImage.Decode(owner, composite.ToPng());
        CollectionAssert.AreEqual(composite.CopyPixels(), roundTrip.CopyPixels());
        using ResourceContext other = new();
        using NativeImage foreign = NativeImage.FromPixels(other, new byte[4], 1, 1);
        Assert.ThrowsExactly<NativeHandleException>(() => source.Composite(foreign));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => NativeImage.FromPixels(owner, ReadOnlyMemory<byte>.Empty, NativeImage.MaxDimension + 1, 1));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => source.Resize(5001, 5000));
    }

    [TestMethod]
    public void PaddedPixelsAndExclusiveLeaseRespectOwnership()
    {
        using ResourceContext owner = new();
        byte[] input = [10, 20, 30, 0, 42, 42, 42, 42, 1, 2, 3, 4];
        using NativeImage source = NativeImage.FromPixels(owner, input, 1, 2, stride: 8,
            format: ImagePixelFormat.Bgra8, alpha: ImageAlpha.Opaque);
        Array.Clear(input);
        Assert.AreEqual(ImageColorStatus.ExplicitSrgb, source.Info.ColorStatus);
        Assert.IsFalse(source.Info.HasAlpha);
        byte[] pixels = [30, 20, 10, 255, 3, 2, 1, 255];
        CollectionAssert.AreEqual(pixels, source.CopyPixels());
        byte[] destination = Enumerable.Repeat((byte)99, 10).ToArray();
        source.CopyPixelsTo(destination, 6, ImagePixelFormat.Bgra8);
        CollectionAssert.AreEqual(new byte[] { 10, 20, 30, 255, 99, 99, 1, 2, 3, 255 }, destination);

        using NativeImage clone = source.Clone();
        using (NativeImage retained = source.Retain())
        {
            Assert.AreEqual(OT_IMAGE_BUSY, Assert.ThrowsExactly<NativeException>(() => source.TakePixels()).Error.Status);
            Assert.AreEqual(OT_IMAGE_BUSY, Assert.ThrowsExactly<NativeException>(() => source.UpdatePixels(pixels)).Error.Status);
        }
        source.UpdatePixels(new byte[] { 6, 7, 8, 9, 10, 11, 12, 13 });
        Assert.IsTrue(source.Info.HasAlpha);
        using ImagePixelLease lease = clone.TakePixels();
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = clone.Info);
        clone.Dispose();
        Assert.AreEqual(4, lease.Stride);
        lease.Read(data =>
        {
            Assert.IsTrue(owner.CheckAccess());
            CollectionAssert.AreEqual(pixels, data.ToArray());
            Assert.ThrowsExactly<InvalidOperationException>(lease.Dispose);
        });
        Assert.ThrowsExactly<NativeContextBusyException>(owner.Dispose);
        lease.Dispose();
        owner.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => lease.Read(_ => Assert.Fail("Released pixels cannot be read.")));
    }
}
