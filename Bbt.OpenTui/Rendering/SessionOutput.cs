namespace Bbt.OpenTui.Rendering;

/// <summary>A synchronous borrowed-byte writer. Return only the actually delivered prefix,
/// zero for pressure, or -1 for transport failure. Never retain the span or block on owner work.</summary>
public delegate long SessionOutputWriter(ReadOnlySpan<byte> bytes);

/// <summary>One immutable transport per Session. Streams and callbacks are borrowed, never disposed.
/// Stream delivery awaits BOTH WriteAsync and FlushAsync before acknowledgement. Use Writer for partial writes.</summary>
public sealed class SessionOutput
{
    internal enum OutputKind { Memory, StandardOutput, Stream, Writer }
    internal OutputKind Kind { get; }
    internal Stream? Stream { get; }
    internal SessionOutputWriter? Write { get; }
    internal MemoryStream? Memory { get; }
    internal int MemoryLimit { get; }
    private int bound;
    private SessionOutput(OutputKind kind, Stream? stream = null, SessionOutputWriter? writer = null, int memoryLimit = 8_388_608)
    { Kind = kind; Stream = stream; Write = writer; MemoryLimit = memoryLimit; if (kind == OutputKind.Memory) Memory = new(); }
    /// <summary>Bounded retained ANSI bytes. Exceeding the bound fails transport rather than dropping/replaying bytes.</summary>
    public static SessionOutput MemoryOutput(int maxRetainedBytes = 8_388_608)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxRetainedBytes);
        return new(OutputKind.Memory, memoryLimit: maxRetainedBytes);
    }
    public static SessionOutput StandardOutput() => new(OutputKind.StandardOutput);
    public static SessionOutput ToStream(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanWrite) throw new ArgumentException("Output must be writable.", nameof(stream));
        return new(OutputKind.Stream, stream);
    }
    public static SessionOutput ToWriter(SessionOutputWriter writer) => new(OutputKind.Writer, writer: writer ?? throw new ArgumentNullException(nameof(writer)));
    internal void Bind()
    {
        if (Interlocked.Exchange(ref bound, 1) != 0) throw new InvalidOperationException("An output strategy belongs to exactly one Session.");
    }
}
