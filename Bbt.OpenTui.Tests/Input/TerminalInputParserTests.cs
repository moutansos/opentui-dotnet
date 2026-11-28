using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Tests.Harness;

namespace Bbt.OpenTui.Tests.Input;

[TestClass]
public sealed class TerminalInputParserTests
{
    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    public void EverySplitAndSingleByteReadsProduceIdenticalKeysAndPaste(TerminalInputParserMode mode)
    {
        byte[] bytes = Encoding.UTF8.GetBytes("aA界e\u0301👩‍💻\t\r\n\x03\x00\x1c\x1b[1;6D\x1bOP\x1b[24~\x1b[Z\x1b界\x1b[200~multi\n界👩‍💻\x1b[201x\x1b[201~z");
        string[] expected = Parse(mode, bytes, bytes.Length);
        for (int split = 0; split <= bytes.Length; split++)
            CollectionAssert.AreEqual(expected, Parse(mode, bytes, split), $"Split at {split}");
        List<InputEventArgs> events = [];
        using InputParserHarness parser = new(mode, events);
        foreach (byte value in bytes) parser.Feed(new byte[] { value });
        parser.Complete();
        CollectionAssert.AreEqual(expected, events.Select(Describe).ToArray());
        Assert.AreEqual("multi\n界👩‍💻\x1b[201x", events.OfType<PasteEventArgs>().Single().Text);
        Assert.AreEqual("界", events.OfType<KeyEventArgs>().Single(key => key.Modifiers == KeyModifiers.Alt).Text);
        Assert.AreEqual("z", ((KeyEventArgs)events[^1]).Text);
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    public void LegacyKeysAndModifiersAreNormalizedWithoutInventingReleases(TerminalInputParserMode mode)
    {
        List<InputEventArgs> events = [];
        using InputParserHarness parser = new(mode, events);
        parser.Feed("A\x03\x1b\x03\x1b[1;6D\x1b[3~\x1bOH\x1b[Z\x1bOp\x1b[[A\x1b[5~\x1b[99~\x1b[2$\x1b[3^"u8);
        KeyEventArgs[] keys = events.OfType<KeyEventArgs>().ToArray();
        string[] names = ["a", "c", "c", "left", "delete", "home", "tab", "0", "f1", "pageup", "unknown", "insert", "delete"];
        if (mode == TerminalInputParserMode.Native)
        {
            Assert.AreEqual("\x1b[99~", Encoding.ASCII.GetString(events.OfType<TerminalReplyEventArgs>().Single().Bytes));
            names = names.Where(key => key != "unknown").ToArray();
        }
        CollectionAssert.AreEqual(names, keys.Select(key => key.Key).ToArray());
        Assert.AreEqual(KeyModifiers.Shift, keys[0].Modifiers);
        Assert.AreEqual("A", keys[0].Text);
        Assert.AreEqual(KeyModifiers.Control, keys[1].Modifiers);
        Assert.AreEqual(KeyModifiers.Control | KeyModifiers.Alt, keys[2].Modifiers);
        Assert.AreEqual(KeyModifiers.Control | KeyModifiers.Shift, keys[3].Modifiers);
        Assert.AreEqual(KeyModifiers.Shift, keys[6].Modifiers);
        Assert.AreEqual("0", keys[7].Text);
        Assert.AreEqual(KeyModifiers.Shift, keys[^2].Modifiers);
        Assert.AreEqual(KeyModifiers.Control, keys[^1].Modifiers);
        Assert.IsTrue(keys.All(key => key.Kind == KeyEventKind.Press && key.Protocol == InputProtocol.Legacy));
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    public void RxvtShiftArrowsRemainKeysAlongsideDeviceAttributeRepliesAtEverySplit(TerminalInputParserMode mode)
    {
        byte[] bytes = "\x1b[a\x1b[b\x1b[c\x1b[d\x1b[0c\x1b[?1;2c"u8.ToArray();
        for (int split = 0; split <= bytes.Length; split++)
        {
            List<InputEventArgs> events = [];
            using InputParserHarness parser = new(mode, events);
            parser.Feed(bytes.AsSpan(0, split));
            parser.Feed(bytes.AsSpan(split));
            parser.Complete();
            KeyEventArgs[] keys = events.OfType<KeyEventArgs>().ToArray();
            Assert.IsInstanceOfType<TerminalReplyEventArgs>(events[^1]);
            CollectionAssert.AreEqual(new[] { "up", "down", "right", "left" }, keys.Select(key => key.Key).ToArray(), $"Split at {split}");
            Assert.IsTrue(keys.All(key => key.Modifiers == KeyModifiers.Shift));
        }
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    public void TimeoutAndEofResolveEscapeAndIncompleteSequencesDeterministically(TerminalInputParserMode mode)
    {
        foreach (bool eof in new[] { false, true })
        {
            List<InputEventArgs> events = [];
            using InputParserHarness parser = new(mode, events);
            parser.Feed("\x1b"u8);
            Assert.AreEqual(0, events.Count);
            if (eof) parser.Complete(); else parser.ExpireEscape();
            Assert.AreEqual("escape", ((KeyEventArgs)events.Single()).Key);
            events.Clear();
            parser.Feed("\x1b[1;"u8);
            if (eof) parser.Complete(); else parser.ExpireEscape();
            if (!eof && mode == TerminalInputParserMode.Native)
                Assert.AreEqual("\x1b[1;", Encoding.ASCII.GetString(((TerminalReplyEventArgs)events.Single()).Bytes));
            else CollectionAssert.AreEqual(new[] { "escape", "[", "1", ";" }, events.Cast<KeyEventArgs>().Select(key => key.Key).ToArray());
        }
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    public void IncompleteUtf8DoesNotTimeOutOrSplitAndEofReplacesIt(TerminalInputParserMode mode)
    {
        List<InputEventArgs> events = [];
        using InputParserHarness parser = new(mode, events);
        parser.Feed(new byte[] { 0xf0, 0x9f });
        parser.ExpireEscape();
        Assert.AreEqual(0, events.Count);
        parser.Feed(new byte[] { 0x98, 0x80 });
        Assert.AreEqual("😀", ((KeyEventArgs)events.Single()).Text);
        parser.Feed(new byte[] { 0xe7, 0x95 });
        parser.Complete();
        Assert.AreEqual("�", ((KeyEventArgs)events[1]).Text);
        CollectionAssert.AreEqual(new byte[] { 0xe7, 0x95 }, ((KeyEventArgs)events[1]).RawBytes.ToArray());
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    public void MalformedUtf8AndTruncatedPastePreserveRawBytesWithoutSyntheticKeys(TerminalInputParserMode mode)
    {
        byte[] malformed = [0xf0, 0x28, 0x8c, 0xbc, 0xe7, 0x95];
        string[] expected = Parse(mode, malformed, malformed.Length);
        for (int split = 0; split <= malformed.Length; split++)
            CollectionAssert.AreEqual(expected, Parse(mode, malformed, split));
        Assert.IsTrue(expected[0].StartsWith(mode == TerminalInputParserMode.Native ? "key:p:Alt:" : "key:�:None:", StringComparison.Ordinal));
        List<InputEventArgs> events = [];
        using InputParserHarness parser = new(mode, events);
        parser.Feed("\x1b[200~"u8);
        parser.Feed(malformed);
        parser.Feed("\x1b[20"u8);
        parser.Complete();
        PasteEventArgs paste = (PasteEventArgs)events.Single();
        CollectionAssert.AreEqual(malformed.Concat("\x1b[20"u8.ToArray()).ToArray(), paste.Bytes.ToArray());
        Assert.IsFalse(paste.IsComplete);
        Assert.AreEqual(Encoding.UTF8.GetString(paste.Bytes.Span), paste.Text);
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    public void BufferLimitsFailExplicitlyAndCancellationDiscardsPartialInput(TerminalInputParserMode mode)
    {
        List<InputEventArgs> events = [];
        using InputParserHarness parser = new(mode, events, new() { MaxSequenceBytes = 8, MaxPasteBytes = 4 });
        Assert.ThrowsExactly<IOException>(() => parser.Feed("\x1b[1234567"u8));
        parser.Reset();
        parser.Feed("\x1b[200~1234"u8);
        Assert.ThrowsExactly<IOException>(() => parser.Feed("5"u8));
        parser.Reset();
        parser.Feed("\x1b[200~界"u8);
        parser.Reset(); // Cancellation/Stop never commits a partial operation.
        Assert.AreEqual(0, events.Count);
        parser.Feed("x"u8);
        Assert.AreEqual("x", ((KeyEventArgs)events.Single()).Text);
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    public void EmptyPasteRepeatedDelimitersAndProtocolRepliesAreNotKeys(TerminalInputParserMode mode)
    {
        List<InputEventArgs> events = [];
        using InputParserHarness parser = new(mode, events);
        byte[] bytes = "\x1b[?1;2c\x1b[12;40R\x1b[4;20;10t\x1b[I\x1b[O\x1b[<0;1;2M\x1b[M !!\x1b]10;rgb:ff/ff/ff\x1b\\\x1bP1+rfoo\x1b\\\x1b[200~\x1b[201~\x1b[200~\x1b[200~\x1b\x1b[201~"u8.ToArray();
        foreach (byte value in bytes) parser.Feed(new byte[] { value });
        parser.Complete();
        Assert.IsFalse(events.OfType<KeyEventArgs>().Any());
        PasteEventArgs[] pastes = events.OfType<PasteEventArgs>().ToArray();
        Assert.AreEqual(2, pastes.Length);
        Assert.AreEqual("", pastes[0].Text);
        Assert.AreEqual("\x1b[200~\x1b", pastes[1].Text);
    }

    [TestMethod]
    public void PayloadsOwnBytesAndCancellationFlagsAreIndependent()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("界");
        PasteEventArgs paste = new(bytes);
        KeyEventArgs key = new("界", text: "界", rawBytes: bytes);
        bytes[0] = 0;
        Assert.AreEqual("界", paste.Text);
        Assert.AreEqual("界", key.RawSequence);
        key.PreventDefault();
        Assert.IsFalse(key.PropagationStopped);
        paste.StopPropagation();
        Assert.IsFalse(paste.DefaultPrevented);
        key.StopPropagation();
        key.PreventDefault();
        Assert.IsTrue(key.DefaultPrevented && key.PropagationStopped);
    }

    [TestMethod]
    public void NativeUnitExhaustionFaultsAndBoundedDrainsOwnTheirBytes()
    {
        List<InputEventArgs> events = [];
        using InputParserHarness parser = new(TerminalInputParserMode.Native, events, new() { MaxSequenceBytes = 8192 });
        foreach ((string prefix, int length) in new[] { ("\x1b[", 257), ("\x1b]", 4097) })
        {
            byte[] overlong = Encoding.ASCII.GetBytes(prefix + new string('1', length) + "~x");
            StringAssert.Contains(Assert.ThrowsExactly<IOException>(() => parser.Feed(overlong)).Message, "pinned native parser's unit limit");
            Assert.IsEmpty(events);
            parser.Reset();
        }
        string longPaste = new('!', 64 * 1024);
        parser.Feed(Encoding.ASCII.GetBytes(new string('q', 200) + "\x1b[200~" + longPaste + "\x1b[201~x"));
        Assert.AreEqual(202, events.Count);
        Assert.IsTrue(events.Take(200).All(e => ((KeyEventArgs)e).RawBytes.Span.SequenceEqual("q"u8)));
        Assert.AreEqual(longPaste, ((PasteEventArgs)events[200]).Text);
        Assert.AreEqual("x", ((KeyEventArgs)events[201]).Text);
    }

    private static string[] Parse(TerminalInputParserMode mode, byte[] bytes, int split)
    {
        List<InputEventArgs> events = [];
        using InputParserHarness parser = new(mode, events);
        parser.Feed(bytes.AsSpan(0, split));
        parser.Feed(bytes.AsSpan(split));
        parser.Complete();
        return events.Select(Describe).ToArray();
    }

    private static string Describe(InputEventArgs input) => input switch
    {
        KeyEventArgs key => $"key:{key.Key}:{key.Modifiers}:{key.Text}:{key.Kind}:{key.Protocol}:{Convert.ToHexString(key.RawBytes.Span)}",
        PasteEventArgs paste => $"paste:{paste.Text}:{paste.IsComplete}:{Convert.ToHexString(paste.Bytes.Span)}",
        MouseEventArgs mouse => $"mouse:{mouse.Kind}:{mouse.Button}:{mouse.X},{mouse.Y}:{mouse.Modifiers}:{mouse.Scroll}:{mouse.Protocol}",
        TerminalFocusEventArgs focus => $"focus:{focus.IsFocused}",
        TerminalReplyEventArgs reply => $"reply:{reply.Kind}:{Convert.ToHexString(reply.Bytes)}",
        _ => throw new AssertFailedException()
    };
}
