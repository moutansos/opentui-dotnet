using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Bbt.OpenTui.Rendering;

/// <summary>A synchronous borrowed-byte writer. Return only the actually delivered prefix,
/// zero for pressure, or -1 for transport failure. Never retain the span or block on owner work.</summary>
public delegate long SessionOutputWriter(ReadOnlySpan<byte> bytes);

/// <summary>One immutable transport per Session. Streams and callbacks are borrowed, never disposed.
/// Stream delivery awaits BOTH WriteAsync and FlushAsync before acknowledgement. Use Writer for partial writes.</summary>
public sealed partial class SessionOutput
{
    internal enum OutputKind { Memory, StandardOutput, Stream, Writer, HostedStandardOutput }
    internal OutputKind Kind { get; }
    internal Stream? Stream { get; }
    internal SessionOutputWriter? Write { get; }
    internal MemoryStream? Memory { get; }
    internal int MemoryLimit { get; }
    internal bool UsePostedStdout { get; }
    internal WindowsStdout? Windows { get; private set; }
    private int bound;
    private volatile bool cancelHostedStdout;
    private SessionOutput(OutputKind kind, Stream? stream = null, SessionOutputWriter? writer = null, int memoryLimit = 8_388_608,
        bool postedStdout = false)
    {
        Kind = kind; Stream = stream; Write = writer; MemoryLimit = memoryLimit; UsePostedStdout = postedStdout;
        if (kind == OutputKind.Memory) Memory = new();
    }
    /// <summary>Bounded retained ANSI bytes. Exceeding the bound fails transport rather than dropping/replaying bytes.</summary>
    public static SessionOutput MemoryOutput(int maxRetainedBytes = 8_388_608)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxRetainedBytes);
        return new(OutputKind.Memory, memoryLimit: maxRetainedBytes);
    }
    /// <summary>Write to process stdout. On Windows the Session borrows the stdout handle present
    /// at construction and uses asynchronous copied delivery. Keep that handle open until the
    /// Session is disposed. The caller owns console modes and code pages. Windows consoles admit one ordinary frame or
    /// write at a time, and raw writes must contain complete UTF-8 scalars. Redirected handles
    /// receive bytes verbatim.</summary>
    public static SessionOutput StandardOutput() => new(OutputKind.StandardOutput);
    internal static SessionOutput HostedStandardOutput(bool posted = false) => new(OutputKind.HostedStandardOutput, postedStdout: posted);
    internal void CancelHostedStdout()
    {
        cancelHostedStdout = true;
        Windows?.Cancel();
    }

    // The pinned native writer polls indefinitely after EAGAIN and cannot be joined by
    // cancellation. An already nonblocking stdout needs the cancellable copied-output sink.
    internal static bool CanPostHostedStdout()
    {
        if (!OperatingSystem.IsLinux()) return false;
        int flags = GetFileFlags(1, 3); // Linux F_GETFL
        return flags >= 0 && (flags & 0x800) == 0; // O_NONBLOCK
    }

    // Runs on the existing copied-output worker, not the Context owner. Neither poll nor
    // write changes fd flags. A blocking write that has already entered the kernel must
    // still settle; the copied ticket keeps the terminal lease held even after cancellation.
    internal unsafe void WriteHostedStdout(ReadOnlySpan<byte> bytes)
    {
        while (!bytes.IsEmpty)
        {
            if (cancelHostedStdout) throw new OperationCanceledException();
            PollFd fd = new() { Descriptor = 1, Events = 4 }; // POLLOUT
            int ready = Poll(ref fd, 1, 20);
            int error = Marshal.GetLastPInvokeError();
            if (ready == 0 || (ready < 0 && error == 4)) continue;
            if (ready < 0) throw new HostedStdoutException(error);
            if ((fd.ReturnedEvents & (8 | 16 | 32)) != 0) throw new HostedStdoutException(); // ERR/HUP/NVAL
            if ((fd.ReturnedEvents & 4) == 0) continue;
            if (cancelHostedStdout) throw new OperationCanceledException();
            fixed (byte* data = bytes)
            {
                nint written = WriteStdout(1, data, (nuint)Math.Min(bytes.Length, 4096)); // Linux PIPE_BUF
                error = Marshal.GetLastPInvokeError();
                if (written < 0 && error is 4 or 11) continue; // EINTR/EAGAIN
                if (written <= 0) throw new HostedStdoutException(written < 0 ? error : null);
                bytes = bytes[(int)written..];
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd { public int Descriptor; public short Events, ReturnedEvents; }
    [LibraryImport("libc", EntryPoint = "fcntl")]
    private static partial int GetFileFlags(int fd, int command);
    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)]
    private static partial int Poll(ref PollFd fd, nuint count, int timeout);
    [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
    private static unsafe partial nint WriteStdout(int fd, byte* bytes, nuint count);
    public static SessionOutput ToStream(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanWrite) throw new ArgumentException("Output must be writable.", nameof(stream));
        return new(OutputKind.Stream, stream);
    }
    public static SessionOutput ToWriter(SessionOutputWriter writer) => new(OutputKind.Writer, writer: writer ?? throw new ArgumentNullException(nameof(writer)));
    internal void Bind()
    {
        if (Interlocked.Exchange(ref bound, 1) != 0) throw new InvalidOperationException("An output strategy belongs to exactly one Session.");
        if (OperatingSystem.IsWindows() && Kind is OutputKind.StandardOutput or OutputKind.HostedStandardOutput) Windows = new();
    }
}

internal sealed class HostedStdoutException(int? errno = null) : IOException("Terminal output disconnected.",
    errno is { } value ? new Win32Exception(value) : null);
