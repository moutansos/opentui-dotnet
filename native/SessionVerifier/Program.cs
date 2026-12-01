using System.Text;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using Bbt.OpenTui;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;
using static Bbt.OpenTui.Interop.NativeConstants;

internal static partial class Program
{
    private static int assertions;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private static void Check(bool condition, string message)
    { Interlocked.Increment(ref assertions); if (!condition) throw new InvalidOperationException(message); }
    private static T Throws<T>(Action action) where T : Exception
    { try { action(); } catch (T error) { assertions++; return error; } throw new Exception("Expected " + typeof(T).Name); }
    private static async Task<Exception> Fails(Task task)
    { try { await task.WaitAsync(Limit); } catch (Exception error) { assertions++; return error; } throw new Exception("Expected failure"); }
    private static IEnumerable<Exception> Errors(Exception error) => error is AggregateException group
        ? group.InnerExceptions.SelectMany(Errors) : [error];
    private static bool HasStatus(Exception error, int status) => Errors(error).OfType<NativeException>().Any(e => e.Error.Status == status);
    private static async Task<CellFrame> Presented(FrameSubmission submission) =>
        await submission.Presentation.WaitAsync(Limit) ?? throw new Exception("Frame was not accepted/presented");

    public static async Task Main(string[] args)
    {
        if (args is ["--clipboard", var clipboardMode, .. var clipboardArguments])
        { await ClipboardChecks(clipboardMode, clipboardArguments.FirstOrDefault()); return; }
        if (args.Length != 0 && args[0] == "--pty") { await Pty(args.Contains("cancel"), args.Contains("error")); return; }
        if (args.Contains("--draft-resize"))
        {
            await DraftResize();
            Console.WriteLine($"Draft resize regression passed: {assertions} assertions");
            return;
        }
        await Memory();
        await DraftResize();
        await Writer();
        await BlockedWriterClose();
        await CopiedStream();
        await Pressure();
        await Leases();
        await Ownership();
        await TerminalAndClock();
        await Endpoint();
        await Collection();
        // Deliberately exact for the UNCHANGED native/verify-headless.py TTY isolation gate.
        Console.WriteLine(args.Contains("--report") ? $"Session contract passed: {assertions} assertions" : "OK");
    }

