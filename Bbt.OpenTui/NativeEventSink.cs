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
        internal readonly Queue<NativeEvent> Events = new();
        internal readonly Callback Callback;
        internal Exception? Error;
        internal State()
        {
            Callback = (name, nameLength, data, dataLength) =>
            {
                try
                {
                    var item = new NativeEvent(Encoding.UTF8.GetString(name, checked((int)nameLength)), Array.AsReadOnly(new ReadOnlySpan<byte>(data, checked((int)dataLength)).ToArray()));
                    lock (Events) Events.Enqueue(item);
                }
                catch (Exception ex) { Error = ex; } // No exception may unwind into Zig.
            };
        }
    }
    private readonly State state;
    public NativeEventSink() : this(new State()) { }
    private NativeEventSink(State state) : base(Create(state), h => { Native.DestroyEventSink(h); GC.KeepAlive(state.Callback); }) { this.state = state; }
    private static uint Create(State state)
    {
        lock (NativeRuntime.Gate) { NativeRuntime.EnsureLoaded(); return Native.CreateEventSink(Marshal.GetFunctionPointerForDelegate(state.Callback)); }
    }
    public IReadOnlyList<NativeEvent> Drain()
    {
        lock (NativeRuntime.Gate)
        {
            _ = Id;
            if (state.Error is not null) throw new InvalidOperationException("Native event capture failed.", state.Error);
            lock (state.Events) { var result = state.Events.ToArray(); state.Events.Clear(); return Array.AsReadOnly(result); }
        }
    }
}
