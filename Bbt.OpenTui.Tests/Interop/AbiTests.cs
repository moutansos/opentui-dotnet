using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Bbt.OpenTui.Rendering;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Text.Json;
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
        Assert.AreEqual("libopentui.so", Path.GetFileName(assetPath));
        using FileStream file = File.OpenRead(assetPath);
        string actual = Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();

        Assert.AreEqual(NativeDiagnostics.Sha256, actual);
    }

    [TestMethod]
    public void PinnedIdentityAndNativeColorRoundTrip()
    {
        Assert.AreEqual("0.8.4", NativeDiagnostics.Version);
        Assert.AreEqual("11236ed3b21d3e7ea3d3f41d84ffdfc6b1082c41f8cb413438b15b9ed8af683f", NativeDiagnostics.Sha256);
        Assert.AreEqual(8, Marshal.SizeOf<Color>()); // native ansi.zig: [4]u16

        using ResourceContext owner = new();
        using OptimizedBuffer b = new(owner, 3, 2);
        Color color = new(0x010c, 0x0122, 56, 255);
        b.Clear(color);

        Assert.AreEqual(3, b.Width);
        Assert.AreEqual(2, b.Height);
        Assert.AreEqual(color, b.Capture()[2, 1].Background);
    }
}