    private static async Task Memory()
    {
        using ResourceContext owner = new();
        using NativeSession session = new(owner, 12, 2);
        using Renderer renderer = new(session);
        Check(ReferenceEquals(owner, renderer.ResourceContext), "canonical owner");
        Check(session.State == SessionState.Open && session.TerminalState == TerminalState.Uninitialized, "memory inert lifecycle");
        Check(session.GetMemoryOutput().Length == 0, "construction emits no bytes");
        Check(session.RendererState.Width == 12 && session.RendererState.Height == 2, "accepted explicit dimensions, not ambient geometry");
        using OptimizedBuffer source = new(owner, 4, 1);
        source.Clear(Color.Black); source.DrawText("é界", 0, 0, Color.Rgb(255, 0, 0), attributes: TextAttributes.Bold);
        FrameDraft draft = renderer.BeginFrame();
        FrameDrawingSurface stale = draft.Surface;
        stale.Compose(source, 1, 0); stale.DrawText("one", 0, 1, Color.White);
        CellFrame candidate = draft.Capture();
        Check(candidate.GetText(1, 0, 3) == "é界" && candidate[3, 0].IsContinuation, "native qualified draft capture");
        FrameSubmission submitted = draft.Commit(true);
        Check(submitted.Status == FrameStatus.Pending, "explicit native pending map, not legacy skipped numeric cast");
        CellFrame first = await Presented(submitted);
        Check(first[1, 0].Foreground == Color.Rgb(255, 0, 0) && first[1, 0].Attributes == TextAttributes.Bold, "packed colors/attributes preserved");
        Check(renderer.CaptureFrame() == first && session.RendererState.PresentedFrames == 1, "owned presentation publication");
        Check(Throws<NativeException>(() => session.SetupTerminal()).Error.Status == OT_INVALID_PHASE, "setup must precede first accepted frame");
        Throws<ObjectDisposedException>(() => stale.Clear(Color.Black));
        Throws<ObjectDisposedException>(() => draft.Commit());
        draft.Dispose();
        CellFrame next = await Presented(renderer.RenderOnce(s => s.DrawText("next", 0, 1, Color.White)));
        Check(next.GetText(0, 0, 12) == new string(' ', 12), "fresh native draft clears prior direct drawing");
        Check(next.GetText(0, 1, 4) == "next", "second frame");
        using FrameDraft cancelled = renderer.BeginFrame();
        cancelled.Surface.DrawText("C", 0, 0, Color.White);
        cancelled.Dispose();
        Throws<ObjectDisposedException>(() => cancelled.Capture());
        using FrameDraft resized = renderer.BeginFrame();
        renderer.Resize(4, 1);
        Throws<InvalidOperationException>(() => resized.Surface.DrawText("bad", 0, 0, Color.White));
        resized.Dispose();
        CellFrame last = await Presented(renderer.RenderOnce(s => s.DrawText("done", 0, 0, Color.White)));
        Check(last.ToPlainText() == "done", "resize direct drawing");
        byte[] ansi = session.GetMemoryOutput();
        Check(Encoding.UTF8.GetString(ansi).Contains("done", StringComparison.Ordinal), "real ANSI frame output");
        Check(session.TakeMemoryOutput().SequenceEqual(ansi) && session.GetMemoryOutput().Length == 0, "bounded owned memory transcript can be taken without native replay");
        long turns = session.Control(s => s.PumpTurns);
        owner.Invoke(() => { }); owner.Invoke(() => { });
        Check(turns == session.Control(s => s.PumpTurns), "idle has no active polling");
        await session.DisposeAsync();
        Check(first.GetText(1, 0, 3) == "é界" && last.ToPlainText() == "done", "retained snapshots survive Session disposal");
        Throws<ObjectDisposedException>(() => renderer.CaptureFrame());
        Check(source.Capture().GetText(0, 0, 3) == "é界", "borrowed Context remains usable");

        using NativeSession env = new(owner, 2, 1, renderer: new()
        {
            Environment = [new("TERM", "xterm-256color"), new("TERM_PROGRAM", "first"), new("TERM_PROGRAM", "second")],
            RemoteMode = SessionRemoteMode.Local
        });
        Check(env.Capabilities.Name == "second", "copied with_env duplicate last wins");
        using NativeSession basic = new(owner, 2, 1, renderer: new() { Environment = null, Remote = true });
        Check(basic.Capabilities.Remote, "basic attach remote boolean");
        Throws<ArgumentException>(() => new NativeSession(owner, 1, 1, renderer: new() { Environment = [new("bad=key", "x")] }));
        Throws<ArgumentOutOfRangeException>(() => new NativeSession(owner, 1, 1, options: new() { ChunkSize = 0 }));
        Throws<ArgumentOutOfRangeException>(() => new NativeSession(owner, 1, 1, options: new() { MaxBytes = 4097 }));
        Throws<ArgumentOutOfRangeException>(() => new NativeSession(owner, 1, 1, options: new() { ChunkSize = 65536, MaxBytes = 65536, ControlCapacity = 4096 }));
        Throws<ArgumentOutOfRangeException>(() => new NativeSession(owner, 1, 1, options: new() { SpanCapacity = 1 }));
        Throws<ArgumentOutOfRangeException>(() => new NativeSession(owner, 1, 1, options: new() { OutputReadCapacity = 0 }));
        Throws<ArgumentOutOfRangeException>(() => new NativeSession(owner, 1, 1, options: new() { DrainMaxBytes = 0 }));
        Throws<ArgumentOutOfRangeException>(() => new NativeSession(owner, 1, 1, SessionOutput.StandardOutput(), new() { DrainMaxBytes = 1 }));
        using MemoryStream byteSink = new();
        using NativeSession byteWriter = new(owner, 2, 1, SessionOutput.ToWriter(bytes => { byteSink.Write(bytes); return bytes.Length; }), new() { DrainMaxBytes = 1 });
        using Renderer byteRenderer = new(byteWriter);
        Check((await Presented(byteRenderer.RenderOnce(s => s.DrawText("界", 0, 0, Color.White), true))).ToPlainText() == "界"
            && Encoding.UTF8.GetString(byteSink.ToArray()).Contains("界", StringComparison.Ordinal),
            "native writer permits one-byte progress budgets, unlike native stdout minimum four");
        SessionOutput unique = SessionOutput.MemoryOutput();
        using NativeSession bound = new(owner, 1, 1, unique);
        Throws<InvalidOperationException>(() => new NativeSession(owner, 1, 1, unique));
        using RendererHarness harness = new(4, 1);
        FrameSnapshot snapshot = harness.RenderOnce(s => s.DrawText("test", 0, 0, Color.White));
        Check(snapshot.ToPlainText() == "test" && !snapshot.Diff(harness.CaptureFrame()).Any(), "shared renderer/snapshot harness uses actual presentation fence");
        FrameSnapshot stable = harness.RenderOnce(s => s.DrawText("test", 0, 0, Color.White));
        Check(!snapshot.Diff(stable).Any(), "unchanged native frame owned snapshot comparison");
        using FrameDraft shape = bound.BeginFrame();
        shape.Surface.DrawBox(0, 0, 1, 1, Color.White, Color.Black);
        shape.Surface.WithClip(0, 0, 0, 0, s => s.DrawText("X", 0, 0, Color.White));
        Throws<IOException>(() => shape.Surface.WithOpacity(0.5f, _ => throw new IOException("scope body")));
        Check(shape.Surface.Opacity == 1, $"frame scoped stacks share native draw logic and unwind: {shape.Surface.Opacity}");

        using NativeSession noBytes = new(owner, 4, 1);
        using Renderer unchanged = new(noBytes);
        await Presented(unchanged.RenderOnce(_ => { }, true));
        FrameSubmission noChange = unchanged.RenderOnce(_ => { });
        Check(noChange.Status == FrameStatus.Rendered, $"native no-byte PRESENTED explicitly maps Rendered, got {noChange.Status}");
        Check((await Presented(noChange)).ToPlainText() == "    ", "no-byte presentation still advances native endpoint");

        using NativeSession cleanup = new(owner, 2, 1);
        using Renderer cleanupRenderer = new(cleanup);
        IOException primary = new("managed draw body failure");
        AggregateException both = Throws<AggregateException>(() => cleanupRenderer.RenderOnce(_ =>
        {
            // Internal fixture deliberately cancels natively without updating facade state,
            // producing a REAL checked frame-cancel cleanup rejection (not allocator injection).
            CancelWithoutFacade(cleanup);
            throw primary;
        }));
        Check(Errors(both).Contains(primary) && Errors(both).OfType<NativeException>().Any(e => e.Error.Operation == "ot_scene_frame_cancel"),
            "Renderer drawing failure and real native draft cleanup failure are both retained");
        cleanup.CancelTransport(); await cleanup.DisposeAsync();
    }
    private static unsafe void CancelWithoutFacade(NativeSession session) => session.WithHandle((owner, handle) =>
    { owner.Check(Native.ot_session_cancel(owner.Pointer, &handle), "test native-only cancellation", handle); return 0; });

