using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Tests.Harness;

namespace Bbt.OpenTui.Tests.Input;

[TestClass]
public sealed class TerminalProtocolParserTests
{
    private static readonly byte[] Interleaved = Encoding.UTF8.GetBytes(
        "a\x1b[<0;3;2M\x1b[I界\x1b[?1004;1$y\x1b[200~p\x1b[<0;1;1M\x1b[201~\x1b[<32;4;2M\x1b[<0;4;2m" +
        "\x1bP>|kitty(0.40.1)\x1b\\\x1b[1;2R\x1b[97;5:3u\x1b[O\x1b[M`!!\x1b[?0u\x1b]11;rgb:0/0/0\x07\x1b[1;2R\x1b[1;5:2A");

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    public void InterleavedKeyMouseFocusPasteAndRepliesRouteIdenticallyAtEverySplit(TerminalInputParserMode mode)
    {
        string[] expected = Parse(mode, Interleaved, Interleaved.Length, kitty: true);
        CollectionAssert.AreEqual(new[]
        {
            "key:a:None:a:Press:Legacy",
            "mouse:Down:Left:2,1:None:None:SgrMouse",
            "focus:True",
            "key:界:None:界:Press:Legacy",
            "reply:Capability:\x1b[?1004;1$y",
            "paste:p\x1b[<0;1;1M",
            "mouse:Drag:Left:3,1:None:None:SgrMouse",
            "mouse:Up:Left:3,1:None:None:SgrMouse",
            "reply:Capability:\x1bP>|kitty(0.40.1)\x1b\\",
            "reply:CursorPosition:\x1b[1;2R",
            "key:a:Control::Release:KittyKeyboard",
            "focus:False",
            "mouse:Scroll:None:0,0:None:Up:X10Mouse",
            "reply:Capability:\x1b[?0u",
            "reply:Other:\x1b]11;rgb:0/0/0\x07",
            "key:f3:Shift::Press:Legacy",
            "key:up:Control::Repeat:KittyKeyboard",
        }, expected);
        for (int split = 0; split <= Interleaved.Length; split++)
            CollectionAssert.AreEqual(expected, Parse(mode, Interleaved, split, kitty: true), $"Split at {split}");

        List<InputEventArgs> events = [];
        using InputParserHarness parser = Create(mode, events, kitty: true);
        foreach (byte value in Interleaved) parser.Feed(new[] { value });
        parser.Complete();
        CollectionAssert.AreEqual(expected, events.Select(Describe).ToArray());
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    public void TraditionalTerminalsKeepLegacyKeysAndOnlyDecodeModifyOtherKeys(TerminalInputParserMode mode)
    {
        List<InputEventArgs> events = [];
        using InputParserHarness parser = Create(mode, events, kitty: false, cursorReports: 0);
        parser.Feed("\x1b[97;5:3u\x1b[1;5:3A\x1b[97;5u\x1b[27;5;13~\x1b[27;2;65~\x1b[1;2R\x1b[1;5A\x03\x1b[<64;1;1M\x1b[I"u8);
        CollectionAssert.AreEqual(new[]
        {
            "key:unknown:None::Press:Legacy",
            "key:unknown:None::Press:Legacy",
            "key:a:Control::Press:ModifyOtherKeys",
            "key:enter:Control::Press:ModifyOtherKeys",
            "key:a:Shift:A:Press:ModifyOtherKeys",
            "key:f3:Shift::Press:Legacy",
            "key:up:Control::Press:Legacy",
            "key:c:Control::Press:Legacy",
            "mouse:Scroll:None:0,0:None:Up:SgrMouse",
            "focus:True",
        }, events.Select(Describe).ToArray());
        Assert.IsFalse(events.OfType<KeyEventArgs>().Any(key => key.Kind != KeyEventKind.Press));
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    public void KittyKeysReportEventKindsModifiersAndText(TerminalInputParserMode mode)
    {
        List<InputEventArgs> events = [];
        using InputParserHarness parser = Create(mode, events, kitty: true);
        parser.Feed("\x1b[97u\x1b[97:65;2u\x1b[97;2:2u\x1b[97;1:3u\x1b[99;5u\x1b[27u\x1b[13;3u\x1b[57399u\x1b[97;1;229u\x1b[97;65u\x1b[5;1:3~\x1b[57441;2u\x1b[1;2A\x1b[0u\x1b[97;9:9u"u8);
        CollectionAssert.AreEqual(new[]
        {
            "key:a:None:a:Press:KittyKeyboard",
            "key:a:Shift:A:Press:KittyKeyboard",
            "key:a:Shift:A:Repeat:KittyKeyboard",
            "key:a:None::Release:KittyKeyboard",
            "key:c:Control::Press:KittyKeyboard",
            "key:escape:None::Press:KittyKeyboard",
            "key:enter:Alt::Press:KittyKeyboard",
            "key:kp0:None:0:Press:KittyKeyboard",
            "key:a:None:å:Press:KittyKeyboard",
            "key:a:None:A:Press:KittyKeyboard",
            "key:pageup:None::Release:KittyKeyboard",
            "key:leftshift:Shift::Press:KittyKeyboard",
            "key:up:Shift::Press:Legacy",
            mode == TerminalInputParserMode.Native ? "reply:Other:\x1b[0u" : "key:unknown:None::Press:KittyKeyboard",
            mode == TerminalInputParserMode.Native ? "key:a:Super::Press:KittyKeyboard" : "key:unknown:None::Press:Legacy",
        }, events.Select(Describe).ToArray());
        Assert.AreEqual(KeyLocks.CapsLock, ((KeyEventArgs)events[9]).Locks);
        events.Clear();
        parser.Feed("\x1b[99;133u\x1b[97;66u\x1b[1;33:1A\x1b[49:33:49;66u\x1b[97;65;u"u8); // NumLock never changes shortcut matching.
        CollectionAssert.AreEqual(new[] { "key:c:Control::Press:KittyKeyboard", "key:a:Shift:a:Press:KittyKeyboard", "key:up:Meta::Press:KittyKeyboard",
            "key:1:Shift:!:Press:KittyKeyboard", "key:a:None:A:Press:KittyKeyboard" },
            events.Select(Describe).ToArray());
        Assert.AreEqual(KeyLocks.NumLock, ((KeyEventArgs)events[0]).Locks);
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    public void LateRowOneCursorReportsKeepTheLegacyModifierLimit(TerminalInputParserMode mode)
    {
        List<InputEventArgs> events = [];
        using InputParserHarness parser = Create(mode, events, kitty: false, cursorReports: 0);
        parser.Feed("\x1b[1;40R\x1b[1;33A"u8);
        CollectionAssert.AreEqual(new[] { "key:unknown:None::Press:Legacy", "key:unknown:None::Press:Legacy" }, events.Select(Describe).ToArray());
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    public void MouseReportsTrackButtonsAndDropUnsupportedOrMalformedReports(TerminalInputParserMode mode)
    {
        List<InputEventArgs> events = [];
        using InputParserHarness parser = Create(mode, events, kitty: false);
        parser.Feed("\x1b[<35;5;5M\x1b[<2;5;5M\x1b[<34;6;5M\x1b[<2;6;5m\x1b[<32;7;5M\x1b[<29;1;2M\x1b[<67;1;1M\x1b[<65;1;1m\x1b[<128;1;1M\x1b[<0;0;1M\x1b[<0;1M\x1b[M !!\x1b[M#!!\x1b[MC!!"u8);
        CollectionAssert.AreEqual(new[]
        {
            "mouse:Move:None:4,4:None:None:SgrMouse",
            "mouse:Down:Right:4,4:None:None:SgrMouse",
            "mouse:Drag:Right:5,4:None:None:SgrMouse",
            "mouse:Up:Right:5,4:None:None:SgrMouse",
            "mouse:Move:Left:6,4:None:None:SgrMouse",
            "mouse:Down:Middle:0,1:Shift, Alt, Control:None:SgrMouse",
            "mouse:Scroll:None:0,0:None:Right:SgrMouse",
            "mouse:Down:Button8:0,0:None:None:SgrMouse",
            "mouse:Down:Left:0,0:None:None:X10Mouse",
            "mouse:Up:None:0,0:None:None:X10Mouse",
            "mouse:Move:None:0,0:None:None:X10Mouse",
        }, events.OfType<MouseEventArgs>().Select(Describe).ToArray());
        CollectionAssert.AreEqual(mode == TerminalInputParserMode.Native ? new[] { "reply:Other:\x1b[<65;1;1m", "reply:Other:\x1b[<0;1M" } : [],
            events.OfType<TerminalReplyEventArgs>().Select(Describe).ToArray());
        parser.Feed("\x1b[<0;1;1M"u8);
        parser.ResetMouse();
        parser.Feed("\x1b[<32;2;1M"u8);
        Assert.AreEqual(MouseEventKind.Move, ((MouseEventArgs)events[^1]).Kind);
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    public void CursorReportsAreRepliesOnlyWhileExpected(TerminalInputParserMode mode)
    {
        List<InputEventArgs> events = [];
        using InputParserHarness parser = Create(mode, events, kitty: false, cursorReports: 2);
        parser.Feed("\x1b[12;40R\x1b[1;2R\x1b[1;2R\x1b[12;40R"u8);
        string[] expected = ["reply:CursorPosition:\x1b[12;40R", "reply:CursorPosition:\x1b[1;2R", "key:f3:Shift::Press:Legacy"];
        if (mode == TerminalInputParserMode.Native) expected = [.. expected, "reply:CursorPosition:\x1b[12;40R"];
        CollectionAssert.AreEqual(expected,
            events.Select(Describe).ToArray());
        Assert.AreEqual(0, parser.ExpectedCursorReports);
    }

    private static InputParserHarness Create(TerminalInputParserMode mode, List<InputEventArgs> events, bool kitty, int cursorReports = 1) =>
        new(mode, events, kitty: kitty, cursorReports: cursorReports);

    private static string[] Parse(TerminalInputParserMode mode, byte[] bytes, int split, bool kitty)
    {
        List<InputEventArgs> events = [];
        using InputParserHarness parser = Create(mode, events, kitty);
        parser.Feed(bytes.AsSpan(0, split));
        parser.Feed(bytes.AsSpan(split));
        parser.Complete();
        return events.Select(Describe).ToArray();
    }

    private static string Describe(InputEventArgs input) => input switch
    {
        KeyEventArgs key => $"key:{key.Key}:{key.Modifiers}:{key.Text}:{key.Kind}:{key.Protocol}",
        PasteEventArgs paste => $"paste:{paste.Text}",
        MouseEventArgs mouse => $"mouse:{mouse.Kind}:{mouse.Button}:{mouse.X},{mouse.Y}:{mouse.Modifiers}:{mouse.Scroll}:{mouse.Protocol}",
        TerminalFocusEventArgs focus => $"focus:{focus.IsFocused}",
        TerminalReplyEventArgs reply => $"reply:{reply.Kind}:{Encoding.Latin1.GetString(reply.Bytes)}",
        _ => throw new AssertFailedException(input.GetType().Name),
    };
}
