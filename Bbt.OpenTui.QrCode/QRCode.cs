// Adapted from OpenTUI qrcode.ts (MIT); see NOTICE.md.
using System.Text;

namespace Bbt.OpenTui.QrCode;

/// <summary>An immutable QR Code Model 2 symbol. A true module is dark.</summary>
public sealed partial class QRCode
{
    public const int MinimumVersion = 1;
    public const int MaximumVersion = 40;
    public const int MinimumQuietZone = 4;

    private readonly bool[][] modules;

    public int Size { get; }
    public int Version { get; }
    public ErrorCorrectionLevel ErrorCorrectionLevel { get; }
    public int Mask { get; }
    public bool ContainsEci { get; }
    public QrFnc1 Fnc1 { get; }
    public string SymbologyIdentifier => (Fnc1, ContainsEci) switch
    {
        (QrFnc1.First, false) => "]Q3",
        (QrFnc1.First, true) => "]Q4",
        (QrFnc1.Second, false) => "]Q5",
        (QrFnc1.Second, true) => "]Q6",
        (_, true) => "]Q2",
        _ => "]Q1",
    };

    private QRCode(int version, ErrorCorrectionLevel level, int? mask, byte[] data, IReadOnlyList<QrSegment> segments)
    {
        Version = version;
        Size = version * 4 + 17;
        ErrorCorrectionLevel = level;
        foreach (QrSegment segment in segments)
        {
            if (segment.Mode == QrMode.Eci) ContainsEci = true;
            else if (segment.Mode == QrMode.Fnc1First) Fnc1 = QrFnc1.First;
            else if (segment.Mode == QrMode.Fnc1Second) Fnc1 = QrFnc1.Second;
        }

        modules = new bool[Size][];
        bool[][] functionModules = new bool[Size][];
        for (int y = 0; y < Size; y++)
        {
            modules[y] = new bool[Size];
            functionModules[y] = new bool[Size];
        }
        DrawFunctionPatterns(functionModules);
        DrawCodewords(AddEccAndInterleave(data, version, level), functionModules);
        Mask = mask ?? FindBestMask(functionModules);
        ApplyMask(Mask, functionModules);
        DrawFormatBits(Mask, functionModules);
    }

    public static QRCode EncodeText(string text, ErrorCorrectionLevel level = ErrorCorrectionLevel.M, QrEncodeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        options ??= new();
        Validate(level, options);
        // Even the largest symbol cannot hold more than 7089 ASCII digits.
        if (text.Length > 2 * 7089) throw DataTooLong();
        if (!options.Optimize) return EncodeSegments(QrSegment.MakeSegments(text, options), level, options);

        for (int first = options.MinVersion; first <= options.MaxVersion;)
        {
            int groupEnd = first < 10 ? 9 : first < 27 ? 26 : MaximumVersion;
            int last = Math.Min(groupEnd, options.MaxVersion);
            List<QrSegment>? optimized = QrSegment.Optimize(text, first, options, DataCapacityBits(last, level));
            if (optimized is not null)
            {
                List<QrSegment> segments = ApplyPrefixes(optimized, options);
                for (int version = first; version <= last; version++)
                    if (TotalBits(segments, version) <= DataCapacityBits(version, level))
                        return Encode(version, level, options, segments);
            }
            first = last + 1;
        }
        throw DataTooLong();
    }

    public static QRCode EncodeBytes(ReadOnlySpan<byte> bytes, ErrorCorrectionLevel level = ErrorCorrectionLevel.M,
        QrEncodeOptions? options = null) => EncodeSegments([QrSegment.MakeBytes(bytes)], level, options);

    public static byte[] EncodeTextBytes(string text, ByteEncoding encoding = ByteEncoding.Utf8) => QrByteEncoding.Encode(text, encoding);

    public static QRCode EncodeEciText(string escapedText, ErrorCorrectionLevel level = ErrorCorrectionLevel.M,
        QrEncodeOptions? options = null) => EncodeSegments(QrSegment.MakeEciSegmentsFromEscapedText(escapedText), level, options);

    public static QRCode EncodeGs1Text(string payload, ErrorCorrectionLevel level = ErrorCorrectionLevel.M, QrEncodeOptions? options = null)
    {
        options = (options ?? new()) with { Fnc1First = true, EciAssignment = null };
        // The upstream GS1 helper chooses segment boundaries using the minimum version.
        var segments = options.Optimize ? QrSegment.MakeOptimizedSegments(payload, options.MinVersion, options) :
            QrSegment.MakeSegments(payload, options);
        return EncodeSegments(segments, level, options);
    }

    public static QRCode EncodeGs1Text(IReadOnlyList<Gs1Element> elements, ErrorCorrectionLevel level = ErrorCorrectionLevel.M,
        QrEncodeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(elements);
        StringBuilder payload = new();
        for (int i = 0; i < elements.Count; i++)
        {
            Gs1Element element = elements[i];
            if (string.IsNullOrEmpty(element.ApplicationIdentifier) || !element.ApplicationIdentifier.All(char.IsAsciiLetterOrDigit))
                throw new ArgumentException("GS1 application identifiers must contain ASCII letters or digits.", nameof(elements));
            ArgumentNullException.ThrowIfNull(element.Data);
            payload.Append(element.ApplicationIdentifier).Append(element.Data.Replace("%", "%%", StringComparison.Ordinal));
            if (element.SeparatorAfter && i < elements.Count - 1) payload.Append('%');
        }
        return EncodeGs1Text(payload.ToString(), level, options);
    }

