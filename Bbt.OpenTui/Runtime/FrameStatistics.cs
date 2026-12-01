using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Runtime;

/// <summary>Owner-only host counters. The sample ring and memory observation never schedule work.</summary>
internal sealed class FrameStatistics(TimeProvider clock, int sampleCapacity, TimeSpan memoryInterval)
{
    private readonly TimeSpan[] samples = sampleCapacity > 0 ? new TimeSpan[sampleCapacity] : [];
    private int nextSample, sampleCount;
    private long? fpsStart, lastMemorySample;
    private long fpsFrames, attempts, presented;
    internal long Epoch { get; private set; }
    internal uint FramesPerSecond { get; private set; }
    internal TimeSpan LastCallbackTime { get; set; }
    internal TimeSpan LastFrameTime { get; private set; }
    internal ManagedMemorySnapshot? Memory { get; private set; }

    internal void Attempted(long now)
    {
        attempts++;
        fpsStart ??= now;
    }

    internal ManagedMemorySnapshot? Presented(long started)
    {
        long now = clock.GetTimestamp();
        presented++;
        LastFrameTime = clock.GetElapsedTime(started, now);
        if (samples.Length != 0)
        {
            samples[nextSample] = LastFrameTime;
            nextSample = (nextSample + 1) % samples.Length;
            if (sampleCount < samples.Length) sampleCount++;
        }

        fpsFrames++;
        TimeSpan window = clock.GetElapsedTime(fpsStart ?? started, now);
        if (window >= TimeSpan.FromSeconds(1))
        {
            FramesPerSecond = (uint)Math.Min(uint.MaxValue, Math.Round(fpsFrames / window.TotalSeconds));
            fpsStart = now;
            fpsFrames = 0;
        }

        if (memoryInterval == TimeSpan.Zero ||
            (lastMemorySample is { } last && clock.GetElapsedTime(last, now) < memoryInterval)) return null;
        lastMemorySample = now;
        return Memory = new(GC.GetTotalMemory(forceFullCollection: false), GC.GetGCMemoryInfo().TotalCommittedBytes);
    }

    internal void Reset()
    {
        Epoch++;
        attempts = presented = fpsFrames = 0;
        sampleCount = nextSample = 0;
        fpsStart = lastMemorySample = null;
        FramesPerSecond = 0;
        LastCallbackTime = LastFrameTime = TimeSpan.Zero;
        Memory = null;
    }

    internal RendererStats Snapshot(NativeRenderStats native)
    {
        TimeSpan[] times = new TimeSpan[sampleCount];
        TimeSpan min = TimeSpan.Zero, max = TimeSpan.Zero;
        Int128 totalTicks = 0;
        int oldest = sampleCount == samples.Length ? nextSample : 0;
        for (int i = 0; i < times.Length; i++)
        {
            TimeSpan time = samples[(oldest + i) % samples.Length];
            times[i] = time;
            if (i == 0 || time < min) min = time;
            if (time > max) max = time;
            totalTicks += time.Ticks;
        }
        TimeSpan average = times.Length == 0 ? TimeSpan.Zero : TimeSpan.FromTicks((long)(totalTicks / times.Length));
        return new(native, attempts, presented, FramesPerSecond, LastCallbackTime, LastFrameTime,
            Array.AsReadOnly(times), average, min, max, Memory);
    }
}
