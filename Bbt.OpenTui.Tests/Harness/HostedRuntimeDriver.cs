using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Input;

namespace Bbt.OpenTui.Tests.Harness;

/// <summary>Drives the production host, dispatcher, tree, Yoga and memory renderer without wall-clock sleeps.</summary>
internal sealed class HostedRuntimeDriver : IAsyncDisposable
{
    internal static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    internal ManualTimeProvider Clock { get; } = new();
    internal CliRenderer Host { get; }
    internal List<FrameRenderedEventArgs> Frames { get; } = [];
    internal Task? Run { get; private set; }

    internal HostedRuntimeDriver(Func<Renderer, bool, FrameStatus>? commit = null)
    {
        Host = new(() => new(20, 3), null, null, true, new() { TimeProvider = Clock, TargetFps = 10 }, commit);
        Host.FrameRendered += (_, frame) => Frames.Add(frame);
    }

    internal async Task StartAsync()
    {
        Run = Host.RunAsync();
        await DispatchAsync(() => { });
    }

    internal Task DispatchAsync(Action action) => Host.InvokeAsync(action).WaitAsync(Timeout);

    internal Task InputAsync(ReadOnlyMemory<byte> bytes) => DispatchAsync(() => Host.InjectInput(bytes));
    internal Task InputAsync(InputEventArgs input) => DispatchAsync(() => Host.InjectInput(input));
    internal Task EndInputAsync() => DispatchAsync(Host.CompleteInput);

    internal async Task AdvanceAsync(TimeSpan? amount = null)
    {
        await DispatchAsync(() => Clock.Advance(amount ?? FrameInterval));
        await DispatchAsync(() => { }); // Due timers enqueue frame work before this barrier.
    }

    public async ValueTask DisposeAsync()
    {
        Host.Stop();
        try { if (Run is not null) await Run.WaitAsync(Timeout); }
        finally { await Host.DisposeAsync(); }
    }
}
