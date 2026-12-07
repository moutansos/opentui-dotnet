using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;

namespace Bbt.OpenTui.Audio;

/// <summary>A copied snapshot of ICY headers and in-band fields. Treat values as untrusted text.</summary>
public sealed class IcyMetadata
{
    internal IcyMetadata(IReadOnlyDictionary<string, string> headers, IReadOnlyDictionary<string, string> fields) =>
        (Headers, Fields) = (headers, fields);

    public string Format => "icy";
    public IReadOnlyDictionary<string, string> Headers { get; }
    public IReadOnlyDictionary<string, string> Fields { get; }
}

/// <summary>Separates ICY metadata blocks from audio bytes. It does not decode or play audio.</summary>
public sealed class IcyStreamDemuxer : IAudioStreamDemuxer<IcyMetadata>
{
    private const long MaxInterval = 9_007_199_254_740_991; // The upstream safe-integer bound.
    private const int MetadataBlockSize = 16;
    // ECMAScript WhiteSpace and LineTerminator characters used by String.trim().
    private const string EcmaScriptWhitespace = "\t\n\v\f\r \u00A0\u1680" +
        "\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200A\u2028\u2029\u202F\u205F\u3000\uFEFF";
    private static readonly Encoding DefaultEncoding = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;
    private static readonly IReadOnlyDictionary<string, string> EmptyFields =
        new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.Ordinal));

    private readonly long interval;
    private readonly Encoding encoding;
    private IReadOnlyDictionary<string, string> fields = EmptyFields;
    private long audioRemaining;
    private byte[]? metadataBuffer;
    private int metadataLength;
    private int metadataOffset;

    /// <summary>Creates a parser with an audio-byte interval; zero passes audio through. Text defaults to Windows-1252.</summary>
    public IcyStreamDemuxer(long metadataInterval, Encoding? metadataEncoding = null,
        IEnumerable<KeyValuePair<string, string>>? headers = null)
    {
        if (metadataInterval is < 0 or > MaxInterval)
            throw new ArgumentOutOfRangeException(nameof(metadataInterval));
        interval = audioRemaining = metadataInterval;
        encoding = metadataEncoding ?? DefaultEncoding;
        Dictionary<string, string> copy = new(StringComparer.Ordinal);
        if (headers is not null)
        {
            foreach (var (name, value) in headers) copy[name.ToLowerInvariant()] = value;
        }
        InitialMetadata = new IcyMetadata(new ReadOnlyDictionary<string, string>(copy), fields);
    }

    public IcyMetadata InitialMetadata { get; }

    /// <summary>Uses the response's ICY headers, returning null if absent. An invalid or ambiguous icy-metaint throws.</summary>
    public static IcyStreamDemuxer? FromResponseHeaders(IEnumerable<KeyValuePair<string, string>> headers,
        Encoding? metadataEncoding = null)
    {
        ArgumentNullException.ThrowIfNull(headers);
        Dictionary<string, string> icy = new(StringComparer.Ordinal);
        foreach (var (name, value) in headers)
        {
            if (!name.StartsWith("icy-", StringComparison.OrdinalIgnoreCase)) continue;
            string key = name.ToLowerInvariant();
            icy[key] = icy.TryGetValue(key, out string? previous) ? previous + ", " + value : value;
        }
        if (icy.Count == 0) return null;

        long interval = 0;
        if (icy.TryGetValue("icy-metaint", out string? raw))
        {
            ReadOnlySpan<char> value = raw.AsSpan().Trim(EcmaScriptWhitespace);
            if (value.ContainsAnyExceptInRange('0', '9') ||
                !long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out interval) || interval > MaxInterval)
                throw new InvalidDataException("Invalid icy-metaint response header.");
        }
        return new IcyStreamDemuxer(interval, metadataEncoding, icy);
    }

    public IReadOnlyList<AudioStreamDemuxOutput<IcyMetadata>> Push(ReadOnlyMemory<byte> chunk)
    {
        if (chunk.IsEmpty) return [];
        if (interval == 0) return [new AudioStreamDemuxOutput<IcyMetadata>.Audio(chunk)];

        List<AudioStreamDemuxOutput<IcyMetadata>> outputs = [];
        while (!chunk.IsEmpty)
        {
            if (audioRemaining > 0)
            {
                int audioCount = (int)Math.Min(audioRemaining, chunk.Length);
                outputs.Add(new AudioStreamDemuxOutput<IcyMetadata>.Audio(chunk[..audioCount]));
                audioRemaining -= audioCount;
                chunk = chunk[audioCount..];
                continue;
            }

            if (metadataLength == 0)
            {
                metadataLength = chunk.Span[0] * MetadataBlockSize;
                chunk = chunk[1..];
                if (metadataLength == 0)
                {
                    audioRemaining = interval;
                    continue;
                }
                metadataBuffer ??= new byte[byte.MaxValue * MetadataBlockSize];
            }

            int metadataCount = Math.Min(metadataLength - metadataOffset, chunk.Length);
            chunk.Span[..metadataCount].CopyTo(metadataBuffer.AsSpan(metadataOffset));
            metadataOffset += metadataCount;
            chunk = chunk[metadataCount..];
            if (metadataOffset != metadataLength) continue;

            ReadOnlySpan<byte> block = metadataBuffer.AsSpan(0, metadataLength);
            metadataLength = metadataOffset = 0;
            audioRemaining = interval;
            Dictionary<string, string> parsed = ParseFields(block);
            if (parsed.Count == 0 || (parsed.Count == fields.Count &&
                parsed.All(field => fields.TryGetValue(field.Key, out string? old) && old == field.Value))) continue;

            fields = new ReadOnlyDictionary<string, string>(parsed);
            outputs.Add(new AudioStreamDemuxOutput<IcyMetadata>.Metadata(new IcyMetadata(InitialMetadata.Headers, fields)));
        }
        return outputs;
    }

    public IReadOnlyList<AudioStreamDemuxOutput<IcyMetadata>> Flush()
    {
        if (interval != 0 && audioRemaining == 0)
            throw new InvalidDataException("ICY stream ended inside a metadata block.");
        return [];
    }

    private Dictionary<string, string> ParseFields(ReadOnlySpan<byte> block)
    {
        // TextDecoder consumes one matching BOM per UTF-8 or UTF-16 decode, independently of encoder preamble settings.
        ReadOnlySpan<byte> bom = encoding.CodePage switch
        {
            65001 => "\uFEFF"u8,
            1200 => [0xFF, 0xFE],
            1201 => [0xFE, 0xFF],
            _ => [],
        };
        if (!bom.IsEmpty && block.StartsWith(bom)) block = block[bom.Length..];
        ReadOnlySpan<char> text = encoding.GetString(block).AsSpan();
        int nul = text.IndexOf('\0');
        if (nul >= 0) text = text[..nul];
        Dictionary<string, string> parsed = new(StringComparer.Ordinal);
        while (!text.IsEmpty)
        {
            int separator = text.IndexOf("='", StringComparison.Ordinal);
            if (separator <= 0) break;
            ReadOnlySpan<char> key = text[..separator];
            if (key.IndexOfAny('\'', ';', '=') >= 0) break;
            ReadOnlySpan<char> value = text[(separator + 2)..];
            int end = value.IndexOf("';", StringComparison.Ordinal);
            if (end < 0) break;
            parsed[key.ToString()] = value[..end].ToString();
            text = value[(end + 2)..];
        }
        return parsed;
    }
}
