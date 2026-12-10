using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Bbt.OpenTui.Rendering;

// The worker performs only OS I/O. The owner handles all ticket and Context calls.
internal sealed partial class WindowsStdout
{
    private const uint MaxWrite = 65536;
    private readonly object gate = new();
    private volatile bool cancelled;
    private SafeWaitHandle? synchronousWriter;
    internal nint Handle { get; }
    internal bool IsConsole { get; }

    internal WindowsStdout()
    {
        Handle = WindowsConsole.GetStdHandle(WindowsConsole.StandardOutput);
        IsConsole = WindowsConsole.GetConsoleMode(Handle, out _) != 0;
    }

    internal void Cancel()
    {
        lock (gate)
        {
            if (cancelled) return;
            cancelled = true;
            // A synchronous write can occupy the last pool thread. Use a dedicated
            // cancellation thread only while a synchronous writer needs to settle.
            if (synchronousWriter is not null)
                new Thread(CancelSynchronousWrite) { IsBackground = true, Name = "OpenTUI stdout cancellation" }.Start();
        }
    }

    private void CancelSynchronousWrite()
    {
        lock (gate)
        {
            while (synchronousWriter is not null)
            {
                // A writer can be between its cancellation check and entering the syscall.
                // Retrying closes that race. Hold the gate only through the cancel request
                // so this thread cannot target unrelated work on a reused pool thread.
                _ = CancelSynchronousIo(synchronousWriter);
                Monitor.Wait(gate, 20);
            }
        }
    }

    internal void Write(ReadOnlySpan<byte> bytes)
    {
        CheckCancellation();
        nint handle = Handle;
        if (handle == 0 || handle == -1) throw new HostedStdoutException(6); // ERROR_INVALID_HANDLE
        if (!IsConsole)
        {
            // FILE_SYNCHRONOUS_IO_ALERT | FILE_SYNCHRONOUS_IO_NONALERT. The pinned
            // native writer declines overlapped handles using this same query.
            int status = NtQueryInformationFile(handle, out _, out uint mode, sizeof(uint), 16); // FileModeInformation
            if (status < 0) throw new HostedStdoutException(unchecked((int)RtlNtStatusToDosError(status)));
            if ((mode & 0x30) == 0)
            {
                WriteOverlapped(handle, bytes);
                return;
            }
        }

        using SafeWaitHandle thread = OpenThread(1, 0, GetCurrentThreadId()); // THREAD_TERMINATE (required by CancelSynchronousIo)
        if (thread.IsInvalid) throw Error();
        lock (gate)
        {
            CheckCancellation();
            synchronousWriter = thread;
        }
        try
        {
            if (IsConsole) WriteConsole(handle, TerminalControlEncoding.Utf8.GetString(bytes));
            else WriteBytes(handle, bytes);
        }
        finally
        {
            lock (gate)
            {
                synchronousWriter = null;
                Monitor.PulseAll(gate);
            }
        }
    }

