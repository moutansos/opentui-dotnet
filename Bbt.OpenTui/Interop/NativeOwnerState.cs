using System.Runtime.ExceptionServices;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Interop;

internal enum NativeOwnerPhase { Starting, Active, Closing, Blocked, NativeDestroyed, ThreadExited }

/// <summary>The OS thread roots ONLY this state. No field may retain a facade, wrapper, finalizable
/// registration, or application callback. Completed work drops its delegate before the next wait.</summary>
internal sealed class NativeOwnerState
{
    [ThreadStatic] internal static NativeOwnerState? Current;
    private readonly object queueGate = new();
    private readonly Queue<IWork> work = new();
    private readonly Dictionary<NativeResourceIdentity, NativeReleaseRecord> ledger = new();
    private readonly List<NativeSessionShutdown> sessions = new();
    private readonly ResourceContextOptions options;
    private readonly TimeProvider clock;
    private readonly long clockOrigin;
    private readonly Thread thread;
    private readonly TaskCompletionSource started = NewCompletion();
    private readonly TaskCompletionSource exited = NewCompletion();
    private TaskCompletionSource? closeAttempt;
    private TaskCompletionSource? closeCompletion;
    private NativeReleaseRecord? releaseHead, releaseTail;
    private TaskCompletionSource? nextOwnerTurn;
    private ITimer? timer;
    private nint pointer;
    private volatile NativeOwnerPhase phase = NativeOwnerPhase.Starting;
    private bool closeRequested;
    private int boundaryDepth;
    private bool ordinaryAdmitted;
    private NativeCallbackPhase callbackPhase;
    private List<ExceptionDispatchInfo>? callbackErrors;
    private bool editObserverInstalled;
    private EditCapture? editCapture;

    private sealed class EditCapture(ot_handle handle)
    {
        internal readonly NativeResourceIdentity Identity = new(handle.context_id, handle.slot, handle.generation);
        internal List<uint>? Events;
        internal Exception? Failure;
    }

    internal int OwnerManagedThreadId { get; private set; }
    internal bool CheckAccess => ReferenceEquals(Current, this);
    internal bool IsNativeDestroyed => phase >= NativeOwnerPhase.NativeDestroyed;
    internal Task ThreadExited => exited.Task;
    internal NativeOwnerPhase Phase => phase;
    internal int PendingWorkCount { get { lock (queueGate) return work.Count; } }

    // Passive owner-side observation. The signal belongs to the next turn, not the probe
    // taking this snapshot, and includes release/close mailbox work outside the FIFO.
    internal (int Queued, bool Maintenance, Task NextTurn) ObserveQueuedWork()
    {
        VerifyOwner();
        lock (queueGate) return (work.Count, releaseHead is not null || closeRequested,
            (nextOwnerTurn ??= NewCompletion()).Task);
    }

    private void SignalOwnerTurn()
    {
        nextOwnerTurn?.TrySetResult(); // queueGate held; continuations are asynchronous.
        nextOwnerTurn = null;
    }
    internal TimeProvider Clock => clock;
    internal ResourceContextOptions Options => options;
    internal TimeSpan ElapsedSinceCreation { get { VerifyOwner(); return clock.GetElapsedTime(clockOrigin); } }
    internal NativeClipboardService Clipboard { get; }
    internal uint RenderCellsMax => options.RenderCellsMax;
    internal unsafe ot_context* Pointer
    {
        get { VerifyOwner(); ObjectDisposedException.ThrowIf(IsNativeDestroyed, this); return (ot_context*)pointer; }
    }
    private static TaskCompletionSource NewCompletion() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal NativeOwnerState(ResourceContextOptions options, TimeProvider clock)
    {
        this.options = options; this.clock = clock; clockOrigin = clock.GetTimestamp();
        ArgumentNullException.ThrowIfNull(options.Clipboard);
        Clipboard = new(this, options.Clipboard, options.Clipboard.Validate());
        // Method group target is the independent state, NEVER a public facade closure.
        thread = new(ThreadMain) { IsBackground = true, Name = "OpenTUI Context owner" };
    }

    internal void Start()
    {
        // A captured caller ExecutionContext can root an AsyncLocal holder that later points
        // back at the facade graph, even though the thread target itself is state-only.
        thread.UnsafeStart();
        started.Task.GetAwaiter().GetResult();
    }

