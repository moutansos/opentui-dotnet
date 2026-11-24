using System.Security.Cryptography;
using System.Text;
using Bbt.OpenTui.Input;

namespace Bbt.OpenTui.Runtime;

// Only the owner produces observations; callers can read the bounded snapshot even after shutdown.
// Store descriptions, not event objects or paste payloads. Never invoke application or transport code.
internal sealed class InputShadow
{
    private const int Window = 8, Backlog = 32, Reports = 64;
    private readonly List<string> managed = [], native = [];
    private readonly Queue<InputParserDifference> differences = new(Reports);
    private readonly object gate = new();
    private long dropped;
    private bool faulted;

    internal void Managed(InputEventArgs input) => Add(managed, input);
    internal void Native(InputEventArgs input) => Add(native, input);
    internal (int Managed, int Native) Mark() => (managed.Count, native.Count);

    internal void DiscardSince((int Managed, int Native) mark)
    {
        managed.RemoveRange(mark.Managed, managed.Count - mark.Managed);
        native.RemoveRange(mark.Native, native.Count - mark.Native);
    }

    private void Add(List<string> lane, InputEventArgs input)
    {
        if (faulted) return;
        lane.Add(Describe(input));
    }

    internal void Fault(string reason)
    {
        Compare(final: true);
        Report(null, $"parser-fault:{reason}");
        faulted = true;
    }

    internal void Compare(bool final = false)
    {
        while (managed.Count != 0 && native.Count != 0)
        {
            (int m, int n) = Anchor();
            if (m >= 0)
            {
                for (int i = 0; i < Math.Max(m, n); i++) Report(i < m ? managed[i] : null, i < n ? native[i] : null);
                managed.RemoveRange(0, m + 1);
                native.RemoveRange(0, n + 1);
            }
            else if (final || Math.Min(managed.Count, native.Count) >= Window)
            {
                Report(managed[0], native[0]);
                managed.RemoveAt(0); native.RemoveAt(0);
            }
            else break;
        }
        if (!final)
        {
            // One bounded segment can temporarily get ahead while its other lane is running.
            Trim(managed, isManaged: true);
            Trim(native, isManaged: false);
            return;
        }
        foreach (string item in managed) Report(item, null);
        foreach (string item in native) Report(null, item);
        managed.Clear(); native.Clear();
    }

    private void Trim(List<string> lane, bool isManaged)
    {
        int count = lane.Count - Backlog;
        if (count <= 0) return;
        for (int i = 0; i < count; i++) Report(isManaged ? lane[i] : null, isManaged ? null : lane[i]);
        lane.RemoveRange(0, count);
    }

    private (int, int) Anchor()
    {
        int mEnd = Math.Min(managed.Count, Window), nEnd = Math.Min(native.Count, Window);
        for (int sum = 0; sum < mEnd + nEnd - 1; sum++)
            for (int m = Math.Max(0, sum - nEnd + 1); m <= Math.Min(sum, mEnd - 1); m++)
                if (managed[m] == native[sum - m]) return (m, sum - m);
        return (-1, -1);
    }

    private void Report(string? m, string? n)
    {
        lock (gate)
        {
            if (differences.Count == Reports) { differences.Dequeue(); if (dropped < long.MaxValue) dropped++; }
            differences.Enqueue(new(m, n));
        }
    }

    internal InputParserDifferences Drain()
    {
        lock (gate)
        {
            InputParserDifferences result = new(Array.AsReadOnly(differences.ToArray()), dropped);
            differences.Clear(); dropped = 0;
            return result;
        }
    }

    private static string Bytes(ReadOnlySpan<byte> bytes) => $"{bytes.Length}/{Convert.ToHexString(SHA256.HashData(bytes))}";

    private static string Describe(InputEventArgs input) => input switch
    {
        KeyEventArgs k => $"key:{(k.Key.Length <= 32 ? k.Key : Bytes(Encoding.UTF8.GetBytes(k.Key)))}:{k.Kind}:{k.Protocol}:{k.Modifiers}:{k.Locks}:{k.KeyCode}:{k.BaseLayoutCode}:text={
            (k.Text is null ? "none" : Bytes(Encoding.UTF8.GetBytes(k.Text)))}:raw={Bytes(k.RawBytes.Span)}",
        PasteEventArgs p => $"paste:{p.IsComplete}:{Bytes(p.Bytes.Span)}",
        MouseEventArgs m => $"mouse:{m.Kind}:{m.Protocol}:{m.Button}:{m.Modifiers}:{m.Scroll}:{m.X},{m.Y}:{m.Pixels}:raw={Bytes(m.RawBytes.Span)}",
        TerminalFocusEventArgs f => $"focus:{f.IsFocused}:raw={Bytes(f.RawBytes.Span)}",
        TerminalReplyEventArgs r => $"reply:{r.Kind}:raw={Bytes(r.Bytes)}",
        _ => throw new ArgumentException("Only decoded terminal events can enter the comparator.", nameof(input)),
    };
}
