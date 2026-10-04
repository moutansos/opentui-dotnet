using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Runtime;

namespace Bbt.OpenTui.Tests.Input;

[TestClass]
public sealed class TerminalInputParserTests
{
    [TestMethod]
    public void EverySplitAndSingleByteReadsProduceIdenticalKeysAndPaste()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("aA界e\u0301👩‍💻\t\r\n\x03\x00\x1c\x1b[1;6D\x1bOP\x1b[24~\x1b[Z\x1b界\x1b[200~multi\n界👩‍💻\x1b[201x\x1b[201~z");
        string[] expected = Parse(bytes, bytes.Length);
        for (int split = 0; split <= bytes.Length; split++)
            CollectionAssert.AreEqual(expected, Parse(bytes, split), $"Split at {split}");
        List<InputEventArgs> events = [];
        TerminalInputParser parser = new(new(), events.Add);
        foreach (byte value in bytes) parser.Feed(new byte[] { value });
        parser.Complete();
        CollectionAssert.AreEqual(expected, events.Select(Describe).ToArray());
        Assert.AreEqual("multi\n界👩‍💻\x1b[201x", events.OfType<PasteEventArgs>().Single().Text);
        Assert.AreEqual("界", events.OfType<KeyEventArgs>().Single(key => key.Modifiers == KeyModifiers.Alt).Text);
        Assert.AreEqual(0, parser.BufferedBytes);
    }

    [TestMethod]
    public void LegacyKeysAndModifiersAreNormalizedWithoutInventingReleases()
    {
        List<InputEventArgs> events = [];
        TerminalInputParser parser = new(new(), events.Add);
        parser.Feed("A\x03\x1b\x03\x1b[1;6D\x1b[3~\x1bOH\x1b[Z\x1bOp\x1b[[A\x1b[5~\x1b[99~\x1b[2$\x1b[3^"u8);
        KeyEventArgs[] keys = events.Cast<KeyEventArgs>().ToArray();
        CollectionAssert.AreEqual(new[] { "a", "c", "c", "left", "delete", "home", "tab", "0", "f1", "pageup", "unknown", "insert", "delete" }, keys.Select(key => key.Key).ToArray());
        Assert.AreEqual(KeyModifiers.Shift, keys[0].Modifiers);
        Assert.AreEqual("A", keys[0].Text);
        Assert.AreEqual(KeyModifiers.Control, keys[1].Modifiers);
        Assert.AreEqual(KeyModifiers.Control | KeyModifiers.Alt, keys[2].Modifiers);
        Assert.AreEqual(KeyModifiers.Control | KeyModifiers.Shift, keys[3].Modifiers);
        Assert.AreEqual(KeyModifiers.Shift, keys[6].Modifiers);
        Assert.AreEqual("0", keys[7].Text);
        Assert.AreEqual(KeyModifiers.Shift, keys[11].Modifiers);
        Assert.AreEqual(KeyModifiers.Control, keys[12].Modifiers);
        Assert.IsTrue(keys.All(key => key.Kind == KeyEventKind.Press && key.Protocol == InputProtocol.Legacy));
    }

    [TestMethod]
    public void RxvtShiftArrowsRemainKeysAlongsideDeviceAttributeRepliesAtEverySplit()
    {
        byte[] bytes = "\x1b[a\x1b[b\x1b[c\x1b[d\x1b[0c\x1b[?1;2c"u8.ToArray();
        for (int split = 0; split <= bytes.Length; split++)
        {
            List<InputEventArgs> events = [];
            TerminalInputParser parser = new(new(), events.Add);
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
    public void TimeoutAndEofResolveEscapeAndIncompleteSequencesDeterministically()
    {
        foreach (bool eof in new[] { false, true })
        {
            List<InputEventArgs> events = [];
            TerminalInputParser parser = new(new(), events.Add);
            parser.Feed("\x1b"u8);
            Assert.IsTrue(parser.NeedsEscapeTimeout);
            Assert.AreEqual(0, events.Count);
            if (eof) parser.Complete(); else parser.ExpireEscape();
            Assert.AreEqual("escape", ((KeyEventArgs)events.Single()).Key);
            events.Clear();
            parser.Feed("\x1b[1;"u8);
            if (eof) parser.Complete(); else parser.ExpireEscape();
            CollectionAssert.AreEqual(new[] { "escape", "[", "1", ";" }, events.Cast<KeyEventArgs>().Select(key => key.Key).ToArray());
            Assert.AreEqual(0, parser.BufferedBytes);
        }
    }

    [TestMethod]
    public void IncompleteUtf8DoesNotTimeOutOrSplitAndEofReplacesIt()
    {
        List<InputEventArgs> events = [];
        TerminalInputParser parser = new(new(), events.Add);
        parser.Feed(new byte[] { 0xf0, 0x9f });
        parser.ExpireEscape();
        Assert.AreEqual(0, events.Count);
        parser.Feed(new byte[] { 0x98, 0x80 });
        Assert.AreEqual("😀", ((KeyEventArgs)events.Single()).Text);
        parser.Feed(new byte[] { 0xe7, 0x95 });
        parser.Complete();
        Assert.AreEqual("�", ((KeyEventArgs)events[1]).Text);
        Assert.AreEqual(0, parser.BufferedBytes);
    }

    [TestMethod]
    public void MalformedUtf8AndTruncatedPastePreserveRawBytesWithoutSyntheticKeys()
    {
        byte[] malformed = [0xf0, 0x28, 0x8c, 0xbc, 0xe7, 0x95];
        string[] expected = Parse(malformed, malformed.Length);
        for (int split = 0; split <= malformed.Length; split++)
            CollectionAssert.AreEqual(expected, Parse(malformed, split));
        List<InputEventArgs> events = [];
        TerminalInputParser parser = new(new(), events.Add);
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
    public void BufferLimitsFailExplicitlyAndCancellationDiscardsPartialInput()
    {
        List<InputEventArgs> events = [];
        TerminalInputParser parser = new(new() { MaxSequenceBytes = 8, MaxPasteBytes = 4 }, events.Add);
        Assert.ThrowsExactly<IOException>(() => parser.Feed("\x1b[1234567"u8));
        Assert.IsLessThanOrEqualTo(8, parser.BufferedBytes);
        parser.Reset();
        parser.Feed("\x1b[200~1234"u8);
        Assert.ThrowsExactly<IOException>(() => parser.Feed("5"u8));
        parser.Reset();
        parser.Feed("\x1b[200~界"u8);
        parser.Reset(); // Cancellation/Stop never commits a partial operation.
        Assert.AreEqual(0, events.Count);
        Assert.AreEqual(0, parser.BufferedBytes);
        parser.Feed("x"u8);
        Assert.AreEqual("x", ((KeyEventArgs)events.Single()).Text);
    }

    [TestMethod]
    public void EmptyPasteRepeatedDelimitersAndProtocolRepliesAreNotKeys()
    {
        List<InputEventArgs> events = [];
        TerminalInputParser parser = new(new(), events.Add);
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

    private static string[] Parse(byte[] bytes, int split)
    {
        List<InputEventArgs> events = [];
        TerminalInputParser parser = new(new(), events.Add);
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
