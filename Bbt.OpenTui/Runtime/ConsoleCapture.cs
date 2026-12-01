using System.Text;
using Microsoft.Extensions.Logging;

namespace Bbt.OpenTui.Runtime;

/// <summary>One lease over process Console.Out/Error; never used as a Session transport.</summary>
internal sealed class ConsoleCapture : IDisposable
{
    private static readonly object Gate = new();
    private static ConsoleCapture? current;
    private readonly TextWriter originalOut, originalError;
    private readonly CaptureWriter stdout, stderr;

    private ConsoleCapture(ConsoleHistory history)
    {
        originalOut = Console.Out;
        originalError = Console.Error;
        stdout = new(history, LogLevel.Information);
        stderr = new(history, LogLevel.Error);
    }

    internal static ConsoleCapture Acquire(ConsoleHistory history)
    {
        lock (Gate)
        {
            if (current is not null) throw new InvalidOperationException("Another terminal host owns Console output capture.");
            ConsoleCapture lease = new(history);
            try
            {
                Console.SetOut(lease.stdout);
                Console.SetError(lease.stderr);
                return current = lease;
            }
            catch
            {
                lease.Restore();
                throw;
            }
        }
    }

    public void Dispose()
    {
        lock (Gate)
        {
            if (!ReferenceEquals(current, this)) return;
            try { Restore(); }
            finally { current = null; }
        }
    }

    private void Restore()
    {
        stdout.Retire();
        stderr.Retire();
        try { Console.SetOut(originalOut); }
        finally { Console.SetError(originalError); }
    }

    private sealed class CaptureWriter(ConsoleHistory history, LogLevel level) : TextWriter
    {
        private readonly ConsoleHistory.Source source = new(level);
        private volatile ConsoleHistory? sink = history;
        public override Encoding Encoding => Encoding.UTF8;

        // A stale copy must never forward to an old real stream during a subsequent lease.
        // Do not flush, dispose or call application code on any original writer.
        internal void Retire() => Interlocked.Exchange(ref sink, null)?.Retire(source);
        public override void Write(char value) => Write(new ReadOnlySpan<char>(in value));
        public override void Write(string? value) => Write(value.AsSpan());
        public override void Write(ReadOnlySpan<char> buffer) => sink?.Write(source, buffer, false);
        public override void Write(char[]? buffer) => Write(buffer.AsSpan());
        public override void Write(char[] buffer, int index, int count)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            Write(buffer.AsSpan(index, count));
        }
        public override void Write(StringBuilder? value) => WriteBuilder(value, false);
        public override void WriteLine() => WriteLine(ReadOnlySpan<char>.Empty);
        public override void WriteLine(char value) => WriteLine(new ReadOnlySpan<char>(in value));
        public override void WriteLine(string? value) => WriteLine(value.AsSpan());
        public override void WriteLine(ReadOnlySpan<char> buffer) => sink?.Write(source, buffer, true);
        public override void WriteLine(char[]? buffer) => WriteLine(buffer.AsSpan());
        public override void WriteLine(char[] buffer, int index, int count)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            WriteLine(buffer.AsSpan(index, count));
        }
        public override void WriteLine(StringBuilder? value) => WriteBuilder(value, true);

        private void WriteBuilder(StringBuilder? value, bool endLine)
        {
            if (value is null) { if (endLine) WriteLine(); return; }
            // Include one excess code unit so bounded append can mark truncation.
            sink?.Write(source, value.ToString(0, Math.Min(value.Length, ConsoleHistory.WriteLimit + 1)), endLine);
        }
    }
}