    private static async Task DraftResize()
    {
        using ResourceContext owner = new();
        using NativeSession session = new(owner, 6, 1);
        using Renderer renderer = new(session);
        CellFrame before = await Presented(renderer.RenderOnce(s => s.DrawText("before", 0, 0, Color.White), true));
        ulong presented = session.RendererState.PresentedFrames;
        byte[] output = session.GetMemoryOutput();

        using FrameDraft invalidated = renderer.BeginFrame();
        invalidated.Surface.DrawText("stale", 0, 0, Color.White);
        renderer.Resize(4, 1);
        Throws<InvalidOperationException>(() => invalidated.Capture());
        Throws<InvalidOperationException>(() => invalidated.Commit(true));
        Throws<InvalidOperationException>(() => invalidated.Commit());
        RendererState rejected = session.RendererState;
        Check(rejected.PresentedFrames == presented && !rejected.FramePending, "resized draft commit rejects without accepting or presenting a frame");
        Check(session.GetMemoryOutput().SequenceEqual(output), "rejected resized draft emits no bytes");
        Check(ReferenceEquals(renderer.CaptureFrame(), before) && before.ToPlainText() == "before", "rejected resized draft preserves the last presented capture");

        // Cancellation deliberately does not require the old storage epoch: the retained
        // native draft must still be revoked so a fresh frame can begin.
        invalidated.Dispose();
        using (FrameDraft fresh = renderer.BeginFrame())
        {
            invalidated.Dispose(); // Late disposal must not cancel the new active identity.
            fresh.Surface.DrawText("done", 0, 0, Color.White);
            CellFrame delivered = await Presented(fresh.Commit(true));
            Check(delivered.ToPlainText() == "done" && session.RendererState.PresentedFrames == presented + 1,
                "invalidated draft remains cancellable and a fresh frame presents normally");
        }

        // Identical accepted dimensions do not replace storage or invalidate the ticket.
        using (FrameDraft sameSize = renderer.BeginFrame())
        {
            renderer.Resize(4, 1);
            sameSize.Surface.DrawText("same", 0, 0, Color.White);
            Check((await Presented(sameSize.Commit(true))).ToPlainText() == "same", "same-size resize preserves the live draft epoch");
        }

        // Returning to the original dimensions must not resurrect an older storage epoch.
        presented = session.RendererState.PresentedFrames;
        output = session.GetMemoryOutput();
        using FrameDraft roundTrip = renderer.BeginFrame();
        renderer.Resize(5, 1); renderer.Resize(4, 1);
        Throws<InvalidOperationException>(() => roundTrip.Commit(true));
        Check(session.RendererState.PresentedFrames == presented && !session.RendererState.FramePending,
            "matching dimensions cannot resurrect an invalidated draft");
        Check(session.GetMemoryOutput().SequenceEqual(output), "round-trip resize rejection emits no bytes");
        roundTrip.Dispose();
        Check((await Presented(renderer.RenderOnce(s => s.DrawText("live", 0, 0, Color.White), true))).ToPlainText() == "live",
            "round-trip invalidation remains cancellable before fresh drawing");
    }

    private static async Task Writer()
    {
        using ResourceContext owner = new();
        List<byte> delivered = new();
        TaskCompletionSource paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0, allow = 0;
        using NativeSession session = new(owner, 10, 1, SessionOutput.ToWriter(bytes =>
        {
            Check(owner.CheckAccess(), "writer is synchronous on native owner");
            if (Interlocked.Increment(ref calls) == 1 || Volatile.Read(ref allow) == 0) { paused.TrySetResult(); return 0; }
            int count = Math.Min(3, bytes.Length); delivered.AddRange(bytes[..count].ToArray()); return count;
        }), new() { DrainMaxBytes = 4 });
        using Renderer renderer = new(session);
        FrameSubmission frame = renderer.RenderOnce(s => s.DrawText("slow", 0, 0, Color.White), true);
        await paused.Task.WaitAsync(Limit);
        Check(!frame.Presentation.IsCompleted && session.RendererState.PresentedFrames == 0, "zero write is pressure, not presentation");
        Check(Throws<NativeException>(() => session.BeginFrame()).Error.Status == OT_OUTPUT_BUSY, "pending frame paint is native output busy, NOT skipped");
        int stopped = calls;
        owner.Invoke(() => { }); owner.Invoke(() => { });
        Check(calls == stopped, "zero writer no busy loop");
        Volatile.Write(ref allow, 1); session.NotifyWritable();
        CellFrame copy = await Presented(frame);
        Check(copy.GetText(0, 0, 4) == "slow" && calls > 2, "partial writes progress in bounded turns");
        using NativeSession expected = new(owner, 10, 1);
        using Renderer comparison = new(expected);
        await Presented(comparison.RenderOnce(s => s.DrawText("slow", 0, 0, Color.White), true));
        Check(delivered.SequenceEqual(expected.GetMemoryOutput()), "partial/zero writer exact bytes, no replay");

        IOException original = new("intentional synchronous failure");
        NativeSession? failing = null;
        failing = new(owner, 4, 1, SessionOutput.ToWriter(bytes =>
        {
            Check(Throws<InvalidOperationException>(() => owner.Invoke(() => { })).Message.Contains("Writer", StringComparison.Ordinal), "writer callback mutation guard");
            throw original;
        }));
        using Renderer bad = new(failing);
        FrameSubmission failed = bad.RenderOnce(s => s.DrawText("bad", 0, 0, Color.White), true);
        Exception error = await Fails(failed.Presentation);
        Check(Errors(error).Contains(original) && HasStatus(error, OT_OUTPUT_FAILED), "writer preserves managed and native output failure after return");
        Check(failing.State == SessionState.Failed, "fatal writer state");
        failing.CancelTransport(); await failing.DisposeAsync();

        using NativeSession invalid = new(owner, 4, 1, SessionOutput.ToWriter(bytes => bytes.Length + 1));
        using Renderer badCount = new(invalid);
        Check(HasStatus(await Fails(badCount.RenderOnce(s => s.DrawText("X", 0, 0, Color.White), true).Presentation), OT_OUTPUT_FAILED), "invalid writer count fails transport");
        invalid.CancelTransport(); await invalid.DisposeAsync();

        // Deterministic failure+recovery in ONE owner turn: no continuation may post a late
        // failure after cancel has already allowed an old Context close generation to succeed.
        ResourceContext racingOwner = new();
        int failNow = 0;
        IOException sameTurnLoss = new("same owner turn writer loss");
        NativeSession racingSession = new(racingOwner, 4, 1, SessionOutput.ToWriter(bytes =>
        { if (Volatile.Read(ref failNow) != 0) throw sameTurnLoss; return 0; }));
        using Renderer racingRenderer = new(racingSession);
        FrameSubmission racingFrame = racingRenderer.RenderOnce(s => s.DrawText("race", 0, 0, Color.White), true);
        Task oldOwnerClose1 = racingOwner.CloseAsync(Limit).AsTask();
        Task oldOwnerClose2 = racingOwner.CloseAsync(Limit).AsTask();
        Volatile.Write(ref failNow, 1);
        Exception? synchronous = null;
        racingOwner.Native.Control(_ =>
        {
            try { racingSession.Pump(); } catch (Exception error) { synchronous = error; }
            racingSession.CancelTransport();
            return 0;
        });
        Check(synchronous is not null && HasStatus(synchronous, OT_OUTPUT_FAILED) && Errors(synchronous).Contains(sameTurnLoss), "writer captures both errors synchronously AFTER native return");
        Check(HasStatus(await Fails(racingFrame.Presentation), OT_OUTPUT_FAILED), "presentation faults before same-turn cancellation");
        Check(HasStatus(await Fails(oldOwnerClose1), OT_OUTPUT_FAILED) && HasStatus(await Fails(oldOwnerClose2), OT_OUTPUT_FAILED),
            "immediate same-turn recovery cannot erase old ResourceContext close failure");
        await racingSession.DisposeAsync(); await racingOwner.CloseAsync(Limit);
        Check(oldOwnerClose1.IsFaulted && oldOwnerClose2.IsFaulted, "old fatal generations stay failed after actual new successful close");
    }

