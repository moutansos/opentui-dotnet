using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.QrCode;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using ZXing;
using ZXing.Common;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class QrCodeTests
{
    [TestMethod]
    public void MatricesMatchCompletePinnedUpstreamSymbolsBitForBit()
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures/qrcode-opentui-0.8.4.json")));
        Assert.AreEqual("d4a2af24ba50636da5f222367f91746a1bf89644", document.RootElement.GetProperty("commit").GetString());
        foreach (JsonElement fixture in document.RootElement.GetProperty("cases").EnumerateArray())
        {
            string name = fixture.GetProperty("name").GetString()!;
            string text = fixture.GetProperty("text").GetString()!;
            ErrorCorrectionLevel level = Enum.Parse<ErrorCorrectionLevel>(fixture.GetProperty("level").GetString()!);
            JsonElement settings = fixture.GetProperty("options");
            QrEncodeOptions options = new()
            {
                MinVersion = Integer("minVersion") ?? 1,
                MaxVersion = Integer("maxVersion") ?? 40,
                Mask = Integer("mask"),
                BoostErrorCorrection = Flag("boostEcl", true),
                Optimize = Flag("optimize", true),
                Kanji = Flag("kanji"),
                EciForUtf8 = Flag("eciForUtf8", true),
                Fnc1First = Flag("fnc1First"),
                Fnc1Second = settings.TryGetProperty("fnc1Second", out JsonElement second) ? second.GetProperty("applicationIndicator").ToString() : null,
                StructuredAppend = settings.TryGetProperty("structuredAppend", out JsonElement header) ?
                    new(header.GetProperty("position").GetInt32(), header.GetProperty("total").GetInt32(), header.GetProperty("parity").GetByte()) : null,
                ByteEncoding = settings.TryGetProperty("byteEncoding", out JsonElement encoding) ? encoding.GetString() switch
                {
                    "iso-8859-1" => ByteEncoding.Iso88591,
                    "shift-jis" => ByteEncoding.ShiftJis,
                    _ => throw new InvalidDataException("Unsupported fixture byte encoding."),
                } : ByteEncoding.Utf8,
            };
            if (settings.TryGetProperty("eciAssignment", out JsonElement assignment))
                options = options with { EciAssignment = assignment.ValueKind == JsonValueKind.Null ? null : assignment.GetInt32() };

            QRCode qr = fixture.GetProperty("kind").GetString() switch
            {
                "numeric" => QRCode.EncodeSegments([QrSegment.MakeNumeric(text)], level, options),
                "alpha" => QRCode.EncodeSegments([QrSegment.MakeAlphanumeric(text)], level, options),
                "kanji" => QRCode.EncodeSegments([QrSegment.MakeKanjiFromShiftJis(Convert.FromHexString(text))], level, options),
                "bytes" => QRCode.EncodeBytes(Convert.FromHexString(text), level, options),
                "eci" => QRCode.EncodeEciText(text, level, options),
                "gs1" => QRCode.EncodeGs1Text([new("10", "LOT%42", true), new("17", "260731")], level, options),
                "text" => QRCode.EncodeText(text, level, options),
                string kind => throw new InvalidDataException("Unsupported fixture input: " + kind),
                _ => throw new InvalidDataException("Missing fixture input kind."),
            };

            Assert.AreEqual(fixture.GetProperty("version").GetInt32(), qr.Version, name);
            Assert.AreEqual(fixture.GetProperty("actualLevel").GetString(), qr.ErrorCorrectionLevel.ToString(), name);
            Assert.AreEqual(fixture.GetProperty("mask").GetInt32(), qr.Mask, name);
            Assert.AreEqual(fixture.GetProperty("identifier").GetString(), qr.SymbologyIdentifier, name);
            byte[] expected = fixture.GetProperty("modules").GetBytesFromBase64();
            bool[][] actual = qr.ToMatrix();
            Assert.AreEqual(qr.Size, actual.Length, name);
            Assert.AreEqual((qr.Size * qr.Size + 7) / 8, expected.Length, name);
            for (int y = 0, i = 0; y < qr.Size; y++)
                for (int x = 0; x < qr.Size; x++, i++)
                    Assert.AreEqual((expected[i / 8] & (128 >> (i % 8))) != 0, actual[y][x], $"{name} at ({x},{y})");

            int? Integer(string key) => settings.TryGetProperty(key, out JsonElement value) ? value.GetInt32() : null;
            bool Flag(string key, bool fallback = false) => settings.TryGetProperty(key, out JsonElement value) ? value.GetBoolean() : fallback;
        }
    }

    [TestMethod]
    public void ConformancePayloadsAndCapacityBoundaries()
    {
        Check(QrSegment.MakeNumeric("01234567"), "000000110001010110011000011", 41);
        Check(QrSegment.MakeAlphanumeric("AC-42"), "0011100111011100111001000010", 41);
        Check(QrSegment.MakeKanjiFromShiftJis([0x93, 0x5f, 0xe4, 0xaa]), "01101100111111101010101010", 38);
        Check(QrSegment.MakeEci(9), "00001001", 12);
        Check(QrSegment.MakeEci(128), "1000000010000000", 20);
        Check(QrSegment.MakeEci(999999), "110011110100001000111111", 28);

        foreach (var (version, level, digits) in new[] { (1, ErrorCorrectionLevel.H, 17), (10, ErrorCorrectionLevel.Q, 364), (40, ErrorCorrectionLevel.L, 7089) })
        {
            QrEncodeOptions exact = new() { MinVersion = version, MaxVersion = version, Mask = 0, BoostErrorCorrection = false };
            Assert.ThrowsExactly<ArgumentException>(() => QRCode.EncodeSegments([QrSegment.MakeNumeric(new string('1', digits + 1))], level, exact));
            Assert.AreEqual(version, QRCode.EncodeText(new string('1', digits), level, exact).Version);
        }
        CollectionAssert.AreEqual(new byte[] { 0x93, 0x5f, 0xe4, 0xaa, 0x5c, 0xb6 }, QRCode.EncodeTextBytes("点茗¥ｶ", ByteEncoding.ShiftJis));
        Assert.IsFalse(QrSegment.IsKanji("ｶ"));
        Assert.ThrowsExactly<ArgumentException>(() => QrSegment.MakeKanji("ｶ"));
        Assert.ThrowsExactly<ArgumentException>(() => QRCode.EncodeTextBytes("😺", ByteEncoding.ShiftJis));
        Assert.ThrowsExactly<ArgumentException>(() => QrSegment.MakeKanjiFromShiftJis([0x93]));
        Assert.AreEqual((byte)0x85, QRCode.ComputeStructuredAppendParity([QrSegment.MakeNumeric("0123456789"), QrSegment.MakeKanji("日本")]));
        QrSegment[] first = [QrSegment.MakeAlphanumeric("PART ONE")], second = [QrSegment.MakeAlphanumeric("PART TWO")];
        QRCode[] parts = QRCode.EncodeStructuredAppend([first, second]);
        for (int i = 0; i < parts.Length; i++)
        {
            QRCode manual = QRCode.EncodeSegments([QrSegment.MakeStructuredAppendHeader(new(i + 1, 2,
                QRCode.ComputeStructuredAppendParity(first.Concat(second)))), .. (i == 0 ? first : second)]);
            CollectionAssert.AreEqual(manual.ToMatrix().SelectMany(row => row).ToArray(), parts[i].ToMatrix().SelectMany(row => row).ToArray());
        }

        static void Check(QrSegment segment, string expected, int count)
        {
            string bytes = string.Concat(segment.GetDataBytes().Select(value => Convert.ToString(value, 2).PadLeft(8, '0')));
            Assert.AreEqual(expected, bytes[..segment.BitLength]);
            Assert.AreEqual(count, segment.GetTotalBits(1));
        }
    }

    [TestMethod]
    public void MatrixCopiesAndSerializedOutputsKeepTheQuietZone()
    {
        QRCode code = QRCode.EncodeText("OPENTUI");
        bool[][] copy = code.ToMatrix();
        copy[0][0] = false;
        Assert.IsTrue(code.GetModule(0, 0));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => code.GetModule(-1, 0));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => code.ToTerminalString(border: 3));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => code.ToSvgString(moduleSize: double.NaN));
        string[] lines = code.ToTerminalString().Split('\n');
        Assert.AreEqual(29, lines.Length);
        Assert.AreEqual(new string(' ', 58), lines[3]);
        Assert.StartsWith("        ██████████████", lines[4]);
        Assert.StartsWith("\x1b[40m  ", code.ToTerminalString(ansi: true, invert: true));
        XNamespace svg = "http://www.w3.org/2000/svg";
        XElement root = XElement.Parse(code.ToSvgString(moduleSize: 2, darkColor: "a&\"b"));
        Assert.AreEqual("0 0 58 58", (string?)root.Attribute("viewBox"));
        Assert.AreEqual("a&\"b", (string?)root.Element(svg + "path")!.Attribute("fill"));
        Assert.StartsWith("M8,8h14v2h-14z", (string)root.Element(svg + "path")!.Attribute("d")!);
    }

    [TestMethod]
    [DataRow("Hello, 世界 🌈", false, 1, 4)]
    [DataRow("日本語漢字東京", true, 2, 5)]
    public async Task NativeHalfBlockCellsWithQuietZoneDecodeIndependently(string text, bool kanji, int scale, int border)
    {
        await using HostedRuntimeDriver driver = new(90, 44);
        RenderContext scene = driver.Host.Context;
        Color ink = Color.Rgb(12, 18, 24), paper = Color.Rgb(251, 240, 225);
        QRCodeRenderable qr = new(scene, text)
        {
            EncodeOptions = new() { Kanji = kanji }, Scale = scale, QuietZone = border,
            ForegroundColor = ink, BackgroundColor = paper,
        };
        scene.Root.Add(qr);
        await driver.StartAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        CellRect bounds = await driver.ReadAsync(() => qr.Bounds);
        int pixels = (qr.ModuleCount + 2 * border) * scale;
        Assert.AreEqual(new CellRect(0, 0, pixels, (pixels + 1) / 2), bounds);
        Assert.AreSame(qr, await driver.ReadAsync(() => scene.HitTest(new(0, 0))));
        Assert.AreNotSame(qr, await driver.ReadAsync(() => scene.HitTest(new(bounds.Width, 0))));

        // Reconstruct the raster from presented glyphs and both colors. The reader sees no QR encoder data.
        const int supersample = 4;
        int width = bounds.Width * supersample, height = bounds.Height * 2 * supersample;
        byte[] raster = new byte[width * height];
        HashSet<string> blocks = [];
        for (int y = 0; y < bounds.Height; y++)
        for (int x = 0; x < bounds.Width; x++)
        {
            Cell cell = frame[x, y];
            Assert.IsFalse(cell.IsContinuation);
            Assert.AreEqual(paper, cell.Background);
            string glyph = cell.Text;
            Assert.IsTrue(glyph is " " or "" or "█" or "▀" or "▄", $"Unexpected glyph {glyph} at {x},{y}.");
            if (glyph is "█" or "▀" or "▄") { blocks.Add(glyph); Assert.AreEqual(ink, cell.Foreground); }
            for (int half = 0; half < 2; half++)
            {
                int py = y * 2 + half;
                bool dark = glyph == "█" || (half == 0 ? glyph == "▀" : glyph == "▄");
                int quiet = border * scale;
                if (x < quiet || py < quiet || x >= pixels - quiet || py >= pixels - quiet) Assert.IsFalse(dark, $"Quiet zone at {x},{py}");
                Color color = dark ? cell.Foreground : cell.Background;
                byte luma = (byte)((color.Red + 2 * color.Green + color.Blue) / 4);
                for (int sample = 0; sample < supersample; sample++)
                    raster.AsSpan((py * supersample + sample) * width + x * supersample, supersample).Fill(luma);
            }
        }
        Assert.IsTrue(blocks.Contains("█"));
        if (scale == 1) Assert.IsTrue(blocks.Contains("▀") && blocks.Contains("▄"));
        // System code pages are for the independent Kanji decoder only. The production package uses the pinned table.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        BinaryBitmap bitmap = new(new HybridBinarizer(new RGBLuminanceSource(raster, width, height, RGBLuminanceSource.BitmapFormat.Gray8)));
        Result decoded = new ZXing.QrCode.QRCodeReader().decode(bitmap, new Dictionary<DecodeHintType, object>
        {
            [DecodeHintType.PURE_BARCODE] = true, // Cell snapshots are rectified pixels with no perspective or sensor noise.
        });
        Assert.IsNotNull(decoded);
        Assert.AreEqual(text, decoded.Text);
    }

    [TestMethod]
    public async Task NativeSizingFallbackClipZOrderAndRetirementFollowPresentedScene()
    {
        await using HostedRuntimeDriver driver = new(65, 36);
        RenderContext scene = driver.Host.Context;
        Color paper = Color.Rgb(255, 244, 242);
        Color labelInk = Color.Rgb(187, 204, 221);
        BoxRenderable clip = new(scene) { Layout = new() { Width = 60, Height = 30, Overflow = Overflow.Hidden } };
        QRCodeRenderable qr = new(scene, "OPENTUI")
        {
            BackgroundColor = paper, Scale = 2, FallbackContent = "Resize for QR", FallbackColor = labelInk,
        };
        clip.Add(qr);
        scene.Root.Add(clip);
        await driver.StartAsync();
        Assert.AreEqual(new CellRect(0, 0, 58, 29), qr.Bounds);

        await driver.DispatchAsync(() => clip.Layout = clip.Layout with { Width = 30, Height = 15 });
        FrameSnapshot frame = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.AreEqual(new CellRect(0, 0, 29, 15), qr.Bounds);
        Assert.AreEqual(paper, frame[28, 14].Background);

        await driver.DispatchAsync(() => clip.Layout = clip.Layout with { Width = 12, Height = 6 });
        frame = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.AreEqual("Resize for Q", frame.GetText(0, 0, 12));
        Assert.AreEqual(labelInk, frame[0, 0].Foreground);
        Assert.AreEqual(new CellRect(0, 0, 12, 1), qr.Bounds);

        await driver.DispatchAsync(() =>
        {
            qr.Fit = QRCodeFitMode.None;
            qr.Layout = qr.Layout with { FlexShrink = 0 };
        });
        frame = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.AreEqual(new CellRect(0, 0, 58, 29), qr.Bounds);
        Assert.AreEqual("█", frame[8, 4].Text);
        Assert.AreNotEqual(paper, frame[12, 4].Background);
        Assert.AreSame(qr, await driver.ReadAsync(() => scene.HitTest(new(11, 4))));
        Assert.AreNotSame(qr, await driver.ReadAsync(() => scene.HitTest(new(12, 4))));

        QRCode before = qr.Symbol;
        TextRenderable overlay = new(scene) { Content = "overlay", ZIndex = 1, Layout = new() { Position = PositionType.Absolute } };
        await driver.DispatchAsync(() =>
        {
            Assert.ThrowsExactly<ArgumentException>(() => qr.Content = new string('x', 8000));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => qr.QuietZone = 3);
            Assert.AreSame(before, qr.Symbol);
            Assert.AreEqual("OPENTUI", qr.Content);
            clip.Add(overlay);
        });
        frame = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.AreEqual("overlay", frame.GetText(0, 0, 7));
        Assert.AreSame(overlay, await driver.ReadAsync(() => scene.HitTest(new(1, 0))));

        await driver.DispatchAsync(() =>
        {
            clip.Layout = clip.Layout with { Width = 60, Height = 33 };
            qr.Scale = 1;
            qr.EncodeOptions = new() { MinVersion = 3, MaxVersion = 3 };
            qr.QuietZone = 5;
            qr.Content = "UPDATED";
        });
        frame = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.AreEqual(new CellRect(0, 0, 39, 20), qr.Bounds);
        Assert.AreEqual(3, qr.Version);
        Assert.AreEqual(paper, frame[38, 19].Background);
        await driver.DispatchAsync(qr.Dispose);
        frame = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.IsTrue(qr.IsDisposed);
        Assert.AreNotEqual(paper, frame[38, 19].Background);
        Assert.AreNotSame(qr, await driver.ReadAsync(() => scene.HitTest(new(38, 19))));
    }

    [TestMethod]
    public async Task NativeScrollMovesTheClippedSymbolAndDetachPreservesIdentity()
    {
        await using HostedRuntimeDriver driver = new(32, 18);
        RenderContext scene = driver.Host.Context;
        Color paper = Color.Rgb(245, 233, 196);
        ScrollBoxRenderable scroll = new(scene)
        {
            ScrollX = true, ScrollY = true, Layout = new() { Width = 22, Height = 10 },
        };
        scroll.HorizontalScrollBar.Options = new() { Visibility = ScrollBarVisibility.Hidden };
        scroll.VerticalScrollBar.Options = new() { Visibility = ScrollBarVisibility.Hidden };
        QRCodeRenderable qr = new(scene, "SHIFTED")
        {
            Scale = 2, Fit = QRCodeFitMode.None, BackgroundColor = paper,
            Layout = new() { Width = 58, Height = 29, FlexShrink = 0 },
        };
        scroll.Add(qr);
        scene.Root.Add(scroll);
        await driver.StartAsync();
        FrameSnapshot initial = await driver.CaptureAsync();
        Assert.AreEqual("█", initial[8, 4].Text);

        await driver.DispatchAsync(() => scroll.ScrollTo(5, 3));
        FrameSnapshot shifted = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.AreEqual(new CellRect(-5, -3, 58, 29), qr.Bounds);
        Assert.AreEqual("█", shifted[3, 1].Text);
        for (int y = 0; y < 7; y++)
            for (int x = 0; x < 17; x++)
                Assert.AreEqual(initial[x + 5, y + 3], shifted[x, y]);
        Assert.AreSame(qr, await driver.ReadAsync(() => scene.HitTest(new(21, 9))));
        Assert.AreNotSame(qr, await driver.ReadAsync(() => scene.HitTest(new(22, 9))));
        Assert.AreNotEqual(paper, shifted[22, 9].Background);

        QRCode encoded = qr.Symbol;
        await driver.DispatchAsync(() => scroll.Remove(qr));
        FrameSnapshot detached = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.AreNotEqual(paper, detached[3, 1].Background);
        Assert.AreNotSame(qr, await driver.ReadAsync(() => scene.HitTest(new(3, 1))));
        Assert.IsFalse(qr.IsDisposed);
        await driver.DispatchAsync(() => scroll.Add(qr));
        FrameSnapshot reattached = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.AreEqual(initial[8, 4], reattached[8, 4]);
        Assert.AreSame(qr, await driver.ReadAsync(() => scene.HitTest(new(8, 4))));
        Assert.AreSame(encoded, qr.Symbol);
    }

    [TestMethod]
    public async Task LargeAdmissibleSymbolPresentsEveryModuleWithPackedColorIntent()
    {
        const int scale = 46, border = 4, extent = 29 * scale, height = extent / 2;
        // The initial terminal stream is also larger than the default 1 MiB output queue.
        await using HostedRuntimeDriver driver = new(extent, height, recordHistory: false,
            sessionOptions: new() { MaxBytes = 8 * 1024 * 1024, ChunkSize = 256 * 1024, OutputReadCapacity = 256 * 1024 });
        RenderContext scene = driver.Host.Context;
        Color ink = Color.FromIndex(17), paper = Color.DefaultBackground(Color.White);
        QRCodeRenderable qr = new(scene, "LARGE QR") { Scale = scale, ForegroundColor = ink, BackgroundColor = paper };
        scene.Root.Add(qr);
        await driver.StartAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual(new CellRect(0, 0, extent, height), qr.Bounds);
        QRCode code = qr.Symbol;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < extent; x++)
        {
            int moduleX = x / scale - border, moduleY = y * 2 / scale - border;
            bool dark = (uint)moduleX < code.Size && (uint)moduleY < code.Size && code.GetModule(moduleX, moduleY);
            Cell cell = frame[x, y];
            if (cell.Text != (dark ? "█" : " ") || cell.Foreground != ink || cell.Background != paper)
                Assert.Fail($"Unexpected cell at ({x},{y}): {cell}.");
        }
    }

    [TestMethod]
    [DataRow(87)]
    [DataRow(1)]
    public async Task BatchedRunsMatchNativeCellBlendingForTranslucentPackedColors(int width)
    {
        const int scale = 3, border = 4, height = 44;
        await using HostedRuntimeDriver driver = new(width * 2, height);
        RenderContext scene = driver.Host.Context;
        scene.Root.Layout = scene.Root.Layout with { FlexDirection = FlexDirection.Row };
        Color ink = Color.FromIndex(17, Color.Rgb(12, 18, 24, 180));
        Color paper = Color.DefaultBackground(Color.Rgb(251, 240, 225, 150));
        LayoutOptions layout = new() { Width = width, Height = height };
        QRCodeRenderable qr = new(scene, "OPENTUI")
        {
            Scale = scale, Fit = QRCodeFitMode.None, Layout = layout, Opacity = 0.65f,
            ForegroundColor = ink, BackgroundColor = paper,
        };
        QRCode code = qr.Symbol;
        BoxRenderable reference = new(scene) { Layout = layout, Opacity = qr.Opacity };
        reference.AfterRender += (_, surface) =>
        {
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                bool top = Dark(x, 2 * y), bottom = Dark(x, 2 * y + 1);
                surface.SetCellWithAlphaBlending(surface.Bounds.X + x, surface.Bounds.Y + y,
                    new Rune(top ? (bottom ? '█' : '▀') : (bottom ? '▄' : ' ')), ink, paper);
            }
        };
        scene.Root.Add(qr);
        scene.Root.Add(reference);
        await driver.StartAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                if (frame[x, y] != frame[x + width, y]) Assert.Fail($"Batched drawing differs at ({x},{y}).");

        bool Dark(int x, int y)
        {
            int mx = x / scale - border, my = y / scale - border;
            return (uint)mx < code.Size && (uint)my < code.Size && code.GetModule(mx, my);
        }
    }

    [TestMethod]
    public async Task InvalidPackedColorsPreserveTheAcceptedPaint()
    {
        await using HostedRuntimeDriver driver = new(40, 20);
        RenderContext scene = driver.Host.Context;
        Color ink = Color.FromIndex(4), paper = Color.DefaultBackground(Color.White), label = Color.Rgb(250, 210, 190);
        QRCodeRenderable qr = new(scene, "OPENTUI")
        {
            ForegroundColor = ink, BackgroundColor = paper, FallbackColor = label, FallbackContent = "Small",
        };
        scene.Root.Add(qr);
        await driver.StartAsync();

        await driver.DispatchAsync(() =>
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => qr.ForegroundColor = new(0, 0x0300, 0, 255));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => qr.BackgroundColor = new(0x0100, 0, 0, 255));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => qr.FallbackColor = new(0, 0, 0, 0x0100));
            Assert.AreEqual(ink, qr.ForegroundColor);
            Assert.AreEqual(paper, qr.BackgroundColor);
            Assert.AreEqual(label, qr.FallbackColor);
        });
        FrameSnapshot frame = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.AreEqual(ink, frame[4, 2].Foreground);
        Assert.AreEqual(paper, frame[4, 2].Background);
        await driver.ResizeAsync(20, 10);
        frame = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.AreEqual("Small", frame.GetText(0, 0, 5));
        Assert.AreEqual(label, frame[0, 0].Foreground);
    }

    [TestMethod]
    public async Task SynchronousSchedulingCanMeasureUpdatedIntrinsicSize()
    {
        await using HostedRuntimeDriver driver = new(80, 42);
        RenderContext scene = driver.Host.Context;
        QRCodeRenderable qr = new(scene, "OPENTUI") { Layout = new() { AlignSelf = Align.FlexStart, FlexShrink = 0 } };
        BoxRenderable parent = new(scene) { Layout = new() { Width = 80, Height = 42 } };
        parent.Add(qr);
        scene.Root.Add(parent);
        await driver.StartAsync();

        await Observe(() => qr.Scale = 2, 58, 29);
        await Observe(() => qr.QuietZone = 5, 62, 31);
        await Observe(() => qr.EncodeOptions = new() { MinVersion = 3, MaxVersion = 3 }, 78, 39);
        await driver.DispatchAsync(() => parent.Layout = parent.Layout with { Width = 20 });
        await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        await Observe(() => qr.FallbackContent = "Resize for QR", 13, 1);
        await Observe(() => qr.Fit = QRCodeFitMode.None, 78, 39);
        await Observe(() => qr.Content = "UPDATED", 78, 39, "UPDATED");

        async Task Observe(Action change, int width, int height, string content = "OPENTUI")
        {
            await driver.DispatchAsync(() =>
            {
                bool measured = false;
                driver.Clock.BeforeTimestamp = () =>
                {
                    driver.Clock.BeforeTimestamp = null;
                    scene.MeasureLayout();
                    Assert.AreEqual((float)width, qr.GetLayout(LayoutObservation.Yoga).Local.Width);
                    Assert.AreEqual((float)height, qr.GetLayout(LayoutObservation.Yoga).Local.Height);
                    Assert.AreEqual(content, qr.Content);
                    measured = true;
                };
                try { change(); }
                finally { driver.Clock.BeforeTimestamp = null; }
                Assert.IsTrue(measured, "The invalidation should synchronously reach the host clock.");
            });
            await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
            Assert.AreEqual(new CellRect(0, 0, width, height), qr.Bounds);
        }
    }
}
