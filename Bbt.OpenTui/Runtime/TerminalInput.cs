using System.ComponentModel;
using System.Runtime.InteropServices;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Runtime;

// Poll avoids an uncancellable blocked stdin ReadAsync.
// Raw bytes go to the host's single input pipeline; protocol decoding is implemented separately.
internal sealed partial class TerminalInput(WindowsStdout? stdout) : IHostInput
{
    private Termios saved;
    private bool raw, reserved;
    private static int active;
    private readonly WindowsTerminalInput? windows = stdout is not null ? new(stdout) : null;

    public void Reserve()
    {
        if ((windows is null && !OperatingSystem.IsLinux()) || RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64))
            throw new PlatformNotSupportedException("Terminal input requires Linux or Windows on x64 or arm64.");
        if (reserved) return;
        if (Interlocked.CompareExchange(ref active, 1, 0) != 0)
            throw new InvalidOperationException("A terminal input reader is already running.");
        reserved = true;
    }

    public void EnterRawMode()
    {
        if (windows is not null) { windows.EnterRawMode(); return; }
        if (raw) return;
        int error = GetModes(out saved);
        if (error != 0) throw InputError(error);
        Termios attributes = saved;
        MakeRaw(ref attributes);
        error = SetModes(ref attributes);
        if (error != 0) throw InputError(error);
        raw = true;
    }

    public Task RunAsync(Func<ReadOnlyMemory<byte>, Task> input, Func<TerminalSize, Action?, Task> resize, CancellationToken cancellationToken)
    {
        Action read = windows is null ? () => ReadLoop(input, resize, cancellationToken) : windows.Reader(input, resize, cancellationToken);
        return Task.Factory.StartNew(read, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public Task WatchDisconnectAsync(CancellationToken cancellationToken) => Task.Factory.StartNew(() =>
    {
        if (windows is not null) { windows.WatchDisconnect(cancellationToken); return; }
        while (!cancellationToken.IsCancellationRequested)
        {
            // Poll always returns ERR/HUP/NVAL, even with no requested read events.
            PollFd fd = new() { Descriptor = 0 };
            int result = Poll(ref fd, 1, 50);
            if (result < 0 && Marshal.GetLastPInvokeError() != 4) throw Error();
            if (result > 0 && (fd.ReturnedEvents & (8 | 16 | 32)) != 0) return;
        }
        cancellationToken.ThrowIfCancellationRequested();
    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static void ReadLoop(Func<ReadOnlyMemory<byte>, Task> input, Func<TerminalSize, Action?, Task> resize, CancellationToken cancellationToken)
    {
        byte[] bytes = new byte[4096];
        TerminalSize previous = GetLinuxSize();
        while (!cancellationToken.IsCancellationRequested)
        {
            int count = ReadAvailable(bytes);
            if (cancellationToken.IsCancellationRequested) return;
            if (count < 0) return; // EOF/hangup.
            if (count > 0) input(bytes.AsMemory(0, count)).WaitAsync(cancellationToken).GetAwaiter().GetResult();
            TerminalSize size = GetLinuxSize();
            if (size != previous)
            {
                previous = size;
                resize(size, null).WaitAsync(cancellationToken).GetAwaiter().GetResult();
            }
        }
    }

    private static unsafe int ReadAvailable(byte[] bytes)
    {
        PollFd fd = new() { Descriptor = 0, Events = 1 };
        // Wake as soon as bytes arrive. Sampling stdin every 20 ms could split
        // ESC sequences over the parser's 25 ms ambiguity window under scheduler jitter.
        int result = Poll(ref fd, 1, 20);
        if (result < 0)
        {
            if (Marshal.GetLastPInvokeError() == 4) return 0; // EINTR
            throw Error();
        }
        if (result == 0) return 0;
        if ((fd.ReturnedEvents & 1) == 0)
        {
            if ((fd.ReturnedEvents & (8 | 16 | 32)) != 0) throw new TerminalDisconnectedException(); // ERR/HUP/NVAL
            return -1;
        }
        fixed (byte* pointer = bytes)
        {
            nint count = Read(0, pointer, (nuint)bytes.Length);
            if (count < 0)
            {
                int error = Marshal.GetLastPInvokeError();
                if (error is 4 or 11) return 0; // EINTR/EAGAIN
                if (Unavailable(error)) throw new TerminalDisconnectedException();
                throw Error();
            }
            if (count == 0 && (fd.ReturnedEvents & (8 | 16 | 32)) != 0) throw new TerminalDisconnectedException();
            return count == 0 ? -1 : checked((int)count);
        }
    }

    internal TerminalSize GetSize() => windows?.GetSize() ?? GetLinuxSize();

    private static TerminalSize GetLinuxSize() => GetWindowSize(0, 0x5413, out WindowSize size) == 0 // TIOCGWINSZ
        ? new(Math.Max(1, (int)size.Columns), Math.Max(1, (int)size.Rows)) : new(1, 1);

    public void LeaveRawMode()
    {
        if (windows is not null) { windows.LeaveRawMode(); return; }
        if (!raw) return;
        // Drop unread terminal reports after ANSI restoration, before releasing stdin to the shell.
        _ = Flush(0, 0); // TCIFLUSH
        int error = SetModes(ref saved);
        if (error != 0 && !Unavailable(error)) throw InputError(error);
        raw = false;
    }

    public void Dispose()
    {
        try { LeaveRawMode(); }
        finally { if (reserved) { reserved = false; Volatile.Write(ref active, 0); } }
    }

    private static bool Unavailable(int errno) => errno is 5 or 6 or 9 or 19; // EIO, ENXIO, EBADF, ENODEV
    private static IOException Error() => InputError(Marshal.GetLastPInvokeError());
    private static IOException InputError(int error) => Unavailable(error) ? new TerminalDisconnectedException()
        : new IOException("Terminal input failed.", new Win32Exception(error));

    private static int GetModes(out Termios modes)
    {
        int error;
        do { error = GetAttributes(0, out modes) == 0 ? 0 : Marshal.GetLastPInvokeError(); } while (error == 4);
        return error;
    }

    private static int SetModes(ref Termios modes)
    {
        int error;
        do { error = SetAttributes(0, 0, ref modes) == 0 ? 0 : Marshal.GetLastPInvokeError(); } while (error == 4);
        return error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Termios
    {
        public uint Input, Output, Control, Local;
        public byte Line;
        public fixed byte Characters[32];
        public uint InputSpeed, OutputSpeed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd { public int Descriptor; public short Events, ReturnedEvents; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowSize { public ushort Rows, Columns, PixelWidth, PixelHeight; }

    [LibraryImport("libc", EntryPoint = "tcgetattr", SetLastError = true)]
    private static partial int GetAttributes(int fd, out Termios attributes);
    [LibraryImport("libc", EntryPoint = "tcsetattr", SetLastError = true)]
    private static partial int SetAttributes(int fd, int action, ref Termios attributes);
    [LibraryImport("libc", EntryPoint = "tcflush")]
    private static partial int Flush(int fd, int queue);
    [LibraryImport("libc", EntryPoint = "cfmakeraw")]
    private static partial void MakeRaw(ref Termios attributes);
    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)]
    private static partial int Poll(ref PollFd fd, nuint count, int timeout);
    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static partial int GetWindowSize(int fd, nuint request, out WindowSize size);
    [LibraryImport("libc", EntryPoint = "read", SetLastError = true)]
    private static unsafe partial nint Read(int fd, byte* bytes, nuint count);
}

internal sealed class TerminalDisconnectedException : IOException;