    private static async Task CopiedStream()
    {
        using ResourceContext owner = new();
        GateStream stream = new(owner);
        using NativeSession session = new(owner, 8, 1, SessionOutput.ToStream(stream), new() { OutputReadCapacity = 7 });
        using Renderer renderer = new(session);
        FrameSubmission frame = renderer.RenderOnce(s => s.DrawText("stream", 0, 0, Color.White), true);
        await stream.Entered.Task.WaitAsync(Limit);
        Check(!frame.Presentation.IsCompleted && session.RendererState.PresentedFrames == 0, "copied bytes are not delivery");
        Check(stream.Writes == 1, "one in-flight ordered copied ticket");
        using CancellationTokenSource cancelWait = new();
        Task closing = session.CloseAsync(Limit, cancelWait.Token).AsTask();
        cancelWait.Cancel();
        Check(await Fails(closing) is OperationCanceledException, "cancellation cancels waiting only");
        session.DropOutput(); // MUST preserve the copied prefix; cannot ACK or free its control state.
        Check(session.Control(s => s.HasOutstandingTransport), "drop preserves in-flight output ownership");
        stream.Release.TrySetResult();
        await session.DisposeAsync();
        Check(stream.Bytes.Count == 7 && stream.Writes == 1 && stream.Flushes == 1, "deadline drop delivers held prefix once, discards queued suffix");
        Check(!stream.OwnerAccess && !stream.Disposed, "stream code off-owner, borrowed Stream not disposed");

        GateStream buffered = new(owner) { DelayFlush = true };
        using NativeSession flushSession = new(owner, 5, 1, SessionOutput.ToStream(buffered));
        using Renderer flushRenderer = new(flushSession);
        FrameSubmission bufferedFrame = flushRenderer.RenderOnce(s => s.DrawText("flush", 0, 0, Color.White), true);
        buffered.Release.TrySetResult();
        await buffered.FlushEntered.Task.WaitAsync(Limit);
        Check(buffered.Bytes.Count > 0 && !bufferedFrame.Presentation.IsCompleted && flushSession.RendererState.PresentedFrames == 0,
            "buffered WriteAsync alone is not delivered; flush boundary is still held");
        buffered.FlushRelease.TrySetResult();
        Check((await Presented(bufferedFrame)).ToPlainText() == "flush", "presentation only after actual Stream flush completion");

        GateStream failing = new(owner) { Failure = new IOException("intentional asynchronous loss") };
        NativeSession failedSession = new(owner, 8, 1, SessionOutput.ToStream(failing));
        using Renderer failedRenderer = new(failedSession);
        FrameSubmission failedFrame = failedRenderer.RenderOnce(s => s.DrawText("failure", 0, 0, Color.White), true);
        await failing.Entered.Task.WaitAsync(Limit);
        Task firstClose = failedSession.CloseAsync(Limit).AsTask();
        Task secondClose = failedSession.CloseAsync(Limit).AsTask();
        failing.Release.TrySetResult();
        Exception delivery = await Fails(failedFrame.Presentation);
        Exception first = await Fails(firstClose), second = await Fails(secondClose);
        Check(Errors(delivery).Contains(failing.Failure) && HasStatus(delivery, OT_OUTPUT_FAILED), "negative copied ACK retains original error and actual native failure");
        Check(HasStatus(first, OT_OUTPUT_FAILED) && HasStatus(second, OT_OUTPUT_FAILED), "all old close waiters retain fatal output failure");
        failedSession.CancelTransport(); await failedSession.DisposeAsync();
        Check(firstClose.IsFaulted && secondClose.IsFaulted && failing.Writes == 1, "new recovered close never rewrites old waiters or replays");

        // Accepted host work keeps even a cancelled Session + Context alive until the worker returns.
        ResourceContext protectedOwner = new();
        GateStream held = new(protectedOwner);
        NativeSession protectedSession = new(protectedOwner, 4, 1, SessionOutput.ToStream(held));
        using Renderer protectedRenderer = new(protectedSession);
        _ = protectedRenderer.RenderOnce(s => s.DrawText("held", 0, 0, Color.White), true);
        await held.Entered.Task.WaitAsync(Limit);
        protectedSession.CancelTransport();
        Throws<NativeContextBusyException>(protectedOwner.Dispose);
        Check(!protectedOwner.Native.State.IsNativeDestroyed, "no late ACK into freed Context after cancellation");
        held.Release.TrySetResult();
        await protectedOwner.CloseAsync(Limit);
        Check(protectedOwner.Native.State.IsNativeDestroyed, "accepted I/O settled before Context destroy");

        ResourceContext failingOwner = new();
        GateStream ownerLoss = new(failingOwner) { Failure = new IOException("owner close output loss") };
        NativeSession ownerSession = new(failingOwner, 4, 1, SessionOutput.ToStream(ownerLoss));
        using Renderer ownerRenderer = new(ownerSession);
        FrameSubmission ownerFrame = ownerRenderer.RenderOnce(s => s.DrawText("loss", 0, 0, Color.White), true);
        await ownerLoss.Entered.Task.WaitAsync(Limit);
        Task ownerClose1 = failingOwner.CloseAsync(Limit).AsTask();
        Task ownerClose2 = failingOwner.CloseAsync(Limit).AsTask();
        ownerLoss.Release.TrySetResult();
        Check(HasStatus(await Fails(ownerFrame.Presentation), OT_OUTPUT_FAILED), "owner close retains presentation failure");
        Exception ownerFailure = await Fails(ownerClose1);
        Check(HasStatus(ownerFailure, OT_OUTPUT_FAILED) && Errors(ownerFailure).Contains(ownerLoss.Failure), "driver propagates original+native failure into #85 close generation");
        Check(HasStatus(await Fails(ownerClose2), OT_OUTPUT_FAILED), "all ResourceContext close waiters fail, not timeout/busy forever");
        ownerSession.CancelTransport();
        await ownerSession.DisposeAsync();
        await failingOwner.CloseAsync(Limit);
        Check(ownerClose1.IsFaulted && ownerClose2.IsFaulted, "later Context recovery cannot turn previous failures into success");

        using NativeSession bounded = new(owner, 4, 1, SessionOutput.MemoryOutput(1));
        using Renderer boundedRenderer = new(bounded);
        Exception memoryFailure = await Fails(boundedRenderer.RenderOnce(s => s.DrawText("limit", 0, 0, Color.White), true).Presentation);
        Check(HasStatus(memoryFailure, OT_OUTPUT_FAILED) && Errors(memoryFailure).OfType<IOException>().Any(), "bounded memory sink fails with actual native status, no unbounded transcript");
        bounded.CancelTransport(); await bounded.DisposeAsync();
    }

