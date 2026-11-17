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
        Assert.AreEqual(28, Marshal.SizeOf<NativeCursorState>());
        Assert.AreEqual(8, (int)Marshal.OffsetOf<NativeCursorState>(nameof(NativeCursorState.Visible)));
        Assert.AreEqual(12, (int)Marshal.OffsetOf<NativeCursorState>(nameof(NativeCursorState.Red)));
        using Renderer renderer = new(10, 5);
        renderer.SetCursor(3, 4, true);
        Assert.AreEqual(new CursorState(3, 4, true), renderer.Cursor);
        renderer.SetCursor(3, 4, false);
        Assert.AreEqual(new CursorState(3, 4, false), renderer.Cursor);
    }

    [TestMethod]
    public void LayoutsMatchExactSourceProbe()
    {
        // All complete header records, fields, actual managed alignment and
        // version initializers. The standalone ABI consumer links this exact
        // production code while legacy public wrappers await migration.
        GeneratedLayoutChecks.Verify();
    }

    [TestMethod]
    public void NativeDiagnosticsDescribeTheLoadedAsset()
    {
        Assert.AreEqual("0.5.11", NativeDiagnostics.Version);
        string assetPath = NativeDiagnostics.AssetPath;
        Assert.AreEqual("libopentui.so", Path.GetFileName(assetPath));
        using FileStream file = File.OpenRead(assetPath);
        string actual = Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();

        Assert.AreEqual(NativeDiagnostics.Sha256, actual);
    }

    [TestMethod]
    public void PinnedIdentityAndNativeColorRoundTrip()
    {
        Assert.AreEqual("0.5.11", NativeDiagnostics.Version);
        Assert.AreEqual("0896d55007790716b136db1d4e7f889a17b189b120c8f0d319b68ed7bd72d776", NativeDiagnostics.Sha256);
        Assert.AreEqual(8, Marshal.SizeOf<Color>()); // native ansi.zig: [4]u16

        using OptimizedBuffer b = new(3, 2);
        Color color = new(0x010c, 0x0122, 56, 255);
        b.Clear(color);

        Assert.AreEqual(3, b.Width);
        Assert.AreEqual(2, b.Height);
        Assert.AreEqual(color, b.Capture()[2, 1].Background);
    }
}
