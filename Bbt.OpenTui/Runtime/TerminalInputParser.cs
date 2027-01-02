using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using Bbt.OpenTui.Input;

namespace Bbt.OpenTui.Runtime;

/// <summary>Incremental byte parser. Neither read boundaries nor UTF-16 code units are input events.</summary>
internal sealed class TerminalInputParser(TerminalInputOptions options, Action<InputEventArgs> emit, Func<bool>? interrupted = null)
{
    private enum State { Text, Escape, AltText, Csi, Ss3, ControlString, Mouse, Paste }
    /// <summary>
    /// ArmedForRecovery: a lone Escape was emitted and the next byte may continue its reply. Deferred: a pending reply
    /// outlived the escape timeout. Recovered: a deferred reply whose Escape was already emitted.
    /// </summary>
    private enum ReplyMode { None, ArmedForRecovery, Deferred, Recovered }
    private State state;
    private ReplyMode replyMode;
    private readonly List<byte> sequence = [];
    private readonly List<byte> scalar = [];
    private readonly List<byte> paste = [];
    private readonly List<byte> delimiter = [];
    private readonly MouseDecoder mouse = new(options.SgrPixelCellSize);
    private static ReadOnlySpan<byte> PasteEnd => "\x1b[201~"u8;

    /// <summary>Set by the host once the terminal has accepted the kitty keyboard protocol.</summary>
    internal bool KittyKeyboard { get; set; }
    /// <summary>Outstanding startup cursor-position queries. While positive, CSI row;col R is a reply, not Shift+F3.</summary>
    internal int ExpectedCursorReports { get; set; }
    internal bool AwaitingStartupReply { get; set; }
    internal bool AwaitingColorReply { get; set; }
    internal bool AwaitingPixelReply { get; set; }
    internal bool AwaitingKittyImageReply { get; set; }

    /// <summary>Pending bytes can begin a startup reply (including a bare introducer).</summary>
    private bool PendingReply => state is State.ControlString or State.Csi &&
        (sequence.Count == 2 && sequence[1] != '^' ||
         sequence.Count >= 3 && TerminalReply.BeginsReply(sequence[1], sequence[2]));
    private bool PendingServiceReply => sequence.Count >= 2 &&
         (state == State.Csi && AwaitingPixelReply && TerminalReply.IsPixelReplyPrefix(CollectionsMarshal.AsSpan(sequence)[2..]) ||
          state == State.ControlString && AwaitingColorReply && sequence[1] == ']' && PendingColorOrOscTerminator(CollectionsMarshal.AsSpan(sequence)[2..]) ||
          PendingKittyImageReply);
    private bool InApc => state == State.ControlString && sequence[1] == '_';
    private bool InKittyImageApc => InApc && sequence.Count >= 3 && sequence[2] == 'G';
    private bool PendingKittyImageReply => AwaitingKittyImageReply && (InKittyImageApc || InApc && sequence.Count == 2);
    private static bool PendingColorOrOscTerminator(ReadOnlySpan<byte> body) => TerminalReply.IsColorReplyPrefix(body) ||
        body.Length >= 2 && body[^1] == 27 && TerminalReply.IsNumericOscCommand(body[..^1]);
    private bool DeferrableReply => AwaitingStartupReply && PendingReply || PendingServiceReply;
    private bool IsDeferredReply => replyMode is ReplyMode.Deferred or ReplyMode.Recovered;
    internal bool NeedsEscapeTimeout => state is State.Escape or State.Csi or State.Ss3 or State.ControlString or State.Mouse;
    internal bool NeedsEscapeTimer => NeedsEscapeTimeout && !IsDeferredReply;
    internal bool WaitingForReplyTimeout => NeedsEscapeTimer && DeferrableReply;
    internal int BufferedBytes => sequence.Count + scalar.Count + paste.Count + delimiter.Count;
    private bool Interrupted => interrupted?.Invoke() == true;