    private static async Task BlockedWriterClose()
    {
        using ResourceContext owner = new();
        using ManualResetEventSlim release = new();
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using NativeSession session = new(owner, 4, 1, SessionOutput.ToWriter(bytes =>
        { entered.TrySetResult(); release.Wait(); return bytes.Length; }));
        using Renderer renderer = new(session);
        FrameSubmission frame = renderer.RenderOnce(s => s.DrawText("held", 0, 0, Color.White), true);
        await entered.Task.WaitAsync(Limit);
        try
        {
            Task close = session.CloseAsync(TimeSpan.Zero).AsTask();
            Check(close.IsCompleted, "zero close budget covers blocked owner DISPATCH, not only later pump completion");
            Check(await Fails(close) is TimeoutException && !session.IsDestroyed && !frame.Presentation.IsCompleted,
                "bounded waiting cannot interrupt writer or pretend its bytes were delivered");
        }
        finally { release.Set(); }
        await Presented(frame);
        await session.DisposeAsync(); // The admitted timed-out close still settles; retry retains control.
    }

    private static async Task Pressure()
    {
        using ResourceContext owner = new();
        bool accept = false;
        using NativeSession session = new(owner, 8, 1, SessionOutput.ToWriter(bytes => accept ? bytes.Length : 0),
            new() { ChunkSize = 128, MaxBytes = 4096, SpanCapacity = 64, ControlCapacity = 0 });
        session.Write(new byte[4096]);
        Check(session.WriteLimit == 4096, "write limit is empty-queue atomic capacity, not current free bytes");
        using Renderer renderer = new(session);
        using FrameDraft draft = renderer.BeginFrame(); draft.Surface.DrawText("pressure", 0, 0, Color.White);
        FrameSubmission skipped = draft.Commit(true);
        Check(skipped.Status == FrameStatus.Skipped && await skipped.Presentation is null, "genuine raw queue pressure is skipped outcome");
        Throws<ObjectDisposedException>(() => draft.Commit());
        Check(session.RendererState.PresentedFrames == 0, "skipped candidate never publishes");
        accept = true; session.NotifyWritable();
        // Native output has a bounded finite number of chunks. Explicit controller turns, no sleeps.
        for (int i = 0; i < 70; i++) session.Pump();
        Check((await Presented(renderer.RenderOnce(s => s.DrawText("fresh", 0, 0, Color.White), true))).GetText(0, 0, 5) == "fresh", "fresh draft after pressure, not replay consumed ticket");

        using NativeSession tiny = new(owner, 80, 2, options: new() { ChunkSize = 64, MaxBytes = 64, SpanCapacity = 2, ControlCapacity = 0 });
        using Renderer oversized = new(tiny);
        using FrameDraft tooLarge = oversized.BeginFrame(); tooLarge.Surface.DrawText(new string('X', 80), 0, 0, Color.Rgb(255, 0, 0));
        FrameSubmission rejected = tooLarge.Commit(true);
        Check(rejected.Status == FrameStatus.Failed && await rejected.Presentation is null, "oversize is FAILED outcome, not ot_status exception");
        Throws<ObjectDisposedException>(() => tooLarge.Commit());
        Check(tiny.RendererState.PresentedFrames == 0 && tiny.RendererState.DroppedFrameBytes > 64, "oversize accounting");
        long turns = tiny.Control(s => s.PumpTurns); owner.Invoke(() => { }); owner.Invoke(() => { });
        Check(tiny.Control(s => s.PumpTurns) == turns, "failed oversize never retries forever");
        Throws<InvalidOperationException>(() => tiny.CaptureFrame());
    }

