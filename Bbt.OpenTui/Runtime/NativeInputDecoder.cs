using System.Buffers.Text;
using System.Runtime.InteropServices;
using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Runtime;

/// <summary>Checked ABI adapter for the host's actual Session. All calls and translation run on its owner.
/// ABI 2 writes caller-owned records, not callbacks, and borrows the three buffers only during feed.</summary>
internal sealed class NativeInputDecoder(NativeSession session, TerminalInputOptions options,
    Action<InputEventArgs> emit, Func<bool> interrupted)
{
    private static ReadOnlySpan<byte> PasteStart => "\x1b[200~"u8;
    private static ReadOnlySpan<byte> PasteEnd => "\x1b[201~"u8;
    private readonly ot_input_event[] records = new ot_input_event[64];
    private readonly byte[] payload = new byte[16 * 1024];
    // Raw wire suffix not yet represented by a record. This is NOT another byte framer:
    // native records retire their exact wire bytes. Retention supplies sequence limits and EOF,
    // neither of which is configurable/signalled by the pinned ABI.
    private readonly List<byte> pending = [];
    private int retired;
    private List<byte>? paste;
    private readonly MouseDecoder mouse = new(options.SgrPixelCellSize);
    private uint baseExpectations, expectations, discarded;
    private bool haveDiscardBaseline, awaitColor, awaitPixels, awaitKittyImageReply, expiredEscape, numericOscEscaped;
    private byte[]? numericOscFragment;
    private ulong nativeDeadline;

    internal bool KittyKeyboard { get; set; }
    internal bool AwaitingStartupReply => (baseExpectations & OT_INPUT_EXPECT_SENTINEL) != 0;
    internal ulong Deadline => HoldingNumericOscTerminator ? 0 : nativeDeadline;

    private bool HoldingNumericOscTerminator => numericOscFragment is not null && pending.Count == 1 && pending[0] == 27 &&
        (awaitColor || AwaitingStartupReply);

    internal void Expect(bool startup, bool cursor, bool kitty, bool color = false, bool pixels = false, bool kittyImageReply = false)
    {
        KittyKeyboard = kitty;
        awaitColor = color;
        awaitPixels = pixels;
        awaitKittyImageReply = kittyImageReply;
        baseExpectations = (startup ? OT_INPUT_EXPECT_SENTINEL : 0) | (cursor ? OT_INPUT_EXPECT_CURSOR_POSITION : 0) |
            (pixels ? OT_INPUT_EXPECT_REPLIES : 0) |
            (kitty ? OT_INPUT_EXPECT_KITTY_KEYBOARD : 0);
        UpdateExpectations();
    }

    private void UpdateExpectations(byte recoveryIntroducer = 0)
    {
        uint flags = baseExpectations;
        if (!AwaitingStartupReply && paste is null && (awaitColor || awaitPixels || awaitKittyImageReply))
        {
            ReadOnlySpan<byte> wire = CollectionsMarshal.AsSpan(pending)[retired..];
            if (!wire.IsEmpty && wire[0] == 27) wire = wire[1..];
            // A recovered native unit may omit the already-delivered lone Escape.
            byte introducer = wire.IsEmpty ? recoveryIntroducer : wire[0];
            bool hold = introducer switch
            {
                (byte)']' => awaitColor && (wire.Length < 2 || TerminalReply.Digit(wire[1])),
                (byte)'[' => awaitPixels && (wire.Length < 2 || TerminalReply.IsPixelReplyPrefix(wire[1..])),
                (byte)'_' => awaitKittyImageReply && (wire.IsEmpty || TerminalReply.IsKittyImageReplyPrefix(wire[1..])),
                _ => false,
            };
            if (hold) flags |= OT_INPUT_EXPECT_SENTINEL;
        }
        if (flags != expectations) SetExpectations(flags);
    }

    private unsafe void SetExpectations(uint flags)
    {
        session.WithHandle((owner, handle) =>
        {
            owner.Check(Native.ot_session_input_expect(owner.Pointer, &handle, flags), "ot_session_input_expect", handle);
            return 0;
        });
        expectations = flags;
    }

    internal void Feed(ReadOnlySpan<byte> bytes, ulong now)
    {
        if (interrupted()) return;
        // Expiry of another query can force an empty feed even though we hid this
        // Escape deadline. Keep the single candidate until real input arrives or
        // its own reply expectation ends. All other empty drains still run.
        if (bytes.IsEmpty && HoldingNumericOscTerminator) return;
        if (!haveDiscardBaseline)
        {
            // The count is for the native Session's lifetime, not this hosted run. A previous
            // run reset its parsing state, but reset deliberately does not clear this statistic.
            ot_input_drain initial = FeedChecked([], now);
            if (initial.count != 0 || initial.deadline_ns != 0)
                throw new IOException("The Session input parser was not reset between hosts.");
            discarded = initial.discarded;
            haveDiscardBaseline = true;
            if (bytes.IsEmpty) return;
        }
        do
        {
            // The host already bounds a segment and stops before the next Escape so a reply
            // can change expectations before parsing the following protocol unit.
            bool loneEscapeDue = nativeDeadline != 0 && now >= nativeDeadline && CollectionsMarshal.AsSpan(pending).SequenceEqual("\x1b"u8);
            int length = bytes.Length;
            if (!bytes.IsEmpty && paste is null)
            {
                int control = FindKittyImageInterrupt(bytes);
                if (control == 0) InterruptKittyImageReply();
                else if (control > 0) length = control;
                if (interrupted()) return;
            }
            UpdateExpectations(!bytes.IsEmpty && (expiredEscape || loneEscapeDue) ? bytes[0] : (byte)0);
            bool sentinel = (expectations & OT_INPUT_EXPECT_SENTINEL) != 0;
            ot_input_drain drain = FeedChecked(bytes[..length], now);
            Append(pending, bytes[..checked((int)drain.consumed)]);
            nativeDeadline = drain.deadline_ns;
            bool overflow = drain.discarded != discarded;
            discarded = drain.discarded;
            ReadOnlySpan<byte> written = payload.AsSpan(0, checked((int)drain.payload_len));
            for (int i = 0; i < drain.count && !interrupted(); i++)
            {
                ot_input_event record = records[i];
                Translate(record, Slice(written, record.raw_offset, record.raw_len), Slice(written, record.text_offset, record.text_len), overflow, sentinel);
            }
            if (interrupted()) return;
            if (overflow) throw SequenceOverflow();
            if (retired != 0) { pending.RemoveRange(0, retired); retired = 0; }
            if (drain.consumed != 0) expiredEscape = false;
            else if (loneEscapeDue) expiredEscape = true;
            UpdateExpectations();
            if (paste is null) CheckLimit(pending.Count);
            else if (pending.Count >= PasteEnd.Length || !PasteEnd.StartsWith(CollectionsMarshal.AsSpan(pending)))
                throw new IOException("The native parser returned an invalid pending paste suffix.");
            if (drain.consumed == 0 && drain.count == 0 && !bytes.IsEmpty)
                throw new IOException("The native input parser did not consume input or report an event.");
            bytes = bytes[(int)drain.consumed..];
        } while (!bytes.IsEmpty && !interrupted());
    }

    private int FindKittyImageInterrupt(ReadOnlySpan<byte> input)
    {
        ReadOnlySpan<byte> wire = CollectionsMarshal.AsSpan(pending);
        ReadOnlySpan<byte> prefix = "\x1b_G"u8;
        if (wire.StartsWith("_"u8) || (wire.IsEmpty && expiredEscape && awaitKittyImageReply && input.StartsWith("_"u8))) prefix = prefix[1..];
        int matched = Math.Min(wire.Length, prefix.Length);
        if (!wire[..matched].SequenceEqual(prefix[..matched]) || !input.StartsWith(prefix[matched..])) return -1;

        // Let native reject an invalid recovered prefix before G<letter>= as usual.
        if (wire.StartsWith("_"u8) && !TerminalReply.HasRecoveredKittyImageHeader(wire) &&
            !input.IsEmpty && TerminalReply.InterruptsKittyImageReply(input[0])) return -1;
        for (int i = prefix.Length - matched; i < input.Length; i++)
            if (TerminalReply.InterruptsKittyImageReply(input[i])) return i;
        return -1;
    }

    private void InterruptKittyImageReply()
    {
        // ABI 2 treats C0/DEL as APC payload even after the reply expectation ends.
        // Drop only the confirmed partial graphics unit; native then sees the unchanged control byte.
        // Keep the adapter's mouse state, which decodes mouse records from their wire bytes.
        ReadOnlySpan<byte> wire = CollectionsMarshal.AsSpan(pending);
        byte[] fragment = wire[0] == '_' ? [0x1b, .. wire] : wire.ToArray();
        ResetNativeUnit();
        pending.Clear();
        nativeDeadline = 0;
        emit(new TerminalReplyEventArgs(TerminalReplyKind.Fragment, fragment));
    }

    private ot_input_drain FeedChecked(ReadOnlySpan<byte> bytes, ulong now)
    {
        ot_input_drain drain = session.FeedInputOnOwner(bytes, now, records, payload);
        if (drain.consumed > bytes.Length || drain.count > records.Length || drain.payload_len > payload.Length)
            throw new IOException("The native input parser returned invalid drain counts.");
        return drain;
    }

    private static ReadOnlySpan<byte> Slice(ReadOnlySpan<byte> data, uint offset, uint length)
    {
        if (offset > data.Length || length > data.Length - offset)
            throw new IOException("The native input parser returned an invalid payload range.");
        return data.Slice((int)offset, (int)length);
    }

    private static void Append(List<byte> bytes, ReadOnlySpan<byte> source)
    {
        int offset = bytes.Count;
        CollectionsMarshal.SetCount(bytes, checked(offset + source.Length));
        source.CopyTo(CollectionsMarshal.AsSpan(bytes)[offset..]);
    }

    private void Retire(ReadOnlySpan<byte> raw, bool overflow, bool allowRecoveredEscape = false)
    {
        ReadOnlySpan<byte> suffix = CollectionsMarshal.AsSpan(pending)[retired..];
        if (!suffix.StartsWith(raw))
        {
            // Pinned recovery after an already emitted Escape can reinstate its introducer.
            if (allowRecoveredEscape && raw.Length >= 2 && raw[0] == 27 && suffix.StartsWith(raw[1..])) raw = raw[1..];
            else throw overflow ? SequenceOverflow() : new IOException("The native parser returned bytes outside the pending input.");
        }
        retired += raw.Length;
    }

    private void Translate(ot_input_event record, ReadOnlySpan<byte> raw, ReadOnlySpan<byte> text, bool overflow, bool sentinel)
    {
        byte[]? priorOsc = numericOscFragment;
        bool priorOscEscaped = numericOscEscaped;
        numericOscFragment = null;
        numericOscEscaped = false;
        if (record.kind == OT_INPUT_PASTE)
        {
            if ((record.flags & OT_INPUT_PASTE_START) != 0)
            {
                CheckLimit(PasteStart.Length);
                Retire(PasteStart, overflow);
                paste = [];
            }
            if (paste is null) throw new IOException("The native parser returned paste data without a start marker.");
            Retire(text, overflow);
            AddPaste(text);
            if ((record.flags & OT_INPUT_PASTE_END) != 0)
            {
                Retire(PasteEnd, overflow);
                PasteEventArgs complete = new(CollectionsMarshal.AsSpan(paste).ToArray());
                paste = null;
                emit(complete);
            }
            return;
        }

        if (raw.IsEmpty || paste is not null) throw new IOException("The native parser returned a record without its wire bytes.");
        Retire(raw, overflow, allowRecoveredEscape: (uint)record.kind is OT_INPUT_REPLY or OT_INPUT_MOUSE);
        if (raw.StartsWith("\x1b\x1b"u8)) CheckLimit(raw.Length - 1);
        else CheckLimit(raw.Length);

        ReadOnlySpan<byte> suffix = CollectionsMarshal.AsSpan(pending)[retired..];
        if (priorOsc is not null && record.kind == OT_INPUT_KEY)
        {
            bool complete = priorOscEscaped ? raw.SequenceEqual("\\"u8) : raw.SequenceEqual("\x07"u8) || raw.SequenceEqual("\x1b\\"u8);
            if (complete)
            {
                EmitNumericOsc(priorOsc, priorOscEscaped ? "\x1b\\"u8 : raw, TerminalReplyKind.Other);
                return;
            }
            if (!priorOscEscaped && (awaitColor || AwaitingStartupReply) && raw.SequenceEqual("\x1b"u8) && suffix.StartsWith("\\"u8))
            {
                // The pin emitted its Escape and backslash separately after its own
                // key timeout. Join them only if the actual adjacent byte is '\'.
                numericOscFragment = priorOsc;
                numericOscEscaped = true;
                return;
            }
        }
        if (sentinel && record.kind == OT_INPUT_REPLY && (record.flags & OT_INPUT_REPLY_FRAGMENT) != 0 &&
            raw.StartsWith("\x1b]"u8) && TerminalReply.IsNumericOscCommand(raw[2..]) && !suffix.IsEmpty && suffix[0] is 7 or 27)
        {
            // ABI 2 may split a semicolonless OSC into an OSC fragment and a key
            // record for its actual wire terminator when the reply hint is active.
            numericOscFragment = raw.ToArray();
            return;
        }

        // Constructors/ToArray own the bytes before any following feed reuses the sink.
        InputEventArgs? input = ((uint)record.kind) switch
        {
            // The pin accepts a numeric parameter on an rxvt lower-case arrow. On the wire
            // numeric CSI ... c is a device-attributes reply, not the unparameterized Shift+Right.
            OT_INPUT_KEY when raw.Length > 3 && raw.StartsWith("\x1b["u8) && raw[^1] == 'c' =>
                new TerminalReplyEventArgs(TerminalReplyKind.Other, raw.ToArray()),
            OT_INPUT_KEY => Key(record, raw, text),
            OT_INPUT_MOUSE when raw.StartsWith("\x1b[<"u8) => mouse.Sgr(raw),
            OT_INPUT_MOUSE when raw.Length == 6 && raw.StartsWith("\x1b[M"u8) => mouse.X10(raw),
            OT_INPUT_FOCUS => new TerminalFocusEventArgs(record.action == OT_INPUT_FOCUS_IN, raw.ToArray()),
            OT_INPUT_REPLY => new TerminalReplyEventArgs((record.flags & OT_INPUT_REPLY_FRAGMENT) != 0 ? TerminalReplyKind.Fragment :
                (record.flags & OT_INPUT_REPLY_CURSOR_POSITION) != 0 ? TerminalReplyKind.CursorPosition : TerminalReply.Classify(raw), raw.ToArray()),
            _ => throw new IOException($"Unexpected native input record kind {record.kind}."),
        };
        if (input is not null) emit(input);
    }

    private void EmitNumericOsc(byte[] prefix, ReadOnlySpan<byte> tail, TerminalReplyKind kind)
    {
        CheckLimit(prefix.Length + tail.Length);
        byte[] sequence = new byte[prefix.Length + tail.Length];
        prefix.CopyTo(sequence, 0);
        tail.CopyTo(sequence.AsSpan(prefix.Length));
        emit(new TerminalReplyEventArgs(kind, sequence));
    }

    private KeyEventArgs Key(ot_input_event record, ReadOnlySpan<byte> raw, ReadOnlySpan<byte> text)
    {
        bool kitty = (record.flags & OT_INPUT_KEY_KITTY) != 0;
        if (raw.StartsWith("\x1b[27;"u8) && raw[^1] == '~' || kitty && !KittyKeyboard)
            return (raw[0] == 27 && raw.Length >= 3 && raw[1] == '[' ? EnhancedKeyDecoder.ModifyOtherKeys(raw) : null)
                ?? new("unknown", rawBytes: raw.ToArray());
        if (!kitty && record.modifiers > 31 && raw.Length >= 3 && raw[0] == 27 && raw[1] is (byte)'[' or (byte)'O')
            return new("unknown", rawBytes: raw.ToArray()); // Do not type a late 1;column CPR as F3 with lock/Meta bits.
        if ((record.flags & OT_INPUT_KEY_TEXT_TRUNCATED) != 0)
            throw new IOException("Associated key text exceeded the pinned native parser's record limit.");

        int code = checked((int)record.code);
        KeyModifiers mods = (KeyModifiers)(record.modifiers & 63);
        KeyLocks locks = (KeyLocks)(record.modifiers >> 6);
        bool typed = (record.flags & OT_INPUT_KEY_TYPED) != 0;
        // The pin uses the Enter code for both CR/LF. The raw wire still distinguishes Alt+LF
        // from Alt+Enter. Do not apply this to functional Kitty Enter or SS3 keys.
        if (!kitty && raw.SequenceEqual("\x1b\n"u8))
            return LegacyKeyDecoder.Character(new Rune('\n'), raw.ToArray(), mods);
        if (!kitty && (raw.Length == 1 && raw[0] < 128 || raw[0] != 27 && typed && raw.Length > 1 ||
            raw[0] == 27 && raw.Length > 1 && typed && raw[1] != '[' && raw[1] != 'O'))
            return LegacyKeyDecoder.Character(new Rune(raw[^1] == '\n' && !typed ? '\n' :
                raw[^1] < 32 && !typed ? raw[^1] : code), raw.ToArray(), mods);

        string? value = text.IsEmpty ? null : Encoding.UTF8.GetString(text);
        string? functional = typed ? null : EnhancedKeyDecoder.FunctionalName(code);
        string name = functional ?? (code == 0 ? value ?? "unknown" : code == 32 ? "space" : new Rune(code).ToString());
        if (functional is null && code is >= 'A' and <= 'Z') { name = name.ToLowerInvariant(); mods |= KeyModifiers.Shift; }
        KeyEventKind action = ((uint)record.action) switch
        {
            OT_INPUT_KEY_PRESS => KeyEventKind.Press,
            OT_INPUT_KEY_REPEAT => KeyEventKind.Repeat,
            OT_INPUT_KEY_RELEASE => KeyEventKind.Release,
            _ => throw new IOException($"Unexpected native key action {record.action}."),
        };
        if (action == KeyEventKind.Release) value = null;
        if (kitty && action != KeyEventKind.Release && raw[^1] == 'u' && functional is null && code != 0)
        {
            int separator = raw.IndexOf((byte)';');
            int textSeparator = separator < 0 ? -1 : raw[(separator + 1)..^1].IndexOf((byte)';');
            bool associatedText = textSeparator >= 0 && separator + textSeparator + 2 < raw.Length - 1;
            // The pin's uppercase table covers only selected scripts, and doesn't suppress
            // shortcut text. Apply the same C# synthesis as Managed only when text was omitted.
            if (!associatedText)
                value = EnhancedKeyDecoder.SynthesizePrintableText(code,
                    ShiftedCode(raw[..(separator < 0 ? raw.Length - 1 : separator)]), mods, locks);
        }
        int? keyCode = kitty ? code : null;
        if (kitty && raw[^1] == 'u')
        {
            // The ABI canonicalizes e.g. Kitty 57344 to Escape 27. Keep the raw numeric
            // identity on the public event (and hence Core's `[57344u` sequence code).
            int bracket = raw.IndexOf((byte)'[');
            if (bracket >= 0 && Utf8Parser.TryParse(raw[(bracket + 1)..^1], out int wireCode, out _)) keyCode = wireCode;
        }
        return new(name, mods, value, raw.ToArray(), action, kitty ? InputProtocol.KittyKeyboard : InputProtocol.Legacy,
            locks, keyCode, record.base_code == 0 ? null : checked((int)record.base_code));
    }

    private static int ShiftedCode(ReadOnlySpan<byte> field)
    {
        int colon = field.IndexOf((byte)':');
        if (colon < 0) return 0;
        ReadOnlySpan<byte> shifted = field[(colon + 1)..];
        int end = shifted.IndexOf((byte)':');
        if (end >= 0) shifted = shifted[..end];
        return Utf8Parser.TryParse(shifted, out int code, out int consumed) && consumed == shifted.Length && code > 0 &&
            Rune.IsValid(code) && !Rune.IsControl(new Rune(code)) ? code : 0;
    }

    private void CheckLimit(int length)
    {
        if (length > options.MaxSequenceBytes) throw SequenceOverflow();
    }

    private IOException SequenceOverflow() => new($"Terminal escape sequence exceeded the configured {options.MaxSequenceBytes}-byte limit or the pinned native parser's unit limit.");

    private void AddPaste(ReadOnlySpan<byte> data)
    {
        if (data.Length > options.MaxPasteBytes - paste!.Count)
            throw new IOException($"Terminal paste exceeded {options.MaxPasteBytes} bytes.");
        Append(paste, data);
    }

    internal void Complete()
    {
        if (interrupted()) return;
        if (paste is not null)
        {
            // Native streams paste bytes but has no EOF record; any retained delimiter prefix is
            // literal paste at EOF, not a synthetic end marker or a key.
            AddPaste(CollectionsMarshal.AsSpan(pending));
            emit(new PasteEventArgs(CollectionsMarshal.AsSpan(paste).ToArray(), isComplete: false));
        }
        else if (pending.Count != 0)
        {
            ReadOnlySpan<byte> wire = CollectionsMarshal.AsSpan(pending);
            if (HoldingNumericOscTerminator)
            {
                EmitNumericOsc(numericOscFragment!, wire, TerminalReplyKind.Fragment);
                return;
            }
            if ((awaitKittyImageReply || AwaitingStartupReply) && wire[0] == '_' && TerminalReply.IsKittyImageReplyPrefix(wire[1..]))
            {
                if (TerminalReply.HasRecoveredKittyImageHeader(wire))
                    emit(new TerminalReplyEventArgs(TerminalReplyKind.Fragment, [0x1b, .. wire]));
                else
                {
                    emit(LegacyKeyDecoder.Character(new Rune('_'), [(byte)'_']));
                    if (wire.Length > 1 && !interrupted()) emit(new TerminalReplyEventArgs(TerminalReplyKind.Fragment, wire[1..].ToArray()));
                }
                return;
            }
            // A lone Escape can already have been delivered before native recognized an awaited
            // reply. The retained bytes then begin at its introducer, not at that retired Escape.
            if (AwaitingStartupReply && wire.Length >= 2 && TerminalReply.BeginsReply(wire[0], wire[1]) ||
                awaitColor && wire[0] == ']' && (wire.Length == 1 || TerminalReply.Digit(wire[1])) ||
                awaitPixels && wire[0] == '[' && TerminalReply.IsPixelReplyPrefix(wire[1..]))
            {
                emit(new TerminalReplyEventArgs(TerminalReplyKind.Fragment, wire.ToArray()));
                return;
            }
            // Replay only the unresolved suffix at EOF, never bytes already represented by records.
            TerminalInputParser suffix = new(options, emit, interrupted)
            {
                AwaitingStartupReply = AwaitingStartupReply,
                AwaitingColorReply = awaitColor,
                AwaitingPixelReply = awaitPixels,
                AwaitingKittyImageReply = awaitKittyImageReply,
            };
            suffix.Feed(wire);
            suffix.Complete();
        }
    }

    internal void ResetMouse() => mouse.Reset();

    internal void Reset(bool nativeAvailable)
    {
        pending.Clear(); retired = 0; paste = null; numericOscFragment = null; nativeDeadline = 0; mouse.Reset();
        baseExpectations = 0; awaitColor = awaitPixels = awaitKittyImageReply = expiredEscape = numericOscEscaped = false;
        if (!nativeAvailable) return;
        ResetNativeUnit();
        if (expectations != 0) SetExpectations(0);
    }

    private unsafe void ResetNativeUnit() => session.WithHandle((owner, handle) =>
    {
        owner.Check(Native.ot_session_input_reset(owner.Pointer, &handle, 0), "ot_session_input_reset", handle);
        return 0;
    });
}
