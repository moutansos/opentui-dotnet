using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Bbt.OpenTui.Interop;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Rendering;

/// <summary>A checked flush rejected a specific staged record. The accepted prefix is not rolled back.</summary>
public sealed class ScenePropertyException : NativeException
{
    public uint NodeNumber { get; }
    public string Property { get; }
    public int AcceptedCount { get; }
    /// <summary>True if the rejected record was discarded. Otherwise the stream requires explicit retry or disposal.</summary>
    public bool Discarded { get; }

    internal ScenePropertyException(NativeException error, uint num, string property, int accepted, bool discarded)
        : base(error.Error with { Operation = $"ot_scene_flush: node {num}, {property} ({accepted} accepted)" }, error)
        => (NodeNumber, Property, AcceptedCount, Discarded) = (num, property, accepted, discarded);
}

// Independent Session state. Records contain no application objects, callbacks or raw pointers.
internal sealed class ScenePropertyStream(NativeOwnerState owner)
{
    private readonly List<Record> pending = [];
    private int first;
    private ScenePropertyException? blocked;
    private SceneTextUpload? inlineRestoration;
    internal bool HasPending => first < pending.Count || inlineRestoration is not null;

    internal readonly record struct Record(ot_handle Node, uint Number, string Name, uint Fields, ulong Low, ulong High, int PayloadSize)
    {
        internal int Size => (Unsafe.SizeOf<ot_scene_property_update>() + PayloadSize + 7) & ~7;

        internal static Record Paint<T>(ot_handle node, uint num, string name, uint fields, T value) where T : unmanaged
        {
            int size = Unsafe.SizeOf<T>();
            if (size > 16) throw new ArgumentException("Property payload exceeds inline storage.", nameof(value));
            Span<ulong> payload = stackalloc ulong[2];
            payload.Clear();
            MemoryMarshal.Write(MemoryMarshal.AsBytes(payload), in value);
            return new(node, num, name, fields, payload[0], payload[1], size);
        }

        internal static Record Style(ot_handle node, uint num, string name, uint group, uint kind, uint edge, uint unit, float value, uint flags = 0)
            => Paint(node, num, name, OT_SCENE_PROPERTY_STYLE, new ot_scene_style_property
            {
                group = checked((byte)group), kind = checked((byte)kind), edge = checked((byte)edge),
                unit = checked((byte)unit), value = value, flags = flags
            });

        internal void Write(Span<byte> target)
        {
            ot_scene_property_update header = new() { node = Node, fields = Fields, size_bytes = (uint)Size };
            MemoryMarshal.Write(target, in header);
            // Writes all available payload/padding bytes and never depends on the pool's previous contents.
            MemoryMarshal.Write(target[Unsafe.SizeOf<ot_scene_property_update>()..], Low);
            if (Size == Unsafe.SizeOf<ot_scene_property_update>() + 16) MemoryMarshal.Write(target[^8..], High);
        }
    }

    internal void Add(Record record)
    {
        owner.VerifyOperation(NativeOperation.Mutation);
        Compact();
        pending.Add(record);
    }

    internal void AddRange(ReadOnlySpan<Record> records)
    {
        owner.VerifyOperation(NativeOperation.Mutation);
        Compact();
        pending.AddRange(records);
    }

    internal void Discard(ot_handle node)
    {
        owner.VerifyOperation(NativeOperation.Mutation);
        Compact(force: true);
        if (pending.Count != 0 && pending[0].Node.Equals(node)) blocked = null;
        pending.RemoveAll(record => record.Node.Equals(node));
        if (inlineRestoration is { } restoration && restoration.Node.Equals(node)) inlineRestoration = null;
    }

    internal void Clear() { pending.Clear(); first = 0; blocked = null; inlineRestoration = null; }

    internal void RestoreInlineOnNextBoundary(SceneTextUpload restoration)
    {
        owner.VerifyOperation(NativeOperation.Mutation);
        inlineRestoration = restoration;
    }

    internal void Retry()
    {
        owner.VerifyOperation(NativeOperation.Mutation);
        blocked = null;
        Flush();
    }

    internal unsafe void Flush()
    {
        owner.VerifyOperation(NativeOperation.Mutation); // Also guards an empty stream against callback reentry.
        if (inlineRestoration is { } restoration)
        {
            // A failed compensating upload cannot permit a frame/solve to see the half move.
            restoration.Apply(owner);
            inlineRestoration = null;
        }
        if (blocked is not null) throw new InvalidOperationException("Scene properties are blocked. Retry explicitly or dispose the failing node/scene.", blocked);
        if (first == pending.Count) return;

        int accepted = 0;
        const int limit = (int)OT_SCENE_MUTATIONS_MAX;
        // The supported records are at most 40 bytes, well below the independent native byte bound.
        byte[] bytes = ArrayPool<byte>.Shared.Rent(40 * Math.Min(limit, pending.Count - first));
        try
        {
            fixed (byte* data = bytes)
            {
                while (first < pending.Count)
                {
                    int count = Math.Min(limit, pending.Count - first), length = 0;
                    for (int i = 0; i < count; i++)
                    {
                        Record record = pending[first + i];
                        record.Write(bytes.AsSpan(length, record.Size));
                        length += record.Size;
                    }
                    uint applied = 0;
                    int status = Native.ot_scene_flush(owner.Pointer, data, (uint)length, &applied);
                    if (applied > count) throw new InvalidDataException("Native flush returned an invalid accepted count.");
                    first += (int)applied;
                    accepted += (int)applied;
                    if (status == OT_OK && applied == count) continue;
                    if (status == OT_OK || applied == count) throw new InvalidDataException("Native flush returned an inconsistent result.");

                    Record rejected = pending[first];
                    // These statuses are per-record in this initialized, bounded stream on the admitted owner.
                    // Discard exactly that record: this is the explicit correction, not a rollback or a skipped suffix.
                    bool discard = status is OT_INVALID_ARGUMENT or OT_WRONG_KIND or OT_STALE_HANDLE;
                    ScenePropertyException error = new(owner.Error(status, "ot_scene_flush", rejected.Node),
                        rejected.Number, rejected.Name, accepted, discard);
                    if (discard) first++;
                    else blocked = error;
                    throw error;
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes);
            Compact();
        }
    }

    private void Compact(bool force = false)
    {
        if (first == 0 || (!force && first != pending.Count && first < pending.Count - first)) return;
        pending.RemoveRange(0, first);
        first = 0;
    }
}

// Owned, fully encoded text upload. Safe to retain in the owner state if compensation fails:
// no facade, application callback, borrowed pointer or logical tree reference is retained.
internal sealed class SceneTextUpload(ot_handle node, byte[] bytes, ot_styled_text_chunk[]? chunks = null, byte[]? urls = null)
{
    internal ot_handle Node { get; } = node;

    internal unsafe void Apply(NativeOwnerState owner)
    {
        owner.VerifyOperation(NativeOperation.Mutation);
        ot_handle handle = Node;
        fixed (byte* text = bytes, urlData = urls)
        fixed (ot_styled_text_chunk* records = chunks)
        {
            if (chunks is null)
                owner.Check(Native.ot_scene_set_text(owner.Pointer, &handle, text, (uint)bytes.Length), "ot_scene_set_text", handle);
            else
                owner.Check(Native.ot_scene_set_styled_text(owner.Pointer, &handle, text, (uint)bytes.Length, records,
                    (uint)chunks.Length, urlData, (uint)(urls?.Length ?? 0)), "ot_scene_set_styled_text", handle);
        }
    }
}
