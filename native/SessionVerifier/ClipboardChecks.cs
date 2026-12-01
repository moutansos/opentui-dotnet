using System.Text;
using Bbt.OpenTui;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Rendering;

internal static partial class Program
{
    private const string ClipboardText = "round trip: 界 e\u0301 👩‍💻\nsecond line";

    private static async Task ClipboardChecks(string mode, string? fixture)
    {
        switch (mode)
        {
            case "no-display": await ClipboardWithoutDisplay(); break;
            case "roundtrip": await ClipboardRoundTrip(); break;
            case "image": await ClipboardImage(fixture!); break;
            case "failed-image": await FailedClipboardImage(); break;
            case "blocked-x11": await ClipboardWorkerShutdown(); break;
            case "pty": await ClipboardPty(fixture == "supported"); break;
            default: throw new ArgumentException("Unknown clipboard check.", nameof(mode));
        }
        Console.WriteLine($"Clipboard {mode}: {assertions} assertions");
    }

    private static async Task ClipboardWithoutDisplay()
    {
        await using ResourceContext owner = new(new ResourceContextOptions { Clipboard = new() { MaxConcurrentOperations = 1 } });
        await using NativeSession session = new(owner, 10, 4);
        using var cancel = new CancellationTokenSource();
        Task<ClipboardHostResult>? first = null, excess = null;
        owner.Invoke(() =>
        {
            first = owner.Clipboard.ReadAsync(["image/png", "text/plain"], cancellationToken: cancel.Token);
            excess = owner.Clipboard.ReadAsync(["text/plain"]);
            cancel.Cancel(); // Accepted first, before the owner can poll either operation.
        });
        Check((await first!.WaitAsync(Limit)).Status == ClipboardHostStatus.Cancelled, "Accepted handle is cancelled through native poll.");
        Check(await excess!.WaitAsync(Limit) is { Status: ClipboardHostStatus.LimitExceeded, Diagnostic: not null }, "Native start limit is reported separately.");
        Check((await owner.Clipboard.ReadAsync(["image/png", "text/plain"]).WaitAsync(Limit)).Status == ClipboardHostStatus.Unsupported, "No display: no image or text backend.");
        Check(await session.Clipboard.ClearAsync(ClipboardDestination.All) is
            { Host.Status: ClipboardHostStatus.Unsupported, Terminal.Status: ClipboardTerminalStatus.Inactive }, "All: no host backend plus inactive terminal.");

        await session.SetupTerminalAsync(TerminalOptions.None).WaitAsync(Limit);
        session.ProcessCapabilityResponse("\x1bP1+r4d73=78\x1b\\"u8);
        Check(session.Capabilities.Osc52, "Actual checked Ms reply");
        _ = session.TakeMemoryOutput();
        Check(await session.Clipboard.WriteTextAsync("copy", ClipboardDestination.All) is
            { Host.Status: ClipboardHostStatus.Unsupported, Terminal.Status: ClipboardTerminalStatus.Accepted }, "All preserves terminal admission when host is unsupported.");
        Check(await session.Clipboard.ClearAsync(ClipboardDestination.BestAvailable, ClipboardSelection.Primary) is
            { Host.Status: ClipboardHostStatus.Unsupported, Terminal.Status: ClipboardTerminalStatus.Accepted }, "Local fallback uses terminal after unsupported host.");
        Check(Encoding.ASCII.GetString(session.TakeMemoryOutput()) == "\x1b]52;c;Y29weQ==\x1b\\\x1b]52;p;\x1b\\", "Exact partial/fallback bytes.");

        await using NativeSession remote = new(owner, 10, 4, renderer: new() { RemoteMode = SessionRemoteMode.Remote });
        await remote.SetupTerminalAsync(TerminalOptions.None).WaitAsync(Limit);
        remote.ProcessCapabilityResponse("\x1bP1+r4d73=78\x1b\\"u8);
        Check(await remote.Clipboard.WriteTextAsync("copy", ClipboardDestination.HostOnly) == default, "Remote HostOnly requires opt-in.");
        Check(await remote.Clipboard.ClearAsync(ClipboardDestination.All) is
            { Host.Status: ClipboardHostStatus.NotAttempted, Terminal.Status: ClipboardTerminalStatus.Accepted }, "Remote All skips host by default.");
        Check(await remote.Clipboard.ClearAsync(ClipboardDestination.All, allowRemoteHost: true) is
            { Host.Status: ClipboardHostStatus.Unsupported, Terminal.Status: ClipboardTerminalStatus.Accepted }, "Remote All can explicitly include the process host.");
        Check(await remote.Clipboard.ClearAsync(ClipboardDestination.BestAvailable, allowRemoteHost: true) is
            { Host.Status: ClipboardHostStatus.NotAttempted, Terminal.Status: ClipboardTerminalStatus.Accepted }, "Remote BestAvailable always uses only terminal.");
        await remote.DisposeAsync();
        await session.DisposeAsync();
        Check(owner.Native.Invoke(NativeOperation.Read, state => state.Clipboard.IsCreated), "Borrowed Session disposal does not stop the Context host service.");
        Check((await owner.Clipboard.ReadAsync(["text/plain"])).Status == ClipboardHostStatus.Unsupported, "Borrowed Context service is still usable.");
        await owner.CloseAsync(Limit);
        Check(owner.Native.State.ThreadExited.IsCompletedSuccessfully, "Context owner exited after clipboard shutdown.");
        Check(await Fails(owner.Clipboard.ReadAsync(["text/plain"])) is ObjectDisposedException, "A closed Context rejects new operations.");
    }

