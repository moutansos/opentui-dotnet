using Bbt.OpenTui.Text;

namespace Bbt.OpenTui;

/// <summary>Queues one document's checked edit notifications for explicit draining. The document is borrowed.</summary>
public sealed class NativeEventSink : IDisposable
{
    private readonly Lock gate = new();
    private readonly Queue<EditChangeKind> events = new();
    private readonly EventHandler<EditChangeKind> handler;
    private EditBuffer? document;

    public NativeEventSink(EditBuffer document)
    {
        ArgumentNullException.ThrowIfNull(document);
        this.document = document;
        // The document must not keep an abandoned queue alive. Document retirement clears the
        // subscription; otherwise the next signal removes an abandoned subscription.
        var weak = new WeakReference<NativeEventSink>(this);
        EventHandler<EditChangeKind>? relay = null;
        relay = (sender, kind) =>
        {
            if (weak.TryGetTarget(out NativeEventSink? sink)) sink.Enqueue(kind);
            else ((EditBuffer)sender!).Changed -= relay;
        };
        handler = relay;
        document.Changed += handler;
    }

    private void Enqueue(EditChangeKind kind)
    {
        lock (gate)
            if (document is not null) events.Enqueue(kind);
    }

    public IReadOnlyList<EditChangeKind> Drain()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(document is null, this);
            EditChangeKind[] result = events.ToArray();
            events.Clear();
            return Array.AsReadOnly(result);
        }
    }

    public void Dispose()
    {
        EditBuffer? source;
        lock (gate)
        {
            source = document;
            document = null;
            events.Clear();
        }
        if (source is not null) source.Changed -= handler;
    }
}
