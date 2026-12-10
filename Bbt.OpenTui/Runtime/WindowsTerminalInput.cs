using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using static Bbt.OpenTui.Rendering.WindowsConsole;

namespace Bbt.OpenTui.Runtime;

internal sealed partial class WindowsTerminalInput
{
    private const uint ProcessedInput = 0x01, LineInput = 0x02, EchoInput = 0x04, WindowInput = 0x08,
        MouseInput = 0x10, QuickEdit = 0x40, ExtendedFlags = 0x80, VirtualTerminalInput = 0x200;
    private const uint ProcessedOutput = 0x01, VirtualTerminalOutput = 0x04, DisableNewlineAutoReturn = 0x08;
    private nint stdin, stdout;
    private SafeFileHandle? consoleOutput;
    private uint savedInput, savedOutput;
    private bool raw;
    private TerminalSize sampledSize;

    internal void EnterRawMode()
    {
        if (raw) return;
        stdin = GetStdHandle(StandardInput);
        if (GetConsoleMode(stdin, out savedInput) == 0) throw Error();
        stdout = GetStdHandle(StandardOutput);
        bool stdoutIsConsole = GetConsoleMode(stdout, out savedOutput) != 0;
        if (!stdoutIsConsole)
        {
            // Stdout can be redirected while stdin still belongs to the console.
            consoleOutput = OpenConsoleOutput("CONOUT$", 0x80000000, 3, 0, 3, 0, 0); // GENERIC_READ, SHARE_READ | SHARE_WRITE, OPEN_EXISTING
            if (consoleOutput.IsInvalid)
            {
                Exception error = Error();
                consoleOutput.Dispose();
                consoleOutput = null;
                throw error;
            }
            stdout = 0; // The private output handle is only used for geometry.
        }

        uint inputMode = (savedInput & ~(ProcessedInput | LineInput | EchoInput | QuickEdit)) |
            WindowInput | MouseInput | ExtendedFlags | VirtualTerminalInput;
        raw = true;
        try
        {
            if (SetConsoleMode(stdin, inputMode) == 0) throw Error();
            if (stdoutIsConsole && SetConsoleMode(stdout, savedOutput | ProcessedOutput | VirtualTerminalOutput | DisableNewlineAutoReturn) == 0)
                throw Error();
            // Changes between this sample and the first wait belong to this reader generation.
            _ = GetSize();
        }
        catch (Exception error)
        {
            // Some console implementations apply mode bits even when SetConsoleMode reports failure.
            try { RestoreModes(flush: false); }
            catch (Exception cleanup) { throw new AggregateException(error, cleanup); }
            throw;
        }
    }

    internal void LeaveRawMode() => RestoreModes(flush: true);

    private void RestoreModes(bool flush)
    {
        if (!raw) return;
        raw = false;
        if (flush) _ = FlushConsoleInputBuffer(stdin);
        int inputError = SetConsoleMode(stdin, savedInput) == 0 ? Marshal.GetLastPInvokeError() : 0;
        int outputError = stdout != 0 && SetConsoleMode(stdout, savedOutput) == 0 ? Marshal.GetLastPInvokeError() : 0;
        consoleOutput?.Dispose();
        consoleOutput = null;
        if (inputError != 0 && !Disconnected(inputError))
        {
            if (outputError != 0 && !Disconnected(outputError)) throw new AggregateException(Error(inputError), Error(outputError));
            throw Error(inputError);
        }
        if (outputError != 0 && !Disconnected(outputError)) throw Error(outputError);
    }

    internal TerminalSize GetSize() => sampledSize = ReadSize(stdout != 0 ? stdout : consoleOutput!.DangerousGetHandle());

    internal Action Reader(Func<ReadOnlyMemory<byte>, Task> input, Func<TerminalSize, Action?, Task> resize, CancellationToken token)
    {
        TerminalSize initial = sampledSize;
        nint output = stdout != 0 ? stdout : consoleOutput!.DangerousGetHandle();
        nint handle = stdin;
        return () => ReadLoop(handle, output, initial, input, resize, token);
    }

    internal void WatchDisconnect(CancellationToken token)
    {
        // Do not wait on or consume console records while the shell owns input.
        while (!token.WaitHandle.WaitOne(50))
            if (GetConsoleMode(stdin, out _) == 0) throw Error();
        token.ThrowIfCancellationRequested();
    }