    private static async Task ClipboardRoundTrip()
    {
        ResourceContextOptions options = new() { Clipboard = new() { TimeoutMilliseconds = 5000 } };
        await using ResourceContext writer = new(options);
        await using ResourceContext reader = new(options);
        bool writable = true;
        await using NativeSession terminal = new(writer, 10, 4, SessionOutput.ToWriter(bytes => writable ? bytes.Length : 0),
            new() { MaxBytes = 24_576 });
        await terminal.SetupTerminalAsync(TerminalOptions.None).WaitAsync(Limit);
        terminal.ProcessCapabilityResponse("\x1bP1+r4d73=78\x1b\\"u8);
        await terminal.WaitForOutputIdleAsync().WaitAsync(Limit);
        ClipboardRepresentation? retained = null;
        foreach (ClipboardSelection selection in Enum.GetValues<ClipboardSelection>())
        {
            byte[] full = new byte[checked((int)terminal.WriteLimit)];
            writer.Invoke(() => { writable = false; terminal.Write(full); });
            try
            {
                ClipboardMutationResult write = await terminal.Clipboard.WriteTextAsync(ClipboardText, ClipboardDestination.All, selection).WaitAsync(Limit);
                Check(write is { Host.Status: ClipboardHostStatus.Written, Terminal.Status: ClipboardTerminalStatus.Rejected },
                    $"All preserves successful host write despite a full terminal queue ({selection}): {write}");
            }
            finally { writer.Invoke(() => { writable = true; terminal.NotifyWritable(); }); }
            await terminal.WaitForOutputIdleAsync().WaitAsync(Limit);
            ClipboardHostResult read = await reader.Clipboard.ReadAsync(["Image/Png", "Text/Plain"], selection).WaitAsync(Limit);
            Check(read is { Status: ClipboardHostStatus.Read, Representation.MimeType: "text/plain" }, $"Read {selection}: {read}");
            retained = read.Representation!;
            Check(Encoding.UTF8.GetString(retained.Data.Span) == ClipboardText, "Exact cross-Context bytes.");
            ClipboardMutationResult clear = await writer.Clipboard.ClearAsync(ClipboardDestination.HostOnly, selection).WaitAsync(Limit);
            Check(clear.Host.Status == ClipboardHostStatus.Cleared, $"Clear {selection}: {clear}");
            Check((await reader.Clipboard.ReadAsync(["text/plain"], selection).WaitAsync(Limit)).Status == ClipboardHostStatus.Empty, $"{selection} is now empty.");
        }
        await terminal.DisposeAsync();
        await writer.DisposeAsync();
        await reader.DisposeAsync();
        Check(Encoding.UTF8.GetString(retained!.Data.Span) == ClipboardText, "Result survives operation, service and Context destruction.");
    }