    // Match the pin's boundary check. The strict UTF-8 decoder validates complete
    // prefixes on the worker; invalid bytes cannot be silently acknowledged.
    internal static int CompleteUtf8Prefix(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty) return 0;
        int lead = bytes.Length - 1;
        while (lead > 0 && bytes.Length - lead < 4 && (bytes[lead] & 0xc0) == 0x80) lead--;
        int length = bytes[lead] switch
        {
            >= 0xc0 and < 0xe0 => 2,
            >= 0xe0 and < 0xf0 => 3,
            >= 0xf0 and < 0xf8 => 4,
            _ => 1,
        };
        return length > bytes.Length - lead ? lead : bytes.Length;
    }

    private unsafe void WriteConsole(nint handle, ReadOnlySpan<char> text)
    {
        while (!text.IsEmpty)
        {
            CheckCancellation();
            int count = Math.Min(4096, text.Length);
            if (char.IsHighSurrogate(text[count - 1])) count--;
            fixed (char* data = text)
            {
                if (WriteConsoleW(handle, data, (uint)count, out uint written, 0) == 0) throw Error();
                // If the console reports a partial write inside a pair, the transport
                // cannot undo that prefix or send a standalone low surrogate.
                if (written == 0 || written > count || char.IsHighSurrogate(text[(int)written - 1]))
                    throw new HostedStdoutException();
                text = text[(int)written..];
            }
        }
    }

    private unsafe void WriteBytes(nint handle, ReadOnlySpan<byte> bytes)
    {
        while (!bytes.IsEmpty)
        {
            CheckCancellation();
            uint count = Math.Min(MaxWrite, (uint)bytes.Length);
            fixed (byte* data = bytes)
            {
                uint written;
                if (WriteFile(handle, data, count, &written, null) == 0) throw Error();
                if (written == 0 || written > count) throw new HostedStdoutException();
                bytes = bytes[(int)written..];
            }
        }
    }

    private unsafe void WriteOverlapped(nint handle, ReadOnlySpan<byte> bytes)
    {
        using SafeWaitHandle signal = CreateEvent(0, 1, 0, 0);
        if (signal.IsInvalid) throw Error();
        // An explicit, tagged event keeps completions out of the handle owner's IOCP.
        // Overlapped disk handles don't use a file pointer; append without an offset race.
        uint offset = GetFileType(handle) == 1 ? uint.MaxValue : 0; // FILE_TYPE_DISK
        while (!bytes.IsEmpty)
        {
            CheckCancellation();
            uint count = Math.Min(MaxWrite, (uint)bytes.Length);
            Overlapped request = new() { Event = signal.DangerousGetHandle() | 1, Offset = offset, OffsetHigh = offset };
            fixed (byte* data = bytes)
            {
                if (WriteFile(handle, data, count, null, &request) == 0)
                {
                    if (Marshal.GetLastPInvokeError() != 997) throw Error(); // ERROR_IO_PENDING
                    uint wait;
                    do { wait = WaitForSingleObject(signal, 20); } while (wait == 258 && !cancelled); // WAIT_TIMEOUT
                    if (wait != 0) _ = CancelIoEx(handle, &request);
                }
                // Even cancellation must settle before the pinned buffer and request go away.
                if (GetOverlappedResult(handle, &request, out uint written, 1) == 0) throw Error();
                if (written == 0 || written > count) throw new HostedStdoutException();
                bytes = bytes[(int)written..];
            }
        }
    }

    private void CheckCancellation()
    {
        if (cancelled) throw new OperationCanceledException();
    }

    private Exception Error()
    {
        int error = Marshal.GetLastPInvokeError();
        return cancelled && error == 995 ? new OperationCanceledException() : new HostedStdoutException(error);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock { public nint Status; public nuint Information; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Overlapped
    {
        public nuint Internal, InternalHigh;
        public uint Offset, OffsetHigh;
        public nint Event;
    }

    [LibraryImport("ntdll")]
    private static partial int NtQueryInformationFile(nint handle, out IoStatusBlock status, out uint information,
        uint length, int informationClass);
    [LibraryImport("ntdll")]
    private static partial uint RtlNtStatusToDosError(int status);
    [LibraryImport("kernel32", SetLastError = true)]
    private static unsafe partial int WriteConsoleW(nint handle, char* text, uint count, out uint written, nint reserved);
    [LibraryImport("kernel32", SetLastError = true)]
    private static unsafe partial int WriteFile(nint handle, byte* bytes, uint count, uint* written, Overlapped* overlapped);
    [LibraryImport("kernel32", SetLastError = true)]
    private static unsafe partial int GetOverlappedResult(nint handle, Overlapped* overlapped, out uint written, int wait);
    [LibraryImport("kernel32", SetLastError = true)]
    private static unsafe partial int CancelIoEx(nint handle, Overlapped* overlapped);
    [LibraryImport("kernel32", EntryPoint = "CreateEventW", SetLastError = true)]
    private static partial SafeWaitHandle CreateEvent(nint attributes, int manualReset, int initialState, nint name);
    [LibraryImport("kernel32", SetLastError = true)]
    private static partial uint WaitForSingleObject(SafeWaitHandle handle, uint milliseconds);
    [LibraryImport("kernel32", SetLastError = true)]
    private static partial uint GetFileType(nint handle);
    [LibraryImport("kernel32", SetLastError = true)]
    private static partial SafeWaitHandle OpenThread(uint access, int inherit, uint threadId);
    [LibraryImport("kernel32")]
    private static partial uint GetCurrentThreadId();
    [LibraryImport("kernel32", SetLastError = true)]
    private static partial int CancelSynchronousIo(SafeWaitHandle thread);
}

internal static partial class WindowsConsole
{
    internal const int StandardInput = -10, StandardOutput = -11;

    [LibraryImport("kernel32", SetLastError = true)]
    internal static partial nint GetStdHandle(int id);

    [LibraryImport("kernel32", SetLastError = true)]
    internal static partial int GetConsoleMode(nint handle, out uint mode);

    [LibraryImport("kernel32", SetLastError = true)]
    internal static partial int SetConsoleMode(nint handle, uint mode);
}
