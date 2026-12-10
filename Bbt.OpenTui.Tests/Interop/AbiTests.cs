using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Bbt.OpenTui.Rendering;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Tests.Interop;

[TestClass]
public sealed class AbiTests
{
    [TestMethod]
    public void WidthMethodsMatchNativeEncoding()
    {
        Assert.AreEqual((byte)0, (byte)WidthMethod.WcWidth);
        Assert.AreEqual((byte)1, (byte)WidthMethod.Unicode);
        Assert.AreEqual((byte)3, (byte)WidthMethod.UnicodeWide);
    }

    [TestMethod]
    public void CursorStateMatchesPinnedExternStructAndNativeRoundTrip()
    {
        Assert.AreEqual(48, Marshal.SizeOf<ot_scene_cursor_state>());
        Assert.AreEqual(16, (int)Marshal.OffsetOf<ot_scene_cursor_state>(nameof(ot_scene_cursor_state.visible)));
        Assert.AreEqual(32, (int)Marshal.OffsetOf<ot_scene_cursor_state>(nameof(ot_scene_cursor_state.r)));
        Assert.AreEqual(24, Marshal.SizeOf<ot_session_cursor_update>());
        using Renderer renderer = new(10, 5);
        renderer.SetCursor(3, 4, true);
        Assert.AreEqual(new CursorState(3, 4, true), renderer.Cursor);
        renderer.SetCursor(3, 4, false);
        Assert.AreEqual(new CursorState(3, 4, false), renderer.Cursor);
    }

    [TestMethod]
    public void LayoutsMatchExactSourceProbe()
    {
        // All complete header records, fields, actual managed alignment and version initializers.
        GeneratedLayoutChecks.Verify();
    }

    [TestMethod]
    public void NativeDiagnosticsDescribeTheLoadedAsset()
    {
        Assert.AreEqual("0.8.4", NativeDiagnostics.Version);
        string assetPath = NativeDiagnostics.AssetPath;
        Assert.AreEqual(OperatingSystem.IsWindows() ? "opentui.dll" : "libopentui.so", Path.GetFileName(assetPath));
        using FileStream file = File.OpenRead(assetPath);
        string actual = Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();

        Assert.AreEqual(NativeDiagnostics.Sha256, actual);
    }

    [TestMethod]
    public void PinnedIdentityAndNativeColorRoundTrip()
    {
        Assert.AreEqual("0.8.4", NativeDiagnostics.Version);
        string expectedHash = NativeRuntime.HostRid switch
        {
            "linux-x64" => "11236ed3b21d3e7ea3d3f41d84ffdfc6b1082c41f8cb413438b15b9ed8af683f",
            "linux-arm64" => "faeb3b8e15faabda765e4bb69545220e7446e15513bbab0cc36e708208f6f785",
            "linux-musl-x64" => "5e945171c6a139f135eef7312b8994e7a04a1a72fcf516224b78a718960479cc",
            "linux-musl-arm64" => "f0c510a7028ac3204f4c0c6158d1c73724325921645fac4f63ff7b1355d7d687",
            "win-x64" => "ad031f3b9fb61cd9d514f7ee8befb9f7d93d808faa8ac28936b083c778cb2b47",
            _ => throw new PlatformNotSupportedException("No reviewed test hash for " + NativeRuntime.HostRid)
        };
        Assert.AreEqual(expectedHash, NativeDiagnostics.Sha256);
        Assert.AreEqual(8, Marshal.SizeOf<Color>()); // native ansi.zig: [4]u16

        using ResourceContext owner = new();
        using OptimizedBuffer b = new(owner, 3, 2);
        Color color = new(0x010c, 0x0122, 56, 255);
        b.Clear(color);

        Assert.AreEqual(3, b.Width);
        Assert.AreEqual(2, b.Height);
        Assert.AreEqual(color, b.Capture()[2, 1].Background);
    }

    [TestMethod]
    public void StandaloneYogaHonorsItsRoundingOriginPolicy()
    {
        using LayoutTree defaults = new();
        Assert.AreEqual(0f, NestedFractionalLeft(defaults));
        using LayoutTree relative = new(new() { RoundFromAbsoluteEdges = false });
        Assert.AreEqual(0f, NestedFractionalLeft(relative));

        if (OperatingSystem.IsWindows())
        {
            var error = Assert.ThrowsExactly<PlatformNotSupportedException>(() => new LayoutTree(new() { RoundFromAbsoluteEdges = true }));
            StringAssert.Contains(error.Message, nameof(LayoutTreeOptions.RoundFromAbsoluteEdges));
            Assert.ThrowsExactly<PlatformNotSupportedException>(() => new LayoutTree(new() { RoundFromAbsoluteEdges = true, PointScaleFactor = 0 }));
        }
        else
        {
            using LayoutTree absolute = new(new() { RoundFromAbsoluteEdges = true });
            Assert.AreEqual(1f, NestedFractionalLeft(absolute));
        }

        static float NestedFractionalLeft(LayoutTree tree)
        {
            LayoutOptions options = new() { Width = 2, Height = 2, Inset = new() { Left = 0.4f } };
            LayoutNode parent = tree.Root.AddChild();
            parent.Apply(options);
            LayoutNode child = parent.AddChild();
            child.Apply(options);
            tree.Calculate(10, 10);
            return child.Layout.Left;
        }
    }
}
