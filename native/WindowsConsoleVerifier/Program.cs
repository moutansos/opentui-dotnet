using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Bbt.OpenTui;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Microsoft.Win32.SafeHandles;

if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("This verifier requires Windows ConPTY.");
using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(25));
if (args is ["--embedded-relay"]) { await EmbeddedTerminalRelay.RunAsync(deadline.Token); return; }
if (args is ["--embedded-child", var controlPipe]) { await EmbeddedTerminalRelay.RunChildAsync(controlPipe, deadline.Token); return; }
if (args is ["--child", var mode, var pipeName])
{
    using NamedPipeClientStream pipe = new(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
    await pipe.ConnectAsync(deadline.Token);
    using StreamReader reader = new(pipe);
    using StreamWriter writer = new(pipe) { AutoFlush = true };
    try
    {
        if (mode is "scalar-budget" or "split-scalar" or "chunk-scalar") await CheckConsoleScalars(mode, writer, deadline.Token);
        else await CheckHost(mode, reader, writer, deadline.Token);
    }
    catch (Exception error)
    {
        await writer.WriteLineAsync($"failure: {error.ToString().ReplaceLineEndings(" ")}");
        throw;
    }
    return;
}

Console.WriteLine($"Windows {Environment.OSVersion.Version}, {RuntimeInformation.ProcessArchitecture}");
CheckDecoderFailureClosesPipe();
foreach (string test in new[] { "alternate", "split", "detach", "suspended-detach" })
{
    using CancellationTokenSource limit = new(TimeSpan.FromSeconds(25));
    await CheckPseudoConsole(test, limit.Token);
    Console.WriteLine($"ConPTY {test} passed");
}
foreach (string test in new[] { "scalar-budget", "split-scalar", "chunk-scalar" })
{
    using CancellationTokenSource limit = new(TimeSpan.FromSeconds(20));
    await CheckScalarConsole(test, limit.Token);
    Console.WriteLine($"ConPTY {test} passed");
}
await CheckPipe(overlapped: false, cancel: false);
await CheckPipe(overlapped: true, cancel: false);
await CheckPipe(overlapped: false, cancel: true);
await CheckPipe(overlapped: true, cancel: true);
Console.WriteLine("Windows console I/O verification passed");

static async Task CheckPseudoConsole(string mode, CancellationToken token)
{
    string name = Guid.NewGuid().ToString("N");
    using NamedPipeServerStream pipe = new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
    using PseudoConsole console = PseudoConsole.Start(mode, name);
    await pipe.WaitForConnectionAsync(token);
    using StreamReader reader = new(pipe);
    using StreamWriter writer = new(pipe) { AutoFlush = true };
    await Receive("active");
    if (mode != "detach")
    {
        console.Resize(100, 30);
        await Receive("resized"); // No keyboard input wakes the Windows reader.
        if (mode != "suspended-detach")
        {
            console.Input.Write("\x1b[1;5A東😀"u8);
            await Receive("keys");
            await writer.WriteLineAsync("protocol");
            await Receive("protocol");
            await console.UnicodeOutput.WaitAsync(token);
        }
        await writer.WriteLineAsync("suspend");
        await Receive("suspended"); // No keyboard input is available to unblock a stuck read.
    }
    if (mode is "detach" or "suspended-detach") await writer.WriteLineAsync("detach");
    else
    {
        console.Resize(90, 26);
        await writer.WriteLineAsync("resume");
        await Receive("resumed");
        console.Input.WriteByte(3); // Raw Ctrl+C travels through the VT parser.
    }
    await Receive("done");
    string transcript = await console.FinishAsync(token);
    if (mode is "alternate" or "split")
        Check(transcript.Contains('界') && transcript.Contains("🐍", StringComparison.Ordinal), $"UTF-8 was not delivered: {transcript}");

    async Task Receive(string expected)
    {
        string? actual = await reader.ReadLineAsync(token);
        Check(actual == expected, $"{mode}: expected {expected}, received {actual ?? "EOF"}");
    }
}

static async Task CheckHost(string mode, StreamReader reader, StreamWriter writer, CancellationToken token)
{
    nint input = Win32.GetStdHandle(-10), output = Win32.GetStdHandle(-11);
    (uint Input, uint Output) before = Modes();
    Check(Win32.SetConsoleCP(437) != 0 && Win32.SetConsoleOutputCP(437) != 0, "Could not set a non-UTF-8 console code page.");
    bool split = mode == "split";
    await using CliRenderer host = CliRenderer.CreateTerminal(options: new()
    {
        ExitOnCtrlC = true, ExitOnSignals = true,
        ScreenMode = split ? ScreenMode.SplitFooter : ScreenMode.AlternateScreen,
        ExternalOutputMode = split ? ExternalOutputMode.CaptureStdout : ExternalOutputMode.Passthrough,
        Input = new() { CapabilityTimeout = TimeSpan.Zero },
    });
    TextRenderable label = new(host.Context) { Content = "WINDOWS HOST" };
    host.Root.Add(label);
    TaskCompletionSource firstFrame = NewSignal(), resized = NewSignal(), arrow = NewSignal(), ideograph = NewSignal(), emoji = NewSignal(),
        paste = NewSignal(), mouse = NewSignal(), focus = NewSignal(), reply = NewSignal();
    host.FrameRendered += (_, _) =>
    {
        firstFrame.TrySetResult();
        if (host.TerminalWidth == 100 && host.TerminalHeight == 30) resized.TrySetResult();
    };
    host.KeyDown += (_, key) =>
    {
        if (key.Key == "up" && key.Modifiers == KeyModifiers.Control) arrow.TrySetResult();
        if (key.Text == "東") ideograph.TrySetResult();
        if (key.Text == "😀") emoji.TrySetResult();
        if (key.Key == "c" && key.Modifiers == KeyModifiers.Control) throw new InvalidOperationException("Ctrl+C leaked to the application.");
    };
    host.Paste += (_, value) => { if (value is { IsComplete: true, Text: "paste 界😀" }) paste.TrySetResult(); };
    host.Mouse += (_, value) => { if (value is { Kind: MouseEventKind.Down, Button: MouseButton.Left }) mouse.TrySetResult(); };
    host.TerminalFocusChanged += (_, value) => { if (!value.IsFocused) focus.TrySetResult(); };
    using var osc = host.SubscribeOsc(value =>
    {
        if (value.Span.SequenceEqual("\x1b]777;io-reply\x07"u8)) reply.TrySetResult();
    });
    Task run = host.RunAsync(token);
    await WaitMilestone(firstFrame.Task);
    AssertActive(80, 24);
    await writer.WriteLineAsync("active");
    if (mode != "detach")
    {
        await WaitMilestone(resized.Task);
        await writer.WriteLineAsync("resized");
        if (mode != "suspended-detach")
        {
            await WaitMilestone(Task.WhenAll(arrow.Task, ideograph.Task, emoji.Task));
            await writer.WriteLineAsync("keys");
            await Expect("protocol");
            // Inject VT character records, independent of the hosting console version's
            // support for translating these wire sequences into ConPTY input mode.
            Win32.WriteVtRecords(input, "\x1b[200~paste 界😀\x1b[201~\x1b[<0;2;2M\x1b[<0;2;2m\x1b[O\x1b]777;io-reply\x07");
            await WaitMilestone(Task.WhenAll(paste.Task, mouse.Task, focus.Task, reply.Task));

            await host.InvokeAsync(() =>
            {
                NativeSession session = host.Context.Session;
                session.Write("\x1b[2;1H界\x1b[3;1H🐍"u8);
            });
            await writer.WriteLineAsync("protocol");
        }
        await Expect("suspend");
        await host.SuspendAsync(token);
        Check(Modes() == before, "Suspend did not restore both console modes.");
        AssertCodePages();
        await writer.WriteLineAsync("suspended");
    }
    if (mode is "detach" or "suspended-detach")
    {
        await Expect("detach");
        Check(Win32.FreeConsole() != 0, "Could not detach from ConPTY.");
    }
    else
    {
        await Expect("resume");
        await host.ResumeAsync(token);
        AssertActive(90, 26);
        await writer.WriteLineAsync("resumed");
    }
    await run.WaitAsync(token);
    token.ThrowIfCancellationRequested();
    if (mode is "alternate" or "split")
    {
        Check(Modes() == before, "Shutdown did not restore both console modes.");
        AssertCodePages();
    }
    await writer.WriteLineAsync("done");

    (uint, uint) Modes()
    {
        Check(Win32.GetConsoleMode(input, out uint inputMode) != 0, "Standard input is not a console.");
        Check(Win32.GetConsoleMode(output, out uint outputMode) != 0, "Standard output is not a console.");
        return (inputMode, outputMode);
    }

    static void AssertCodePages() => Check(Win32.GetConsoleCP() == 437 && Win32.GetConsoleOutputCP() == 437, "Host changed the console code pages.");

    void AssertActive(int width, int height)
    {
        (uint im, uint om) = Modes();
        Check((im & 0x200) != 0 && (im & 0x47) == 0 && (om & 5) == 5, $"Wrong raw console modes: {im:x}/{om:x}");
        Check(host.TerminalWidth == width && host.TerminalHeight == height, $"Expected {width}x{height}, got {host.TerminalWidth}x{host.TerminalHeight}.");
        AssertCodePages();
    }

    async Task Expect(string expected) => Check(await reader.ReadLineAsync(token) == expected, $"Expected command {expected}.");

    async Task WaitMilestone(Task milestone)
    {
        Task completed = await Task.WhenAny(run, milestone).WaitAsync(token);
        if (completed == run) { await run; throw new InvalidOperationException("Host stopped before reaching the milestone."); }
        await milestone;
    }
}

static async Task CheckScalarConsole(string mode, CancellationToken token)
{
    string name = Guid.NewGuid().ToString("N");
    using NamedPipeServerStream pipe = new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
    using PseudoConsole console = PseudoConsole.Start(mode, name);
    await pipe.WaitForConnectionAsync(token);
    using StreamReader reader = new(pipe);
    string? result = await reader.ReadLineAsync(token);
    Check(result == "done", $"{mode}: {result ?? "EOF"}");
    string transcript = await console.FinishAsync(token);
    Check(transcript.Contains("🐍", StringComparison.Ordinal) == (mode == "scalar-budget"), $"Unexpected scalar delivery: {transcript}");
    if (mode == "chunk-scalar") Check(transcript.Contains("PREFIX", StringComparison.Ordinal), "The complete prefix was not delivered before the diagnostic.");
}

static async Task CheckConsoleScalars(string mode, StreamWriter writer, CancellationToken token)
{
    nint output = Win32.GetStdHandle(-11);
    Win32.Check(Win32.GetConsoleMode(output, out uint original));
    try
    {
        using Renderer unexpected = Renderer.CreateTerminal(10, 5);
        throw new InvalidOperationException("The low-level factory accepted a Windows console without owning its modes.");
    }
    catch (PlatformNotSupportedException error) when (error.Message.Contains("CliRenderer.CreateTerminal", StringComparison.Ordinal)) { }
    Win32.Check(Win32.GetConsoleMode(output, out uint afterAttempt));
    Check(afterAttempt == original, "The unsupported factory changed console modes.");

    Win32.Check(Win32.SetConsoleMode(output, original | 5)); // The low-level Session borrows caller-managed VT output.
    try
    {
        SessionOptions? options = mode == "scalar-budget" ? new() { OutputReadCapacity = 5 } : null;
        await using NativeSession session = new(10, 5, SessionOutput.StandardOutput(), options);
        session.ResourceContext.Invoke(() =>
        {
            if (mode == "scalar-budget") session.Write("OK🐍\r\n"u8); // The five-byte copy budget intersects the scalar, not the native span.
            else if (mode == "split-scalar")
            {
                session.Write([0xf0]);
                session.Write([0x9f, 0x90, 0x8d]);
            }
            else session.Write(Encoding.UTF8.GetBytes("PREFIX" + new string('\r', 4089) + "🐍"));
        });

        if (mode == "scalar-budget") await session.CloseAsync(TimeSpan.FromSeconds(5), token);
        else
        {
            try
            {
                await session.CloseAsync(TimeSpan.FromSeconds(5), token);
                throw new InvalidOperationException("An unrepresentable split scalar was accepted.");
            }
            catch (InvalidDataException error) when (error.Message.Contains("split across native output spans", StringComparison.Ordinal))
            {
                session.CancelTransport();
                await session.CloseAsync(TimeSpan.FromSeconds(5), token);
            }
        }
    }
    finally { Win32.Check(Win32.SetConsoleMode(output, original)); }
    await writer.WriteLineAsync("done");
}

static void CheckDecoderFailureClosesPipe()
{
    Win32.Check(Win32.CreatePipe(out SafeFileHandle read, out SafeFileHandle write, 0, 0));
    using FileStream input = new(read, FileAccess.Read);
    using FileStream producer = new(write, FileAccess.Write, bufferSize: 1);
    producer.WriteByte(0xff); // Keep the producer open, as conhost would be while blocked on its output.
    try
    {
        PseudoConsole.ReadTranscript(input);
        throw new InvalidOperationException("Invalid ConPTY UTF-8 was accepted.");
    }
    catch (DecoderFallbackException) { Check(read.IsClosed, "The failed decoder left the ConPTY read end open."); }
}

static async Task CheckPipe(bool overlapped, bool cancel)
{
    using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
    CancellationToken token = deadline.Token;
    string name = Guid.NewGuid().ToString("N");
    int inputBuffer = cancel && !overlapped ? 16_384 : 1024;
    using NamedPipeServerStream pipe = new(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, inputBuffer, 0);
    Task connected = pipe.WaitForConnectionAsync(token);
    using SafeFileHandle client = Win32.OpenFile($@"\\.\pipe\{name}", 0x40000000, 0, 0, 3, overlapped ? 0x40000000u : 0, 0);
    Check(!client.IsInvalid, "Could not open stdout pipe.");
    await connected;
    // Verify our event-based fallback does not post unrelated packets to an existing IOCP.
    using ThreadPoolBoundHandle? bound = overlapped ? ThreadPoolBoundHandle.BindHandle(client) : null;
    nint original = Win32.GetStdHandle(-11);
    Check(Win32.SetStdHandle(-11, client.DangerousGetHandle()) != 0, "Could not redirect stdout.");
    try
    {
        await using NativeSession session = new(1, 1, SessionOutput.StandardOutput());
        byte[] output = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("output 世界😀\x1b[0m\n", 12000)));
        if (cancel && !overlapped)
        {
            await Task.Factory.StartNew(() => CancelBlockedSyncWrite(session, pipe, output), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
            await session.CloseAsync(TimeSpan.FromSeconds(5), token);
        }
        else await WritePipe();

        async Task WritePipe()
        {
            session.Write(output);
            // A non-reading pipe is backed up. The Context owner must remain responsive.
            SessionPumpResult pump = await Task.Run(session.Pump, token).WaitAsync(token);
            Check(pump.Status == SessionPumpStatus.OutputPending, $"Output already completed before pipe drain: {pump}.");
            if (cancel)
            {
                await Task.Run(session.CancelTransport, token).WaitAsync(token);
                Check(session.State == SessionState.Cancelled, "Cancel did not retire the pending pipe write.");
                await session.CloseAsync(TimeSpan.FromSeconds(5), token);
            }
            else
            {
                byte[] received = new byte[output.Length];
                Task reading = pipe.ReadExactlyAsync(received, token).AsTask();
                await session.CloseAsync(TimeSpan.FromSeconds(5), token);
                await reading;
                Check(received.AsSpan().SequenceEqual(output), "Redirected stdout changed or reordered bytes.");
            }
        }
    }
    finally { Check(Win32.SetStdHandle(-11, original) != 0, "Could not restore stdout handle."); }
    Console.WriteLine($"Redirected {(overlapped ? "overlapped" : "synchronous")} stdout {(cancel ? "cancellation" : "completion")} passed");
}

