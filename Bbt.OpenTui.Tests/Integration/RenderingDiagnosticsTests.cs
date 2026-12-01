using System.Text;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Runtime;
using Bbt.OpenTui.Tests.Harness;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class RenderingDiagnosticsTests
{
    [TestMethod]
    public async Task InitialResizeReportsDeferredStartupUntilTheSchedulerIsReady()
    {
        bool blocked = true;
        await using HostedRuntimeDriver driver = new(output: SessionOutput.ToWriter(bytes => blocked ? 0 : bytes.Length),
            options: new() { DebugOverlayEnabled = false });
        CliRenderer host = driver.Host;
        host.Root.Add(new TextRenderable(host.Context) { Content = "startup" });
        SchedulerState? startup = null;
        Task? idle = null;
        host.Resized += (_, _) => { startup = host.GetSchedulerState(); idle = host.IdleAsync(); };

        try
        {
            await driver.StartAsync();
            Assert.IsNotNull(startup);
            Assert.AreEqual(0L, startup.Value.FrameId);
            Assert.IsTrue(startup.Value.HasDeferredHostWork);
            Assert.IsFalse(startup.Value.IsIdle);
            Assert.IsFalse(startup.Value.HasScheduledFrame || startup.Value.HasFrameDemand || startup.Value.IsRendering);

            SchedulerState waiting = await driver.ReadAsync(host.GetSchedulerState);
            Assert.AreEqual(1L, waiting.FrameId);
            Assert.IsFalse(waiting.HasDeferredHostWork);
            Assert.IsTrue(waiting.WaitingForOutput);
            Assert.IsFalse(waiting.IsIdle);
            Assert.IsNotNull(idle);
            Assert.IsFalse(idle.IsCompleted);

            await driver.DispatchAsync(() => { blocked = false; host.Context.Session.NotifyWritable(); });
            await idle.WaitAsync(TimeSpan.FromSeconds(10));
            SchedulerState presented = await driver.ReadAsync(host.GetSchedulerState);
            Assert.AreEqual(1L, presented.FrameId);
            Assert.IsTrue(presented.IsIdle);
            Assert.AreEqual("startup", (await driver.CaptureAsync()).GetText(0, 0, 7));
        }
        finally
        {
            await host.Context.ResourceContext.InvokeAsync(() => { blocked = false; host.Context.Session.NotifyWritable(); });
        }
    }

    [TestMethod]
    public async Task RetainedIdleSmallAndForcedFramesReportActualWork()
    {
        await using HostedRuntimeDriver driver = new(width: 20, height: 6,
            options: new() { MaxStatSamples = 2, DebugOverlayEnabled = false });
        CliRenderer host = driver.Host;
        TextRenderable label = new(host.Context) { Content = "A", Layout = new() { Height = 1 } };
        host.Root.Add(label);
        await driver.StartAsync();

        RendererStats initial = await driver.ReadAsync(host.GetStats);
        Assert.AreEqual(1UL, initial.Native.FrameCount);
        Assert.AreEqual(1L, initial.FrameAttempts);
        Assert.AreEqual(1L, initial.PresentedFrames);
        Assert.AreEqual(6u, initial.Native.FrameWork.DamageRows);
        Assert.IsTrue((await driver.ReadAsync(host.GetSchedulerState)).IsIdle);
        Assert.AreEqual(0, await driver.RunUntilIdleAsync());
        Assert.AreEqual(initial.Native, await driver.ReadAsync(host.GetNativeStats));

        await driver.DispatchAsync(host.RequestRender);
        Assert.IsTrue((await driver.ReadAsync(host.GetSchedulerState)).HasScheduledFrame);
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        RendererStats idle = await driver.ReadAsync(host.GetStats);
        Assert.AreEqual(2UL, idle.Native.FrameCount);
        Assert.AreEqual(0u, idle.Native.CellsUpdated);
        Assert.AreEqual(0u, idle.Native.FrameWork.DamageRows);
        Assert.AreEqual(0UL, idle.Native.FrameWork.RowsDiffed);
        Assert.AreEqual(0UL, idle.Native.FrameWork.MemberCells);

        TimeSpan callbackDuration = TimeSpan.FromMilliseconds(7);
        using IDisposable callback = host.RequestAnimationFrame(_ =>
        {
            Assert.IsTrue(host.GetSchedulerState().IsRendering);
            driver.Clock.Advance(callbackDuration);
            label.Content = "B";
        });
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        RendererStats small = await driver.ReadAsync(host.GetStats);
        Assert.AreEqual(1u, small.Native.CellsUpdated);
        Assert.AreEqual(1u, small.Native.FrameWork.DamageRows);
        Assert.AreEqual(1UL, small.Native.FrameWork.RowsDiffed);
        Assert.AreEqual(callbackDuration, small.LastFrameCallbackTime);
        Assert.AreEqual(callbackDuration, small.LastFrameTime);
        CollectionAssert.AreEqual(new[] { TimeSpan.Zero, callbackDuration }, small.FrameTimes.ToArray());
        Assert.AreEqual("B", (await driver.CaptureAsync()).GetText(0, 0, 1));

        await driver.DispatchAsync(host.RequestFullRepaint);
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        RendererStats full = await driver.ReadAsync(host.GetStats);
        Assert.AreEqual(120u, full.Native.CellsUpdated);
        Assert.AreEqual(6UL, full.Native.FrameWork.RowsDiffed);
        Assert.IsTrue(full.Native.FrameWork.FullPathReasons.HasFlag(FullFrameReasons.Screen));
        Assert.AreEqual(0u, full.Native.FrameWork.DamageRows, "A forced encode of an unchanged scene need not repaint it.");
        Assert.IsTrue(full.Native.FrameWork.FrameId > small.Native.FrameWork.FrameId && small.Native.FrameWork.FrameId > idle.Native.FrameWork.FrameId);
        CollectionAssert.AreEqual(new[] { callbackDuration, TimeSpan.Zero }, full.FrameTimes.ToArray());
        Assert.AreEqual(TimeSpan.FromMilliseconds(3.5), full.AverageFrameTime);
        Assert.AreEqual(TimeSpan.Zero, full.MinFrameTime);
        Assert.AreEqual(callbackDuration, full.MaxFrameTime);

        long frameId = (await driver.ReadAsync(host.GetSchedulerState)).FrameId;
        await driver.DispatchAsync(host.ResetStats);
        RendererStats reset = await driver.ReadAsync(host.GetStats);
        Assert.AreEqual(full.Native, reset.Native);
        Assert.AreEqual(0L, reset.FrameAttempts);
        Assert.AreEqual(0L, reset.PresentedFrames);
        Assert.AreEqual(0, reset.FrameTimes.Count);
        Assert.AreEqual(frameId, (await driver.ReadAsync(host.GetSchedulerState)).FrameId);
        Assert.AreEqual(0, await driver.RunUntilIdleAsync());
        Assert.AreEqual(2, full.FrameTimes.Count, "Readers own their sample snapshots.");

        using IDisposable forceDuringPreparation = host.RequestAnimationFrame(_ => host.RequestFullRepaint());
        Assert.AreEqual(2, await driver.RunUntilIdleAsync(), "A repaint requested during preparation still forces a subsequent encode.");
        Assert.AreEqual(120u, (await driver.ReadAsync(host.GetNativeStats)).CellsUpdated);
    }

    [TestMethod]
    public async Task PendingStatisticsResetAndMemoryFollowPresentation()
    {
        bool blocked = true;
        await using HostedRuntimeDriver driver = new(output: SessionOutput.ToWriter(bytes => blocked ? 0 : bytes.Length),
            options: new() { MaxStatSamples = 2, MemorySnapshotInterval = TimeSpan.FromMilliseconds(250), DebugOverlayEnabled = false });
        CliRenderer host = driver.Host;
        TextRenderable text = new(host.Context) { Content = "one" };
        host.Root.Add(text);
        List<ManagedMemorySnapshot> memory = [];
        host.MemorySnapshot += (_, snapshot) =>
        {
            Assert.IsTrue(host.CheckAccess());
            Assert.IsTrue(host.GetSchedulerState().IsPublishing);
            Assert.AreSame(snapshot, host.GetStats().Memory);
            memory.Add(snapshot);
        };
        try
        {
            await driver.StartAsync();
            RendererStats pending = await driver.ReadAsync(host.GetStats);
            Assert.AreEqual(0UL, pending.Native.FrameCount);
            Assert.AreEqual(0UL, pending.Native.FrameWork.FrameId);
            Assert.AreEqual(1L, pending.FrameAttempts);
            Assert.AreEqual(0L, pending.PresentedFrames);
            Assert.IsTrue((await driver.ReadAsync(host.GetSchedulerState)).WaitingForOutput);
            Assert.IsNull(pending.Memory);

            await driver.DispatchAsync(host.ResetStats);
            await driver.AdvanceAsync(TimeSpan.FromMilliseconds(50));
            await driver.DispatchAsync(() => { blocked = false; host.Context.Session.NotifyWritable(); });
            RendererStats delivered = await driver.ReadAsync(host.GetStats);
            Assert.AreEqual(1UL, delivered.Native.FrameCount);
            Assert.AreEqual(0L, delivered.PresentedFrames, "A pre-reset attempt cannot backfill the reset statistics.");
            Assert.AreEqual(0, memory.Count);

            await driver.DispatchAsync(() => { blocked = true; text.Content = "two"; });
            await driver.AdvanceAsync(TimeSpan.FromMilliseconds(50));
            Assert.AreEqual(delivered.Native, await driver.ReadAsync(host.GetNativeStats));
            await driver.AdvanceAsync(TimeSpan.FromMilliseconds(80));
            await driver.DispatchAsync(() => { blocked = false; host.Context.Session.NotifyWritable(); });
            RendererStats next = await driver.ReadAsync(host.GetStats);
            Assert.AreEqual(2UL, next.Native.FrameCount);
            Assert.AreEqual(1L, next.PresentedFrames);
            Assert.AreEqual(TimeSpan.FromMilliseconds(80), next.LastFrameTime);
            Assert.AreEqual(1, memory.Count);
            Assert.IsTrue(memory[0].HeapUsedBytes > 0 && memory[0].HeapCommittedBytes >= 0);

            await driver.DispatchAsync(host.RequestRender);
            await driver.RunUntilIdleAsync();
            Assert.AreEqual(1, memory.Count);
            await driver.AdvanceAsync(TimeSpan.FromSeconds(1));
            Assert.AreEqual(1, memory.Count, "The memory interval does not arm its own timer.");
            await driver.DispatchAsync(host.RequestRender);
            Assert.AreEqual(2, memory.Count);
            Assert.IsTrue((await driver.ReadAsync(host.GetStats)).FramesPerSecond > 0);
        }
        finally
        {
            await host.Context.ResourceContext.InvokeAsync(() => { blocked = false; host.Context.Session.NotifyWritable(); });
        }
    }

    [TestMethod]
    public async Task NativeOverlayChangesEncodingWithoutChangingDraftCaptureOrHits()
    {
        await using HostedRuntimeDriver driver = new(width: 64, height: 16, options: new()
        {
            DebugOverlayEnabled = true,
            DebugOverlayCorner = DebugOverlayCorner.TopLeft,
        });
        CliRenderer host = driver.Host;
        NativeSession session = host.Context.Session;
        BoxRenderable panel = new(host.Context) { ShouldFill = true, Layout = new() { Width = 20, Height = 7 } };
        host.Root.Add(panel);
        await driver.StartAsync();
        Assert.AreEqual(new DebugOverlayState(true, DebugOverlayCorner.TopLeft), await driver.ReadAsync(() => host.DebugOverlay));
        StringAssert.Contains(Encoding.UTF8.GetString(session.TakeMemoryOutput()), "Debug Information");
        Assert.AreSame(panel, await driver.ReadAsync(() => host.Context.HitTest(new(2, 2))));
        FrameSnapshot before = await driver.CaptureAsync();
        Assert.IsFalse(before.GetText(0, 2, before.Width).Contains("Debug Information", StringComparison.Ordinal));
        await driver.DispatchAsync(() => host.ConfigureDebugOverlay(corner: DebugOverlayCorner.BottomRight));
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        StringAssert.Contains(Encoding.UTF8.GetString(session.TakeMemoryOutput()), "Debug Information");
        await driver.DispatchAsync(host.ToggleDebugOverlay);
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        Assert.IsFalse(Encoding.UTF8.GetString(session.TakeMemoryOutput()).Contains("Debug Information", StringComparison.Ordinal));
        Assert.AreEqual(0, before.Diff(await driver.CaptureAsync()).Count);
        Assert.AreSame(panel, await driver.ReadAsync(() => host.Context.HitTest(new(2, 2))));
        await driver.DispatchAsync(() => Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => host.ConfigureDebugOverlay(corner: (DebugOverlayCorner)99)));
        Assert.AreEqual(new DebugOverlayState(false, DebugOverlayCorner.BottomRight), await driver.ReadAsync(() => host.DebugOverlay));
    }

    [TestMethod]
    public async Task FirstDrawUsesContextClockAndNativeGraphemeFitting()
    {
        await using HostedRuntimeDriver driver = new(options: new() { DebugOverlayEnabled = false });
        CliRenderer host = driver.Host;
        var marker = new TimeToFirstDrawRenderable(host.Context)
        {
            Visible = false, Label = "e\u0301界👩‍💻", Precision = 0, Layout = new() { Width = 4, Height = 1 },
        };
        host.Root.Add(marker);
        await driver.StartAsync();
        Assert.IsNull(marker.Elapsed);
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(125));
        await driver.DispatchAsync(() => marker.Visible = true);
        Assert.AreEqual(TimeSpan.FromMilliseconds(125), marker.Elapsed);
        Assert.AreEqual("e\u0301界 ", (await driver.CaptureAsync()).GetText(0, 0, 4));

        await driver.DispatchAsync(() => { marker.Label = "First"; marker.Layout = new() { Width = 20, Height = 1 }; });
        await driver.RunUntilIdleAsync();
        Assert.AreEqual("First: 125ms", (await driver.CaptureAsync()).GetText(0, 0, 12));

        await driver.DispatchAsync(() =>
        {
            marker.Reset();
            Assert.IsNull(marker.Elapsed);
        });
        await driver.RunUntilIdleAsync();
        Assert.AreEqual(TimeSpan.FromMilliseconds(325), marker.Elapsed);
        Assert.AreEqual("First: 325ms", (await driver.CaptureAsync()).GetText(0, 0, 12));
    }

    [TestMethod]
    public void NativeDiagnosticsReadExactPinAndRejectNativeCallbackReentry()
    {
        using ResourceContext owner = new(new() { ObjectCapacity = 17, RenderCellsMax = 500 });
        using NativeSession session = new(owner, 20, 6);
        using RenderContext scene = new(session);
        Assert.AreEqual(2u, NativeDiagnostics.AbiVersion);
        Assert.AreEqual(new NativeContextLimits(17, 4_194_304, 500), NativeDiagnostics.GetContextLimits(owner));
        var stats = NativeDiagnostics.GetAllocatorStats(owner);
        Assert.IsNull(stats.RequestedBytes, "The pin was shipped without requested-byte tracking.");
        Assert.AreEqual(stats.ActiveAllocations, stats.SmallAllocations + stats.LargeAllocations);
        BoxRenderable box = new(scene);
        int calls = 0;
        box.SetMeasureProvider((_, _, _, _) =>
        {
            calls++;
            Assert.ThrowsExactly<InvalidOperationException>(() => session.GetStats());
            Assert.ThrowsExactly<InvalidOperationException>(() => session.SetDebugOverlay(true));
            Assert.ThrowsExactly<InvalidOperationException>(session.DumpHitGrid);
            Assert.ThrowsExactly<InvalidOperationException>(() => NativeDiagnostics.GetAllocatorStats(owner));
            return new(2, 1);
        });
        scene.Root.Add(box);
        Assert.IsNotNull(scene.Render().Presentation.GetAwaiter().GetResult());
        Assert.IsTrue(calls > 0);
        Assert.AreEqual(1UL, session.GetStats().FrameCount);
    }

    // Run in a child with an explicit process environment, so a test never changes the environment of other hosts.
    internal static async Task CheckEnvironmentAsync(bool expected)
    {
        await Check(null, expected);
        await Check(!expected, !expected);

        static async Task Check(bool? option, bool enabled)
        {
            await using HostedRuntimeDriver driver = new(width: 44, height: 16, options: new() { DebugOverlayEnabled = option });
            await driver.StartAsync();
            Assert.AreEqual(enabled, await driver.ReadAsync(() => driver.Host.DebugOverlay.Enabled));
            Assert.AreEqual(enabled, Encoding.UTF8.GetString(driver.Host.Context.Session.GetMemoryOutput())
                .Contains("Debug Information", StringComparison.Ordinal));
        }
    }

    // The verifier provides an empty, disposable working directory; the native API chooses the file name.
    internal static async Task CheckPresentedHitDumpAsync()
    {
        bool blocked = false;
        await using HostedRuntimeDriver driver = new(width: 10, height: 3, output: SessionOutput.ToWriter(bytes => blocked ? 0 : bytes.Length),
            options: new() { DebugOverlayEnabled = false });
        CliRenderer host = driver.Host;
        BoxRenderable box = new(host.Context) { ShouldFill = true, BackgroundColor = Color.White, Layout = new() { Width = 2, Height = 1 } };
        host.Root.Add(box);
        await driver.StartAsync();
        try
        {
            string[] first = await DumpAsync();
            Assert.AreEqual(3, first.Length);
            Assert.AreEqual(10, first[0].Length);
            Assert.AreNotEqual(first[0][0], first[0][5]);
            Assert.AreSame(box, await driver.ReadAsync(() => host.Context.HitTest(new(0, 0))));
            await driver.DispatchAsync(() => { blocked = true; box.TranslateX = 5; });
            await driver.AdvanceAsync();
            Assert.IsTrue((await driver.ReadAsync(host.GetSchedulerState)).WaitingForOutput);
            CollectionAssert.AreEqual(first, await DumpAsync(), "An admitted but blocked frame cannot change the native dump.");

            await driver.DispatchAsync(() => { blocked = false; host.Context.Session.NotifyWritable(); });
            string[] second = await DumpAsync();
            Assert.AreEqual(first[0][5], second[0][0]);
            Assert.AreEqual(first[0][0], second[0][5]);
            Assert.AreSame(box, await driver.ReadAsync(() => host.Context.HitTest(new(5, 0))));
        }
        finally
        {
            await host.Context.ResourceContext.InvokeAsync(() => { blocked = false; host.Context.Session.NotifyWritable(); });
        }

        async Task<string[]> DumpAsync()
        {
            // Read the most recent dump; if native used the same second it overwrote that file.
            await driver.DispatchAsync(host.DumpHitGrid);
            string latest = Directory.EnumerateFiles(".", "hitgrid_*.txt").Order(StringComparer.Ordinal).Last();
            return File.ReadAllLines(latest);
        }
    }
}
