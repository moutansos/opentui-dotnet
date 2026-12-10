using System.Globalization;
using System.IO.Pipes;
using System.Text;

internal static class EmbeddedTerminalRelay
{
    // The embedded terminal test needs the child's pre-conhost byte stream: ConPTY
    // emits screen changes, not a transparent log of WriteConsole calls and queries.
    // Size and input still cross ConPTY, and the child renders on the real console too.
    internal static async Task RunAsync(CancellationToken token)
    {
        string name = Guid.NewGuid().ToString("N");
        using NamedPipeServerStream source = new(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using PseudoConsole console = PseudoConsole.Start($"--embedded-child {name}", 10, 5);
        await source.WaitForConnectionAsync(token);
        using Stream output = Console.OpenStandardOutput();
        Task transfer = source.CopyToAsync(output, token);
        Task commands = Task.Run(ForwardInput, token);
        if (await Task.WhenAny(transfer, commands).WaitAsync(token) == commands) await commands;
        await transfer.WaitAsync(token);
        await output.FlushAsync(token);
        string transcript = await console.FinishAsync(token);
        if (!transcript.Contains("PTY", StringComparison.Ordinal) || !transcript.Contains("SIZE 6", StringComparison.Ordinal))
            throw new IOException($"The embedded PTY child did not paint both frames in ConPTY: {transcript}");

        async Task ForwardInput()
        {
            string? line;
            while ((line = await Console.In.ReadLineAsync(token)) is not null)
            {
                switch (line.Split(' '))
                {
                    case ["write", var hex]: console.Input.Write(Convert.FromHexString(hex)); break;
                    case ["resize", var columns, var rows]:
                        console.Resize(short.Parse(columns, CultureInfo.InvariantCulture), short.Parse(rows, CultureInfo.InvariantCulture));
                        break;
                    default: throw new InvalidDataException($"Unexpected embedded PTY command: {line}");
                }
            }
        }
    }

    internal static async Task RunChildAsync(string name, CancellationToken token)
    {
        using NamedPipeClientStream output = new(".", name, PipeDirection.Out, PipeOptions.Asynchronous);
        await output.ConnectAsync(token);
        using var console = Win32.OpenAttachedConsole();
        nint inputHandle = Win32.GetStdHandle(-10), outputHandle = Win32.GetStdHandle(-11);
        Win32.Check(Win32.GetConsoleMode(inputHandle, out uint inputMode));
        Win32.Check(Win32.GetConsoleMode(outputHandle, out uint outputMode));
        try
        {
            Win32.Check(Win32.SetConsoleMode(inputHandle, (inputMode & ~7u) | 0x200)); // VT input, no echo/line/processed input
            Win32.Check(Win32.SetConsoleMode(outputHandle, outputMode | 5));
            ExpectSize(10, 5);
            Console.Write("\x1b[?1hPTY\r\nABCDEFGHIJKLMNO");
            output.Write("\x1b[?1;1000;1004;1006;2004h\x1b[5n\x1b[1;32mPTY\x1b[0m\r\nABCDEFGHIJKLMNO"u8);
            // Conhost can interpret terminal replies, focus, mouse and paste delimiters
            // itself. Verify the accepted application key and paste text at the child.
            ReadUntil(inputHandle, text => (text.Contains("\x1bOA", StringComparison.Ordinal) || text.Contains("\x1b[A", StringComparison.Ordinal)) &&
                text.Contains("one", StringComparison.Ordinal) && text.Contains("two", StringComparison.Ordinal));
            output.Write("\x1b[5n"u8);
            ReadUntil(inputHandle, text => text.Contains('r'));
            await WaitForSizeAsync(6, 5, token);
            Console.Write("\x1b[HSIZE 6");
            output.Write("\r\nSIZE 6"u8);
        }
        finally
        {
            _ = Win32.SetConsoleMode(inputHandle, inputMode);
            _ = Win32.SetConsoleMode(outputHandle, outputMode);
        }
    }

    private static unsafe void ReadUntil(nint input, Func<string, bool> done)
    {
        StringBuilder received = new();
        char* chars = stackalloc char[256];
        while (received.Length < 2048)
        {
            Win32.Check(Win32.ReadConsole(input, chars, 256, out uint count, 0));
            if (count == 0) break;
            received.Append(new ReadOnlySpan<char>(chars, (int)count));
            if (done(received.ToString())) return;
        }
        throw new IOException($"Unexpected embedded PTY input: {received}");
    }

    private static void ExpectSize(int columns, int rows)
    {
        if (Console.WindowWidth != columns || Console.WindowHeight != rows)
            throw new IOException($"Expected ConPTY {columns}x{rows}, got {Console.WindowWidth}x{Console.WindowHeight}.");
    }

    private static async Task WaitForSizeAsync(int columns, int rows, CancellationToken token)
    {
        // ResizePseudoConsole can return before conhost applies the new viewport.
        // Keep the child-side assertion, but wait for that observable state rather
        // than assuming the following key and the resize are delivered together.
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
        long started = TimeProvider.System.GetTimestamp();
        while (Console.WindowWidth != columns || Console.WindowHeight != rows)
        {
            if (TimeProvider.System.GetElapsedTime(started) >= TimeSpan.FromSeconds(5))
            {
                ExpectSize(columns, rows);
                return;
            }
            await timer.WaitForNextTickAsync(token);
        }
    }
}