    public static QRCode[] EncodeStructuredAppend(IReadOnlyList<IReadOnlyList<QrSegment>> parts,
        ErrorCorrectionLevel level = ErrorCorrectionLevel.M, QrEncodeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Count is < 2 or > 16) throw new ArgumentOutOfRangeException(nameof(parts), "Structured append requires 2–16 parts.");
        options ??= new();
        byte parity = ComputeStructuredAppendParity(parts.SelectMany(part => part));
        QRCode[] symbols = new QRCode[parts.Count];
        for (int i = 0; i < symbols.Length; i++)
            symbols[i] = EncodeSegments(parts[i], level, options with { StructuredAppend = new(i + 1, parts.Count, parity) });
        return symbols;
    }

    public static byte ComputeStructuredAppendParity(IEnumerable<QrSegment> segments)
    {
        ArgumentNullException.ThrowIfNull(segments);
        byte parity = 0;
        foreach (QrSegment segment in segments)
        {
            ArgumentNullException.ThrowIfNull(segment);
            foreach (byte value in segment.OriginalBytes) parity ^= value;
        }
        return parity;
    }

    public static QRCode EncodeSegments(IEnumerable<QrSegment> segments, ErrorCorrectionLevel level = ErrorCorrectionLevel.M,
        QrEncodeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(segments);
        options ??= new();
        Validate(level, options);
        List<QrSegment> full = ApplyPrefixes(segments, options);
        for (int version = options.MinVersion; version <= options.MaxVersion; version++)
            if (TotalBits(full, version) <= DataCapacityBits(version, level))
                return Encode(version, level, options, full);
        throw DataTooLong();
    }

    public bool GetModule(int x, int y)
    {
        if ((uint)x >= Size) throw new ArgumentOutOfRangeException(nameof(x));
        if ((uint)y >= Size) throw new ArgumentOutOfRangeException(nameof(y));
        return modules[y][x];
    }

    /// <summary>Returns an independent row-major copy.</summary>
    public bool[][] ToMatrix() => modules.Select(row => (bool[])row.Clone()).ToArray();

    public static void ValidateVersion(int version)
    {
        if (version is < MinimumVersion or > MaximumVersion) throw new ArgumentOutOfRangeException(nameof(version));
    }

    private static void Validate(ErrorCorrectionLevel level, QrEncodeOptions options)
    {
        if (!Enum.IsDefined(level)) throw new ArgumentOutOfRangeException(nameof(level));
        ValidateVersion(options.MinVersion);
        ValidateVersion(options.MaxVersion);
        if (options.MinVersion > options.MaxVersion) throw new ArgumentException("MinVersion cannot exceed MaxVersion.", nameof(options));
        if (options.Mask is < 0 or > 7) throw new ArgumentOutOfRangeException(nameof(options), "Mask must be in 0–7.");
        if (options.Fnc1First && options.Fnc1Second is not null) throw new ArgumentException("Use only one FNC1 position.", nameof(options));
    }

    private static ArgumentException DataTooLong() => new("Data too long for the requested QR version range and error correction level.");

    private static int TotalBits(IReadOnlyList<QrSegment> segments, int version)
    {
        int bits = 0;
        foreach (QrSegment segment in segments)
        {
            if (segment.GetTotalBits(version) is not int segmentBits || segmentBits > int.MaxValue - bits) return int.MaxValue;
            bits += segmentBits;
        }
        return bits;
    }

    private static List<QrSegment> ApplyPrefixes(IEnumerable<QrSegment> segments, QrEncodeOptions options)
    {
        List<QrSegment> full = new(segments);
        foreach (QrSegment segment in full) ArgumentNullException.ThrowIfNull(segment);
        int position = 0;
        while (position < full.Count && full[position].Mode == QrMode.Eci) position++;
        if (options.Fnc1First) full.Insert(position, QrSegment.MakeFnc1FirstPosition());
        if (options.Fnc1Second is string indicator) full.Insert(position, QrSegment.MakeFnc1SecondPosition(indicator));
        if (options.StructuredAppend is { } header) full.Insert(0, QrSegment.MakeStructuredAppendHeader(header));

        position = full.Count > 0 && full[0].Mode == QrMode.StructuredAppend ? 1 : 0;
        while (position < full.Count && full[position].Mode == QrMode.Eci) position++;
        if (position < full.Count && full[position].Mode is QrMode.Fnc1First or QrMode.Fnc1Second) position++;
        for (int i = 0; i < full.Count; i++)
        {
            if (full[i].Mode == QrMode.StructuredAppend && i != 0)
                throw new ArgumentException("A structured-append header can appear only once at the start.", nameof(segments));
            if (full[i].Mode is QrMode.Fnc1First or QrMode.Fnc1Second && i >= position)
                throw new ArgumentException("FNC1 can appear only once, after leading structured-append/ECI headers and before data.", nameof(segments));
        }
        return full;
    }

    private static QRCode Encode(int version, ErrorCorrectionLevel level, QrEncodeOptions options, List<QrSegment> segments)
    {
        int dataBits = TotalBits(segments, version);
        if (options.BoostErrorCorrection)
            for (ErrorCorrectionLevel candidate = level + 1; candidate <= ErrorCorrectionLevel.H; candidate++)
                if (dataBits <= DataCapacityBits(version, candidate)) level = candidate;

        int capacity = DataCapacityBits(version, level);
        QrBitBuffer bits = new();
        foreach (QrSegment segment in segments) segment.AppendTo(bits, version);
        bits.Append(0, Math.Min(4, capacity - bits.Length));
        bits.Append(0, (8 - bits.Length % 8) % 8);
        for (int padding = 0xec; bits.Length < capacity; padding ^= 0xec ^ 0x11)
            bits.Append(padding, 8);
        return new(version, level, options.Mask, bits.ToBytes(), segments);
    }
}