    private static async Task ClipboardImage(string path)
    {
        byte[] expected = await File.ReadAllBytesAsync(path);
        await using ResourceContext owner = new(new ResourceContextOptions { Clipboard = new() { TimeoutMilliseconds = 5000 } });
        ClipboardHostResult result = await owner.Clipboard.ReadAsync(["image/jpeg", "Image/PNG", "text/plain"]).WaitAsync(Limit);
        Check(result is { Status: ClipboardHostStatus.Read, Representation.MimeType: "image/png" }, $"Image MIME: {result}");
        await owner.DisposeAsync();
        Check(result.Representation!.Data.Span.SequenceEqual(expected), "Clipboard image is byte-exact, including embedded zeroes.");
        await using ResourceContext limited = new(new ResourceContextOptions { Clipboard = new() { MaxReadBytes = expected.Length - 1, TimeoutMilliseconds = 5000 } });
        result = await limited.Clipboard.ReadAsync(["image/png"]).WaitAsync(Limit);
        Check(result is { Status: ClipboardHostStatus.LimitExceeded, Representation: null }, $"Native image byte limit: {result}");
    }

    private static async Task FailedClipboardImage()
    {
        await using ResourceContext owner = new(new ResourceContextOptions { Clipboard = new() { TimeoutMilliseconds = 5000 } });
        ClipboardHostResult result = await owner.Clipboard.ReadAsync(["image/png"]).WaitAsync(Limit);
        await owner.DisposeAsync();
        Check(result is { Status: ClipboardHostStatus.Failed, NativeErrorCode: 203, Diagnostic: "X11 clipboard property transfer failed", Representation: null },
            $"Copy the real native diagnostic and separate error domain: {result}");
    }

    private static async Task ClipboardWorkerShutdown()
    {
        ResourceContext owner = new(new ResourceContextOptions { Clipboard = new() { TimeoutMilliseconds = 60_000 } });
        using var cancel = new CancellationTokenSource();
        Console.WriteLine("START");
        Check(Console.ReadLine() == "read", "Wait for the external X11 test barrier.");
        Task<ClipboardHostResult> cancelled = owner.Clipboard.ReadAsync(["text/plain"], cancellationToken: cancel.Token);
        Check(Console.ReadLine() == "cancel", "Native X11 worker sent the library handshake.");
        cancel.Cancel();
        Check((await cancelled.WaitAsync(Limit)).Status == ClipboardHostStatus.Cancelled, "Cancellation settles while the shared X11 handshake is still blocked.");
        Task<ClipboardHostResult> pending = owner.Clipboard.ReadAsync(["image/png"]);
        await owner.InvokeAsync(() => Check(!pending.IsCompleted, "Real host operation still pending at the owner fence."));
        Console.WriteLine("PENDING");
        Check(Console.ReadLine() == "close", "Wait for the external shutdown test barrier.");
        await owner.CloseAsync(Limit);
        Check(pending.IsCompletedSuccessfully && pending.Result.Status == ClipboardHostStatus.Cancelled, "Close retires the native worker and settles the public operation before returning.");
        Check(owner.Native.State.ThreadExited.IsCompletedSuccessfully, "Owner joined after service destruction.");
        Console.WriteLine("CLOSED");
        Check(Console.ReadLine() == "exit", "Keep process alive while the peer confirms worker/socket retirement.");
    }

    private static async Task ClipboardPty(bool supported)
    {
        await using NativeSession session = new(20, 3, SessionOutput.StandardOutput(), renderer: new()
        {
            Environment = [KeyValuePair.Create("TERM", "xterm-256color")],
        });
        await session.SetupTerminalAsync().WaitAsync(Limit);
        session.ProcessCapabilityResponse(supported ? "\x1bP1+r4d73=78\x1b\\"u8 : "\x1bP0+r4d73\x1b\\"u8);
        Check(session.Capabilities.Osc52Support == (supported ? 1u : 0u), "Checked terminal capability on PTY.");
        ClipboardTerminalStatus expected = supported ? ClipboardTerminalStatus.Accepted : ClipboardTerminalStatus.Unsupported;
        session.Write("CLIPBOARD-BEFORE"u8);
        Check((await session.Clipboard.WriteTextAsync("hé 且", ClipboardDestination.TerminalOnly)).Terminal.Status == expected, "PTY write admission.");
        Check((await session.Clipboard.ClearAsync(ClipboardDestination.TerminalOnly, ClipboardSelection.Primary)).Terminal.Status == expected, "PTY clear admission.");
        session.Write("CLIPBOARD-AFTER"u8);
        await session.DisposeAsync();
        Check(session.TerminalState == TerminalState.Restored, "Ordered shutdown restores terminal after clipboard bytes.");
    }
}