    private static async Task Leases()
    {
        using ResourceContext owner = new();
        using NativeSession session = new(owner, 4, 1);
        using Renderer renderer = new(session);
        using FrameDraft frame = renderer.BeginFrame(); frame.Surface.DrawText("live", 0, 0, Color.White);
        Check(RejectAltered(frame) == OT_STALE_FRAME, "native checks every retained DONE field, not a naked frame ID");
        ot_handle lease = Acquire(frame);
        Check(Throws<NativeException>(() => frame.Commit(true)).Error.Status == OT_FRAME_BUSY, "qualified lease commit busy preserves ticket");
        Release(owner, lease);
        Check((await Presented(frame.Commit(true))).ToPlainText() == "live", "same unconsumed exact ticket retry after release");

        using FrameDraft resized = renderer.BeginFrame();
        lease = Acquire(resized); renderer.Resize(5, 1);
        Check(Validate(owner, lease) == OT_STALE_LEASE, "resize stales qualified lease");
        Throws<InvalidOperationException>(() => resized.Capture());
        Release(owner, lease); resized.Dispose();
        using FrameDraft cancelled = renderer.BeginFrame(); lease = Acquire(cancelled); cancelled.Dispose();
        Check(Validate(owner, lease) == OT_STALE_LEASE, "cancel stales qualified lease but does not release it");
        Release(owner, lease);
        Check(Validate(owner, lease) == OT_STALE_HANDLE, "whole lease identity is retired only after release");
        Throws<NativeHandleException>(() => owner.Native.Invoke(NativeOperation.Release, state => ReleaseRaw(state, lease)));

        NativeSession blocked = new(owner, 4, 1);
        using FrameDraft destroyed = blocked.BeginFrame(); lease = Acquire(destroyed);
        blocked.CancelTransport();
        Task oldClose = blocked.CloseAsync(Limit).AsTask();
        Check(HasStatus(await Fails(oldClose), OT_CONTEXT_BUSY), "cancelled Session destroy remains BUSY under qualified lease");
        Check(!blocked.IsDestroyed && Validate(owner, lease) == OT_STALE_LEASE, "failed destroy retains Session/root and stale release obligation");
        Release(owner, lease); await blocked.DisposeAsync();
        Check(oldClose.IsFaulted, "release/retry never rewrites failed close generation");
    }
    private static unsafe int RejectAltered(FrameDraft frame) => frame.Use((state, session, request) =>
    { request.width++; uint status = 99; return Native.ot_scene_frame_commit(state.Pointer, &session, &request, 0, &status); });
    private static unsafe ot_handle Acquire(FrameDraft frame) => frame.Use((state, session, request) =>
    {
        ot_buffer_lease_snapshot snapshot = ot_buffer_lease_snapshot.Init();
        state.Check(Native.ot_scene_frame_acquire_buffer_lease(state.Pointer, &session, &request, OT_SESSION_BUFFER_NEXT, &snapshot), "test qualified acquire", session);
        return snapshot.lease;
    });
    private static unsafe int Validate(ResourceContext owner, ot_handle lease) => owner.Native.Control(state =>
    { ot_handle value = lease; return Native.ot_buffer_lease_validate(state.Pointer, &value); });
    private static void Release(ResourceContext owner, ot_handle lease) => owner.Native.Control(state => ReleaseRaw(state, lease));
    private static unsafe int ReleaseRaw(NativeOwnerState state, ot_handle lease)
    { state.Check(Native.ot_buffer_lease_release(state.Pointer, &lease), "test qualified release", lease); return 0; }

    private static async Task Ownership()
    {
        using ResourceContext owner = new();
        using ResourceContext foreign = new();
        using OptimizedBuffer other = new(foreign, 2, 1);
        using NativeSession session = new(owner, 3, 1);
        using Renderer renderer = new(session);
        using FrameDraft draft = renderer.BeginFrame();
        Check(Throws<NativeHandleException>(() => draft.Surface.Compose(other, 0, 0)).Failure == NativeHandleFailure.WrongContext, "foreign frame source rejected before drawing");
        Throws<InvalidOperationException>(() => foreign.Invoke(() => session.BeginFrame()));
        draft.Dispose();
        NativeRegistration detached = CreateDetached(session);
        using NativeSession unrelated = new(owner, 2, 1);
        NativeRegistration unrelatedNode = CreateDetached(unrelated);
        using OptimizedBuffer buffer = new(owner, 2, 1);
        await session.DisposeAsync();
        Check(detached.Record.Retired && !unrelatedNode.Record.Retired, "destroy retires exactly owning Session detached nodes");
        detached.Dispose();
        buffer.DrawText("OK", 0, 0, Color.White);
        Check(buffer.Capture().ToPlainText() == "OK", "unrelated buffer remains alive");
        unrelatedNode.Dispose();
        Renderer borrowed = new(unrelated); borrowed.Dispose();
        Check(unrelated.State == SessionState.Open, "borrowed renderer does not close Session");
    }
    private static unsafe NativeRegistration CreateDetached(NativeSession session) => session.WithHandle((state, handle) =>
    {
        ot_handle node = default;
        state.Check(Native.ot_scene_create_node(state.Pointer, &handle, OT_SCENE_BOX, 42, &node), "test detached node", handle);
        return new NativeRegistration(state, state.Register(node, NativeResourceKind.SceneNode, owningSession: handle));
    });

