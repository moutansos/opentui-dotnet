using System.Text;
using System.Runtime.InteropServices;
using Bbt.OpenTui.Interop;

namespace Bbt.OpenTui.Text;

public sealed unsafe class TextBuffer : NativeResource
{
    private sealed class RetainedMemory
    {
        internal readonly List<GCHandle> Pins = new();
        internal void Clear() { foreach (var pin in Pins) pin.Free(); Pins.Clear(); }
    }
    private readonly RetainedMemory? retained;
    public TextBuffer() : this(new RetainedMemory()) { }
    private TextBuffer(RetainedMemory retained) : base(Create(), h => { Native.DestroyText(h); retained.Clear(); }) { this.retained = retained; }
    internal TextBuffer(uint id, NativeResource owner) : base(id, null, owner) { }
    private static uint Create() { lock (NativeRuntime.Gate) { NativeRuntime.EnsureLoaded(); return Native.CreateText(WidthMethod.Unicode); } }
    public int ByteSize { get { lock (NativeRuntime.Gate) return checked((int)Native.TextByteSize(Id)); } }
    public string Text
    {
        get
        {
            lock (NativeRuntime.Gate)
            {
                var bytes = new byte[ByteSize];
                fixed (byte* p = bytes) return Encoding.UTF8.GetString(bytes, 0, (int)Native.GetText(Id, p, (uint)bytes.Length));
            }
        }
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            lock (NativeRuntime.Gate)
            {
                _ = Id;
                if (retained is null) throw new InvalidOperationException("Modify editor-owned storage through EditBuffer.");
                // Native clear preserves the memory registry. Reset discards all old
                // references before we unpin them, and avoids exhausting its 255 slots.
                Native.ResetText(Id); retained.Clear(); Append(value);
            }
        }
    }
    /// <summary>Retains pinned UTF-8 storage until replacement or disposal. Native append permits at most 255 nonempty chunks between replacements.</summary>
    public void Append(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var bytes = Encoding.UTF8.GetBytes(text);
        lock (NativeRuntime.Gate)
        {
            _ = Id;
            if (retained is null) throw new InvalidOperationException("Modify editor-owned storage through EditBuffer.");
            if (bytes.Length == 0) return;
            if (retained.Pins.Count >= 255) throw new InvalidOperationException("Native text registry is full (255 chunks). Replace Text to reset it.");
            var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try { retained.Pins.Add(pin); }
            catch { pin.Free(); throw; }
            Native.AppendText(Id, (byte*)pin.AddrOfPinnedObject(), (uint)bytes.Length);
        }
    }
    public void SetStyle(Color foreground, Color background, TextAttributes attributes = TextAttributes.None)
    {
        uint attr = (uint)attributes;
        lock (NativeRuntime.Gate) { Native.TextForeground(Id, &foreground); Native.TextBackground(Id, &background); Native.TextAttributes(Id, &attr); }
    }
    public TextBufferView CreateView() { lock (NativeRuntime.Gate) return new TextBufferView(this); }
}