    internal void Feed(ReadOnlySpan<byte> bytes)
    {
        foreach (byte value in bytes)
        {
            if (Interrupted) break;
            FeedByte(value);
        }
        if (Interrupted) Reset();
    }

    private void FeedByte(byte value)
    {
        if (Interrupted) return;
        if (state == State.Paste) { PasteByte(value); return; }
        if (replyMode == ReplyMode.ArmedForRecovery)
        {
            replyMode = ReplyMode.None;
            if (AwaitingStartupReply && value is (byte)'[' or (byte)']' or (byte)'P' or (byte)'_' ||
                AwaitingColorReply && value == ']' || AwaitingPixelReply && value == '[' || AwaitingKittyImageReply && value == '_')
            {
                sequence.Add(27);
                sequence.Add(value);
                state = value == '[' ? State.Csi : State.ControlString;
                replyMode = ReplyMode.Recovered;
                return;
            }
        }
        if (replyMode == ReplyMode.Recovered && sequence.Count == 2 && !TerminalReply.BeginsReply(sequence[1], value))
        {
            byte introducer = sequence[1];
            ResetSequence();
            FeedByte(introducer);
            FeedByte(value);
            return;
        }
        // Even after the expectation ends, a fresh APC can remain buffered until a byte or timeout arrives.
        if (IsDeferredReply && (sequence[1] == '_' && !DeferrableReply ||
            !TerminalReply.ContinuesStartupReply(CollectionsMarshal.AsSpan(sequence), value, ExpectedCursorReports > 0)) ||
            InKittyImageApc && TerminalReply.InterruptsKittyImageReply(value))
        {
            DiscardReply();
            FeedByte(value);
            return;
        }
        if (state is State.Text or State.AltText)
        {
            if (value == 27)
            {
                FlushScalar();
                if (Interrupted) return;
                sequence.Add(value);
                state = State.Escape;
            }
            else
            {
                scalar.Add(value);
                DecodeScalar();
            }
            return;
        }

        if (state == State.Escape)
        {
            switch (value)
            {
                case 27:
                    EmitEscape();
                    if (Interrupted) return;
                    sequence.Add(value);
                    state = State.Escape;
                    return;
                case (byte)'[': state = State.Csi; break;
                case (byte)'O': state = State.Ss3; break;
                case (byte)']' or (byte)'P' or (byte)'_' or (byte)'^': state = State.ControlString; break;
                default:
                    state = State.AltText;
                    scalar.Add(value);
                    DecodeScalar();
                    return;
            }
            AddSequence(value);
            return;
        }

        // A new Escape resynchronizes a malformed CSI/SS3 without swallowing subsequent text.
        if (value == 27 && state is State.Csi or State.Ss3)
        {
            if (DeferrableReply || IsDeferredReply) DiscardReply();
            else ExpireEscape();
            FeedByte(value);
            return;
        }
        if (state == State.ControlString && sequence.Count >= 3 && sequence[^1] == 27 && value != '\\')
        {
            sequence.RemoveAt(sequence.Count - 1);
            DiscardReply();
            FeedByte(27);
            FeedByte(value);
            return;
        }
        AddSequence(value);
        if (state == State.ControlString)
        {
            if ((value == 7 && sequence[1] == ']') || (value == (byte)'\\' && sequence[^2] == 27))
            {
                emit(new TerminalReplyEventArgs(TerminalReply.Classify(CollectionsMarshal.AsSpan(sequence)), sequence.ToArray()));
                ResetSequence();
            }
            return;
        }
        if (state == State.Mouse)
        {
            if (sequence.Count == 6)
            {
                MouseEventArgs? mouse = this.mouse.X10(CollectionsMarshal.AsSpan(sequence));
                if (mouse is not null) emit(mouse);
                ResetSequence();
            }
            return;
        }
        if (state == State.Csi && sequence.Count == 3 && value == (byte)'M')
        {
            state = State.Mouse;
            return;
        }
        // Linux-console F1–F5 use CSI [ A through E.
        if (state == State.Csi && sequence.Count == 3 && value == (byte)'[') return;
        if (value is >= 0x40 and <= 0x7e || (state == State.Csi && value == (byte)'$' && sequence[2] is >= (byte)'1' and <= (byte)'8'))
        {
            if (CollectionsMarshal.AsSpan(sequence).SequenceEqual("\x1b[200~"u8))
            {
                ResetSequence();
                state = State.Paste;
            }
            else
            {
                InputEventArgs? input = DecodeSequence(CollectionsMarshal.AsSpan(sequence));
                if (input is not null) emit(input);
                ResetSequence();
            }
        }
        else if (value < 0x20 || value > 0x3f) ExpireEscape();
    }