    private static async Task TerminalAndClock()
    {
        ManualClock clock = new();
        using ResourceContext owner = new(clock);
        using NativeSession session = new(owner, 8, 1);
        await session.SetupTerminalAsync(TerminalOptions.None).WaitAsync(Limit);
        Check(session.TerminalState == TerminalState.Active && session.GetMemoryOutput().Length > 0, "explicit setup delivered to memory");
        session.ProcessCapabilityResponse("\u001b[?1u"u8);
        using Renderer renderer = new(session);
        await Presented(renderer.RenderOnce(s => s.DrawText("terminal", 0, 0, Color.Rgb(0, 255, 0)), true));
        session.SetTitle("after-frame");
        Task closing = session.CloseAsync(TimeSpan.FromMinutes(1)).AsTask();
        for (int turn = 0; !closing.IsCompleted && turn < 40; turn++)
        {
            await owner.Native.ControlAsync(_ =>
            {
                session.Control(core => { if (!core.IsDestroyed) core.Drive(); return 0; });
                return 0;
            });
            clock.AdvanceNativeDeadline();
        }
        await closing.WaitAsync(Limit);
        Check(clock.Fires > 0, "native close WAIT_UNTIL driven by manual TimeProvider deadlines");
        Check(session.TerminalState == TerminalState.Restored && session.State == SessionState.Closed, "normal close actually restored terminal");
    }
    private static async Task Endpoint()
    {
        using ResourceContext owner = new();
        int block = 0;
        int wireBytes = 0;
        TaskCompletionSource titlePending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using NativeSession session = new(owner, 8, 1, SessionOutput.ToWriter(bytes =>
        {
            if (Volatile.Read(ref block) == 1 && Encoding.UTF8.GetString(bytes).Contains("after-endpoint", StringComparison.Ordinal))
            { titlePending.TrySetResult(); return 0; }
            if (Volatile.Read(ref block) == 2) return 0;
            Interlocked.Add(ref wireBytes, bytes.Length);
            return bytes.Length;
        }));
        await session.SetupTerminalAsync(TerminalOptions.None).WaitAsync(Limit);
        using Renderer renderer = new(session);
        NativeRegistration node = AddHitBox(session);
        CellFrame first = await Presented(renderer.RenderOnce(s => s.DrawText("first", 0, 0, Color.White), true, useMouse: true));
        Check(renderer.CheckHit(0, 0) == 42, "native published hit list, no managed grid");
        MoveHitBox(owner, node);
        Volatile.Write(ref block, 2);
        using FrameDraft draft = renderer.BeginFrame(useMouse: true);
        Check(draft.CaptureEncoderComparison().ToPlainText() == first.ToPlainText(), "CURRENT is encoder comparison before commit");
        draft.Surface.DrawText("second", 0, 0, Color.White);
        CellFrame next = draft.Capture();
        Check(next.GetText(0, 0, 6) == "second", "NEXT candidate before commit");
        FrameSubmission second = draft.Commit(true);
        Check(renderer.CaptureFrame() == first, "encoder mutation does not prematurely replace last-presented owned capture");
        Check(renderer.CheckHit(0, 0) == 42 && renderer.CheckHit(4, 0) == 0, "candidate native layout/hits do not publish before delivery ACK");
        session.SetTitle("after-endpoint");
        Volatile.Write(ref block, 1); session.NotifyWritable();
        CellFrame actual = await Presented(second);
        await titlePending.Task.WaitAsync(Limit);
        Check(actual.GetText(0, 0, 6) == "second" && renderer.CaptureFrame() == actual, "frame endpoint publishes while later control is blocked");
        Check(session.RendererState.PresentedFrames == 2, "native endpoint, not simple queue empty assumption");
        Check(renderer.CheckHit(0, 0) == 0 && renderer.CheckHit(4, 0) == 42, "native hit publication follows actual delivered endpoint");
        Volatile.Write(ref block, 0); session.NotifyWritable();
        node.Dispose();
        await Presented(renderer.RenderOnce(_ => { }, true));
        ulong baseline = session.RendererState.PresentedFrames;
        int beforeRaw = Volatile.Read(ref wireBytes);
        Volatile.Write(ref block, 2);
        session.Write("BEFORE"u8);
        FrameSubmission noByte = renderer.RenderOnce(_ => { });
        session.SetTitle("after-endpoint");
        Check(noByte.Status == FrameStatus.Pending && !noByte.Presentation.IsCompleted && session.RendererState.PresentedFrames == baseline,
            "no-byte frame still waits for EARLIER raw output, not commit admission");
        Volatile.Write(ref block, 1); session.NotifyWritable();
        await Presented(noByte);
        Check(session.RendererState.PresentedFrames == baseline + 1 && Volatile.Read(ref wireBytes) == beforeRaw + 6,
            "no-byte endpoint completes after preceding raw prefix and before LATER blocked control");
        Volatile.Write(ref block, 0); session.NotifyWritable();
        await session.DisposeAsync();
    }
    // A tiny REAL native scene fixture, not a managed tree/geometry implementation for #89.
    private static unsafe NativeRegistration AddHitBox(NativeSession session) => session.WithScene((state, handle, root) =>
    {
        ot_handle node = default;
        state.Check(Native.ot_scene_create_node(state.Pointer, &handle, OT_SCENE_BOX, 42, &node), "test hit box", handle);
        NativeRegistration registration = new(state, state.Register(node, NativeResourceKind.SceneNode, owningSession: handle));
        state.Check(Native.ot_scene_set_style(state.Pointer, &node, OT_STYLE_DIMENSION, OT_DIMENSION_WIDTH, 0, OT_UNIT_POINT, 4, 0), "test box width", node);
        state.Check(Native.ot_scene_set_style(state.Pointer, &node, OT_STYLE_DIMENSION, OT_DIMENSION_HEIGHT, 0, OT_UNIT_POINT, 1, 0), "test box height", node);
        state.Check(Native.ot_scene_move_node(state.Pointer, &node, &root, 0), "test box attach", node);
        return registration;
    });
    private static unsafe void MoveHitBox(ResourceContext owner, NativeRegistration registration) => owner.Native.Invoke(NativeOperation.Mutation, state =>
    {
        ot_handle node = registration.GetHandle(state);
        state.Check(Native.ot_scene_set_style(state.Pointer, &node, OT_STYLE_VALUE, OT_STYLE_VALUE_POSITION, OT_EDGE_LEFT, OT_UNIT_POINT, 4, 0), "test hit box move", node);
        return 0;
    });
    private static readonly AsyncLocal<Holder?> ambient = new();
    private sealed class Holder { internal NativeSession? Session; internal Renderer? Renderer; }
    private sealed record Abandoned(WeakReference<NativeSession> Session, WeakReference<ResourceContext> Owner, WeakReference<Renderer> Renderer, Task Exited);
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Abandoned AbandonWriterGraph()
    {
        Holder holder = new(); ambient.Value = holder;
        NativeSession session = new(4, 1, SessionOutput.ToWriter(bytes => { GC.KeepAlive(holder.Session); GC.KeepAlive(holder.Renderer); return bytes.Length; }));
        Renderer renderer = new(session);
        holder.Session = session; holder.Renderer = renderer; // Assigned AFTER UnsafeStart: inherited ambient holder must not root this graph.
        renderer.RenderOnce(s => s.DrawText("idle", 0, 0, Color.White), true).Presentation.WaitAsync(Limit).GetAwaiter().GetResult();
        session.ResourceContext.Invoke(() => { });
        Abandoned result = new(new(session), new(session.ResourceContext), new(renderer), session.ResourceContext.Native.State.ThreadExited);
        ambient.Value = null;
        return result;
    }
    private static async Task Collection()
    {
        Abandoned graph = AbandonWriterGraph();
        for (int attempt = 0; attempt < 16; attempt++)
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            await Task.Yield();
            if (!Alive(graph)) break;
        }
        Check(!Alive(graph), "idle transport callback/ambient holder cannot root public Session/Renderer/ResourceContext facades");
        await graph.Exited.WaitAsync(Limit);
        Check(graph.Exited.IsCompletedSuccessfully, "finalizers post only; owner destroys and exits without user I/O/finalizer PInvoke");

