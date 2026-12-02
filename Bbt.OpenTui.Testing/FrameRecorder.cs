namespace Bbt.OpenTui.Testing;

/// <summary>A native presentation and its monotonic offset from the beginning of recording.</summary>
public sealed record RecordedFrame(long Number, long FrameId, TimeSpan Elapsed, FrameSnapshot Snapshot);

/// <summary>Records delivered frames with a bounded buffer. Stored snapshots remain readable after stop or disposal.</summary>
public sealed class FrameRecorder : IDisposable
{
    private readonly TestRenderer renderer;
    private readonly int capacity;
    private readonly object gate = new();
    private readonly Queue<RecordedFrame> frames = new();
    private long start, nextNumber, droppedFrames;
    private bool recording, disposed;

    public FrameRecorder(TestRenderer renderer, int capacity = 256)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        this.renderer = renderer;
        this.capacity = capacity;
    }

    public bool IsRecording { get { lock (gate) return recording && !renderer.IsDisposed; } }
    public long DroppedFrames { get { lock (gate) return droppedFrames; } }
    public IReadOnlyList<RecordedFrame> Frames { get { lock (gate) return frames.ToArray(); } }

    /// <summary>Starts a fresh recording. Repeated starts while recording are a no-op.</summary>
    public void Start()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            ObjectDisposedException.ThrowIf(renderer.IsDisposed, renderer);
            if (recording) return;
            Clear();
            start = renderer.Clock.GetTimestamp();
            recording = true;
            renderer.Renderer.FrameRendered += Record;
        }
    }

    public void Stop()
    {
        lock (gate)
        {
            if (!recording) return;
            recording = false;
            renderer.Renderer.FrameRendered -= Record;
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            frames.Clear();
            nextNumber = droppedFrames = 0;
        }
    }

    private void Record(object? sender, FrameRenderedEventArgs frame)
    {
        lock (gate)
        {
            if (!recording) return;
            FrameSnapshot snapshot = new(renderer.Renderer.CaptureFrame());
            if (frames.Count == capacity)
            {
                frames.Dequeue();
                droppedFrames++;
            }
            frames.Enqueue(new(nextNumber++, frame.FrameId, renderer.Clock.GetElapsedTime(start), snapshot));
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            Stop();
            disposed = true;
        }
    }
}