    private InputEventArgs? DecodeSequence(ReadOnlySpan<byte> raw)
    {
        if (raw[1] == (byte)'O') return LegacyKeyDecoder.Decode(raw);
        byte final = raw[^1];
        byte prefix = raw.Length > 3 ? raw[2] : (byte)0;
        if (prefix == (byte)'<' && final is (byte)'M' or (byte)'m') return mouse.Sgr(raw);
        if (prefix == (byte)'?')
        {
            // DECRPM mode reports, kitty keyboard flags and primary device attributes are capability replies.
            return new TerminalReplyEventArgs(TerminalReply.Classify(raw), raw.ToArray());
        }
        if (prefix is (byte)'>' or (byte)'=' || TerminalReply.IsPixelReport(raw))
            return new TerminalReplyEventArgs(TerminalReplyKind.Other, raw.ToArray());
        if (raw.Length == 3 && final is (byte)'I' or (byte)'O') return new TerminalFocusEventArgs(final == (byte)'I', raw.ToArray());
        if (final == (byte)'R' && ExpectedCursorReports > 0 && IsCursorReport(raw))
        {
            ExpectedCursorReports--;
            return new TerminalReplyEventArgs(TerminalReplyKind.CursorPosition, raw.ToArray());
        }
        if (KittyKeyboard && EnhancedKeyDecoder.Kitty(raw) is { } kitty) return kitty;
        if (final == (byte)'u') return EnhancedKeyDecoder.ModifyOtherKeys(raw) ?? new KeyEventArgs("unknown", rawBytes: raw.ToArray());
        if (final == (byte)'~' && raw.StartsWith("\x1b[27;"u8)) return EnhancedKeyDecoder.ModifyOtherKeys(raw) ?? LegacyKeyDecoder.Decode(raw);
        return LegacyKeyDecoder.Decode(raw);
    }

    private static bool IsCursorReport(ReadOnlySpan<byte> raw)
    {
        int separator = raw.IndexOf((byte)';');
        if (separator <= 2 || separator >= raw.Length - 2) return false;
        foreach (byte value in raw[2..^1])
            if (value != (byte)';' && !char.IsAsciiDigit((char)value)) return false;
        return raw[(separator + 1)..^1].IndexOf((byte)';') < 0;
    }

    private void AddSequence(byte value)
    {
        if (sequence.Count == options.MaxSequenceBytes)
            throw new IOException($"Terminal escape sequence exceeded {options.MaxSequenceBytes} bytes.");
        sequence.Add(value);
    }

    private void DecodeScalar()
    {
        while (scalar.Count > 0 && !Interrupted)
        {
            OperationStatus status = Rune.DecodeFromUtf8(CollectionsMarshal.AsSpan(scalar), out Rune rune, out int consumed);
            if (status == OperationStatus.NeedMoreData) return;
            if (status == OperationStatus.InvalidData) rune = Rune.ReplacementChar;
            byte[] raw = sequence.Concat(scalar.Take(consumed)).ToArray();
            emit(LegacyKeyDecoder.Character(rune, raw, state == State.AltText ? KeyModifiers.Alt : KeyModifiers.None));
            scalar.RemoveRange(0, consumed);
            ResetSequence();
        }
    }

