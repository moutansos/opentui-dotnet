namespace Bbt.OpenTui.Audio;

/// <summary>An item emitted in input order by a stream demuxer.</summary>
public abstract record AudioStreamDemuxOutput<TMetadata> where TMetadata : class
{
    /// <summary>Encoded audio or PCM bytes. The data may borrow the input chunk.</summary>
    public sealed record Audio(ReadOnlyMemory<byte> Data) : AudioStreamDemuxOutput<TMetadata>;

    /// <summary>A metadata snapshot, or null to clear it.</summary>
    public sealed record Metadata(TMetadata? Value) : AudioStreamDemuxOutput<TMetadata>;
}

/// <summary>Splits one connection's byte stream into audio and metadata. Calls are serial and do not use a native Context.</summary>
public interface IAudioStreamDemuxer<TMetadata> where TMetadata : class
{
    TMetadata? InitialMetadata { get; }

    /// <summary>Consumes the chunk synchronously. Consume its outputs before reusing the input memory.</summary>
    IReadOnlyList<AudioStreamDemuxOutput<TMetadata>> Push(ReadOnlyMemory<byte> chunk);

    /// <summary>On clean EOF, validates or emits any remaining data.</summary>
    IReadOnlyList<AudioStreamDemuxOutput<TMetadata>> Flush();

    /// <summary>On interruption, releases demuxer-owned resources without processing EOF.</summary>
    void Abort(Exception? reason = null) { }
}
