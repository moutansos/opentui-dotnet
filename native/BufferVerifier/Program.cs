using Bbt.OpenTui;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;
using static Bbt.OpenTui.Interop.NativeConstants;

internal static class Program
{
    private static int assertions;
    private static void Check(bool value, string message)
    {
        assertions++;
        if (!value) throw new InvalidOperationException(message);
    }
    private static void Equal<T>(T expected, T actual, string message) => Check(EqualityComparer<T>.Default.Equals(expected, actual), $"{message}: expected {expected}, got {actual}");
    private static T Throws<T>(Action action) where T : Exception
    {
        try { action(); } catch (T error) { assertions++; return error; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    private static int Main(string[] args)
    {
        try
        {
            if (args.Contains("--observe")) { Observe(); return 0; }
            OriginalBufferTests();
            Golden();
            ReviewedUnicode();
            CompositionAndColors();
            TextBoundsAndGeometry();
            StacksAndResize();
            CaptureLifetimesAndFailures();
            FullAttributesAndImages();
            HarnessAtomicityAndPhase();
            Console.WriteLine($"Standalone production buffers/harness: {assertions} assertions passed (not full library compatibility).");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    // Complete behavior mirror of existing BufferTests; its original assertions remain in place.
    private static void OriginalBufferTests()
    {
        using (BufferHarness harness = new(20, 4))
        {
            Color color = Color.Rgb(12, 34, 56, 178);
            FrameSnapshot frame = harness.Draw(b => { b.Clear(Color.Black); b.DrawText("Hello", 1, 1, color, attributes: TextAttributes.Bold); });
            Equal("Hello", frame.GetText(1, 1, 5), "text"); Equal(color, frame[1, 1].Foreground, "exact foreground");
            Equal(TextAttributes.Bold, frame[1, 1].Attributes, "style"); Equal(Color.Black, frame[0, 0].Background, "background");
            Equal(new string(' ', 20), frame.GetText(0, 0, 20), "spaces");
        }
        using (BufferHarness harness = new(16, 2))
        {
            FrameSnapshot frame = harness.Draw(b => { b.Clear(Color.Black); b.DrawText("e\u0301界👩‍💻!", 0, 0, Color.White); });
            Equal("e\u0301", frame[0, 0].Text, "combining"); Equal("界", frame[1, 0].Text, "CJK");
            Check(frame[2, 0].IsContinuation, "CJK continuation"); Equal("👩‍💻", frame[3, 0].Text, "ZWJ");
            Check(frame[4, 0].IsContinuation, "ZWJ continuation"); Equal("!", frame[5, 0].Text, "following scalar");
            Equal("e\u0301界👩‍💻!", frame.GetText(0, 0, 6), "native boundaries"); Equal("", frame[4, 0].Text, "empty continuation");
        }
        {
            BufferHarness harness = new(8, 2);
            FrameSnapshot before = harness.Draw(b => { b.Clear(Color.Black); b.DrawText("old界", 0, 0, Color.White); });
            FrameSnapshot after = harness.Draw(b => b.DrawText("new", 0, 0, Color.White));
            Equal(3, before.Diff(after).Count, "cell diff"); Check(before.Diff(after)[0].StartsWith("(0,0)", StringComparison.Ordinal), "diff coordinates");
            harness.Buffer.Resize(2, 1); harness.Dispose();
            Equal("old界", before.GetText(0, 0, 5), "snapshot before"); Equal("new界", after.GetText(0, 0, 5), "snapshot after");
            Throws<ObjectDisposedException>(() => harness.Buffer.Clear(Color.Black)); Check(before.Serialize().Contains("NativeVersion", StringComparison.Ordinal), "metadata serialization");
        }
        using ResourceContext owner = new();
        using (OptimizedBuffer source = new(owner, 6, 3))
        using (OptimizedBuffer target = new(owner, 8, 4))
        {
            source.Clear(Color.Black); source.DrawBox(0, 0, 6, 3, Color.White, Color.Black);
            Equal("┌────┐", source.Capture().GetText(0, 0, 6), "box");
            target.Clear(Color.Black); target.Compose(source, 1, 1);
            Equal(" ┌────┐ ", target.Capture().GetText(0, 1, 8), "compose");
            target.PushClip(2, 2, 2, 1); target.DrawText("abcdef", 0, 2, Color.White); target.PopClip();
            Equal("cd", target.Capture().GetText(2, 2, 2), "clip"); Equal("│", target.Capture()[1, 2].Text, "outside clip");
            target.PushOpacity(0.5f); target.FillRect(0, 0, 1, 1, Color.White); target.PopOpacity();
            Check(target.Capture()[0, 0].Background.Red is >= 127 and <= 128, "opacity");
        }
        for (int i = 0; i < 100; i++)
        {
            using OptimizedBuffer b = new(owner, 2, 1); b.Clear(Color.Black); b.DrawText("界", 1, 0, Color.White);
            CellFrame frame = b.Capture(); Check(!frame[0, 0].IsContinuation, "wide edge"); Equal(2, frame.Width, "width");
        }
        Throws<ArgumentOutOfRangeException>(() => new OptimizedBuffer(owner, 0, 1));
    }

    private static FrameSnapshot GoldenActual()
    {
        using BufferHarness harness = new(4, 1);
        return harness.Draw(b => { b.Clear(Color.Black); b.DrawText("A", 0, 0, Color.White, attributes: TextAttributes.Bold); b.DrawText("界", 1, 0, Color.White); });
    }
    private static void Golden()
    {
        FrameSnapshot actual = GoldenActual();
        FrameSnapshot reference = FrameSnapshot.Deserialize(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Snapshots/unicode.json")));
        FrameSnapshot expected = new(new CellFrame(reference.Width, reference.Height, reference.Cells.ToArray(), reference.NativeVersion,
            NativeRuntime.HostRid, reference.WidthMethod));
        Equal(0, expected.Diff(actual).Count, string.Join("\n", expected.Diff(actual)));
        Equal(0, actual.Diff(FrameSnapshot.Deserialize(actual.Serialize())).Count, "JSON roundtrip");
        Equal("0.8.4", actual.NativeVersion, "captured native version"); Equal(NativeRuntime.HostRid, actual.Rid, "captured RID");
        Equal(1, actual.Diff(FrameSnapshot.Deserialize(actual.Serialize().Replace("0.8.4", "0.5.11", StringComparison.Ordinal))).Count, "old provenance cannot pass");
        using BufferHarness otherMethod = new(4, 1, WidthMethod.NoZwj);
        FrameSnapshot other = otherMethod.Draw(b => b.Clear(Color.Black));
        Equal(WidthMethod.NoZwj, other.WidthMethod, "actual width method");
        Check(other.Diff(FrameSnapshot.Deserialize(other.Serialize().Replace("NoZwj", "Unicode", StringComparison.Ordinal))).Any(d => d.StartsWith("WidthMethod:", StringComparison.Ordinal)), "width metadata participates in diff");
        Check(actual.Diff(FrameSnapshot.Deserialize(actual.Serialize().Replace(actual.Rid, "other-rid", StringComparison.Ordinal))).Any(d => d.StartsWith("Rid:", StringComparison.Ordinal)), "RID metadata participates in diff");
    }

    private static void CompositionAndColors()
    {
        using ResourceContext owner = new(); using ResourceContext foreignOwner = new();
        using OptimizedBuffer target = new(owner, 6, 2), source = new(owner, 3, 1), foreign = new(foreignOwner, 1, 1);
        source.Clear(Color.Black); source.DrawText("é界", 0, 0, Color.White); target.Clear(Color.Black); target.Compose(source, 0, 0);
        Equal("é界   ", target.GetText().Substring(0, 6), "same-owner pooled composition");
        string before = target.GetText();
        FrameSnapshot unchanged = new(target.Capture());
        Throws<ArgumentException>(() => target.Compose(target, 0, 0)); Equal(before, target.GetText(), "self rejection before mutation");
        Equal(0, unchanged.Diff(new(target.Capture())).Count, "self rejection preserves every cell field");
        Equal(NativeHandleFailure.WrongContext, Throws<NativeHandleException>(() => target.Compose(foreign, 0, 0)).Failure, "foreign owner rejection");
        Equal(before, target.GetText(), "foreign rejection before mutation");
        Equal(0, unchanged.Diff(new(target.Capture())).Count, "foreign rejection preserves every cell field");
        source.Dispose(); Throws<ObjectDisposedException>(() => target.Compose(source, 0, 0)); Equal(before, target.GetText(), "disposed source rejection");
        Equal(0, unchanged.Diff(new(target.Capture())).Count, "disposed source preserves every cell field");
        using OptimizedBuffer crop = new(owner, 4, 1); crop.Clear(Color.Black); crop.DrawText("abcd", 0, 0, Color.White);
        target.Clear(Color.Black); target.Compose(crop, 0, 0, sourceX: 1); Equal("bcd   ", target.Capture().GetText(0, 0, 6), "omitted extents mean remaining");
        target.Clear(Color.Black); target.Compose(crop, 0, 0, sourceWidth: 0); Equal(new string(' ', 12), target.GetText(), "explicit zero width");
        target.Compose(crop, 0, 0, sourceHeight: 0); Equal(new string(' ', 12), target.GetText(), "explicit zero height");

        Color indexed = new(0x072a, 0x0133, 0x0044, 0x00ff), terminalDefault = new(0x0011, 0x0222, 0x0033, 0x00ff);
        crop.Clear(terminalDefault); crop.DrawText("X", 0, 0, indexed);
        target.Clear(Color.Black); target.Compose(crop, 0, 0);
        Equal(indexed, target.Capture()[0, 0].Foreground, "palette slot/intent survives native draw/compose/capture");
        Equal(terminalDefault, target.Capture()[0, 0].Background, "default intent survives");
        FrameSnapshot packed = new(target.Capture()); Equal(0, packed.Diff(FrameSnapshot.Deserialize(packed.Serialize())).Count, "all packed words roundtrip");
        before = target.GetText();
        foreach (Color invalid in new[] { new Color(0x0100, 0, 0, 255), new Color(0, 0x0300, 0, 255), new Color(0, 0, 0x0100, 255), new Color(0, 0, 0, 0x01ff) })
        {
            Throws<NativeException>(() => target.DrawText("!", 0, 0, invalid)); Equal(before, target.GetText(), "invalid metadata unchanged");
        }
        Throws<NativeException>(() => target.DrawText("!", 0, 0, Color.White, attributes: (TextAttributes)0x100));
        Equal(before, target.GetText(), "link bits not accepted as direct draw styles");

        using OptimizedBuffer opaqueSource = new(owner, 1, 1), alphaSource = new(owner, 1, 1, respectAlpha: true);
        Color translucent = Color.Rgb(200, 100, 50, 128);
        opaqueSource.Clear(translucent); alphaSource.Clear(translucent);
        target.Clear(Color.Black); target.Compose(opaqueSource, 0, 0);
        Equal(translucent, target.Capture()[0, 0].Background, "non-alpha SOURCE copies translucent cells");
        target.Clear(Color.Black); target.Compose(alphaSource, 0, 0);
        Color blended = target.Capture()[0, 0].Background;
        Check(blended.Red is >= 100 and <= 101 && blended.Alpha == 255, "alpha SOURCE blends into opaque destination");
    }

    private static void ReviewedUnicode()
    {
        using BufferHarness harness = new(26, 1);
        FrameSnapshot frame = harness.Draw(b => { b.Clear(Color.Black); b.DrawText("‼‼︎‼️☢☢︎☢️🖥🖥︎🖥️🗑🗑︎🗑️界é👩‍💻👨‍👩‍👧‍👦", 0, 0, Color.White); });
        // Manually reviewed --observe output, exact locked 0.8.4. No automatic expected-file writer.
        string[] text = ["‼", "‼︎", "‼️", "", "☢", "☢︎", "☢️", "", "🖥", "🖥︎", "🖥️", "", "🗑", "🗑︎", "🗑️", "", "界", "", "é", "👩‍💻", "", "👨‍👩‍👧‍👦", "", " ", " ", " "];
        for (int i = 0; i < text.Length; i++)
        {
            Equal(text[i], frame[i, 0].Text, "reviewed Unicode cell " + i);
            Equal(text[i].Length == 0, frame[i, 0].IsContinuation, "reviewed Unicode continuation " + i);
            Equal(Color.White, frame[i, 0].Foreground, "reviewed Unicode fg " + i);
            Equal(Color.Black, frame[i, 0].Background, "reviewed Unicode bg " + i);
            Equal(TextAttributes.None, frame[i, 0].Attributes, "reviewed Unicode style " + i);
        }
        string eight = string.Join("‍", Enumerable.Repeat("👩", 8));
        string nine = string.Join("‍", Enumerable.Repeat("👩", 9));
        foreach (WidthMethod method in Enum.GetValues<WidthMethod>())
        {
            using BufferHarness wide = new(40, 1, method);
            FrameSnapshot frame8 = wide.Draw(b => { b.Clear(Color.Black); b.DrawText(eight + "X", 0, 0, Color.White); });
            if (method == WidthMethod.WcWidth)
            {
                Equal(eight, frame8[0, 0].Text, "native 16-cell cluster resolved whole");
                for (int i = 1; i < 16; i++) { Equal("", frame8[i, 0].Text, "16-cell continuation text"); Check(frame8[i, 0].IsContinuation, "16-cell continuation tag"); }
            }
            else if (method == WidthMethod.NoZwj)
            {
                for (int i = 0; i < 8; i++)
                {
                    Equal(i == 7 ? "👩" : "👩‍", frame8[i * 2, 0].Text, "native NoZwj segmentation");
                    Check(frame8[i * 2 + 1, 0].IsContinuation, "NoZwj wide scalar continuation");
                }
            }
            else { Equal(eight, frame8[0, 0].Text, "Unicode cluster"); Check(frame8[1, 0].IsContinuation, "Unicode cluster continuation"); }
            Equal("X", frame8[method is WidthMethod.WcWidth or WidthMethod.NoZwj ? 16 : 2, 0].Text, "explicit width method honored");
            FrameSnapshot frame9 = wide.Draw(b => { b.Clear(Color.Black); b.DrawText(nine + "X", 0, 0, Color.White); });
            if (method == WidthMethod.WcWidth)
                for (int i = 0; i < 18; i++) { Equal(" ", frame9[i, 0].Text, "over-16-cell cluster falls back to spaces of native width"); Check(!frame9[i, 0].IsContinuation, "fallback spaces are ordinary cells"); }
            Equal("X", frame9[method is WidthMethod.WcWidth or WidthMethod.NoZwj ? 18 : 2, 0].Text, "over-16 native width remains authoritative");
            Equal(method, frame9.WidthMethod, "capture records width method");
        }
    }

    private static void TextBoundsAndGeometry()
    {
        using ResourceContext owner = new(); using OptimizedBuffer b = new(owner, 12, 3);
        string exact = new('a', 65536), over = exact + "b";
        b.Clear(Color.Black); b.DrawText(exact, 0, 0, Color.White); Equal(new string('a', 12), b.Capture().GetText(0, 0, 12), "exact UTF8 limit accepted");
        string before = b.GetText();
        Check(Throws<ArgumentException>(() => b.DrawText(over, 0, 0, Color.White)).Message.Contains("65,536", StringComparison.Ordinal), "clear byte limit error");
        Equal(before, b.GetText(), "oversize text leaves cells unchanged");
        b.DrawText(new string('界', 21845) + "a", 0, 0, Color.White); // 65,536 bytes, not UTF-16 code units.
        before = b.GetText(); Throws<ArgumentException>(() => b.DrawText(new string('界', 21846), 0, 0, Color.White)); Equal(before, b.GetText(), "multibyte limit");
        foreach (bool top in new[] { true, false })
        {
            b.DrawBox(0, 0, 12, 3, new BoxDrawingOptions { Border = BorderSides.All, Title = top ? exact : "top", BottomTitle = top ? "bottom" : exact });
            before = b.GetText();
            Throws<ArgumentException>(() => b.DrawBox(0, 0, 12, 3, new BoxDrawingOptions { Border = BorderSides.All, Title = top ? over : exact, BottomTitle = top ? exact : over }));
            Equal(before, b.GetText(), top ? "oversize top atomic" : "oversize bottom atomic");
        }
        b.Clear(Color.Black); b.DrawText("\ud800", 0, 0, Color.White); Equal("�", b.Capture()[0, 0].Text, "unpaired surrogate replacement");
        b.Clear(Color.Black); b.DrawText("abc", -1, 0, Color.White); Equal("bc", b.Capture().GetText(0, 0, 2), "negative origin native clipping");
        b.Clear(Color.Black); b.DrawText("界X", -1, 0, Color.White); Equal(" X", b.Capture().GetText(0, 0, 2), "left-partial wide glyph skipped whole");
        b.DrawText("offscreen", 0, -1, Color.White); Equal(" X", b.Capture().GetText(0, 0, 2), "negative y clipped");
        b.Clear(Color.Black); b.PushClip(1, 0, 1, 1); b.DrawText("界X", 0, 0, Color.White); b.PopClip(); Equal("  ", b.Capture().GetText(0, 0, 2), "partial wide glyph under clip omitted");
        b.Clear(Color.Black); b.FillRect(-1, -1, 2, 2, Color.White); Equal(Color.White, b.Capture()[0, 0].Background, "signed fill");
        before = b.GetText(); b.FillRect(0, 0, 0, 1, Color.White); b.DrawBox(0, 0, 0, 1, Color.White, Color.White); Equal(before, b.GetText(), "zero rect no-op");
        Throws<ArgumentOutOfRangeException>(() => b.FillRect(0, 0, -1, 1, Color.White));
        b.Clear(Color.Black); b.DrawText("a\tB\u0000\u001f\u007f\u0085C", 0, 0, Color.White); Equal("a  BC", b.Capture().GetText(0, 0, 5), "native two-cell tab and zero-cell controls");
        b.Clear(Color.Black); b.DrawText("\u0301X", 0, 0, Color.White); Equal("X", b.Capture()[0, 0].Text, "zero-width-only cluster omitted");
        b.Clear(Color.Black); b.DrawText("a" + new string('\u0301', 65) + "X", 0, 0, Color.White); Equal(" X", b.Capture().GetText(0, 0, 2), "over-128-byte cluster becomes width-preserving space");
        b.Clear(Color.Rgb(1, 2, 3)); b.DrawText("N", 0, 0, Color.White); Equal(Color.Rgb(1, 2, 3), b.Capture()[0, 0].Background, "omitted background preserves destination");
        b.DrawText("T", 1, 0, Color.White, Color.Transparent); Equal(Color.Rgb(1, 2, 3), b.Capture()[1, 0].Background, "native transparent background blends over existing opaque color");
        b.Clear(Color.Rgb(100, 40, 20, 128)); b.DrawText("N", 0, 0, Color.White); b.DrawText("T", 1, 0, Color.White, Color.Transparent);
        Check(b.Capture()[0, 0].Background != b.Capture()[1, 0].Background, "missing background and explicit transparent remain distinct native inputs");
        BoxStyles(b);
    }

    private static void BoxStyles(OptimizedBuffer b)
    {
        foreach ((BorderStyle style, string top) in new[] { (BorderStyle.Single, "┌───┐"), (BorderStyle.Double, "╔═══╗"), (BorderStyle.Rounded, "╭───╮"), (BorderStyle.Heavy, "┏━━━┓") })
        {
            b.Clear(Color.Black); b.DrawBox(0, 0, 5, 3, new BoxDrawingOptions { Border = BorderSides.All, BorderStyle = style });
            Equal(top, b.Capture().GetText(0, 0, 5), "11-scalar border style " + style);
        }
        b.Clear(Color.Black); b.DrawBox(0, 0, 7, 3, new BoxDrawingOptions { Border = BorderSides.All, BorderColor = Color.Rgb(8, 9, 10), Title = "T", TitleAlignment = TitleAlignment.Center, BottomTitle = "B", BottomTitleAlignment = TitleAlignment.Right });
        Equal("┌──T──┐", b.Capture().GetText(0, 0, 7), "center top title");
        Equal("└───B─┘", b.Capture().GetText(0, 2, 7), "right bottom title with native one-cell inset");
        Equal(Color.Rgb(8, 9, 10), b.Capture()[3, 0].Foreground, "title color fallback");
        b.Clear(Color.Black); b.DrawBox(-1, 0, 4, 3, new BoxDrawingOptions { Border = BorderSides.Right | BorderSides.Top, ShouldFill = false });
        Equal("──┐", b.Capture().GetText(0, 0, 3), "signed box/sides");
    }

    private static void StacksAndResize()
    {
        using ResourceContext owner = new(new ResourceContextOptions { RenderCellsMax = 64 });
        using OptimizedBuffer b = new(owner, 4, 2);
        Throws<NativeException>(() => new OptimizedBuffer(owner, 65, 1));
        Throws<ArgumentOutOfRangeException>(() => new OptimizedBuffer(owner, 1, 1, widthMethod: (WidthMethod)99));
        b.Clear(Color.Black); b.PushClip(1, 0, 2, 1); b.PushClip(0, 0, 0, 1); b.DrawText("xxxx", 0, 0, Color.White);
        Equal("    ", b.Capture().GetText(0, 0, 4), "empty clip pushes real empty entry");
        b.PopClip(); b.DrawText("abcd", 0, 0, Color.White); Equal(" bc ", b.Capture().GetText(0, 0, 4), "empty pop preserves prior clip"); b.PopClip(); b.PopClip();
        b.PushOpacity(0.5f); b.PushOpacity(0.5f); Equal(0.25f, b.Opacity, "nested multiply"); b.PopOpacity(); Equal(0.5f, b.Opacity, "nested pop"); b.PopOpacity(); b.PopOpacity(); Equal(1f, b.Opacity, "underflow no-op");
        b.PushOpacity(2); Equal(1f, b.Opacity, "native high clamp"); b.PopOpacity(); b.PushOpacity(-1); Equal(0f, b.Opacity, "native low clamp"); b.PopOpacity();
        Throws<ArgumentOutOfRangeException>(() => b.PushOpacity(float.NaN)); Throws<ArgumentOutOfRangeException>(() => b.PushOpacity(float.PositiveInfinity));
        for (int i = 0; i < 256; i++) { b.PushClip(0, 0, 4, 2); b.PushOpacity(1); }
        Throws<NativeException>(() => b.PushClip(0, 0, 0, 0)); Throws<NativeException>(() => b.PushOpacity(0)); Equal(1f, b.Opacity, "failed opacity push unchanged");
        Throws<NativeException>(() => b.WithClip(0, 0, 1, 1, _ => throw new Exception("must not run")));
        b.PopClip(); b.PushClip(0, 0, 4, 2); // Failure did not pop an existing entry: still reaches 256.
        Throws<NativeException>(() => b.PushClip(0, 0, 4, 2)); b.ClearClips(); b.ClearOpacity();
        Throws<InvalidOperationException>(() => b.WithOpacity(0.5f, _ => throw new InvalidOperationException("primary"))); Equal(1f, b.Opacity, "exception-safe opacity scope");
        Throws<InvalidOperationException>(() => b.WithClip(0, 0, 0, 0, _ => throw new InvalidOperationException("primary")));
        b.Clear(Color.Black); b.DrawText("X", 0, 0, Color.White); Equal("X", b.Capture()[0, 0].Text, "exception-safe clip scope");
        b.PushClip(1, 0, 1, 1); b.PushOpacity(0.5f); b.Clear(Color.White);
        Equal(Color.White, b.Capture()[0, 1].Background, "clear ignores stacks"); Equal(0.5f, b.Opacity, "clear does not reset opacity");
        b.Resize(4, 2); Equal(Color.White, b.Capture()[0, 1].Background, "same-size resize preserves cells");
        string before = b.GetText(); FrameSnapshot accepted = new(b.Capture());
        Throws<NativeException>(() => b.Resize(65, 1)); Equal(4, b.Width, "failed resize width"); Equal(2, b.Height, "failed resize height"); Equal(before, b.GetText(), "failed resize cells");
        Equal(0, accepted.Diff(new(b.Capture())).Count, "failed resize preserves complete colors/attributes/cells");
        Throws<OverflowException>(() => b.Resize(int.MaxValue, 2)); Throws<ArgumentOutOfRangeException>(() => b.Resize(0, 2));
        b.Resize(5, 2); Equal(5, b.Width, "accepted size updated"); Equal(Color.Black, b.Capture()[0, 0].Background, "size change clears opaque black");
        Equal(0.5f, b.Opacity, "resize keeps opacity"); b.FillRect(0, 0, 5, 2, Color.White);
        Equal(Color.Black, b.Capture()[0, 0].Background, "resize keeps clip"); Check(b.Capture()[1, 0].Background.Red is >= 127 and <= 128, "resize keeps both stacks");
        b.ClearClips(); b.ClearOpacity();
        using OptimizedBuffer doomed = new(owner, 1, 1);
        AggregateException both = Throws<AggregateException>(() => doomed.WithOpacity(0.5f, buffer => { buffer.Dispose(); throw new InvalidOperationException("drawing failed"); }));
        Check(both.InnerExceptions[0] is InvalidOperationException && both.InnerExceptions[1] is ObjectDisposedException, "scope preserves primary AND cleanup");
    }

    private static void CaptureLifetimesAndFailures()
    {
        ResourceContext owner = new(new ResourceContextOptions { ObjectCapacity = 1 });
        OptimizedBuffer b = new(owner, 4, 2);
        b.Clear(Color.Black); b.DrawText("界", 0, 0, Color.White);
        Equal("界      ", b.GetText(), "GetText exact spaces/no separators");
        Equal("界  \n    \n", b.GetText(true), "GetText separators include final LF");
        Equal("界  \n    ", b.Capture().ToPlainText(), "frame no final LF");
        CellFrame saved = b.Capture();
        for (int i = 0; i < 4200; i++) _ = b.Capture();
        b.Use(NativeOperation.Mutation, (state, handle) =>
        {
            Throws<InvalidOperationException>(() => BufferCapture.Copy(state, handle, WidthMethod.Unicode, BufferCaptureFault.AfterAcquire));
            AggregateException both = Throws<AggregateException>(() => BufferCapture.Copy(state, handle, WidthMethod.Unicode, BufferCaptureFault.ReleaseThenFail));
            Check(both.InnerExceptions[0] is InvalidOperationException && both.InnerExceptions[1] is NativeException, "capture preserves primary and real duplicate-release error");
            Equal(OT_STALE_HANDLE, ((NativeException)both.InnerExceptions[1]).Error.Status, "duplicate release is real native stale handle");
            return 0;
        });
        b.Resize(2, 1); b.Dispose(); owner.Dispose();
        Equal("界  \n    ", saved.ToPlainText(), "capture survives mutation, resize, child/owner destruction");
        Throws<ObjectDisposedException>(() => _ = b.Width); Throws<ObjectDisposedException>(() => b.Capture());
        Throws<ObjectDisposedException>(() => _ = b.WidthMethod);
        using ResourceContext staleOwner = new(); using OptimizedBuffer stale = new(staleOwner, 2, 1);
        stale.Use(NativeOperation.Mutation, (state, handle) =>
        {
            NativeException error = Throws<NativeException>(() => BufferCapture.Copy(state, handle, WidthMethod.Unicode, BufferCaptureFault.ResizeThenRead));
            Equal(OT_STALE_LEASE, error.Error.Status, "stale storage still released"); return 0;
        });
        staleOwner.Dispose(); // No BUSY lease remains after stale/faulted capture.
    }

    // Raw fixture resources only populate inputs not exposed by this slice (documents/images).
    // Drawing/capture assertions still use the actual production OptimizedBuffer and canonical owner.
    private sealed class Fixture(ResourceContext owner, NativeRegistration registration) : NativeResource(owner, registration)
    {
        internal static unsafe Fixture Document(ResourceContext owner) => owner.Native.CreateResource(NativeResourceKind.TextBuffer,
            (ot_context* context, ot_handle* result) =>
            {
                ot_edit_buffer_options options = ot_edit_buffer_options.Init(); options.width_method = OT_WIDTH_METHOD_UNICODE;
                return Native.ot_text_buffer_create(context, &options, result);
            }, registration => new Fixture(owner, registration));
        internal unsafe Fixture View() => Use(NativeOperation.Mutation, (_, document) =>
            ResourceContext.Native.CreateResource(NativeResourceKind.TextView, (ot_context* context, ot_handle* result) =>
            {
                ot_handle value = document;
                return Native.ot_text_buffer_view_create(context, &value, result);
            }, registration => new Fixture(ResourceContext, registration), owningDocument: document));
        internal static unsafe Fixture Image(ResourceContext owner) => owner.Native.CreateResource(NativeResourceKind.Image,
            (ot_context* context, ot_handle* result) =>
            {
                byte* pixels = stackalloc byte[4] { 200, 100, 50, 255 };
                return Native.ot_image_create_pixels(context, pixels, 4, 1, 1, 4, OT_IMAGE_RGBA8, OT_IMAGE_ALPHA_STRAIGHT, result);
            }, registration => new Fixture(owner, registration));
    }

    private static unsafe void FullAttributesAndImages()
    {
        using ResourceContext owner = new(); using OptimizedBuffer b = new(owner, 4, 1);
        using Fixture document = Fixture.Document(owner);
        document.Use(NativeOperation.Mutation, (state, handle) =>
        {
            ot_styled_text_chunk chunk = ot_styled_text_chunk.Init();
            chunk.byte_count = 3; chunk.flags = OT_SCENE_TEXT_LINK; chunk.attributes = (uint)TextAttributes.Bold;
            ReadOnlySpan<byte> url = "https://example.test/buffer-86"u8;
            chunk.link_byte_count = (uint)url.Length;
            fixed (byte* bytes = "界"u8) fixed (byte* urls = url)
                state.Check(Native.ot_text_buffer_set_styled_text(state.Pointer, &handle, bytes, 3, &chunk, 1, urls, (uint)url.Length), "linked text fixture");
            return 0;
        });
        using Fixture view = document.View();
        view.Use(NativeOperation.Mutation, (state, handle) =>
        {
            ot_editor_viewport viewport = ot_editor_viewport.Init(); viewport.width = 4; viewport.height = 1;
            state.Check(Native.ot_text_buffer_view_set_viewport(state.Pointer, &handle, &viewport, 0), "linked text fixture viewport");
            return 0;
        });
        b.Clear(Color.Black);
        b.Use(NativeOperation.Mutation, (state, handle) => view.Use(NativeOperation.Read, (_, source) =>
        {
            ot_handle target = handle;
            state.Check(Native.ot_buffer_draw_text_view(state.Pointer, &target, null, &source, 0, 0), "linked text fixture drawing"); return 0;
        }));
        CellFrame linked = b.Capture(); uint attributes = (uint)linked[0, 0].Attributes;
        Check(attributes > 255 && (attributes & 255) == 1, "capture preserves full u32 hyperlink attributes");
        Equal(attributes, (uint)linked[1, 0].Attributes, "continuation keeps full attributes");
        FrameSnapshot snapshot = new(linked); Equal(0, snapshot.Diff(FrameSnapshot.Deserialize(snapshot.Serialize())).Count, "full attribute JSON roundtrip");
        using OptimizedBuffer target = new(owner, 4, 1); target.Clear(Color.Black); target.Compose(b, 0, 0);
        Equal(attributes, (uint)target.Capture()[0, 0].Attributes, "native composition retains linked attributes");
        Throws<NativeException>(() => target.DrawText("x", 0, 0, Color.White, attributes: linked[0, 0].Attributes));

        using Fixture image = Fixture.Image(owner);
        b.Use(NativeOperation.Mutation, (state, handle) => image.Use(NativeOperation.Read, (_, source) =>
        {
            ot_handle destination = handle;
            ot_image_draw_options options = ot_image_draw_options.Init(); options.width = options.height = 1;
            options.pixel_width = options.pixel_height = 1; options.protocol = OT_IMAGE_PROTOCOL_KITTY;
            uint drawn = 0;
            state.Check(Native.ot_buffer_draw_image(state.Pointer, &destination, null, &source, &options, &drawn), "real image fixture drawing");
            Equal(1u, drawn, "image fixture accepted"); return 0;
        }));
        Cell imageCell = b.Capture()[0, 0];
        Check(imageCell.IsImage && !imageCell.IsContinuation, "capture reports the actual native image tag");
        Equal(" ", imageCell.Text, "unencoded native image cell resolves to space");
        Check(b.GetText().Length > 0, "GetText uses native image fallback");
        b.Dispose(); target.Dispose(); view.Dispose(); document.Dispose(); image.Dispose(); owner.Dispose();
        Equal("界", linked[0, 0].Text, "full attributed owned capture survives all resource/owner disposal");
    }

    private static void HarnessAtomicityAndPhase()
    {
        using BufferHarness harness = new(1, 1);
        using ManualResetEventSlim entered = new(), release = new();
        Task<FrameSnapshot> drawing = Task.Run(() => harness.Draw(buffer =>
        {
            Check(harness.Owner.CheckAccess(), "harness callback on canonical owner");
            buffer.Clear(Color.Black); buffer.DrawText("A", 0, 0, Color.White);
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("harness test release");
        }));
        Task follower;
        try
        {
            Check(entered.Wait(TimeSpan.FromSeconds(5)), "harness callback entered");
            follower = harness.Owner.InvokeAsync(() => harness.Buffer.DrawText("B", 0, 0, Color.White));
        }
        finally { release.Set(); }
        Equal("A", drawing.GetAwaiter().GetResult()[0, 0].Text, "capture cannot interleave after callback");
        follower.GetAwaiter().GetResult(); Equal("B", harness.Buffer.Capture()[0, 0].Text, "queued follower runs after atomic harness draw/capture");
        harness.Owner.Invoke(() =>
        {
            using var phase = harness.Owner.Native.State.EnterCallback(NativeCallbackPhase.Measure);
            Throws<InvalidOperationException>(() => harness.Buffer.Capture());
            Throws<InvalidOperationException>(() => harness.Buffer.GetText());
        });
        using ResourceContext owner = new(new ResourceContextOptions { ObjectCapacity = 1 }); using OptimizedBuffer first = new(owner, 1, 1);
        first.Use(NativeOperation.Read, (_, handle) => { Equal(0u, handle.slot, "full checked identity permits slot zero"); return 0; });
    }

    private static void Observe()
    {
        Console.WriteLine(GoldenActual().Serialize());
        using BufferHarness harness = new(80, 1);
        FrameSnapshot observed = harness.Draw(b => { b.Clear(Color.Black); b.DrawText("‼‼︎‼️☢☢︎☢️🖥🖥︎🖥️🗑🗑︎🗑️界é👩‍💻👨‍👩‍👧‍👦", 0, 0, Color.White); });
        for (int x = 0; x < 40; x++) Console.WriteLine($"{x}: [{observed[x, 0].Text}] continuation={observed[x, 0].IsContinuation}");
        foreach (WidthMethod method in Enum.GetValues<WidthMethod>())
        {
            using BufferHarness wide = new(40, 1, method);
            string cluster = string.Join("‍", Enumerable.Repeat("👩", 8));
            FrameSnapshot eight = wide.Draw(b => { b.Clear(Color.Black); b.DrawText(cluster + "X", 0, 0, Color.White); });
            Console.WriteLine($"{method} eight-person cluster: {string.Join("|", Enumerable.Range(0, 20).Select(x => eight[x, 0].IsContinuation ? "<cont>" : eight[x, 0].Text))}");
            cluster = string.Join("‍", Enumerable.Repeat("👩", 9));
            FrameSnapshot nine = wide.Draw(b => { b.Clear(Color.Black); b.DrawText(cluster + "X", 0, 0, Color.White); });
            Console.WriteLine($"{method} nine-person cluster: {string.Join("|", Enumerable.Range(0, 20).Select(x => nine[x, 0].IsContinuation ? "<cont>" : nine[x, 0].Text))}");
        }
    }
}
