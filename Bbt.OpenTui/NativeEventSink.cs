using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Text;
using Bbt.OpenTui.Interop;

namespace Bbt.OpenTui;

public sealed record NativeEvent(string Name, ReadOnlyCollection<byte> Data);

/// <summary>Copies native events into a queue. Drain explicitly on the application's dispatch thread.</summary>
public sealed unsafe class NativeEventSink : NativeResource
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Callback(byte* name, uint nameLength, byte* data, uint dataLength);

    private sealed class State
    {
        private readonly Lock gate = new();
        private readonly Queue<NativeEvent> events = new();
        internal readonly Callback Callback;
        private Exception? error;

        internal State()
        {
            Callback = (name, nameLength, data, dataLength) =>
            {
                try
                {
                    lock (gate)
                    {
                        if (error is not null) return;
                        try
                        {
                            NativeEvent item = new(Encoding.UTF8.GetString(name, checked((int)nameLength)), Array.AsReadOnly(new ReadOnlySpan<byte>(data, checked((int)dataLength)).ToArray()));
                            events.Enqueue(item);
                        }
                        catch (Exception ex)
                        {
                            error ??= ex;
                            events.Clear();
                        }
                    }
                }
                catch (Exception)
                {
                    // Last-resort native boundary guard, including lock acquisition.
                    // If locking fails, we cannot safely update the shared fault state.
                }
            };
        }

        internal IReadOnlyList<NativeEvent> Drain()
        {
            lock (gate)
            {
                if (error is not null) throw new InvalidOperationException("Native event capture failed.", error);
                NativeEvent[] result = events.ToArray();
                events.Clear();
                return Array.AsReadOnly(result);
            }
        }
    }

    private readonly State state;

    public NativeEventSink() : this(new State()) { }

    private NativeEventSink(State state) :
        base(Create(state), h => { Native.DestroyEventSink(h); GC.KeepAlive(state.Callback); })
    {
        this.state = state;
    }

    private static uint Create(State state)
    {
        lock (NativeRuntime.Gate)
        {
            NativeRuntime.EnsureLoaded();
            return Native.CreateEventSink(Marshal.GetFunctionPointerForDelegate(state.Callback));
        }
    }

    public IReadOnlyList<NativeEvent> Drain()
    {
        lock (NativeRuntime.Gate)
        {
            _ = Id;
        }

        return state.Drain();
    }
}