    private unsafe void CreateNative()
    {
        NativeRuntime.EnsureLoaded();
        ot_context_options nativeOptions = ot_context_options.Init();
        nativeOptions.object_capacity = options.ObjectCapacity;
        nativeOptions.render_cells_max = options.RenderCellsMax;
        ot_context* result = null;
        int status = Native.ot_context_create(&nativeOptions, &result);
        // No error query exists on a failed create. Native guarantees a NULL result.
        if (status != OT_OK) throw Error(status, "ot_context_create", query: false);
        pointer = (nint)result;
    }

    private void ThreadMain()
    {
        Current = this;
        OwnerManagedThreadId = Environment.CurrentManagedThreadId;
        try
        {
            try
            {
                CreateNative();
                lock (queueGate) phase = NativeOwnerPhase.Active;
                started.TrySetResult();
            }
            catch (Exception error) { started.TrySetException(error); return; }

            while (!IsNativeDestroyed)
            {
                IWork? next = null;
                NativeReleaseRecord? release = null;
                bool close = false;
                lock (queueGate)
                {
                    while (work.Count == 0 && releaseHead is null && !closeRequested)
                        Monitor.Wait(queueGate);
                    // Drain every atomically admitted work item before attempting destruction.
                    if (work.Count != 0) next = work.Dequeue();
                    else if (releaseHead is not null)
                    {
                        release = releaseHead; releaseHead = release.Next;
                        if (releaseHead is null) releaseTail = null;
                        release.Next = null; release.Queued = false;
                    }
                    else { close = closeRequested; closeRequested = false; }
                    SignalOwnerTurn();
                }
                if (next is not null) { next.Run(this); next = null; }
                else if (release is not null)
                {
                    TryRelease(release);
                    release = null;
                    if (phase is NativeOwnerPhase.Closing or NativeOwnerPhase.Blocked) WakeClose();
                }
                else if (close)
                {
                    try { AttemptClose(); }
                    catch (Exception error)
                    {
                        // A managed cleanup/controller failure must not strand waiters or abandon
                        // a still-live pointer on a dead OS thread. Keep the control seam reusable.
                        if (pointer != 0) phase = NativeOwnerPhase.Blocked;
                        PublishCloseResult(error, retryableBusy: false);
                    }
                }
            }
        }
        finally
        {
            timer?.Dispose(); timer = null;
            lock (queueGate)
            {
                SignalOwnerTurn();
                // Control work can race a successful destroy; settle it without touching native.
                while (work.TryDequeue(out IWork? pending)) pending.Reject(new ObjectDisposedException(nameof(ResourceContext)));
                phase = NativeOwnerPhase.ThreadExited;
            }
            Current = null;
            exited.TrySetResult();
        }
    }

    private interface IWork
    {
        void Run(NativeOwnerState owner);
        void Reject(Exception error);
    }
    private sealed class Work<T>(NativeOperation operation, Func<NativeOwnerState, T> action, bool control) : IWork
    {
        private Func<NativeOwnerState, T>? action = action;
        internal readonly TaskCompletionSource<T> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Run(NativeOwnerState owner)
        {
            try { Completion.TrySetResult(owner.Boundary(operation, action!, control)); }
            catch (Exception error) { Completion.TrySetException(error); }
            finally { action = null; } // An idle thread's last stack local cannot root an application graph.
        }
        public void Reject(Exception error) { action = null; Completion.TrySetException(error); }
    }

    internal T Invoke<T>(NativeOperation operation, Func<NativeOwnerState, T> action, bool control = false)
    {
        if (CheckAccess) { CheckAdmission(control); return Boundary(operation, action, control); }
        if (Current is not null || NativeRuntime.InStandaloneLayoutCallback)
            throw new InvalidOperationException("Synchronous cross-owner dispatch is forbidden. Coordinate asynchronously with copied data.");
        return InvokeAsync(operation, action, control).GetAwaiter().GetResult();
    }

    internal Task<T> InvokeAsync<T>(NativeOperation operation, Func<NativeOwnerState, T> action, bool control = false, bool defer = false)
    {
        NativeRuntime.VerifyOutsideStandaloneLayoutCallback();
        if (CheckAccess && !defer)
        {
            try { CheckAdmission(control); return Task.FromResult(Boundary(operation, action, control)); }
            catch (Exception error) { return Task.FromException<T>(error); }
        }
        Work<T> item = new(operation, action, control);
        lock (queueGate)
        {
            CheckAdmission(control);
            work.Enqueue(item); // Admission and enqueue are one atomic action, not a liveness snapshot.
            Monitor.Pulse(queueGate);
        }
        return item.Completion.Task;
    }