    private void FlushScalar()
    {
        if (scalar.Count > 0 && !Interrupted)
        {
            byte[] raw = sequence.Concat(scalar).ToArray();
            emit(new KeyEventArgs("�", state == State.AltText ? KeyModifiers.Alt : KeyModifiers.None, "�", raw));
            scalar.Clear();
            ResetSequence();
        }
    }

    private void PasteByte(byte value)
    {
        delimiter.Add(value);
        while (!PasteEnd.StartsWith(CollectionsMarshal.AsSpan(delimiter)))
        {
            AddPaste(delimiter[0]);
            delimiter.RemoveAt(0);
        }
        if (delimiter.Count == PasteEnd.Length)
        {
            emit(new PasteEventArgs(paste.ToArray()));
            paste.Clear();
            delimiter.Clear();
            state = State.Text;
        }
    }

    private void AddPaste(byte value)
    {
        if (paste.Count == options.MaxPasteBytes)
            throw new IOException($"Terminal paste exceeded {options.MaxPasteBytes} bytes.");
        paste.Add(value);
    }

    internal void ExpireEscape()
    {
        if (Interrupted || !NeedsEscapeTimeout) return;
        if (state is State.ControlString or State.Mouse)
        {
            emit(new KeyEventArgs("unknown", rawBytes: sequence.ToArray()));
            ResetSequence();
            return;
        }
        byte[] tail = sequence.Skip(1).ToArray();
        EmitEscape();
        if (tail.Length == 0 && (AwaitingStartupReply || AwaitingColorReply || AwaitingPixelReply || AwaitingKittyImageReply) && !Interrupted) replyMode = ReplyMode.ArmedForRecovery;
        Feed(tail); // Deterministic recovery: Escape followed by the unfinished literal suffix.
    }

    internal void OnEscapeTimeout()
    {
        if (Interrupted || !NeedsEscapeTimer) return;
        if (WaitingForReplyTimeout) replyMode = ReplyMode.Deferred;
        else ExpireEscape();
    }

    internal void EndStartupDeferral()
    {
        if (IsDeferredReply && !DeferrableReply && !Interrupted) DiscardReply();
    }

    private void EmitEscape()
    {
        emit(new KeyEventArgs("escape", rawBytes: new byte[] { 27 }));
        ResetSequence();
    }

    private void DiscardReply()
    {
        ReadOnlySpan<byte> wire = CollectionsMarshal.AsSpan(sequence);
        if (replyMode == ReplyMode.Recovered && wire[1] == '_')
        {
            if (!TerminalReply.HasRecoveredKittyImageHeader(wire[1..]))
            {
                // An already delivered Escape cannot turn a typed '_' into a fragment
                // unless the following bytes matched the graphics reply header.
                byte[] suffix = wire[2..].ToArray();
                ResetSequence();
                FeedByte((byte)'_');
                if (suffix.Length != 0 && !Interrupted) emit(new TerminalReplyEventArgs(TerminalReplyKind.Fragment, suffix));
                return;
            }
            // Native includes the reinstated Escape in fragments of a recognized APC.
        }
        else if (replyMode == ReplyMode.Recovered) wire = wire[1..];
        emit(new TerminalReplyEventArgs(TerminalReplyKind.Fragment, wire.ToArray()));
        ResetSequence();
    }

    private void ResetSequence() { sequence.Clear(); state = State.Text; replyMode = ReplyMode.None; }

    internal void Complete()
    {
        if (Interrupted) { Reset(); return; }
        if (state == State.Paste)
        {
            foreach (byte value in delimiter) AddPaste(value);
            emit(new PasteEventArgs(paste.ToArray(), isComplete: false));
        }
        else if (DeferrableReply || IsDeferredReply) DiscardReply();
        else { ExpireEscape(); FlushScalar(); }
        Reset();
    }

    internal void ResetMouse() => mouse.Reset();

    internal void Reset()
    {
        ResetSequence();
        mouse.Reset();
        scalar.Clear();
        paste.Clear();
        delimiter.Clear();
    }
}
