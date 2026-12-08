using System.Runtime.CompilerServices;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Runtime;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class CliRendererTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private static CliRenderer MemoryHost(Func<IHostInput>? input = null) => new(new RenderContext(10, 2), null, true, null, input);

    [TestMethod]
    public async Task InputEofStopsHostAndReleasesResourcesDuringStartupOrWhileIdle()
    {
        foreach (bool immediate in new[] { true, false })
        {
            FakeInput input = new();
            if (immediate) input.End.SetResult();
            await using CliRenderer host = MemoryHost(() => input);
            Task run = host.RunAsync();
            if (!immediate)
            {
                await host.InvokeAsync(() => { }).WaitAsync(Timeout);
                input.End.SetResult();
            }
            await run.WaitAsync(Timeout);
            Assert.IsTrue(input.Finished);
            Assert.IsTrue(input.Disposed);
            Assert.ThrowsExactly<ObjectDisposedException>(() => host.Backend.CaptureFrame());
            host.Root.Visible = false;
            Assert.AreEqual(10, host.Context.Session.RendererState.Width, "Memory Session survives the run");
        }
    }

    [TestMethod]
    public async Task NativeRestorationPrecedesInputLeaseReleaseOnStopAndFailure()
    {
        foreach (bool failHandler in new[] { false, true })
        {
            FakeInput input = new();
            await using CliRenderer next = new(10, 2);
            Task? nextRun = null;
            TaskCompletionSource nextPresented = new(TaskCreationOptions.RunContinuationsAsynchronously);
            next.FrameRendered += (_, _) => nextPresented.TrySetResult();
            await using CliRenderer host = CliRenderer.CreateTerminal(SessionOutput.MemoryOutput(), () => input, true,
                new() { Input = new() { CapabilityTimeout = TimeSpan.Zero } }, width: 10, height: 2);
            // The next host can start at input disposal. Old restoration must already have settled.
            input.OnDispose = () =>
            {
                Assert.AreEqual(TerminalState.Restored, host.Context.Session.TerminalState);
                Assert.ThrowsExactly<ObjectDisposedException>(() => host.Backend.CaptureFrame());
                nextRun = next.RunAsync();
            };
            if (failHandler) host.Resized += (_, _) => throw new IOException("handler failure");
            Task run = host.RunAsync();
            if (failHandler)
                await Assert.ThrowsExactlyAsync<IOException>(() => run.WaitAsync(Timeout));
            else
            {
                await host.InvokeAsync(() => { }).WaitAsync(Timeout);
                host.Stop();
                await run.WaitAsync(Timeout);
            }
            Assert.IsTrue(input.Finished);
            Assert.IsTrue(input.Disposed);
            Assert.IsNotNull(nextRun);
            await nextPresented.Task.WaitAsync(Timeout);
            await next.InvokeAsync(() => next.CaptureFrame()).WaitAsync(Timeout);
            next.Stop();
            await nextRun.WaitAsync(Timeout);
        }
    }

    [TestMethod]
    public async Task PaintAndInputStartupFailuresReleaseOwnership()
    {
        await using CliRenderer host = MemoryHost();
        Renderable painter = new(host.Context);
        painter.BeforeRender += (_, _) => throw new IOException("paint failure");
        host.Root.Add(painter);
        await Assert.ThrowsExactlyAsync<IOException>(() => host.RunAsync().WaitAsync(Timeout));
        Assert.ThrowsExactly<ObjectDisposedException>(() => host.Backend.CaptureFrame());
        host.Root.Visible = false;

        FailingInput input = new();
        await using CliRenderer failedInput = MemoryHost(() => input);
        await Assert.ThrowsExactlyAsync<IOException>(() => failedInput.RunAsync().WaitAsync(Timeout));
        Assert.IsTrue(input.Disposed);
        Assert.IsFalse(failedInput.Context.Session.RendererState.FramePending);
        failedInput.Root.Visible = false;
    }

    [TestMethod]
    public async Task StaticTreeAndBackgroundUpdatesUseOneUiThread()
    {
        await using CliRenderer host = new(20, 3);
        TextRenderable text = new(host.Context) { Content = "initial" };
        host.Root.Add(text);
        CellFrame? frame = null;
        TaskCompletionSource initial = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource updated = new(TaskCreationOptions.RunContinuationsAsynchronously);
        host.FrameRendered += (_, args) =>
        {
            initial.TrySetResult();
            if (args.Status == FrameStatus.Rendered && host.CaptureFrame().GetText(0, 0, 7) == "updated") updated.TrySetResult();
        };
        Task run = host.RunAsync();
        await initial.Task.WaitAsync(Timeout);
        int uiThread = 0;
        await host.InvokeAsync(() => { uiThread = Environment.CurrentManagedThreadId; frame = host.CaptureFrame(); }).WaitAsync(Timeout);
        Assert.AreEqual("initial", frame!.GetText(0, 0, 7));
        text.Content = "marshaled";
        Assert.AreEqual("marshaled", text.Content);
        Renderable child = new(host.Context);
        child.AttachmentChanged += (_, _) => Assert.AreEqual(uiThread, Environment.CurrentManagedThreadId);
        host.Root.Add(child);
        host.Context.RequestRender();
        Assert.ThrowsExactly<InvalidOperationException>(host.Context.Dispose);
        CollectionAssert.Contains(host.Root.Children.ToArray(), child);
        Assert.ThrowsExactly<InvalidOperationException>(() => host.CaptureFrame());

        await Task.Run(async () =>
        {
            await host.InvokeAsync(() =>
            {
                Assert.AreEqual(uiThread, Environment.CurrentManagedThreadId);
                text.Content = "updated";
                Assert.IsTrue(host.InvokeAsync(() => text.Opacity = 1).IsCompletedSuccessfully);
            });
        }).WaitAsync(Timeout);
        await updated.Task.WaitAsync(Timeout);
        await host.InvokeAsync(() => frame = host.CaptureFrame()).WaitAsync(Timeout);
        Assert.AreEqual("updated", frame!.GetText(0, 0, 7));
        host.Stop();
        await run.WaitAsync(Timeout);
        text.Content = "stopped tree";
        Assert.IsFalse(text.IsDisposed);
        Assert.ThrowsExactly<InvalidOperationException>(() => host.Post(() => { }));
        Assert.ThrowsExactly<InvalidOperationException>(() => host.RunAsync());
        await host.DisposeAsync();
        await host.DisposeAsync();
        Assert.IsTrue(text.IsDisposed);
    }

    [TestMethod]
    public async Task InvocationFailureIsObservedAndPostedFailureStopsAndJoinsInput()
    {
        FakeInput input = new();
        await using CliRenderer host = MemoryHost(() => input);
        Task run = host.RunAsync();
        InvalidOperationException failure = new("callback failed");
        Exception observed = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => host.InvokeAsync(() => throw failure).WaitAsync(Timeout));
        Assert.AreSame(failure, observed);
        await host.InvokeAsync(() => host.Root.Add(new TextRenderable(host.Context) { Content = "alive" })).WaitAsync(Timeout);
        host.Post(() => throw failure);
        observed = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => run.WaitAsync(Timeout));
        Assert.AreSame(failure, observed);
        Assert.IsTrue(input.Finished);
        Assert.IsTrue(input.Disposed);
        Assert.ThrowsExactly<ObjectDisposedException>(() => host.Backend.CaptureFrame());
    }

    [TestMethod]
    public async Task CancellationStopsInputButPreservesBorrowedResources()
    {
        using RenderContext context = new(10, 2);
        using Renderer backend = new(context.Session);
        FakeInput input = new();
        await using CliRenderer host = new(context, backend, false, null, () => input);
        using CancellationTokenSource cancellation = new();
        Task run = host.RunAsync(cancellation.Token);
        await host.InvokeAsync(() => { }).WaitAsync(Timeout);
        cancellation.Cancel();
        host.Stop();
        await run.WaitAsync(Timeout);
        await host.DisposeAsync();
        Assert.IsTrue(input.Finished);
        Assert.IsTrue(input.Disposed);
        context.Root.Add(new TextRenderable(context) { Content = "borrowed" });
        context.Render(backend);
        Assert.AreEqual("borrowed", backend.CaptureFrame().GetText(0, 0, 8));
    }

    [TestMethod]
    public async Task RendererAloneBorrowsItsCanonicalSceneAndRejectsAForeignSession()
    {
        await using Renderer renderer = new(12, 2);
        using (RenderContext foreignScene = new(renderer.ResourceContext, 12, 2))
            Assert.ThrowsExactly<InvalidOperationException>(() => new CliRenderer(renderer, foreignScene));

        await using CliRenderer first = new(renderer);
        await using CliRenderer second = new(renderer);
        Assert.AreSame(first.Context, second.Context);
        Assert.AreSame(renderer.Session, first.Context.Session);
        Renderable node = new TextRenderable(first.Context) { Content = "same scene" };
        first.Root.Add(node);
        TaskCompletionSource presented = new(TaskCreationOptions.RunContinuationsAsynchronously);
        first.FrameRendered += (_, _) => presented.TrySetResult();
        Task run = first.RunAsync();
        await presented.Task.WaitAsync(Timeout);
        await first.InvokeAsync(() => Assert.AreEqual("same scene", first.CaptureFrame().GetText(0, 0, 10)));
        first.Stop();
        await run.WaitAsync(Timeout);
        await first.DisposeAsync();
        Assert.IsFalse(node.IsDisposed);
        await renderer.DisposeAsync();
        Assert.IsTrue(node.IsDisposed);
    }

    [TestMethod]
    [DataRow("dispose", true)]
    [DataRow("dispose-async", false)]
    [DataRow("close-async", true)]
    [DataRow("concurrent-close", false)]
    public async Task ExplicitSessionCloseRetiresItsCanonicalSceneOnOwner(string close, bool ownsContext)
    {
        using ResourceContext? externalOwner = ownsContext ? null : new();
        using NativeSession session = externalOwner is null ? new(12, 2) : new(externalOwner, 12, 2);
        using Renderer renderer = new(session);
        int ownerThread = 0;
        session.ResourceContext.Invoke(() => ownerThread = Environment.CurrentManagedThreadId);
        CleanupNode attached, detached;
        RenderContext scene;
        await using (CliRenderer host = new(renderer))
        {
            scene = host.Context;
            attached = new(scene);
            detached = new(scene);
            host.Root.Add(attached);
            Task run = host.RunAsync();
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => session.CloseAsync(Timeout).AsTask());
            Assert.AreEqual(0, attached.CleanupCount);
            host.Stop();
            await run.WaitAsync(Timeout);
        }
        renderer.Dispose();
        Assert.IsFalse(attached.IsDisposed);
        Assert.AreEqual(0, detached.CleanupCount);
        switch (close)
        {
            case "dispose": session.Dispose(); break;
            case "dispose-async": await session.DisposeAsync(); break;
            case "close-async": await session.CloseAsync(Timeout); break;
            case "concurrent-close": await Task.WhenAll(session.CloseAsync(Timeout).AsTask(), Task.Run(session.Dispose)); break;
            default: Assert.Fail(close); break;
        }
        foreach (CleanupNode node in new[] { attached, detached })
        {
            Assert.IsTrue(node.IsDisposed);
            Assert.AreEqual(1, node.CleanupCount);
            Assert.AreEqual(ownerThread, node.CleanupThread);
        }
        scene.Dispose();
        Assert.AreEqual(1, attached.CleanupCount);
        Assert.AreEqual(1, detached.CleanupCount);
        if (externalOwner is not null)
        {
            using OptimizedBuffer independent = new(externalOwner, 2, 1);
            Assert.AreEqual(2, independent.Width);
        }
    }

    private sealed class CleanupNode(RenderContext context) : Renderable(context)
    {
        public Exception? CleanupFailure { get; init; }
        public int CleanupCount { get; private set; }
        public int CleanupThread { get; private set; }
        protected override void DisposeResources()
        {
            CleanupCount++;
            CleanupThread = Environment.CurrentManagedThreadId;
            Assert.AreEqual(SessionState.Open, Context.Session.State, "Explicit close must retire managed resources before native close");
            if (CleanupFailure is not null) throw CleanupFailure;
        }
    }

    [TestMethod]
    public async Task SceneCleanupFailureDoesNotSuppressSessionCloseOrRepeatCleanup()
    {
        using NativeSession session = new(12, 2);
        using Renderer renderer = new(session);
        await using CliRenderer host = new(renderer);
        IOException failure = new("scene cleanup");
        CleanupNode failing = new(host.Context) { CleanupFailure = failure };
        CleanupNode other = new(host.Context);
        host.Root.Add(failing);

        Assert.AreSame(failure, await Assert.ThrowsExactlyAsync<IOException>(() => session.DisposeAsync().AsTask()));
        Assert.IsTrue(other.IsDisposed);
        Assert.AreEqual(1, other.CleanupCount);
        Assert.AreEqual(1, failing.CleanupCount);
        Assert.ThrowsExactly<ObjectDisposedException>(() => session.ResourceContext.Invoke(() => { }));
        session.Dispose();
        Assert.AreEqual(1, failing.CleanupCount);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CancelledSessionWaitKeepsCleanupFailureForAnotherCloser(bool closeOwnerWhileBlocked)
    {
        using ResourceContext owner = new();
        using NativeSession session = new(owner, 12, 2);
        using Renderer renderer = new(session);
        await using CliRenderer host = new(renderer);
        using ManualResetEventSlim release = new();
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IOException failure = new("cleanup failed after waiter cancellation");
        BlockingCleanupNode node = new(host.Context, entered, release, failure);
        host.Root.Add(node);
        using CancellationTokenSource cancel = new();
        Task close = session.CloseAsync(Timeout, cancel.Token).AsTask();
        Task? ownerClose = null;
        Task<bool>[] retries;
        try
        {
            await entered.Task.WaitAsync(Timeout);
            cancel.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => close.WaitAsync(Timeout));
            if (closeOwnerWhileBlocked) ownerClose = owner.CloseAsync(Timeout).AsTask();
            retries = closeOwnerWhileBlocked ? [] : [ObserveClose(), ObserveClose()];
        }
        finally { release.Set(); }

        if (ownerClose is not null)
        {
            await ownerClose.WaitAsync(Timeout);
            retries = [ObserveClose(), ObserveClose()];
        }
        bool[] outcomes = await Task.WhenAll(retries).WaitAsync(Timeout);
        Assert.AreEqual(1, outcomes.Count(observed => observed));
        Assert.AreEqual(1, node.CleanupCount);
        session.Dispose(); // An already reported failure is not replayed.

        async Task<bool> ObserveClose()
        {
            try { await session.CloseAsync(Timeout); return false; }
            catch (IOException error) when (ReferenceEquals(error, failure)) { return true; }
        }
    }

    private sealed class BlockingCleanupNode(RenderContext context, TaskCompletionSource entered, ManualResetEventSlim release, IOException failure)
        : Renderable(context)
    {
        internal int CleanupCount { get; private set; }
        protected override void DisposeResources()
        {
            CleanupCount++;
            entered.TrySetResult();
            if (!release.Wait(Timeout)) throw new TimeoutException("Test did not release cleanup");
            throw failure;
        }
    }

    [TestMethod]
    public async Task SceneDisposalAfterExternalOwnerExitDropsReferencesWithoutCallbacks()
    {
        using ResourceContext owner = new();
        using NativeSession session = new(owner, 12, 2);
        using Renderer renderer = new(session);
        await using CliRenderer host = new(renderer);
        CleanupNode sentinel = new(host.Context);
        host.Root.Add(sentinel);
        int attachmentEvents = 0;
        sentinel.AttachmentChanged += (_, _) => attachmentEvents++;
        (WeakReference attached, WeakReference detached) = CreateUnretainedNodes(host.Context);

        await owner.DisposeAsync();
        Assert.IsTrue(attached.IsAlive);
        Assert.IsTrue(detached.IsAlive);
        await Task.WhenAll(Task.Run(host.Context.Dispose), session.DisposeAsync().AsTask()).WaitAsync(Timeout);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.IsFalse(attached.IsAlive);
        Assert.IsFalse(detached.IsAlive);
        Assert.IsTrue(sentinel.IsDisposed);
        Assert.AreEqual(0, sentinel.CleanupCount);
        Assert.AreEqual(0, attachmentEvents);
        GC.KeepAlive(host.Context);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Attached, WeakReference Detached) CreateUnretainedNodes(RenderContext context)
    {
        Renderable attached = new(context);
        context.Root.Add(attached);
        return (new(attached), new(new Renderable(context)));
    }

    [TestMethod]
    public async Task InputReservationAndInitialHandlerFailuresReleaseExecution()
    {
        foreach (bool failReservation in new[] { true, false })
        {
            FakeInput input = new() { FailReservation = failReservation };
            await using CliRenderer host = MemoryHost(() => input);
            host.Resized += (_, _) => throw new IOException("handler");
            IOException error = await Assert.ThrowsExactlyAsync<IOException>(() => host.RunAsync().WaitAsync(Timeout));
            Assert.AreEqual(failReservation ? "reserve" : "handler", error.Message);
            Assert.AreEqual(!failReservation, input.Finished);
            Assert.IsTrue(input.Disposed);
            Assert.ThrowsExactly<ObjectDisposedException>(() => host.Backend.CaptureFrame());
            host.Root.Add(new(host.Context)); // Execution ownership released even after startup failure.
        }
    }

    [TestMethod]
    public async Task InputFailureAndDisposalJoinTheReader()
    {
        FakeInput input = new();
        await using CliRenderer host = MemoryHost(() => input);
        Task run = host.RunAsync();
        await host.InvokeAsync(() => { }).WaitAsync(Timeout);
        input.End.SetException(new IOException("input failed"));
        await Assert.ThrowsExactlyAsync<IOException>(() => run.WaitAsync(Timeout));
        Assert.IsTrue(input.Finished);
        Assert.IsTrue(input.Disposed);

        FakeInput second = new();
        CliRenderer another = MemoryHost(() => second);
        Task secondRun = another.RunAsync();
        await another.InvokeAsync(() => { }).WaitAsync(Timeout);
        await another.DisposeAsync().AsTask().WaitAsync(Timeout);
        await secondRun.WaitAsync(Timeout);
        Assert.IsTrue(second.Finished);
        Assert.IsTrue(second.Disposed);
    }

    [TestMethod]
    public async Task InputAndResizeAreDeliveredInOrderOnUiThread()
    {
        FakeInput input = new();
        await using CliRenderer host = MemoryHost(() => input);
        List<TerminalSize> sizes = [];
        List<byte> received = [];
        bool resizeAcknowledged = false;
        TaskCompletionSource resizedFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Resized += (_, size) => { Assert.IsTrue(host.CheckAccess()); sizes.Add(size); };
        host.InputReceived += bytes => { Assert.IsTrue(host.CheckAccess()); received.AddRange(bytes.ToArray()); };
        host.FrameRendered += (_, _) => { if (host.CaptureFrame().Width == 14) resizedFrame.TrySetResult(); };
        Task run = host.RunAsync();
        await host.InvokeAsync(() => { }).WaitAsync(Timeout);
        byte[] bytes = [1, 2, 3];
        await input.Input!(bytes);
        bytes[0] = 99; // Producers can reuse their read buffer immediately.
        await input.Resize!(new(14, 4), () =>
        {
            Assert.IsTrue(host.CheckAccess(), "The acknowledgment must run in the owner turn, before the reader resumes.");
            Assert.AreEqual(new TerminalSize(14, 4), sizes[^1]);
            resizeAcknowledged = true;
        });
        await resizedFrame.Task.WaitAsync(Timeout);
        await host.InvokeAsync(() =>
        {
            CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, received);
            CollectionAssert.AreEqual(new[] { new TerminalSize(10, 2), new TerminalSize(14, 4) }, sizes);
            Assert.IsTrue(resizeAcknowledged);
            Assert.AreEqual(14, host.CaptureFrame().Width);
            Assert.AreEqual(4, host.CaptureFrame().Height);
        }).WaitAsync(Timeout);
        host.Stop();
        await run.WaitAsync(Timeout);
    }

    [TestMethod]
    public async Task ShutdownCancelsQueuedInvocationsAndSecondHostCannotAcquireContext()
    {
        using RenderContext context = new();
        await using CliRenderer host = new(context, null, false, null);
        await using CliRenderer other = new(context, null, false, null);
        Task run = host.RunAsync();
        Assert.ThrowsExactly<InvalidOperationException>(() => other.RunAsync());
        using ManualResetEventSlim entered = new(), release = new();
        host.Post(() => { entered.Set(); if (!release.Wait(Timeout)) throw new TimeoutException(); });
        Assert.IsTrue(entered.Wait(Timeout));
        Task queued = host.InvokeAsync(() => Assert.Fail("Shutdown must discard queued callbacks."));
        host.Stop();
        release.Set();
        await run.WaitAsync(Timeout);
        await Assert.ThrowsExactlyAsync<TaskCanceledException>(() => queued);
        Task secondRun = other.RunAsync();
        other.Stop();
        await secondRun.WaitAsync(Timeout);
    }

    [TestMethod]
    public async Task PrecancelledRunAndDisposalBeforeRunDoNotStartInputOrPresent()
    {
        await using CliRenderer host = MemoryHost(() => throw new AssertFailedException("Input created"));
        host.FrameRendered += (_, _) => Assert.Fail("Frame presented");
        await host.RunAsync(new CancellationToken(true)).WaitAsync(Timeout);
        Assert.AreEqual(0, host.Context.Session.GetMemoryOutput().Length);
        CliRenderer neverRun = MemoryHost(() => throw new AssertFailedException("Input created"));
        neverRun.FrameRendered += (_, _) => Assert.Fail("Frame presented");
        await neverRun.DisposeAsync();
        Assert.ThrowsExactly<ObjectDisposedException>(() => neverRun.RunAsync());
        Assert.IsTrue(neverRun.Root.IsDisposed);
    }

    private sealed class FakeInput : IHostInput
    {
        public TaskCompletionSource End { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Func<ReadOnlyMemory<byte>, Task>? Input;
        public Func<TerminalSize, Action?, Task>? Resize;
        public bool Finished, Disposed;
        public bool FailReservation;
        public Action? OnDispose;

        public void Reserve()
        {
            if (FailReservation) throw new IOException("reserve");
        }

        public async Task RunAsync(Func<ReadOnlyMemory<byte>, Task> input, Func<TerminalSize, Action?, Task> resize, CancellationToken cancellationToken)
        {
            Input = input;
            Resize = resize;
            try { await End.Task.WaitAsync(cancellationToken); }
            finally { Finished = true; }
        }

        public void Dispose()
        {
            Assert.IsTrue(FailReservation || Finished, "Dispose must follow a started reader's completion.");
            OnDispose?.Invoke();
            Disposed = true;
        }
    }

    private sealed class FailingInput : IHostInput
    {
        public bool Disposed;
        public Task RunAsync(Func<ReadOnlyMemory<byte>, Task> input, Func<TerminalSize, Action?, Task> resize, CancellationToken cancellationToken) =>
            throw new IOException("input startup");
        public void Dispose() => Disposed = true;
    }
}