    private void CheckAdmission(bool control)
    {
        bool alreadyAdmitted = CheckAccess && boundaryDepth > 0 && ordinaryAdmitted;
        ObjectDisposedException.ThrowIf(IsNativeDestroyed || (!control && !alreadyAdmitted && phase != NativeOwnerPhase.Active), typeof(ResourceContext));
    }

    private T Boundary<T>(NativeOperation operation, Func<NativeOwnerState, T> action, bool control = false)
    {
        VerifyOperation(operation);
        bool outer = boundaryDepth++ == 0;
        if (outer) ordinaryAdmitted = !control;
        T result = default!;
        Exception? primary = null;
        try { result = action(this); }
        catch (Exception error) { primary = error; }
        finally { boundaryDepth--; if (outer) ordinaryAdmitted = false; }
        if (outer && callbackErrors is { Count: > 0 } captured)
        {
            callbackErrors = null;
            if (primary is null && captured.Count == 1) captured[0].Throw();
            List<Exception> failures = new();
            if (primary is not null) failures.Add(primary);
            failures.AddRange(captured.Select(e => e.SourceException));
            throw new AggregateException(failures);
        }
        if (primary is not null) ExceptionDispatchInfo.Capture(primary).Throw();
        return result;
    }

    internal void VerifyOwner()
    {
        if (!CheckAccess) throw Error(OT_WRONG_THREAD, "managed owner check", query: false);
    }

    internal void VerifyOperation(NativeOperation operation)
    {
        VerifyOwner();
        ObjectDisposedException.ThrowIf(IsNativeDestroyed, this);
        if (callbackPhase == NativeCallbackPhase.None) return;
        // MeasurementRead is an explicit allowlist designation, not arbitrary native getters.
        if (callbackPhase == NativeCallbackPhase.Measure && operation == NativeOperation.MeasurementRead) return;
        if (callbackPhase == NativeCallbackPhase.Record && operation is NativeOperation.MeasurementRead or NativeOperation.RequestRender) return;
        throw new InvalidOperationException($"{operation} is forbidden in a {callbackPhase} callback. No flush, release, drain or mutation is allowed.");
    }

    internal bool InMeasurementCallback => callbackPhase == NativeCallbackPhase.Measure;
    internal bool InRecording => callbackPhase == NativeCallbackPhase.Record;
    // Only during the final diagnostic frame. The native measurement callback returns
    // its initialized NaNs, so Yoga uses its fallback and retries a later normal solve.
    internal bool SuppressMeasurementCallbacks { get; set; }

    internal T? FindRetirement<T>(ot_handle handle) where T : NativeRetirementState =>
        ledger.TryGetValue(IdentityOf(handle), out NativeReleaseRecord? record) &&
        record.Retirement is { } weak && weak.TryGetTarget(out NativeRetirementState? state) ? state as T : null;

    internal NativeReleaseRecord SceneNodeRecord(ot_handle handle)
    {
        VerifyOwner();
        if (ledger.TryGetValue(IdentityOf(handle), out var record) && record.Kind == NativeResourceKind.SceneNode)
            return record;
        throw new InvalidOperationException("Scene view binding requires a registered scene node.");
    }

    internal void FlushSceneProperties()
    {
        VerifyOperation(NativeOperation.Measurement);
        foreach (NativeSessionShutdown session in sessions) session.Driver?.FlushSceneProperties();
    }

    // Native may return a valid fallback/draft despite a failed managed provider. Do not
    // publish it or proceed to commit just because an outer owner dispatch is still active.
    internal void ThrowCallbackErrors()
    {
        if (callbackErrors is not { Count: > 0 } captured) return;
        callbackErrors = null;
        if (captured.Count == 1) captured[0].Throw();
        throw new AggregateException(captured.Select(error => error.SourceException));
    }

    internal CallbackScope EnterCallback(NativeCallbackPhase phase)
    {
        VerifyOwner();
        if (callbackPhase != NativeCallbackPhase.None) throw new InvalidOperationException("Nested native callback phase.");
        callbackPhase = phase;
        return new(this);
    }
    internal readonly struct CallbackScope(NativeOwnerState owner) : IDisposable
    {
        public void Dispose() => owner.callbackPhase = NativeCallbackPhase.None;
    }
    internal void CaptureCallbackException(Exception error)
    {
        VerifyOwner();
        (callbackErrors ??= new()).Add(ExceptionDispatchInfo.Capture(error));
    }