static void CancelBlockedSyncWrite(NativeSession session, NamedPipeServerStream pipe, byte[] output)
{
    ThreadPool.GetMinThreads(out int minimum, out int minCompletion);
    ThreadPool.GetMaxThreads(out int maximum, out int maxCompletion);
    TaskCompletionSource released = NewSignal();
    bool settled = false;
    try
    {
        Check(ThreadPool.SetMinThreads(1, minCompletion) && ThreadPool.SetMaxThreads(1, maxCompletion), "Could not isolate one pool worker.");
        TaskCompletionSource<uint> workerId = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ThreadPool.UnsafeQueueUserWorkItem(static marker => marker.TrySetResult(Win32.GetCurrentThreadId()), workerId, preferLocal: false);
        Check(workerId.Task.Wait(TimeSpan.FromSeconds(4)), "The pool worker did not start.");
        using SafeWaitHandle worker = Win32.OpenThread(0x40, 0, workerId.Task.Result); // THREAD_QUERY_INFORMATION
        Check(!worker.IsInvalid, "Could not inspect the pool worker's I/O state.");
        session.Write(output);
        // The pipe has no reader. Require that a thread actually entered kernel I/O,
        // not merely that the Context accepted a ticket or queued a worker.
        Check(SpinWait.SpinUntil(() =>
        {
            Win32.Check(Win32.PeekNamedPipe(pipe.SafePipeHandle, 0, 0, 0, out uint available, 0));
            return available != 0 && Win32.GetThreadIOPendingFlag(worker, out int pending) != 0 && pending != 0;
        }, TimeSpan.FromSeconds(4)),
            "The synchronous stdout write never became pending in the kernel.");
        Check(session.Pump().Status == SessionPumpStatus.OutputPending, "The Context owner did not remain available during a blocked write.");
        ThreadPool.UnsafeQueueUserWorkItem(static marker => marker.TrySetResult(), released, preferLocal: false);
        ThreadPool.GetAvailableThreads(out int workers, out _);
        Check(workers == 0 && !released.Task.IsCompleted, "The blocked write did not occupy the last pool worker.");
        session.CancelTransport(); // Dedicated caller; no callback or wait depends on the pool.
        settled = released.Task.Wait(TimeSpan.FromSeconds(4));
        Check(settled && session.State == SessionState.Cancelled, "Cancellation could not release the blocked pool worker.");
    }
    finally
    {
        ThreadPool.SetMaxThreads(maximum, maxCompletion);
        ThreadPool.SetMinThreads(minimum, minCompletion);
        if (!settled) pipe.Dispose(); // Break the kernel write even if cancellation regressed.
    }
}

static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
