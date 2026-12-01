using System.Text;
using Microsoft.Extensions.Logging;

namespace Bbt.OpenTui.Runtime;

internal sealed class ConsoleHistory
{
    internal const int LineLimit = 1_000, LineLengthLimit = 1_024, WriteLimit = 16_384;
    private const string Truncation = "…";
    private readonly object gate = new();
    private readonly LinkedList<Line> lines = new();
    private long revision;
    private volatile bool active;
    private Action? changed;

    internal bool Active => active;

    internal void Start(Action notify)
    {
        lock (gate) { changed = notify; active = true; }
    }

    internal void Stop()
    {
        lock (gate) { active = false; changed = null; lines.Clear(); }
    }

    internal sealed class Line(LogLevel level)
    {
        internal readonly LogLevel Level = level;
        internal readonly StringBuilder Text = new();
        internal bool Truncated, PendingCr;
    }

    // These cursors are separate for stdout and stderr. All mutable state, including the
    // cursors, is used under the history lock. A forgotten partial cannot grow off-ring.
    internal sealed class Source(LogLevel level)
    {
        internal readonly LogLevel Level = level;
        internal LinkedListNode<Line>? Partial;
        internal bool Retired;
    }

    internal void Retire(Source source)
    {
        lock (gate) { source.Retired = true; source.Partial = null; }
    }

    internal void Write(Source source, ReadOnlySpan<char> text, bool endLine)
    {
        if (text.IsEmpty && !endLine) return;
        lock (gate)
        {
            if (!active || source.Retired) return;
            Append(source, text, endLine);
            revision++;
        }
        Volatile.Read(ref changed)?.Invoke(); // No history lock across producer notification.
    }

    internal void Log(LogLevel level, string category, string text, string? detail)
    {
        lock (gate)
        {
            if (!active) return;
            Source source = new(level);
            if (category.Length != 0)
            {
                Append(source, category, false);
                Append(source, ": ", false);
            }
            Append(source, text, true);
            if (!string.IsNullOrEmpty(detail)) Append(source, detail, true);
            revision++;
        }
        Volatile.Read(ref changed)?.Invoke();
    }

    private void Append(Source source, ReadOnlySpan<char> text, bool endLine)
    {
        foreach (char value in text[..Math.Min(text.Length, WriteLimit)])
        {
            Line line = Current(source);
            if (value == '\n') { line.PendingCr = false; source.Partial = null; continue; }
            if (line.PendingCr) AppendCell(line, '\r');
            line.PendingCr = value == '\r';
            if (!line.PendingCr) AppendCell(line, value);
        }
        if (text.Length > WriteLimit) Current(source).Truncated = true;
        if (endLine)
        {
            Current(source).PendingCr = false;
            source.Partial = null;
        }
    }

    private Line Current(Source source)
    {
        if (source.Partial?.List is not null) return source.Partial.Value;
        if (lines.Count == LineLimit) lines.RemoveFirst();
        source.Partial = lines.AddLast(new Line(source.Level));
        return source.Partial.Value;
    }

    private static void AppendCell(Line line, char value)
    {
        if (line.Truncated) return;
        bool escape = char.IsControl(value) && value != '\t';
        if (line.Text.Length > LineLengthLimit - (escape ? 4 : 1)) { line.Truncated = true; return; }
        if (escape) line.Text.Append('\\').Append('x').Append(((int)value).ToString("X2"));
        else line.Text.Append(value);
    }

    internal static string FormatFailure(string type, string message)
    {
        Line line = new(LogLevel.Critical);
        foreach (char value in type)
        {
            AppendCell(line, value);
            if (line.Truncated) return Format(line);
        }
        AppendCell(line, ':');
        AppendCell(line, ' ');
        foreach (char value in message)
        {
            AppendCell(line, value is '\r' or '\n' ? ' ' : value);
            if (line.Truncated) break;
        }
        return Format(line);
    }

    internal long Revision { get { lock (gate) return revision; } }

    internal (long Revision, (string Text, LogLevel Level)[] Lines) Snapshot()
    {
        lock (gate)
        {
            var snapshot = new (string, LogLevel)[lines.Count];
            int index = 0;
            foreach (Line line in lines)
                snapshot[index++] = (Format(line), line.Level);
            return (revision, snapshot);
        }
    }

    private static string Format(Line line)
    {
        string text = line.Text.ToString() + (line.Truncated ? Truncation : line.PendingCr ? "\\x0D" : "");
        // TextWriter accepts independent UTF-16 code units; native requires valid UTF-8.
        return text.Any(char.IsSurrogate) ? Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text)) : text;
    }
}