        using ResourceContext borrowedOwner = new();
        WeakReference<NativeSessionState> retired = RetireBorrowed(borrowedOwner);
        for (int attempt = 0; attempt < 16 && Retained(retired); attempt++)
        { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); await Task.Yield(); }
        Check(!Retained(retired), "a long-lived borrowed Context must not retain retired Session state/captures through its shutdown participant");
        using OptimizedBuffer stillLive = new(borrowedOwner, 2, 1);
        stillLive.DrawText("OK", 0, 0, Color.White);
        Check(stillLive.Capture().ToPlainText() == "OK", "retired Session collection leaves borrowed Context usable");
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<NativeSessionState> RetireBorrowed(ResourceContext owner)
    {
        using NativeSession session = new(owner, 4, 1);
        using Renderer renderer = new(session);
        renderer.RenderOnce(s => s.DrawText("gone", 0, 0, Color.White), true).Presentation.WaitAsync(Limit).GetAwaiter().GetResult();
        WeakReference<NativeSessionState> result = session.Control(state => new WeakReference<NativeSessionState>(state));
        session.Dispose(); owner.Invoke(() => { });
        return result;
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Retained(WeakReference<NativeSessionState> state) => state.TryGetTarget(out _);
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Alive(Abandoned graph) => graph.Session.TryGetTarget(out _) || graph.Owner.TryGetTarget(out _) || graph.Renderer.TryGetTarget(out _);
    [LibraryImport("libc", EntryPoint = "close")]
    private static partial int CloseDescriptor(int descriptor);
    private static async Task Pty(bool cancel, bool error)
    {
        using ResourceContext owner = new();
        using NativeSession session = new(owner, 20, 2, SessionOutput.StandardOutput());
        await session.SetupTerminalAsync(TerminalOptions.AlternateScreen).WaitAsync(Limit);
        using Renderer renderer = new(session);
        CellFrame frame = await Presented(renderer.RenderOnce(s => s.DrawText("PTY-88界", 0, 0, Color.Rgb(255, 0, 0), attributes: TextAttributes.Bold), true));
        Check(frame.GetText(0, 0, 8) == "PTY-88界" && frame[0, 0].Foreground == Color.Rgb(255, 0, 0), "PTY captured text/color");
        if (error)
        {
            Check(CloseDescriptor(1) == 0, "close real PTY stdout for EBADF failure fixture");
            Exception lost = await Fails(renderer.RenderOnce(s => s.DrawText("lost", 0, 0, Color.White), true).Presentation);
            Check(HasStatus(lost, OT_OUTPUT_FAILED) && session.State == SessionState.Failed, "actual native stdout failure");
            cancel = true;
        }
        if (cancel) session.CancelTransport();
        await session.DisposeAsync();
        Check(session.State == (cancel ? SessionState.Cancelled : SessionState.Closed), "PTY native close/cancel state");
        Check(session.TerminalState == (cancel ? TerminalState.Cancelled : TerminalState.Restored), "PTY native restoration truth");
        if (error) Console.Error.WriteLine("PTY-OUTPUT-FAILED-CANCELLED-NOT-RESTORED");
        else Console.WriteLine(cancel ? "PTY-CANCELLED-NOT-RESTORED" : "PTY-RESTORED");
    }

    private sealed class GateStream(ResourceContext owner) : Stream
    {
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource FlushEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource FlushRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly List<byte> Bytes = new();
        internal IOException? Failure;
        internal int Writes, Flushes;
        internal bool OwnerAccess, Disposed;
        internal bool DelayFlush;
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            OwnerAccess |= owner.CheckAccess(); Interlocked.Increment(ref Writes); Entered.TrySetResult();
            await Release.Task.ConfigureAwait(false);
            if (Failure is not null) throw Failure;
            Bytes.AddRange(buffer.ToArray());
        }
        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            OwnerAccess |= owner.CheckAccess(); Interlocked.Increment(ref Flushes); FlushEntered.TrySetResult();
            if (DelayFlush) await FlushRelease.Task.ConfigureAwait(false);
        }
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
        public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // Controller-only clock, real Session lifecycle/output. No fake geometry or native timer sleeps.
    private sealed class ManualClock : TimeProvider
    {
        private readonly object gate = new();
        private readonly List<Timer> timers = new();
        private long ticks;
        internal int Fires;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() { lock (gate) return ticks; }
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        { Timer timer = new(this, callback, state); lock (gate) timers.Add(timer); timer.Change(dueTime, period); return timer; }
        internal void AdvanceNativeDeadline()
        {
            List<Timer> due;
            lock (gate)
            {
                long next = timers.Where(t => t.Due is not null).Select(t => t.Due!.Value).DefaultIfEmpty(long.MaxValue).Min();
                if (next == long.MaxValue || next - ticks > TimeSpan.FromSeconds(1).Ticks) return;
                ticks = next; due = timers.Where(t => t.Due <= ticks).ToList();
                foreach (Timer timer in due) timer.Due = null;
            }
            foreach (Timer timer in due) { Fires++; timer.Fire(); }
        }
        private sealed class Timer(ManualClock clock, TimerCallback callback, object? state) : ITimer
        {
            internal long? Due;
            private bool disposed;
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (clock.gate)
                {
                    if (disposed) return false;
                    if (period != Timeout.InfiniteTimeSpan) throw new InvalidOperationException("Expected one-shot timer");
                    Due = dueTime == Timeout.InfiniteTimeSpan ? null : checked(clock.ticks + dueTime.Ticks); return true;
                }
            }
            internal void Fire() => callback(state);
            public void Dispose() { lock (clock.gate) { disposed = true; Due = null; } }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
