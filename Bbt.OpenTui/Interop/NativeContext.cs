using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Interop;

// Read is NOT callback permission. Only reviewed header-allowlisted queries
// may use MeasurementRead; generic resource/lease getters must use Read instead.
internal enum NativeOperation { Mutation, Read, Measurement, MeasurementRead, RequestRender, Diagnostic, Release, Control }
internal enum NativeCallbackPhase { None, Measure, EditObserver, Writer, Record, ImagePixels }
internal enum NativeResourceKind { Buffer, BufferLease, EditBuffer, TextBuffer, TextView, EditorView, SyntaxStyle, Session, SceneNode, Image, ImageLease, EncodedUnicode, AudioEngine, EmbeddedTerminal }
internal unsafe delegate int NativeCreate(ot_context* context, ot_handle* result);

/// <summary>Safe internal boundary. No caller obtains a pointer/handle separately from dispatch.</summary>
internal sealed class NativeContext
{
    internal NativeOwnerState State { get; }
    internal NativeContext(ResourceContextOptions options, TimeProvider? clock = null)
    {
        NativeRuntime.VerifyOutsideStandaloneLayoutCallback();
        if (options.ObjectCapacity == 0) throw new ArgumentOutOfRangeException(nameof(options.ObjectCapacity));
        if (options.RenderCellsMax == 0) throw new ArgumentOutOfRangeException(nameof(options.RenderCellsMax));
        State = new(options, clock ?? TimeProvider.System);
        State.Start();
    }

    internal T Invoke<T>(NativeOperation operation, Func<NativeOwnerState, T> action) => State.Invoke(operation, action);
    internal Task<T> InvokeAsync<T>(NativeOperation operation, Func<NativeOwnerState, T> action) => State.InvokeAsync(operation, action);
    internal Task<T> ControlAsync<T>(Func<NativeOwnerState, T> action) => State.InvokeAsync(NativeOperation.Control, action, control: true);
    internal T Control<T>(Func<NativeOwnerState, T> action) => State.Invoke(NativeOperation.Control, action, control: true);

    internal unsafe T CreateResource<T>(NativeResourceKind kind, NativeCreate create, Func<NativeRegistration, T> publish,
        ot_handle? owningSession = null, ot_handle? owningDocument = null, NativeRetirementState? retirement = null) =>
        Invoke(NativeOperation.Mutation, state =>
        {
            state.ValidateRegistration(kind, owningSession, owningDocument);
            WeakReference<NativeRetirementState>? observer = retirement is null ? null : new(retirement);
            ot_handle handle = default;
            state.Check(create(state.Pointer, &handle), "create " + kind);
            NativeReleaseRecord? record = null;
            try
            {
                record = state.Register(handle, kind, owningSession, owningDocument);
                record.Retirement = observer;
                T published = publish(new NativeRegistration(state, record));
                if (published is null) throw new InvalidOperationException("Native resource publication returned null.");
                return published;
            }
            catch (Exception primary)
            {
                // Publication is part of creation: an unpublished native object is still ours.
                try { if (record is not null) state.ReleaseNow(record); else state.ReleaseUnregistered(handle, kind); }
                catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
                throw;
            }
        });

    internal unsafe NativeDiagnosticBatch DrainDiagnostics(uint capacity) => Invoke<NativeDiagnosticBatch>(NativeOperation.Diagnostic, state =>
    {
        if (capacity > 64) throw new ArgumentOutOfRangeException(nameof(capacity), "The native queue holds at most 64 records.");
        ot_diagnostic[] records = new ot_diagnostic[capacity];
        ot_diagnostic_drain drain = ot_diagnostic_drain.Init();
        fixed (ot_diagnostic* data = records)
            state.Check(Native.ot_context_drain_diagnostics(state.Pointer, data, capacity, &drain), "ot_context_drain_diagnostics");
        List<NativeDiagnostic> owned = new((int)drain.count);
        for (int i = 0; i < drain.count; i++)
            owned.Add(NativeDiagnostic.Copy(records[i]));
        return new(Array.AsReadOnly(owned.ToArray()), drain.remaining, drain.dropped);
    });

    internal void Close() => State.Close();
    internal Task CloseAsync(TimeSpan timeout, CancellationToken cancellationToken) => State.CloseAsync(timeout, cancellationToken);
}

// Managed slot cleanup only. Never call application code or native APIs here. The owner ledger
// holds a weak reference so a subscription or borrowed resource cannot root its own wrapper graph.
internal abstract class NativeRetirementState
{
    internal abstract void Retire();
}

// A finalizable token, not a SafeHandle containing a truncated native handle. The ledger never
// retains this object. Its single preallocated record is the mailbox message/retry obligation.
internal sealed class NativeRegistration(NativeOwnerState state, NativeReleaseRecord record) : IDisposable
{
    internal bool BelongsTo(NativeOwnerState owner) => ReferenceEquals(owner, state);
    internal bool IsLive => Volatile.Read(ref record.Requested) == 0 && !record.Retired && !state.IsNativeDestroyed &&
        (record.Document is not { } document || Volatile.Read(ref document.Requested) == 0);
    internal ot_handle GetHandle(NativeOwnerState caller)
    {
        ObjectDisposedException.ThrowIf(!IsLive, this);
        if (!ReferenceEquals(caller, state)) throw caller.Error(OT_WRONG_CONTEXT, "managed registration Context check", record.Handle, query: false);
        return record.Handle;
    }
    internal NativeReleaseRecord Record => record;
    public void Dispose()
    {
        state.DisposeResource(record);
        GC.SuppressFinalize(this);
    }
    internal void RetireFromRecording(bool coalesceBufferRelease = false)
    {
        state.ReleaseRecordingTarget(record, coalesceBufferRelease);
        GC.SuppressFinalize(this);
    }
    ~NativeRegistration() => state.PostRelease(record);
}

internal sealed class NativeReleaseRecord(ot_handle handle, NativeResourceKind kind, NativeResourceIdentity? owningSession)
{
    internal readonly ot_handle Handle = handle;
    internal readonly NativeResourceKind Kind = kind;
    // Only scene nodes have this native ownership edge. Never a managed Session/wrapper reference.
    internal readonly NativeResourceIdentity? OwningSession = owningSession;
    // Accepted scene text-view binding, for the viewport option guard only. Not an
    // ownership edge; native still admits or rejects and retires the actual binding.
    internal ot_handle? BoundTextView { get; set; }
    // Owner-thread-only links between ledger records, never managed resource wrappers.
    internal NativeReleaseRecord? Document, FirstView, PreviousView, NextView;
    internal WeakReference<NativeRetirementState>? Retirement;
    internal int Requested;
    internal volatile bool Retired;
    internal bool Queued;
    internal NativeReleaseRecord? Next;
    internal Exception? Failure;
    internal TaskCompletionSource Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal NativeResourceIdentity Identity => new(Handle.context_id, Handle.slot, Handle.generation);
}