    internal unsafe NativeException Error(int status, string operation, ot_handle? handle = null, bool query = true)
    {
        int? queryStatus = null;
        NativeErrorRecord? copied = null;
        // Wrong-thread calls do NOT update last_error. Never misattribute an older record to them.
        // Restricted callbacks do not perform any error/diagnostic query.
        if (query && CheckAccess && pointer != 0 && !IsNativeDestroyed && status != OT_WRONG_THREAD && callbackPhase == NativeCallbackPhase.None)
        {
            ot_context_error record = ot_context_error.Init();
            queryStatus = Native.ot_context_get_last_error((ot_context*)pointer, &record);
            if (queryStatus == OT_OK) copied = new(record.struct_size, record.abi_version, record.status, record.reserved);
        }
        NativeResourceIdentity? identity = handle is { } value ? new(value.context_id, value.slot, value.generation) : null;
        NativeErrorInfo info = new(status, operation, identity, OwnerManagedThreadId, Environment.CurrentManagedThreadId, queryStatus, copied);
        return status switch
        {
            OT_WRONG_THREAD => new NativeThreadAccessException(info),
            OT_STALE_HANDLE => new NativeHandleException(info, NativeHandleFailure.Stale),
            OT_WRONG_KIND => new NativeHandleException(info, NativeHandleFailure.WrongKind),
            OT_WRONG_CONTEXT => new NativeHandleException(info, NativeHandleFailure.WrongContext),
            OT_WRONG_SESSION => new NativeHandleException(info, NativeHandleFailure.WrongSession),
            OT_CONTEXT_BUSY => new NativeContextBusyException(info, CheckAccess ? Blockers() : [new("Unknown native blocker")]),
            OT_AUDIO_DECODE_FAILED => new NativeAudioException(info, NativeAudioFailure.Decode),
            OT_AUDIO_DEVICE_FAILED => new NativeAudioException(info, NativeAudioFailure.Device),
            _ => new NativeException(info),
        };
    }

    internal void Check(int status, string operation, ot_handle? handle = null)
    {
        if (status != OT_OK) throw Error(status, operation, handle);
    }