    private static unsafe void ReadLoop(nint stdin, nint output, TerminalSize previous, Func<ReadOnlyMemory<byte>, Task> input,
        Func<TerminalSize, Action?, Task> resize, CancellationToken token)
    {
        const int batchSize = 256;
        InputRecord* records = stackalloc InputRecord[batchSize];
        nint* handles = stackalloc nint[] { token.WaitHandle.SafeWaitHandle.DangerousGetHandle(), stdin };
        Encoder encoder = Encoding.UTF8.GetEncoder();
        char[] chars = new char[4096];
        byte[] bytes = new byte[Encoding.UTF8.GetMaxByteCount(chars.Length)];
        int length = 0;

        while (!token.IsCancellationRequested)
        {
            // Console input is a waitable handle. Read records so a resize or other
            // non-character event cannot leave a ReadConsoleW waiting for a keystroke.
            uint wait = WaitForMultipleObjects(2, handles, 0, 20);
            if (wait == 0 || token.IsCancellationRequested) return;
            if (wait == 1)
            {
                if (ReadConsoleInput(stdin, records, batchSize, out uint count) == 0) throw Error();
                for (int i = 0; i < count; i++)
                {
                    ref InputRecord record = ref records[i];
                    if (!record.HasCharacter) continue;
                    int remaining = record.Repeat;
                    while (remaining > 0)
                    {
                        int copied = Math.Min(remaining, chars.Length - length);
                        chars.AsSpan(length, copied).Fill((char)record.Character);
                        length += copied;
                        remaining -= copied;
                        if (length == chars.Length) Emit();
                    }
                }
                if (length != 0) Emit();
            }
            else if (wait != 258) throw Error(); // WAIT_TIMEOUT

            // Use the visible viewport rather than the backing buffer or event dimensions.
            // On some console hosts a viewport-only resize generates no input record.
            TerminalSize size = ReadSize(output);
            if (size != previous)
            {
                previous = size;
                resize(size, null).WaitAsync(token).GetAwaiter().GetResult();
            }
        }

        void Emit()
        {
            token.ThrowIfCancellationRequested();
            // A surrogate pair can straddle console events or reads. Only UTF-8 goes downstream.
            int count = encoder.GetBytes(chars.AsSpan(0, length), bytes, flush: false);
            if (count != 0) input(bytes.AsMemory(0, count)).WaitAsync(token).GetAwaiter().GetResult();
            length = 0;
        }
    }

    private static TerminalSize ReadSize(nint handle)
    {
        if (GetConsoleScreenBufferInfo(handle, out ScreenBufferInfo info) == 0) throw Error();
        return new(Math.Max(1, info.Right - info.Left + 1), Math.Max(1, info.Bottom - info.Top + 1));
    }

    private static bool Disconnected(int error) => error is 6 or 109 or 232 or 233 or 995 or 1167;
    private static IOException Error() => Error(Marshal.GetLastPInvokeError());
    private static IOException Error(int error) => Disconnected(error) ? new TerminalDisconnectedException()
        : new IOException("Windows console input failed.", new Win32Exception(error));

    // WinCon.h: INPUT_RECORD is a 2-byte event type and a DWORD-aligned 16-byte union.
    [StructLayout(LayoutKind.Explicit, Size = 20)]
    private struct InputRecord
    {
        [FieldOffset(0)] public ushort EventType;
        [FieldOffset(4)] public int KeyDown;
        [FieldOffset(8)] public ushort Repeat;
        [FieldOffset(10)] public ushort VirtualKey;
        [FieldOffset(12)] public ushort ScanCode;
        [FieldOffset(14)] public ushort Character;
        [FieldOffset(16)] public uint ControlKeyState;

        // conhost turns VT sequences into Unicode key-down records. It uses a
        // synthesized Ctrl key event with no scan code to carry a VT NUL.
        public readonly bool HasCharacter => EventType == 1 && (KeyDown != 0
            ? Character != 0 || (ControlKeyState & 0x0c) != 0 && (ScanCode == 0 || VirtualKey is 0x20 or 0x32)
            : Character != 0 && VirtualKey == 0x12); // Alt+numpad composition is delivered on Alt release.
    }

    // COORD (two SHORTs) x2, WORD, SMALL_RECT (four SHORTs), COORD.
    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenBufferInfo
    {
        public short Width, Height, CursorX, CursorY;
        public ushort Attributes;
        public short Left, Top, Right, Bottom, MaxWidth, MaxHeight;
    }

    [LibraryImport("kernel32", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle OpenConsoleOutput(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [LibraryImport("kernel32", SetLastError = true)]
    private static partial int GetConsoleScreenBufferInfo(nint handle, out ScreenBufferInfo info);
    [LibraryImport("kernel32", EntryPoint = "ReadConsoleInputW", SetLastError = true)]
    private static unsafe partial int ReadConsoleInput(nint handle, InputRecord* records, uint capacity, out uint count);
    [LibraryImport("kernel32", SetLastError = true)]
    private static partial int FlushConsoleInputBuffer(nint handle);
    [LibraryImport("kernel32", SetLastError = true)]
    private static unsafe partial uint WaitForMultipleObjects(uint count, nint* handles, int waitAll, uint milliseconds);
}
