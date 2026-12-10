using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

internal sealed class PseudoConsole : IDisposable
{
    private nint console;
    private readonly SafeProcessHandle child;
    private readonly FileStream output;
    private readonly Task<string> transcript;
    private readonly TaskCompletionSource unicodeOutput = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal FileStream Input { get; }
    internal Task UnicodeOutput => unicodeOutput.Task;

    private PseudoConsole(nint console, SafeProcessHandle child, SafeFileHandle input, SafeFileHandle output)
    {
        this.console = console;
        this.child = child;
        Input = new(input, FileAccess.Write, bufferSize: 1);
        this.output = new(output, FileAccess.Read);
        // Server 2022's ClosePseudoConsole can wait for final output to drain.
        transcript = Task.Factory.StartNew(DrainOutput, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    internal static PseudoConsole Start(string mode, string pipeName)
    {
        Win32.Check(Win32.CreatePipe(out SafeFileHandle readInput, out SafeFileHandle input, 0, 0));
        SafeFileHandle? output = null;
        nint console = 0;
        try
        {
            using (readInput)
            {
                Win32.Check(Win32.CreatePipe(out output, out SafeFileHandle writeOutput, 0, 0));
                using (writeOutput)
                    Marshal.ThrowExceptionForHR(Win32.CreatePseudoConsole(new(80, 24), readInput, writeOutput, 0, out console));
            }
            SafeProcessHandle child = Win32.Launch(console, mode, pipeName);
            return new(console, child, input, output);
        }
        catch
        {
            input.Dispose();
            output?.Dispose();
            if (console != 0) Win32.ClosePseudoConsole(console);
            throw;
        }
    }

    internal void Resize(short width, short height) => Marshal.ThrowExceptionForHR(Win32.ResizePseudoConsole(console, new(width, height)));

    internal async Task<string> FinishAsync(CancellationToken token)
    {
        await Task.Run(() => Win32.WaitForSingleObject(child, uint.MaxValue), token).WaitAsync(token);
        Win32.Check(Win32.GetExitCodeProcess(child, out uint code));
        CloseConsole();
        string text = await transcript.WaitAsync(token);
        if (code != 0) throw new InvalidOperationException($"ConPTY child exit {code}: {text}");
        return text;
    }

    private string DrainOutput()
    {
        using StreamReader reader = new(output, new UTF8Encoding(false, true), leaveOpen: true);
        StringBuilder text = new();
        char[] chars = new char[4096];
        int count;
        while ((count = reader.Read(chars)) != 0)
        {
            text.Append(chars, 0, count);
            if (!UnicodeOutput.IsCompleted)
            {
                string received = text.ToString();
                if (received.Contains('界') && received.Contains("🐍", StringComparison.Ordinal)) unicodeOutput.TrySetResult();
            }
        }
        return text.ToString();
    }

    private void CloseConsole()
    {
        if (console == 0) return;
        Win32.ClosePseudoConsole(console);
        console = 0;
    }

    public void Dispose()
    {
        if (Win32.WaitForSingleObject(child, 0) != 0) _ = Win32.TerminateProcess(child, 1);
        CloseConsole();
        Input.Dispose();
        output.Dispose();
        child.Dispose();
    }
}

internal static partial class Win32
{
    internal static void Check(int value)
    {
        if (value == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    internal static unsafe SafeProcessHandle Launch(nint console, string mode, string pipeName)
    {
        nuint size = 0;
        _ = InitializeProcThreadAttributeList(0, 1, 0, ref size);
        nint list = (nint)NativeMemory.Alloc(size);
        try
        {
            Check(InitializeProcThreadAttributeList(list, 1, 0, ref size));
            try
            {
                Check(UpdateProcThreadAttribute(list, 0, 0x00020016, console, (nuint)sizeof(nint), 0, 0)); // PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE
                StartupInfo start = new() { Size = (uint)sizeof(StartupInfo), Attributes = list };
                char[] command = $"\"{Environment.ProcessPath}\" --child {mode} {pipeName}\0".ToCharArray();
                fixed (char* commandLine = command)
                {
                    Check(CreateProcess(0, commandLine, 0, 0, 0, 0x00080000, 0, 0, ref start, out ProcessInfo process)); // EXTENDED_STARTUPINFO_PRESENT
                    using SafeWaitHandle thread = new(process.Thread, ownsHandle: true);
                    return new(process.Process, ownsHandle: true);
                }
            }
            finally { DeleteProcThreadAttributeList(list); }
        }
        finally { NativeMemory.Free((void*)list); }
    }

    internal static unsafe void WriteVtRecords(nint input, string text)
    {
        InputRecord[] records = new InputRecord[text.Length];
        for (int i = 0; i < text.Length; i++)
            records[i] = new() { EventType = 1, KeyDown = 1, Repeat = 1, Character = text[i] };
        fixed (InputRecord* data = records)
        {
            Check(WriteConsoleInput(input, data, (uint)records.Length, out uint written));
            if (written != records.Length) throw new IOException("Incomplete Win32 input injection.");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct Coord(short x, short y) { public readonly short X = x, Y = y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public uint Size;
        public nint Reserved, Desktop, Title;
        public uint X, Y, Width, Height, Columns, Rows, FillAttribute, Flags;
        public ushort ShowWindow, ReservedBytes;
        public nint ReservedBuffer, Input, Output, Error, Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo { public nint Process, Thread; public uint ProcessId, ThreadId; }

    [StructLayout(LayoutKind.Explicit, Size = 20)]
    private struct InputRecord
    {
        [FieldOffset(0)] public ushort EventType;
        [FieldOffset(4)] public int KeyDown;
        [FieldOffset(8)] public ushort Repeat;
        [FieldOffset(14)] public ushort Character;
    }

    [LibraryImport("kernel32", SetLastError = true)]
    internal static partial int CreatePipe(out SafeFileHandle input, out SafeFileHandle output, nint security, uint size);
    [LibraryImport("kernel32")]
    internal static partial int CreatePseudoConsole(Coord size, SafeFileHandle input, SafeFileHandle output, uint flags, out nint console);
    [LibraryImport("kernel32")]
    internal static partial int ResizePseudoConsole(nint console, Coord size);
    [LibraryImport("kernel32")]
    internal static partial void ClosePseudoConsole(nint console);
    [LibraryImport("kernel32", SetLastError = true)]
    private static partial int InitializeProcThreadAttributeList(nint list, uint count, uint flags, ref nuint size);
    [LibraryImport("kernel32", SetLastError = true)]
    private static partial int UpdateProcThreadAttribute(nint list, uint flags, nuint attribute, nint value, nuint size, nint prev, nint returned);
    [LibraryImport("kernel32")]
    private static partial void DeleteProcThreadAttributeList(nint list);
    [LibraryImport("kernel32", EntryPoint = "CreateProcessW", SetLastError = true)]
    private static unsafe partial int CreateProcess(nint application, char* commandLine, nint processAttrs, nint threadAttrs,
        int inherit, uint flags, nint environment, nint directory, ref StartupInfo startup, out ProcessInfo info);
    [LibraryImport("kernel32", SetLastError = true)]
    internal static partial uint WaitForSingleObject(SafeProcessHandle child, uint milliseconds);
    [LibraryImport("kernel32", SetLastError = true)]
    internal static partial int GetExitCodeProcess(SafeProcessHandle child, out uint code);
    [LibraryImport("kernel32", SetLastError = true)]
    internal static partial int TerminateProcess(SafeProcessHandle child, uint code);
    [LibraryImport("kernel32", SetLastError = true)]
    internal static partial nint GetStdHandle(int id);
    [LibraryImport("kernel32", SetLastError = true)]
    internal static partial int SetStdHandle(int id, nint handle);
    [LibraryImport("kernel32", SetLastError = true)]
    internal static partial int GetConsoleMode(nint handle, out uint mode);
    [LibraryImport("kernel32", SetLastError = true)]
    internal static partial int FreeConsole();
    [LibraryImport("kernel32")]
    internal static partial uint GetConsoleCP();
    [LibraryImport("kernel32")]
    internal static partial uint GetConsoleOutputCP();
    [LibraryImport("kernel32", SetLastError = true)]
    internal static partial int SetConsoleCP(uint value);
    [LibraryImport("kernel32", SetLastError = true)]
    internal static partial int SetConsoleOutputCP(uint value);
    [LibraryImport("kernel32", EntryPoint = "WriteConsoleInputW", SetLastError = true)]
    private static unsafe partial int WriteConsoleInput(nint input, InputRecord* records, uint count, out uint written);
    [LibraryImport("kernel32", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    internal static partial SafeFileHandle OpenFile(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);
}
