using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Bbt.OpenTui.Runtime;

// The supported native RID is linux-x64. Poll avoids an uncancellable blocked stdin ReadAsync.
// Raw bytes go to the host's single input pipeline; protocol decoding is implemented separately.
internal sealed partial class TerminalInput(TimeProvider clock) : IHostInput
{
    private Termios saved;
    private bool raw;
    private static int active;

    public Task RunAsync(Action<ReadOnlyMemory<byte>> input, Action<TerminalSize> resize, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException("Terminal input currently supports Linux x64.");
        if (Interlocked.CompareExchange(ref active, 1, 0) != 0)
            throw new InvalidOperationException("A terminal input reader is already running.");
        try
        {
            if (GetAttributes(0, out saved) != 0) throw Error();
            Termios attributes = saved;
            MakeRaw(ref attributes);
            if (SetAttributes(0, 0, ref attributes) != 0) throw Error();
            raw = true;
            return ReadAsync(input, resize, cancellationToken);
        }
        catch { Volatile.Write(ref active, 0); throw; }
    }

    private async Task ReadAsync(Action<ReadOnlyMemory<byte>> input, Action<TerminalSize> resize, CancellationToken cancellationToken)
    {
        byte[] bytes = new byte[4096];
        TerminalSize previous = GetSize();
        while (!cancellationToken.IsCancellationRequested)
        {
            int count = ReadAvailable(bytes);
            if (count < 0) return; // EOF/hangup.
            if (count > 0) input(bytes.AsMemory(0, count));
            TerminalSize size = GetSize();
            if (size != previous) { previous = size; resize(size); }
            await Task.Delay(TimeSpan.FromMilliseconds(20), clock, cancellationToken).ConfigureAwait(false);
        }
    }

    private static unsafe int ReadAvailable(byte[] bytes)
    {
        PollFd fd = new() { Descriptor = 0, Events = 1 };
        int result = Poll(ref fd, 1, 0);
        if (result < 0)
        {
            if (Marshal.GetLastPInvokeError() == 4) return 0; // EINTR
            throw Error();
        }
        if (result == 0) return 0;
        if ((fd.ReturnedEvents & 1) == 0)
        {
            if ((fd.ReturnedEvents & 8) != 0) throw new IOException("Terminal input poll failed.");
            return -1;
        }
        fixed (byte* pointer = bytes)
        {
            nint count = Read(0, pointer, (nuint)bytes.Length);
            if (count < 0) throw Error();
            return count == 0 ? -1 : checked((int)count);
        }
    }

    internal static TerminalSize GetSize() => new(Math.Max(1, Console.WindowWidth), Math.Max(1, Console.WindowHeight));

    public void Dispose()
    {
        if (!raw) return;
        raw = false;
        try { if (SetAttributes(0, 0, ref saved) != 0) throw Error(); }
        finally { Volatile.Write(ref active, 0); }
    }

    private static IOException Error() => new("Terminal input failed.", new Win32Exception(Marshal.GetLastPInvokeError()));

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

    [LibraryImport("libc", EntryPoint = "tcgetattr", SetLastError = true)]
    private static partial int GetAttributes(int fd, out Termios attributes);
    [LibraryImport("libc", EntryPoint = "tcsetattr", SetLastError = true)]
    private static partial int SetAttributes(int fd, int action, ref Termios attributes);
    [LibraryImport("libc", EntryPoint = "cfmakeraw")]
    private static partial void MakeRaw(ref Termios attributes);
    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)]
    private static partial int Poll(ref PollFd fd, nuint count, int timeout);
    [LibraryImport("libc", EntryPoint = "read", SetLastError = true)]
    private static unsafe partial nint Read(int fd, byte* bytes, nuint count);
}
