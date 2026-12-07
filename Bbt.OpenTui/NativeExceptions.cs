namespace Bbt.OpenTui;

/// <summary>A copied Context-qualified identity. Slot zero is valid; copying does not retain a resource.</summary>
public readonly record struct NativeResourceIdentity(ulong ContextId, uint Slot, uint Generation);

/// <summary>The owned status record, not diagnostic text. Null means that querying was unsafe or unavailable.</summary>
public sealed record NativeErrorRecord(uint StructSize, uint AbiVersion, int Status, uint Reserved);

public sealed record NativeErrorInfo(int Status, string Operation, NativeResourceIdentity? Resource,
    int OwnerManagedThreadId, int CallingManagedThreadId, int? ErrorQueryStatus, NativeErrorRecord? LastError);

/// <summary>Preserves the direct ot_status, including values unknown to this binding.</summary>
public class NativeException : Exception
{
    public NativeErrorInfo Error { get; }
    internal NativeException(NativeErrorInfo error, Exception? innerException = null) : base($"{error.Operation}: native status {error.Status}.", innerException) => Error = error;
}

public enum NativeHandleFailure { Stale, WrongKind, WrongContext, WrongSession }

public sealed class NativeHandleException : NativeException
{
    public NativeHandleFailure Failure { get; }
    internal NativeHandleException(NativeErrorInfo error, NativeHandleFailure failure) : base(error) => Failure = failure;
}

public sealed class NativeThreadAccessException : NativeException
{
    internal NativeThreadAccessException(NativeErrorInfo error) : base(error) { }
}

public enum NativeAudioFailure { Decode, Device }

/// <summary>A checked audio decoder or device failure.</summary>
public sealed class NativeAudioException : NativeException
{
    public NativeAudioFailure Failure { get; }
    internal NativeAudioException(NativeErrorInfo error, NativeAudioFailure failure) : base(error) => Failure = failure;
}

/// <summary>A known managed observation, not an invented enumeration of native internals.</summary>
public sealed record NativeContextBlocker(string Cause, NativeResourceIdentity? Resource = null);

public sealed class NativeContextBusyException : NativeException
{
    public IReadOnlyList<NativeContextBlocker> Blockers { get; }
    public override string Message => base.Message + " Blockers: " + string.Join("; ", Blockers.Select(blocker => blocker.Cause));
    internal NativeContextBusyException(NativeErrorInfo error, IEnumerable<NativeContextBlocker> blockers, Exception? innerException = null) : base(error, innerException) =>
        Blockers = Array.AsReadOnly(blockers.ToArray());
}
