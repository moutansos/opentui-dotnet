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
if (args is ["--child", var mode, var pipeName])
{
    using NamedPipeClientStream pipe = new(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
    await pipe.ConnectAsync(deadline.Token);
    using StreamReader reader = new(pipe);
    using StreamWriter writer = new(pipe) { AutoFlush = true };
    try { await CheckHost(mode, reader, writer, deadline.Token); }
    catch (Exception error)
    {
        await writer.WriteLineAsync($"failure: {error.ToString().ReplaceLineEndings(" ")}");
        throw;
    }
    return;
}

Console.WriteLine($"Windows {Environment.OSVersion.Version}, {RuntimeInformation.ProcessArchitecture}");
foreach (string test in new[] { "alternate", "split", "detach", "suspended-detach" })
{
    using CancellationTokenSource limit = new(TimeSpan.FromSeconds(25));
    await CheckPseudoConsole(test, limit.Token);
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
        Check(transcript.Contains('界') && transcript.Contains("🐍", StringComparison.Ordinal), $"Split UTF-8 was not delivered: {transcript}");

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
                // The scalar crosses three distinct native queue spans. A second one
                // also crosses the default 4096-byte chunk boundary within a write.
                NativeSession session = host.Context.Session;
                session.Write("\x1b[2;1H"u8);
                session.Write([0xe7]);
                session.Write([0x95]);
                session.Write([0x8c]);
                session.Write("\x1b[3;1H"u8);
                byte[] chunkSplit = Encoding.UTF8.GetBytes(new string('\r', 4095) + "🐍");
                session.Write(chunkSplit);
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

static async Task CheckPipe(bool overlapped, bool cancel)
{
    using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
    CancellationToken token = deadline.Token;
    string name = Guid.NewGuid().ToString("N");
    using NamedPipeServerStream pipe = new(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 1024, 0);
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
    finally { Check(Win32.SetStdHandle(-11, original) != 0, "Could not restore stdout handle."); }
    Console.WriteLine($"Redirected {(overlapped ? "overlapped" : "synchronous")} stdout {(cancel ? "cancellation" : "completion")} passed");
}

static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
