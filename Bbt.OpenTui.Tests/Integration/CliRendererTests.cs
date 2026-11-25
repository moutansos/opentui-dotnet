using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Runtime;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class CliRendererTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [TestMethod]
    public async Task InputEofStopsHostAndReleasesResourcesDuringStartupOrWhileIdle()
    {
        foreach (bool immediate in new[] { true, false })
        {
            FakeInput input = new();
            Renderer? backend = null;
            if (immediate) input.End.SetResult();
            await using CliRenderer host = new(() => backend = new(10, 2), null, () => input, true);
            Task run = host.RunAsync();
            if (!immediate)
            {
                await host.InvokeAsync(() => { }).WaitAsync(Timeout);
                input.End.SetResult();
            }
            await run.WaitAsync(Timeout);
            Assert.IsTrue(input.Finished);
            Assert.IsTrue(input.Disposed);
            if (immediate) Assert.IsNull(backend);
            else Assert.ThrowsExactly<ObjectDisposedException>(() => backend!.CaptureFrame());
            host.Root.Visible = false;
        }
    }

    [TestMethod]
    public async Task NativeRestorationPrecedesInputLeaseReleaseOnStopAndFailure()
    {
        foreach (bool failHandler in new[] { false, true })
        {
            Renderer? backend = null;
            FakeInput input = new();
            await using CliRenderer next = new(10, 2);
            Task? nextRun = null;
            // A new terminal host can acquire ownership at input disposal. Check that
            // no old native renderer remains to restore terminal modes underneath it.
            input.OnDispose = () =>
            {
                Assert.ThrowsExactly<ObjectDisposedException>(() => backend!.CaptureFrame());
                nextRun = next.RunAsync();
            };
            await using CliRenderer host = new(() => backend = new(10, 2), null, () => input, true);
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
            await next.InvokeAsync(() => next.CaptureFrame()).WaitAsync(Timeout);
            next.Stop();
            await nextRun.WaitAsync(Timeout);
        }
    }

    [TestMethod]
    public async Task PaintAndInputStartupFailuresReleaseOwnership()
    {
        Renderer? backend = null;
        await using CliRenderer host = new(() => backend = new(10, 2), null, null, true);
        host.Root.BeforeRender += (_, _) => throw new IOException("paint failure");
        await Assert.ThrowsExactlyAsync<IOException>(() => host.RunAsync().WaitAsync(Timeout));
        Assert.ThrowsExactly<ObjectDisposedException>(() => backend!.CaptureFrame());
        host.Root.Visible = false;

        FailingInput input = new();
        await using CliRenderer failedInput = new(() => throw new AssertFailedException("Backend created before input startup"),
            null, () => input, true);
        await Assert.ThrowsExactlyAsync<IOException>(() => failedInput.RunAsync().WaitAsync(Timeout));
        Assert.IsTrue(input.Disposed);
        failedInput.Root.Visible = false;
    }

    [TestMethod]
    public async Task StaticTreeAndBackgroundUpdatesUseOneUiThread()
    {
        await using CliRenderer host = new(20, 3);
        TextRenderable text = new(host.Context) { Content = "initial" };
        host.Root.Add(text);
        Task run = host.RunAsync();
        CellFrame? frame = null;
        TaskCompletionSource updated = new(TaskCreationOptions.RunContinuationsAsynchronously);
        host.FrameRendered += (_, args) =>
        {
            if (args.Status == FrameStatus.Rendered && host.CaptureFrame().GetText(0, 0, 7) == "updated") updated.TrySetResult();
        };
        int uiThread = 0;
        await host.InvokeAsync(() => { uiThread = Environment.CurrentManagedThreadId; frame = host.CaptureFrame(); }).WaitAsync(Timeout);
        Assert.AreEqual("initial", frame!.GetText(0, 0, 7));
        Assert.ThrowsExactly<InvalidOperationException>(() => text.Content = "wrong thread");
        Assert.ThrowsExactly<InvalidOperationException>(() => _ = text.Content);
        Assert.ThrowsExactly<InvalidOperationException>(() => host.Root.Add(new(host.Context)));
        Assert.ThrowsExactly<InvalidOperationException>(host.Context.RequestRender);
        Assert.ThrowsExactly<InvalidOperationException>(host.Context.Dispose);
        Assert.ThrowsExactly<InvalidOperationException>(() => _ = host.Root.Children);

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
        Renderer? backend = null;
        await using CliRenderer host = new(() => backend = new(10, 2), null, () => input, true);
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
        Assert.ThrowsExactly<ObjectDisposedException>(() => backend!.CaptureFrame());
    }

    [TestMethod]
    public async Task CancellationStopsInputButPreservesBorrowedResources()
    {
        using Renderer backend = new(10, 2);
        using RenderContext context = new();
        FakeInput input = new();
        await using CliRenderer host = new(() => backend, context, () => input, false);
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
    public async Task StartupAndInitialHandlerFailuresCleanUpInputAndNativeBackend()
    {
        foreach (bool failFactory in new[] { true, false })
        {
            FakeInput input = new();
            Renderer? backend = null;
            await using CliRenderer host = new(() => failFactory ? throw new IOException("startup") : backend = new(10, 2),
                null, () => input, true);
            host.Resized += (_, _) => throw new IOException("handler");
            await Assert.ThrowsExactlyAsync<IOException>(() => host.RunAsync().WaitAsync(Timeout));
            Assert.IsTrue(input.Finished);
            Assert.IsTrue(input.Disposed);
            if (backend is not null) Assert.ThrowsExactly<ObjectDisposedException>(backend.CaptureFrame);
            host.Root.Add(new(host.Context)); // Execution ownership released even after startup failure.
        }
    }

    [TestMethod]
    public async Task InputFailureAndDisposalJoinTheReader()
    {
        FakeInput input = new();
        await using CliRenderer host = new(() => new(10, 2), null, () => input, true);
        Task run = host.RunAsync();
        await host.InvokeAsync(() => { }).WaitAsync(Timeout);
        input.End.SetException(new IOException("input failed"));
        await Assert.ThrowsExactlyAsync<IOException>(() => run.WaitAsync(Timeout));
        Assert.IsTrue(input.Finished);
        Assert.IsTrue(input.Disposed);

        FakeInput second = new();
        CliRenderer another = new(() => new(10, 2), null, () => second, true);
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
        await using CliRenderer host = new(() => new(10, 2), null, () => input, true);
        List<TerminalSize> sizes = [];
        List<byte> received = [];
        host.Resized += (_, size) => { Assert.IsTrue(host.CheckAccess()); sizes.Add(size); };
        host.InputReceived += bytes => { Assert.IsTrue(host.CheckAccess()); received.AddRange(bytes.ToArray()); };
        Task run = host.RunAsync();
        await host.InvokeAsync(() => { }).WaitAsync(Timeout);
        byte[] bytes = [1, 2, 3];
        await input.Input!(bytes);
        bytes[0] = 99; // Producers can reuse their read buffer immediately.
        input.Resize!(new(14, 4));
        await host.InvokeAsync(() =>
        {
            CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, received);
            CollectionAssert.AreEqual(new[] { new TerminalSize(10, 2), new TerminalSize(14, 4) }, sizes);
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
        await using CliRenderer host = new(() => new(10, 2), context, null, true);
        await using CliRenderer other = new(() => new(10, 2), context, null, true);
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
    public async Task PrecancelledRunAndDisposalBeforeRunDoNotCreateBackend()
    {
        await using CliRenderer host = new(() => throw new AssertFailedException("Backend created"), null, null, true);
        await host.RunAsync(new CancellationToken(true)).WaitAsync(Timeout);
        CliRenderer neverRun = new(() => throw new AssertFailedException("Backend created"), null, null, true);
        await neverRun.DisposeAsync();
        Assert.ThrowsExactly<ObjectDisposedException>(() => neverRun.RunAsync());
    }

    private sealed class FakeInput : IHostInput
    {
        public TaskCompletionSource End { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Func<ReadOnlyMemory<byte>, Task>? Input;
        public Action<TerminalSize>? Resize;
        public bool Finished, Disposed;
        public Action? OnDispose;

        public async Task RunAsync(Func<ReadOnlyMemory<byte>, Task> input, Action<TerminalSize> resize, CancellationToken cancellationToken)
        {
            Input = input;
            Resize = resize;
            try { await End.Task.WaitAsync(cancellationToken); }
            finally { Finished = true; }
        }

        public void Dispose()
        {
            Assert.IsTrue(Finished, "Dispose must follow the reader's completion.");
            OnDispose?.Invoke();
            Disposed = true;
        }
    }

    private sealed class FailingInput : IHostInput
    {
        public bool Disposed;
        public Task RunAsync(Func<ReadOnlyMemory<byte>, Task> input, Action<TerminalSize> resize, CancellationToken cancellationToken) =>
            throw new IOException("input startup");
        public void Dispose() => Disposed = true;
    }
}
