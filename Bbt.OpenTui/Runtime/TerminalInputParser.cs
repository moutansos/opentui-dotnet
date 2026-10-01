using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using Bbt.OpenTui.Input;

namespace Bbt.OpenTui.Runtime;

/// <summary>Incremental byte parser. Neither read boundaries nor UTF-16 code units are input events.</summary>
internal sealed class TerminalInputParser(TerminalInputOptions options, Action<InputEventArgs> emit, Func<bool>? interrupted = null)
{
    private enum State { Text, Escape, AltText, Csi, Ss3, ControlString, Mouse, Paste }
    private State state;
    private readonly List<byte> sequence = [];
    private readonly List<byte> scalar = [];
    private readonly List<byte> paste = [];
    private readonly List<byte> delimiter = [];
    private static ReadOnlySpan<byte> PasteEnd => "\x1b[201~"u8;

    internal bool NeedsEscapeTimeout => state is State.Escape or State.Csi or State.Ss3 or State.ControlString or State.Mouse;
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
            ExpireEscape();
            FeedByte(value);
            return;
        }
        AddSequence(value);
        if (state == State.ControlString)
        {
            if (value == 7 || (value == (byte)'\\' && sequence[^2] == 27)) ResetSequence();
            return; // OSC/DCS/APC replies are not keyboard input. Negotiation belongs to #39.
        }
        if (state == State.Mouse)
        {
            if (sequence.Count == 6) ResetSequence(); // Legacy X10 mouse report.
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
                KeyEventArgs? key = LegacyKeyDecoder.Decode(CollectionsMarshal.AsSpan(sequence));
                if (key is not null) emit(key);
                ResetSequence();
            }
        }
        else if (value < 0x20 || value > 0x3f) ExpireEscape();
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
        Feed(tail); // Deterministic recovery: Escape followed by the unfinished literal suffix.
    }

    private void EmitEscape()
    {
        emit(new KeyEventArgs("escape", rawBytes: new byte[] { 27 }));
        ResetSequence();
    }

    private void ResetSequence() { sequence.Clear(); state = State.Text; }

    internal void Complete()
    {
        if (Interrupted) { Reset(); return; }
        if (state == State.Paste)
        {
            foreach (byte value in delimiter) AddPaste(value);
            emit(new PasteEventArgs(paste.ToArray(), isComplete: false));
        }
        else { ExpireEscape(); FlushScalar(); }
        Reset();
    }

    internal void Reset()
    {
        ResetSequence();
        scalar.Clear();
        paste.Clear();
        delimiter.Clear();
    }
}
