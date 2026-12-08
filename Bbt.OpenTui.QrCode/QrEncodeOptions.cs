namespace Bbt.OpenTui.QrCode;

/// <summary>Error correction in increasing order of redundancy.</summary>
public enum ErrorCorrectionLevel { L, M, Q, H }

public enum ByteEncoding { Utf8, Iso88591, ShiftJis }

public static class EciAssignment
{
    public const int Iso88591 = 3;
    public const int ShiftJis = 20;
    public const int Utf8 = 26;
}

public enum QrFnc1 { None, First, Second }

/// <summary>Structured-append header: one-based position, 2–16 symbols and shared XOR parity.</summary>
public readonly record struct StructuredAppendInfo(int Position, int Total, byte Parity);

/// <summary>GS1 application identifier and its data, with an optional separator before the next element.</summary>
public readonly record struct Gs1Element(string ApplicationIdentifier, string Data, bool SeparatorAfter = false);

/// <summary>Model 2 encoding options. The null mask chooses the lowest penalty automatically.</summary>
public sealed record QrEncodeOptions
{
    private int? eciAssignment;
    private bool inferEci = true;

    public int MinVersion { get; init; } = 1;
    public int MaxVersion { get; init; } = 40;
    public int? Mask { get; init; }
    public bool BoostErrorCorrection { get; init; } = true;
    public bool Optimize { get; init; } = true;
    public bool Kanji { get; init; }
    public ByteEncoding ByteEncoding { get; init; }
    public bool EciForUtf8 { get; init; } = true;

    /// <summary>Omit to infer from <see cref="ByteEncoding"/>; explicitly assign null to suppress.</summary>
    public int? EciAssignment
    {
        get => inferEci ? ByteEncoding switch
        {
            ByteEncoding.Utf8 when EciForUtf8 => QrCode.EciAssignment.Utf8,
            ByteEncoding.ShiftJis => QrCode.EciAssignment.ShiftJis,
            _ => null,
        } : eciAssignment;
        init { eciAssignment = value; inferEci = false; }
    }

    public bool Fnc1First { get; init; }
    /// <summary>Two decimal digits or one ASCII letter. Use a zero-padded string for a numeric indicator.</summary>
    public string? Fnc1Second { get; init; }
    public StructuredAppendInfo? StructuredAppend { get; init; }
}