    internal unsafe void EnsureEditObserver()
    {
        VerifyOperation(NativeOperation.Mutation);
        if (editObserverInstalled) return;
        Check(Native.ot_context_set_edit_event_callback(Pointer, &ObserveEdit), "ot_context_set_edit_event_callback");
        editObserverInstalled = true;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ObserveEdit(ulong context, uint slot, uint generation, uint kind)
    {
        NativeOwnerState? owner = Current;
        if (owner?.editCapture is not { } capture || capture.Failure is not null) return;
        try
        {
            using var phase = owner.EnterCallback(NativeCallbackPhase.EditObserver);
            if (capture.Identity != new NativeResourceIdentity(context, slot, generation))
                throw new InvalidDataException("Native edit event did not name the active edit buffer.");
            (capture.Events ??= []).Add(kind);
        }
        catch (Exception error) { capture.Failure = error; }
    }

    // Clear the capture before any application delivery, including on rejection or reentry.
    internal T RunEditMutation<T>(ot_handle document, Func<T> mutate, Action<List<uint>?, bool> publish)
    {
        VerifyOperation(NativeOperation.Mutation);
        if (editCapture is not null) throw new InvalidOperationException("Nested native edit mutation.");
        EditCapture capture = new(document);
        T result = default!;
        Exception? primary = null;
        editCapture = capture;
        try { result = mutate(); }
        catch (Exception error) { primary = error; }
        finally { editCapture = null; }

        Exception? secondary = capture.Failure;
        try { publish(secondary is null ? capture.Events : null, primary is null && secondary is null); }
        catch (Exception error) { secondary = secondary is null ? error : new AggregateException(secondary, error); }
        if (primary is not null && secondary is not null) throw new AggregateException(primary, secondary);
        if ((primary ?? secondary) is { } failure) ExceptionDispatchInfo.Capture(failure).Throw();
        return result;
    }

    internal void ValidateRegistration(NativeResourceKind kind, ot_handle? owningSession, ot_handle? owningDocument)
    {
        if ((kind == NativeResourceKind.SceneNode) != owningSession.HasValue || owningSession is { context_id: 0 })
            throw new ArgumentException("Scene-node registrations require their exact owning Session; other resource kinds must not declare this ownership edge.", nameof(owningSession));
        if ((kind is NativeResourceKind.TextView or NativeResourceKind.EditorView) != owningDocument.HasValue)
            throw new ArgumentException("View registrations require their exact owning document.", nameof(owningDocument));
        if (owningDocument is { } document &&
            (!ledger.TryGetValue(IdentityOf(document), out NativeReleaseRecord? parent) ||
             parent.Kind != (kind == NativeResourceKind.TextView ? NativeResourceKind.TextBuffer : NativeResourceKind.EditBuffer)))
            throw new ArgumentException("The view must name a registered document of the corresponding kind.", nameof(owningDocument));
    }

    private static NativeResourceIdentity IdentityOf(ot_handle handle) => new(handle.context_id, handle.slot, handle.generation);

    internal NativeReleaseRecord Register(ot_handle handle, NativeResourceKind kind, ot_handle? owningSession = null, ot_handle? owningDocument = null)
    {
        VerifyOperation(NativeOperation.Mutation);
        ValidateRegistration(kind, owningSession, owningDocument);
        if (handle.context_id == 0) throw new InvalidDataException("Native returned an invalid resource identity.");
        if (owningSession is { } parent && parent.context_id != handle.context_id)
            throw Error(OT_WRONG_CONTEXT, "managed scene ownership registration", parent, query: false);
        if (owningDocument is { } document && document.context_id != handle.context_id)
            throw Error(OT_WRONG_CONTEXT, "managed view ownership registration", document, query: false);
        NativeReleaseRecord record = new(handle, kind, owningSession is { } session ? IdentityOf(session) : null);
        NativeReleaseRecord? owner = owningDocument is { } text ? ledger[IdentityOf(text)] : null;
        ledger.Add(record.Identity, record);
        if (owner is not null)
        {
            record.Document = owner;
            record.NextView = owner.FirstView;
            if (record.NextView is { } next) next.PreviousView = record;
            owner.FirstView = record;
        }
        return record;
    }

    internal void DisposeResource(NativeReleaseRecord record)
    {
        if (CheckAccess)
        {
            if (record.Retired || IsNativeDestroyed) return;
            VerifyOperation(NativeOperation.Release); // Reject BEFORE claiming the obligation.
            Interlocked.Exchange(ref record.Requested, 1);
            ReleaseNow(record);
            return;
        }
        if (Current is not null || NativeRuntime.InStandaloneLayoutCallback) throw new InvalidOperationException("Synchronous cross-owner release is forbidden.");
        if (record.Retired || IsNativeDestroyed) return;
        Task attempt;
        lock (queueGate)
        {
            if (record.Retired || IsNativeDestroyed) return;
            if (record.Completion.Task.IsFaulted) record.Completion = NewCompletion();
            PostRelease(record);
            attempt = record.Completion.Task;
        }
        // The first release attempt completes this task, even if BUSY. The ledger retains retry duty.
        attempt.GetAwaiter().GetResult();
    }

    internal void PostRelease(NativeReleaseRecord record)
    {
        Interlocked.Exchange(ref record.Requested, 1);
        lock (queueGate)
        {
            if (record.Retired || IsNativeDestroyed || record.Queued) return;
            record.Queued = true;
            if (releaseTail is null) releaseHead = record;
            else releaseTail.Next = record;
            releaseTail = record;
            Monitor.Pulse(queueGate); // Monitor has no disposable wake handle for late finalizers to race.
        }
    }

    private void TryRelease(NativeReleaseRecord record)
    {
        try { ReleaseNow(record); record.Completion.TrySetResult(); }
        catch (Exception error) { record.Failure = error; record.Completion.TrySetException(error); }
    }

    internal void ReleaseNow(NativeReleaseRecord record)
    {
        VerifyOperation(NativeOperation.Release);
        if (record.Retired) return; // ONLY proven retired identities may suppress late release.
        Interlocked.Exchange(ref record.Requested, 1);
        ReleaseUnregistered(record.Handle, record.Kind);
        Retire(record);
    }

    // A recording intent owns no release obligation unless native accepts this exact identity.
    // Do not claim Requested on failure, or erase a concurrent independently posted release.
    internal void ReleaseRecordingTarget(NativeReleaseRecord record, bool coalesceBufferRelease = false)
    {
        VerifyOperation(NativeOperation.Release);
        if (record.Kind is not (NativeResourceKind.SceneNode or NativeResourceKind.Buffer))
            throw new InvalidOperationException("Not a recording retirement target.");
        if (coalesceBufferRelease && record.Kind != NativeResourceKind.Buffer)
            throw new InvalidOperationException("Only an owned buffer release can coalesce with the mailbox.");
        if (coalesceBufferRelease && record.Retired) return; // Proven native acceptance, not just Requested.
        ObjectDisposedException.ThrowIf(record.Retired || (!coalesceBufferRelease && Volatile.Read(ref record.Requested) != 0), typeof(NativeRegistration));
        ReleaseUnregistered(record.Handle, record.Kind);
        Retire(record);
    }

    internal unsafe void ReleaseUnregistered(ot_handle handle, NativeResourceKind kind)
    {
        if (kind == NativeResourceKind.Session)
            foreach (NativeSessionShutdown session in sessions)
                if (session.Matches(handle) && session.HasOutstandingTransport)
                    throw Error(OT_CONTEXT_BUSY, "Session has accepted host transport work", handle, query: false);
        int status = kind switch
        {
            NativeResourceKind.Buffer => Native.ot_buffer_destroy(Pointer, &handle),
            NativeResourceKind.BufferLease => Native.ot_buffer_lease_release(Pointer, &handle),
            NativeResourceKind.EditBuffer => Native.ot_edit_buffer_destroy(Pointer, &handle),
            NativeResourceKind.TextBuffer => Native.ot_text_buffer_destroy(Pointer, &handle),
            NativeResourceKind.TextView => Native.ot_text_buffer_view_destroy(Pointer, &handle),
            NativeResourceKind.EditorView => Native.ot_editor_view_destroy(Pointer, &handle),
            NativeResourceKind.SyntaxStyle => Native.ot_syntax_style_destroy(Pointer, &handle),
            NativeResourceKind.Session => Native.ot_session_destroy(Pointer, &handle),
            NativeResourceKind.SceneNode => Native.ot_scene_destroy_node(Pointer, &handle),
            NativeResourceKind.Image => Native.ot_image_destroy(Pointer, &handle),
            NativeResourceKind.ImageLease => Native.ot_image_pixels_release(Pointer, &handle),
            NativeResourceKind.EncodedUnicode => Native.ot_unicode_destroy(Pointer, &handle),
            NativeResourceKind.AudioEngine => Native.ot_audio_destroy(Pointer, &handle),
            NativeResourceKind.EmbeddedTerminal => Native.ot_embedded_terminal_destroy(Pointer, &handle),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        Check(status, "release " + kind, handle);
    }

    private void Retire(NativeReleaseRecord record)
    {
        if (record.Kind == NativeResourceKind.Session) RetireSessionNodes(record.Identity);
        // Native has already destroyed exactly these dependent views. No allocation or
        // native release after successful document destruction, including mailbox races.
        while (record.FirstView is { } child) Retire(child);
        if (record.Retirement is { } weak && weak.TryGetTarget(out NativeRetirementState? lifetime)) lifetime.Retire();
        record.Retirement = null;
        // Publish retirement after managed cleanup, and before severing the document link.
        // An off-owner subscriber must not see a live view with no pending parent release.
        record.Retired = true; record.Failure = null;
        if (record.Document is { } document)
        {
            if (record.PreviousView is { } previous) previous.NextView = record.NextView;
            else document.FirstView = record.NextView;
            if (record.NextView is { } next) next.PreviousView = record.PreviousView;
            record.Document = record.PreviousView = record.NextView = null;
        }
        ledger.Remove(record.Identity);
        if (record.Kind == NativeResourceKind.Session)
            foreach (NativeSessionShutdown session in sessions)
                if (session.Matches(record.Handle)) session.MarkDestroyed();
        record.Completion.TrySetResult();
    }

    internal void RetireTransferredImage(ot_handle handle)
    {
        VerifyOwner();
        // Only after ot_image_take_pixels succeeds; the old handle no longer exists in native.
        Retire(ledger[IdentityOf(handle)]);
    }

    private void RetireSessionNodes(NativeResourceIdentity session)
    {
        // Successful native Session destruction owns ALL its scene nodes, detached nodes included.
        // No lease, document, view, buffer or another Session's node is covered by that contract.
        foreach (NativeReleaseRecord child in ledger.Values.Where(record =>
            record.Kind == NativeResourceKind.SceneNode && record.OwningSession == session).ToArray()) Retire(child);
    }

    internal void RetireSession(ot_handle handle)
    {
        VerifyOwner();
        NativeResourceIdentity identity = new(handle.context_id, handle.slot, handle.generation);
        if (ledger.TryGetValue(identity, out NativeReleaseRecord? record))
        {
            if (record.Kind != NativeResourceKind.Session) throw new InvalidDataException("Session retirement requires a Session registration.");
            Retire(record);
        }
        else
        {
            // The state-only shutdown seam also supports raw, unwrapped Sessions.
            RetireSessionNodes(identity);
            foreach (NativeSessionShutdown session in sessions)
                if (session.Matches(handle)) session.MarkDestroyed();
        }
    }

    private IReadOnlyList<NativeContextBlocker> Blockers()
    {
        List<NativeContextBlocker> blockers = new();
        foreach (NativeReleaseRecord record in ledger.Values)
            if (!record.Retired && record.Kind is NativeResourceKind.BufferLease or NativeResourceKind.ImageLease)
                blockers.Add(new("Unreleased checked storage lease", record.Identity));
        foreach (NativeSessionShutdown session in sessions) session.Describe(blockers);
        if (Clipboard.IsCreated) blockers.Add(new("Clipboard service shutdown may still be pending"));
        if (blockers.Count == 0) blockers.Add(new("Unknown native blocker (native has no blocker enumeration API)"));
        return blockers;
    }

    internal void RegisterSession(NativeSessionShutdown session) { VerifyOperation(NativeOperation.Mutation); sessions.Add(session); }
    internal ulong NowNanoseconds
    {
        get => checked((ulong)ElapsedSinceCreation.Ticks * 100UL);
    }

    private (Task Attempt, Task Completion) BeginClose()
    {
        if (CheckAccess) throw new InvalidOperationException("The owner cannot synchronously join or await its own shutdown. Request shutdown from a non-owner caller.");
        if (Current is not null || NativeRuntime.InStandaloneLayoutCallback) throw new InvalidOperationException("Cross-owner close is forbidden.");
        lock (queueGate)
        {
            if (IsNativeDestroyed) return (Task.CompletedTask, exited.Task);
            phase = NativeOwnerPhase.Closing;
            // BUSY completes an immediate attempt, NOT the ongoing close generation. A non-BUSY
            // failure permanently faults its generation; an explicit retry starts a fresh one.
            if (closeCompletion is null || closeCompletion.Task.IsCompleted) closeCompletion = NewCompletion();
            if (closeAttempt is null || closeAttempt.Task.IsCompleted) closeAttempt = NewCompletion();
            closeRequested = true;
            Monitor.Pulse(queueGate);
            return (closeAttempt.Task, closeCompletion.Task);
        }
    }

    internal void Close()
    {
        BeginClose().Attempt.GetAwaiter().GetResult();
        exited.Task.GetAwaiter().GetResult();
        thread.Join();
    }

    internal async Task CloseAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (timeout < TimeSpan.Zero || timeout.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(nameof(timeout), "Shutdown waits must be bounded and fit the runtime's one-shot timer range.");
        long start = clock.GetTimestamp();
        var request = BeginClose();
        try { await request.Attempt.WaitAsync(timeout, clock, cancellationToken).ConfigureAwait(false); }
        catch (NativeContextBusyException) { /* A busy pointer remains owned. Wait for progress, not polling. */ }
        TimeSpan remaining = timeout - clock.GetElapsedTime(start);
        await request.Completion.WaitAsync(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, clock, cancellationToken).ConfigureAwait(false);
        remaining = timeout - clock.GetElapsedTime(start);
        await exited.Task.WaitAsync(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, clock, cancellationToken).ConfigureAwait(false);
        thread.Join();
    }

    internal void Abandon()
    {
        lock (queueGate)
        {
            if (phase != NativeOwnerPhase.Active) return;
            phase = NativeOwnerPhase.Closing;
            closeRequested = true;
            Monitor.Pulse(queueGate);
        }
    }

    internal void WakeClose()
    {
        lock (queueGate)
        {
            if (phase is not (NativeOwnerPhase.Closing or NativeOwnerPhase.Blocked)) return;
            if (closeCompletion?.Task.IsFaulted == true) return; // A non-BUSY failure requires an explicit new close generation.
            closeRequested = true;
            Monitor.Pulse(queueGate);
        }
    }

    internal void ReportCloseFailure(Exception failure)
    {
        VerifyOwner();
        lock (queueGate)
        {
            if (phase is not (NativeOwnerPhase.Closing or NativeOwnerPhase.Blocked)) return;
            phase = NativeOwnerPhase.Blocked;
        }
        // Publish on THIS owner turn, before an admitted recovery/cancel can clear the
        // Session failure. Existing close generations must never become success afterward.
        PublishCloseResult(failure, retryableBusy: false);
    }

    private void Schedule(TimeSpan due)
    {
        timer ??= clock.CreateTimer(static state => ((NativeOwnerState)state!).WakeClose(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        timer.Change(due, Timeout.InfiniteTimeSpan);
    }

    private unsafe void AttemptClose()
    {
        List<Exception> failures = new();
        TimeSpan? nextTurn = null;
        bool again = false;
        // Clipboard shutdown is independent of leases, Session restoration and host output.
        // The Context destroy call is admitted only when the service has retired its workers.
        try { Clipboard.AdvanceShutdown(); }
        catch (Exception error) { failures.Add(error); }
        // Each participant is state-only. No transport, user writer, implicit cancellation or output ACK.
        foreach (NativeSessionShutdown session in sessions)
        {
            try
            {
                NativeShutdownTurn turn = session.Advance(this, NowNanoseconds);
                again |= turn.Again;
                if (turn.Delay is { } delay && (nextTurn is null || delay < nextTurn)) nextTurn = delay;
            }
            catch (Exception error) { failures.Add(error); }
        }
        // Independent releases always get an attempt, even when another release fails.
        foreach (NativeReleaseRecord record in ledger.Values.ToArray())
            if (record.Requested != 0)
                try { ReleaseNow(record); } catch (Exception error) { record.Failure = error; failures.Add(error); }

        // A cancelled Session can be natively destroyable while an accepted host write is
        // still returning. Its eventual completion must run before this pointer is freed.
        bool hostOutputPending = sessions.Any(session => session.HasOutstandingTransport);
        string? blocker = hostOutputPending ? "Context close awaits accepted host transport work"
            : Clipboard.IsCreated ? "Context close awaits clipboard service shutdown" : null;
        int status = blocker is not null ? OT_CONTEXT_BUSY : Native.ot_context_destroy(Pointer);
        if (status == OT_OK)
        {
            // Never query last_error or call any native function with this pointer again.
            pointer = 0;
            lock (queueGate) phase = NativeOwnerPhase.NativeDestroyed;
            foreach (NativeReleaseRecord record in ledger.Values.ToArray()) Retire(record);
            sessions.Clear();
            lock (queueGate) { releaseHead = releaseTail = null; }
        }
        else
        {
            // A managed host obligation is not a native call/last-error record. Do not attach
            // an unrelated previous native error to this deliberately earlier close barrier.
            failures.Add(Error(status, blocker ?? "ot_context_destroy", query: blocker is null));
            lock (queueGate) phase = NativeOwnerPhase.Blocked;
        }
        bool retryableBusy = status == OT_CONTEXT_BUSY && failures.All(error => error is NativeContextBusyException);
        Exception? failure = null;
        if (retryableBusy && failures.Count > 1)
        {
            // Several independent busy releases plus a busy Context are still a retryable close,
            // not a fatal AggregateException. Preserve EVERY owned error record in the inner aggregate.
            NativeContextBusyException contextBusy = (NativeContextBusyException)failures[^1];
            failure = new NativeContextBusyException(contextBusy.Error, contextBusy.Blockers, new AggregateException(failures));
        }
        else if (failures.Count != 0) failure = failures.Count == 1 ? failures[0] : new AggregateException(failures);
        PublishCloseResult(failure, retryableBusy);
        if (!IsNativeDestroyed && (failure is null || retryableBusy))
        {
            if (again) WakeClose(); // One bounded turn, back through the FIFO; never a recursive pump.
            else if (nextTurn is { } delay) Schedule(delay);
        }
    }

    private void PublishCloseResult(Exception? failure, bool retryableBusy)
    {
        if (failure is not null && !retryableBusy) timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        lock (queueGate)
        {
            if (failure is null)
            {
                closeAttempt?.TrySetResult();
                closeCompletion?.TrySetResult();
            }
            else
            {
                closeAttempt?.TrySetException(failure);
                if (!retryableBusy)
                {
                    closeRequested = false;
                    closeCompletion?.TrySetException(failure);
                }
            }
        }
    }
}
