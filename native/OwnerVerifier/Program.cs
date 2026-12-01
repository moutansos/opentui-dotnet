using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Bbt.OpenTui;
using Bbt.OpenTui.Interop;
using static Bbt.OpenTui.Interop.NativeConstants;

internal static class Program
{
    private static int assertions;
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(15);
    private static int Main(string[] args)
    {
        try
        {
            GeneratedLayoutChecks.Verify();
            if (args.Length != 0)
            {
                Action regression = args.Single() switch
                {
                    "ambient-context" => AmbientContextLifetime,
                    "late-close-failure" => LaterAsyncCloseFailure,
                    "session-children" => SessionChildRetirement,
                    _ => throw new ArgumentException("Unknown focused regression."),
                };
                regression();
                Console.WriteLine($"Focused regression passed: {args[0]} ({assertions} assertions).");
                return 0;
            }
            Basics();
            AdmissionAndReleaseRaces();
            IdentityAndErrors();
            PublicationCleanupFailures();
            MultipleBusyReleases();
            UnexpectedStaleRelease();
            LeasesAndClose();
            CallbacksConcurrencyAndDiagnostics();
            EditAndWriterCallbacks();
            SessionShutdown();
            ClipboardShutdown();
            Finalizers();
            AmbientContextLifetime();
            LaterAsyncCloseFailure();
            SessionChildRetirement();
            Console.WriteLine($"Owner verifier passed: {assertions} assertions (real native, exact production owner layer; NOT package compatibility).");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static void Check(bool value, string name)
    {
        if (!value) throw new InvalidDataException(name);
        Interlocked.Increment(ref assertions);
    }
    private static T Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T error) { Interlocked.Increment(ref assertions); return error; }
        throw new InvalidDataException("Expected " + typeof(T).Name);
    }
    private static void Wait(Task task) => task.WaitAsync(Guard).GetAwaiter().GetResult();

    // Tiny test consumers of the production resource/factory/dispatcher, NOT a second owner implementation.
    private sealed class Probe : NativeResource
    {
        private readonly NativeReleaseRecord record;
        internal Probe(ResourceContext owner, NativeRegistration registration) : base(owner, registration) => record = registration.Record;
        internal NativeReleaseRecord Record => record;
        internal void SameContext(Probe other) => RequireSameContext(other);
        internal ot_handle Identity => Use(NativeOperation.Read, (_, handle) => handle);
        internal static unsafe Probe Buffer(ResourceContext owner) => owner.Native.CreateResource(NativeResourceKind.Buffer,
            static (ot_context* context, ot_handle* result) =>
            {
                ot_buffer_options options = ot_buffer_options.Init();
                options.width = 3; options.height = 2; options.width_method = OT_WIDTH_METHOD_UNICODE;
                return Native.ot_buffer_create(context, &options, result);
            }, registration => new Probe(owner, registration));
        internal static unsafe Probe Session(ResourceContext owner) => owner.Native.CreateResource(NativeResourceKind.Session,
            static (ot_context* context, ot_handle* result) =>
            {
                ot_session_options options = ot_session_options.Init();
                options.chunk_size = 256; options.span_capacity = 32; options.max_bytes = 8192;
                return Native.ot_session_create(context, &options, result);
            }, registration => new Probe(owner, registration));
        internal static unsafe Probe Node(ResourceContext owner, ot_handle session, uint kind, uint number) =>
            owner.Native.CreateResource(NativeResourceKind.SceneNode, (ot_context* context, ot_handle* result) =>
            {
                ot_handle value = session;
                return Native.ot_scene_create_node(context, &value, kind, number, result);
            }, registration => new Probe(owner, registration), owningSession: session);
        internal static unsafe Probe Document(ResourceContext owner) => owner.Native.CreateResource(NativeResourceKind.TextBuffer,
            static (ot_context* context, ot_handle* result) =>
            {
                ot_edit_buffer_options options = ot_edit_buffer_options.Init(); options.width_method = OT_WIDTH_METHOD_UNICODE;
                return Native.ot_text_buffer_create(context, &options, result);
            }, registration => new Probe(owner, registration));
        internal unsafe Probe TextView() => Use(NativeOperation.Mutation, (_, document) =>
            ResourceContext.Native.CreateResource(NativeResourceKind.TextView, (ot_context* context, ot_handle* result) =>
            {
                ot_handle value = document;
                return Native.ot_text_buffer_view_create(context, &value, result);
            }, registration => new Probe(ResourceContext, registration), owningDocument: document));
        internal unsafe void Resize(uint width = 3, uint height = 2) => Use(NativeOperation.Mutation, (state, handle) =>
        {
            state.Check(Native.ot_buffer_resize(state.Pointer, &handle, width, height), "ot_buffer_resize", handle);
            return 0;
        });
        internal unsafe Probe Lease() => Use(NativeOperation.Mutation, (_, handle) =>
            ResourceContext.Native.CreateResource(NativeResourceKind.BufferLease, (ot_context* context, ot_handle* result) =>
            {
                ot_buffer_lease_snapshot snapshot = ot_buffer_lease_snapshot.Init();
                ot_handle value = handle;
                int status = Native.ot_buffer_acquire_lease(context, &value, &snapshot);
                if (status == OT_OK) *result = snapshot.lease;
                return status;
            }, registration => new Probe(ResourceContext, registration)));
        internal static unsafe Probe SessionLease(ResourceContext owner, ot_handle session) =>
            owner.Native.CreateResource(NativeResourceKind.BufferLease, (ot_context* context, ot_handle* result) =>
            {
                ot_handle value = session;
                ot_buffer_lease_snapshot snapshot = ot_buffer_lease_snapshot.Init();
                int status = Native.ot_session_acquire_buffer_lease(context, &value, OT_SESSION_BUFFER_CURRENT, &snapshot);
                if (status == OT_OK) *result = snapshot.lease;
                return status;
            }, registration => new Probe(owner, registration));
        internal unsafe void ValidateLease() => Use(NativeOperation.Read, (state, handle) =>
        {
            state.Check(Native.ot_buffer_lease_validate(state.Pointer, &handle), "lease validate", handle);
            return 0;
        });
    }

    private static unsafe void Basics()
    {
        Throws<ArgumentOutOfRangeException>(() => new ResourceContext(new() { ObjectCapacity = 0 }));
        Throws<ArgumentOutOfRangeException>(() => new ResourceContext(new() { RenderCellsMax = 0 }));
        // Real native startup failure, including completion of the worker instead of stranding a waiter.
        NativeOwnerState invalid = new(new() { ObjectCapacity = 0 }, TimeProvider.System);
        NativeException startup = Throws<NativeException>(invalid.Start);
        Check(startup.Error.Status == OT_INVALID_ARGUMENT && startup.Error.LastError is null, "create failure has no Context error record");
        Wait(invalid.ThreadExited);

        using ResourceContext owner = new(new() { ObjectCapacity = 1, RenderCellsMax = 1024 });
        Throws<ArgumentOutOfRangeException>(() => owner.CloseAsync(Timeout.InfiniteTimeSpan).AsTask().GetAwaiter().GetResult());
        Throws<ArgumentOutOfRangeException>(() => owner.CloseAsync(TimeSpan.MaxValue).AsTask().GetAwaiter().GetResult());
        NativeOwnerState state = owner.Native.State;
        Check(!owner.CheckAccess(), "setup caller is not the OS owner");
        owner.Invoke(() => Check(owner.CheckAccess() && state.OwnerManagedThreadId == Environment.CurrentManagedThreadId, "owner inline access"));
        int calls = 0;
        owner.Invoke(() => owner.Invoke(() => calls++));
        Check(calls == 1, "inline nested invocation");
        List<int> order = new();
        Task[] tasks = Enumerable.Range(0, 20).Select(i => owner.InvokeAsync(() => order.Add(i))).ToArray();
        Wait(Task.WhenAll(tasks));
        Check(order.SequenceEqual(Enumerable.Range(0, 20)), "FIFO admitted work");
        using Probe first = Probe.Buffer(owner);
        using Probe second = Probe.Buffer(owner);
        owner.Invoke(() =>
        {
            using Probe inline = Probe.Buffer(owner);
            inline.Dispose();
            Check(inline.Record.Retired, "owner-inline resource release when phase-legal");
        });
        Check(first.Identity.slot == 0 && first.Identity.context_id != 0 && second.Identity.slot != first.Identity.slot, "slot zero valid; initial capacity grows");
        first.Resize();
        Throws<NativeThreadAccessException>(state.VerifyOwner);
        owner.Invoke(() => Throws<InvalidOperationException>(owner.Dispose));
        using ResourceContext other = new();
        owner.Invoke(() => Throws<InvalidOperationException>(() => other.Invoke(() => { })));

        Probe race = Probe.Buffer(owner);
        Wait(Task.WhenAll(Enumerable.Range(0, 24).Select(_ => Task.Run(race.Dispose))));
        Check(race.Record.Retired, "concurrent double dispose retires once");
        Throws<ObjectDisposedException>(() => race.Resize());

        owner.Dispose();
        Check(state.Phase == NativeOwnerPhase.ThreadExited && first.Record.Retired && second.Record.Retired, "ordinary children bulk-invalidated on owner destroy");
        Throws<ObjectDisposedException>(() => first.Resize());
        first.Dispose(); second.Dispose(); owner.Dispose();
    }

    private static unsafe void IdentityAndErrors()
    {
        using ResourceContext owner = new();
        using ResourceContext other = new();
        Probe resource = Probe.Buffer(owner);
        ot_handle stale = resource.Identity;
        resource.Dispose();
        using Probe replacement = Probe.Buffer(owner);
        ot_handle current = replacement.Identity;
        Check(stale.slot == current.slot && stale.generation != current.generation, "destroy/reuse changes generation");
        NativeHandleException staleError = Throws<NativeHandleException>(() => owner.Native.Invoke(NativeOperation.Mutation, state =>
        {
            ot_handle handle = stale;
            state.Check(Native.ot_buffer_resize(state.Pointer, &handle, 1, 1), "stale resize", handle); return 0;
        }));
        Check(staleError.Failure == NativeHandleFailure.Stale && staleError.Error.LastError?.Status == OT_STALE_HANDLE && staleError.Error.ErrorQueryStatus == OT_OK, "copied direct/last status and identity");
        NativeHandleException wrongKind = Throws<NativeHandleException>(() => owner.Native.Invoke(NativeOperation.Mutation, state =>
        {
            ot_handle handle = current;
            state.Check(Native.ot_edit_buffer_destroy(state.Pointer, &handle), "wrong kind", handle); return 0;
        }));
        Check(wrongKind.Failure == NativeHandleFailure.WrongKind, "typed wrong kind");
        NativeHandleException cross = Throws<NativeHandleException>(() => other.Native.Invoke(NativeOperation.Mutation, state =>
        {
            ot_handle handle = current;
            state.Check(Native.ot_buffer_resize(state.Pointer, &handle, 1, 1), "cross Context", handle); return 0;
        }));
        Check(cross.Failure == NativeHandleFailure.WrongContext, "typed wrong Context");
        Scene scene = CreateScene(owner);
        Scene secondScene = CreateScene(owner);
        NativeHandleException wrongSession = Throws<NativeHandleException>(() => owner.Native.Invoke(NativeOperation.Mutation, state =>
        {
            ot_handle leaf = scene.Leaf, root = secondScene.Root;
            state.Check(Native.ot_scene_move_node(state.Pointer, &leaf, &root, 0), "wrong Session", leaf); return 0;
        }));
        Check(wrongSession.Failure == NativeHandleFailure.WrongSession, "typed wrong Session");
        // A deliberate raw wrong-thread call while the owner is idle, before disposal. No pointer is public.
        nint pointer = owner.Native.Invoke(NativeOperation.Control, state => (nint)state.Pointer);
        ot_handle raw = current;
        int status = Native.ot_buffer_resize((ot_context*)pointer, &raw, 1, 1);
        NativeThreadAccessException wrongThread = (NativeThreadAccessException)owner.Native.State.Error(status, "raw wrong-thread proof", current);
        Check(status == OT_WRONG_THREAD && wrongThread.Error.LastError is null && wrongThread.Error.ErrorQueryStatus is null, "wrong thread never borrows unrelated error");
        owner.Native.Invoke(NativeOperation.Control, state =>
        {
            ot_context_error error = ot_context_error.Init();
            state.Check(Native.ot_context_get_last_error(state.Pointer, &error), "last error proof");
            Check(error.status == OT_WRONG_SESSION, "raw wrong-thread call did not change prior last error"); return 0;
        });
        replacement.Resize();
        NativeException unknown = owner.Native.Invoke(NativeOperation.Control, state => state.Error(-12345, "unknown status"));
        Check(unknown.GetType() == typeof(NativeException) && unknown.Error.Status == -12345, "unknown native status preserved");

        InvalidOperationException publication = new("publication failed");
        NativeReleaseRecord? published = null;
        Throws<InvalidOperationException>(() => owner.Native.CreateResource<Probe>(NativeResourceKind.Buffer,
            static (ot_context* context, ot_handle* result) =>
            {
                ot_buffer_options options = ot_buffer_options.Init(); options.width = options.height = 1;
                return Native.ot_buffer_create(context, &options, result);
            }, registration => { published = registration.Record; throw publication; }));
        Check(published?.Retired == true, "failed publication immediately releases native object");
    }

    private static void AdmissionAndReleaseRaces()
    {
        using ResourceContext owner = new();
        using Probe resource = Probe.Buffer(owner);
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int accepted = 0;
        Task held = owner.InvokeAsync(() => { entered.TrySetResult(); Wait(resume.Task); resource.Resize(); accepted++; });
        Wait(entered.Task);
        Task[] admitted = Enumerable.Range(0, 16).Select(_ => owner.InvokeAsync(() => { resource.Resize(); accepted++; })).ToArray();
        Task close = owner.CloseAsync(Guard).AsTask(); // Closes admission synchronously, without waiting on held work.
        Throws<ObjectDisposedException>(() => owner.Invoke(() => { }));
        resume.TrySetResult();
        Wait(Task.WhenAll(admitted.Append(held).Append(close)));
        Check(accepted == 17 && resource.Record.Retired, "accepted whole operations and nested calls settle before destroy");
        Wait(Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(resource.Dispose))));

        for (int i = 0; i < 8; i++)
        {
            ResourceContext graph = new();
            Probe child = Probe.Buffer(graph);
            NativeOwnerState state = graph.Native.State;
            Task[] disposal = [Task.Run(child.Dispose), Task.Run(graph.Dispose)];
            Wait(Task.WhenAll(disposal));
            Check(child.Record.Retired && state.IsNativeDestroyed, "release/close publication race retires exactly once");
        }
    }

    private static unsafe void PublicationCleanupFailures()
    {
        using ResourceContext owner = new();
        InvalidOperationException primary = new("publication primary failure");
        NativeReleaseRecord? unpublished = null;
        AggregateException both = Throws<AggregateException>(() => owner.Native.CreateResource<Probe>(NativeResourceKind.Session,
            static (ot_context* context, ot_handle* result) =>
            {
                ot_session_options options = ot_session_options.Init(); options.chunk_size = 256; options.span_capacity = 32; options.max_bytes = 8192;
                return Native.ot_session_create(context, &options, result);
            }, registration =>
            {
                unpublished = registration.Record;
                owner.Native.Invoke(NativeOperation.Mutation, state =>
                {
                    ot_handle handle = registration.Record.Handle;
                    byte value = 42;
                    state.Check(Native.ot_session_write(state.Pointer, &handle, &value, 1), "unpublished pending output"); return 0;
                });
                throw primary;
            }));
        Check(ReferenceEquals(both.InnerExceptions[0], primary) && both.InnerExceptions[1] is NativeContextBusyException && unpublished is { Retired: false, Requested: 1 }, "real cleanup BUSY preserves publication primary and retry obligation");
        owner.Native.Control(state =>
        {
            ot_handle handle = unpublished!.Handle;
            state.Check(Native.ot_session_cancel(state.Pointer, &handle), "explicit test transport loss"); return 0;
        });
        owner.Dispose();
        Check(unpublished!.Retired, "failed publication cleanup eventually retires on owner");

        using ResourceContext retryOwner = new();
        Probe session = Probe.Session(retryOwner);
        ot_handle sessionId = session.Identity;
        retryOwner.Native.Invoke(NativeOperation.Mutation, state =>
        {
            ot_handle value = sessionId; byte data = 1;
            state.Check(Native.ot_session_write(state.Pointer, &value, &data, 1), "busy release setup"); return 0;
        });
        Throws<NativeContextBusyException>(session.Dispose);
        Check(!session.Record.Retired && session.Record.Requested != 0, "BUSY release is not marked successful");
        retryOwner.Native.Control(state => { DrainCopied(state, sessionId); return 0; });
        session.Dispose();
        Check(session.Record.Retired, "explicit release retries successfully after actual output delivery");
    }

    private static unsafe void MultipleBusyReleases()
    {
        using ResourceContext owner = new();
        Probe first = Probe.Session(owner), second = Probe.Session(owner);
        ot_handle a = first.Identity, b = second.Identity;
        owner.Native.Invoke(NativeOperation.Mutation, state =>
        {
            byte data = 42; ot_handle x = a, y = b;
            state.Check(Native.ot_session_write(state.Pointer, &x, &data, 1), "first pending release");
            state.Check(Native.ot_session_write(state.Pointer, &y, &data, 1), "second pending release"); return 0;
        });
        Throws<NativeContextBusyException>(first.Dispose);
        Throws<NativeContextBusyException>(second.Dispose);
        NativeContextBusyException busy = Throws<NativeContextBusyException>(owner.Dispose);
        Check(busy.InnerException is AggregateException related && related.InnerExceptions.Count == 3
            && related.InnerExceptions.All(error => error is NativeContextBusyException), "all independent BUSY releases retained inside a typed retryable Context report");
        Throws<TimeoutException>(() => owner.CloseAsync(TimeSpan.Zero).AsTask().GetAwaiter().GetResult());
        owner.Native.Control(state =>
        {
            ot_handle x = a, y = b;
            state.Check(Native.ot_session_cancel(state.Pointer, &x), "explicit first transport loss");
            state.Check(Native.ot_session_cancel(state.Pointer, &y), "explicit second transport loss");
            state.WakeClose(); return 0;
        });
        Wait(owner.Native.State.ThreadExited);
        Check(first.Record.Retired && second.Record.Retired, "independent releases retry after actual transport progress");
        first.Dispose(); second.Dispose();
    }

    private static unsafe void UnexpectedStaleRelease()
    {
        using ResourceContext owner = new();
        Probe resource = Probe.Buffer(owner);
        ot_handle handle = resource.Identity;
        owner.Native.Invoke(NativeOperation.Mutation, state =>
        {
            ot_handle value = handle;
            state.Check(Native.ot_buffer_destroy(state.Pointer, &value), "intentional external destroy"); return 0;
        });
        NativeHandleException stale = Throws<NativeHandleException>(resource.Dispose);
        Check(stale.Failure == NativeHandleFailure.Stale && !resource.Record.Retired, "unexpected stale release is NOT suppressed or marked successful");
        Throws<NativeHandleException>(owner.Dispose);
        Wait(owner.Native.State.ThreadExited);
        Check(resource.Record.Retired, "successful bulk destruction retires ledger even when cleanup reports an earlier failure");
        resource.Dispose(); owner.Dispose();
    }

    private static void LeasesAndClose()
    {
        ResourceContext owner = new();
        using Probe buffer = Probe.Buffer(owner);
        Probe lease = buffer.Lease();
        lease.ValidateLease();
        buffer.Resize(4, 3);
        NativeException stale = Throws<NativeException>(lease.ValidateLease);
        Check(stale.Error.Status == OT_STALE_LEASE, "stale lease still needs release");
        NativeContextBusyException busy = Throws<NativeContextBusyException>(owner.Dispose);
        Check(busy.Blockers.Any(b => b.Cause.Contains("lease")) && !owner.Native.State.IsNativeDestroyed, "lease BUSY retains pointer and known blocking cause");
        Throws<ObjectDisposedException>(() => buffer.Resize());
        Throws<TimeoutException>(() => owner.CloseAsync(TimeSpan.Zero).AsTask().GetAwaiter().GetResult());
        using CancellationTokenSource cancellation = new(); cancellation.Cancel();
        Throws<OperationCanceledException>(() => owner.CloseAsync(Guard, cancellation.Token).AsTask().GetAwaiter().GetResult());
        Check(!owner.Native.State.IsNativeDestroyed, "timeout/cancel does not free BUSY Context");
        lease.Dispose();
        Wait(owner.Native.State.ThreadExited);
        owner.Dispose(); lease.Dispose();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Resource, Task Release) AbandonChild(ResourceContext owner)
    {
        Probe resource = Probe.Buffer(owner);
        return (new(resource), resource.Record.Completion.Task);
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Owner, WeakReference Child, Task Exit) AbandonGraph()
    {
        ResourceContext owner = new();
        Probe resource = Probe.Buffer(owner);
        return (new(owner), new(resource), owner.Native.State.ThreadExited);
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Owner, WeakReference Child, Task Exit) AbandonLeasedGraph()
    {
        ResourceContext owner = new();
        Probe buffer = Probe.Buffer(owner);
        Probe lease = buffer.Lease();
        return (new(owner), new(lease), owner.Native.State.ThreadExited);
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Owner, Probe Child) RetainedOwner()
    {
        ResourceContext owner = new();
        return (new(owner), Probe.Buffer(owner));
    }
    private static void CollectUntil(Task completion)
    {
        for (int i = 0; i < 12 && !completion.IsCompleted; i++)
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            // Owner completion is the rendezvous; no sleep/GC timing assumptions.
            Thread.Yield();
        }
        Wait(completion);
    }
    private static void Finalizers()
    {
        using ResourceContext owner = new();
        var child = AbandonChild(owner);
        CollectUntil(child.Release);
        Check(!child.Resource.IsAlive, "abandoned child finalizer released on owner");
        var graph = AbandonGraph();
        CollectUntil(graph.Exit);
        Check(!graph.Owner.IsAlive && !graph.Child.IsAlive, "thread/last work/ledger do not root abandoned whole graph");
        var leased = AbandonLeasedGraph();
        CollectUntil(leased.Exit);
        Check(!leased.Owner.IsAlive && !leased.Child.IsAlive, "abandoned leased graph releases and exits despite finalizer order");
        var retained = RetainedOwner();
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        Check(retained.Owner.IsAlive && !retained.Child.ResourceContext.Native.State.IsNativeDestroyed, "live child strongly retains canonical facade");
        retained.Child.Dispose(); retained.Child.ResourceContext.Dispose();
        // Explicitly exercise BOTH mailbox orders; distinct from the actual GC/finalizer tests above.
        foreach (bool ownerFirst in new[] { false, true })
        {
            using ResourceContext ordered = new();
            Probe buffer = Probe.Buffer(ordered), lease = buffer.Lease();
            NativeOwnerState state = ordered.Native.State;
            if (ownerFirst) state.Abandon();
            state.PostRelease(lease.Record); state.PostRelease(buffer.Record);
            if (!ownerFirst) state.Abandon();
            Wait(state.ThreadExited);
            lease.Dispose(); buffer.Dispose();
            Check(lease.Record.Retired && buffer.Record.Retired, "owner/child finalizer mailbox order (controller seam)");
        }
    }

    private sealed class AmbientHolder
    {
        internal ResourceContext? Owner;
        internal Probe? Child;
    }
    private static readonly AsyncLocal<AmbientHolder?> ambient = new();
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Owner, WeakReference Holder, WeakReference Child, Task Exit, bool WorkerSawAmbient) AbandonAmbientGraph()
    {
        AmbientHolder holder = new();
        ambient.Value = holder;
        try
        {
            ResourceContext owner = new();
            bool sawAmbient = owner.Native.Invoke(NativeOperation.Read, static _ => ambient.Value is not null);
            Check(ReferenceEquals(ambient.Value, holder), "starting the owner does not alter caller ambient context");
            // Assignment AFTER thread startup reproduces the inherited ExecutionContext's mutable-holder root.
            holder.Owner = owner;
            holder.Child = Probe.Buffer(owner);
            return (new(owner), new(holder), new(holder.Child), owner.Native.State.ThreadExited, sawAmbient);
        }
        finally { ambient.Value = null; }
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CleanupAbandonedOwner(WeakReference reference)
    {
        if (reference.Target is ResourceContext owner) owner.Dispose();
    }
    private static void AmbientContextLifetime()
    {
        var graph = AbandonAmbientGraph();
        try
        {
            CollectUntil(graph.Exit);
            Check(!graph.WorkerSawAmbient, "owner startup does not inherit caller ExecutionContext/AsyncLocal values");
            Check(!graph.Owner.IsAlive && !graph.Holder.IsAlive && !graph.Child.IsAlive && graph.Exit.IsCompleted,
                "caller ambient holder, owner and child collect, and the real native owner exits");
        }
        finally { CleanupAbandonedOwner(graph.Owner); }
    }

    private static IEnumerable<NativeException> NativeFailures(Exception error)
    {
        if (error is NativeException native) yield return native;
        if (error is AggregateException aggregate)
            foreach (Exception inner in aggregate.InnerExceptions)
                foreach (NativeException failure in NativeFailures(inner)) yield return failure;
    }
    private static void CheckOutputFailure(Exception error, string name) => Check(NativeFailures(error).Any(failure =>
        failure.Error.Status == OT_OUTPUT_FAILED && failure.Error.Operation == "ot_session_pump" && failure.Error.LastError?.Status == OT_OUTPUT_FAILED), name);

    private static unsafe void LaterAsyncCloseFailure()
    {
        ResourceContext owner = new();
        Probe session = Probe.Session(owner);
        ot_handle handle = session.Identity;
        NativeSessionShutdown shutdown = new(handle) { CopiedOutputPending = true };
        ot_output_ticket ticket = default;
        Task firstTurn = owner.Native.Invoke(NativeOperation.Mutation, state =>
        {
            ot_handle value = handle; byte data = 42;
            state.Check(Native.ot_session_write(state.Pointer, &value, &data, 1), "late-failure queued output");
            ot_output_ticket copy = default;
            state.Check(Native.ot_session_read_output(state.Pointer, &value, &data, 1, &copy), "late-failure copied output");
            ticket = copy;
            state.RegisterSession(shutdown);
            return shutdown.NextProgress;
        });
        Task original = owner.CloseAsync(Guard).AsTask();
        Task concurrent = owner.CloseAsync(Guard).AsTask();
        try
        {
            Wait(firstTurn);
            Check(!original.IsCompleted && !owner.Native.State.IsNativeDestroyed, "initial output BUSY leaves async close pending and native owner alive");
            Task failedTurn = owner.Native.Control(state =>
            {
                ot_handle value = handle; ot_output_ticket copy = ticket;
                state.Check(Native.ot_session_complete_output(state.Pointer, &value, &copy, 0), "report actual failed copied delivery");
                shutdown.CopiedOutputPending = false;
                Task next = shutdown.NextProgress;
                state.WakeClose(); return next;
            });
            Wait(failedTurn);
            owner.Native.Control(_ => 0); // FIFO rendezvous AFTER the close turn publishes its result.
            Exception firstFailure = Throws<Exception>(() => Wait(original));
            Exception otherFailure = Throws<Exception>(() => Wait(concurrent));
            CheckOutputFailure(firstFailure, "original async waiter receives the later owned native pump error");
            CheckOutputFailure(otherFailure, "concurrent async waiter receives the same close-generation failure");
            Check(!owner.Native.State.IsNativeDestroyed && !session.Record.Retired, "non-BUSY close failure retains pointer and release obligation");

            // A fresh explicit attempt reports the still-failed transport; it must not erase old waiters' errors.
            Exception retryFailure = Throws<Exception>(() => Wait(owner.CloseAsync(Guard).AsTask()));
            CheckOutputFailure(retryFailure, "fresh close generation reports a persistent native transport failure");
            owner.Native.Control(state =>
            {
                ot_handle value = handle;
                state.Check(Native.ot_session_cancel(state.Pointer, &value), "explicit transport-loss recovery after failed close");
                state.WakeClose(); return 0;
            });
            Wait(owner.CloseAsync(Guard).AsTask());
            Check(owner.Native.State.IsNativeDestroyed && session.Record.Retired, "new explicit close generation succeeds after control recovery");
            CheckOutputFailure(Throws<Exception>(() => Wait(original)), "recovery cannot turn the original failed waiter into success");
            CheckOutputFailure(Throws<Exception>(() => Wait(concurrent)), "recovery cannot turn another failed waiter into success");
        }
        finally
        {
            if (!owner.Native.State.IsNativeDestroyed)
                owner.Native.Control(state =>
                {
                    ot_handle value = handle;
                    state.Check(Native.ot_session_cancel(state.Pointer, &value), "late-failure test cleanup transport cancellation"); return 0;
                });
            owner.Dispose(); session.Dispose();
        }
    }

    private static unsafe void AttachRenderer(ResourceContext owner, ot_handle session) => owner.Native.Invoke(NativeOperation.Mutation, state =>
    {
        ot_handle value = session;
        ot_session_renderer_options renderer = ot_session_renderer_options.Init(); renderer.width = renderer.height = 4;
        state.Check(Native.ot_session_attach_renderer(state.Pointer, &value, &renderer), "tracked-node renderer attach"); return 0;
    });

    private static unsafe void SessionChildRetirement()
    {
        using ResourceContext owner = new();
        using Probe buffer = Probe.Buffer(owner);
        using Probe lease = buffer.Lease();
        using Probe document = Probe.Document(owner);
        using Probe view = document.TextView();
        using Probe session = Probe.Session(owner);
        using Probe otherSession = Probe.Session(owner);
        ot_handle parent = session.Identity, otherParent = otherSession.Identity;
        AttachRenderer(owner, parent); AttachRenderer(owner, otherParent);
        using Probe root = Probe.Node(owner, parent, OT_SCENE_ROOT, 42);
        using Probe detached = Probe.Node(owner, parent, OT_SCENE_BOX, 43);
        using Probe otherRoot = Probe.Node(owner, otherParent, OT_SCENE_ROOT, 51);
        using Probe otherDetached = Probe.Node(owner, otherParent, OT_SCENE_BOX, 52);
        NativeSessionShutdown shutdown = new(parent);
        owner.Native.Invoke(NativeOperation.Mutation, state => { state.RegisterSession(shutdown); return 0; });
        try
        {
            Throws<NativeContextBusyException>(owner.Dispose);
            Check(session.Record.Retired && root.Record.Retired && detached.Record.Retired,
                "successful Session shutdown retires exactly its registered root AND detached scene nodes");
            Check(!otherSession.Record.Retired && !otherRoot.Record.Retired && !otherDetached.Record.Retired
                && !document.Record.Retired && !view.Record.Retired && !buffer.Record.Retired && !lease.Record.Retired && !owner.Native.State.IsNativeDestroyed,
                "Session child retirement does not retire unrelated Sessions, nodes, documents, views, buffers or leases");
            root.Dispose(); detached.Dispose(); session.Dispose(); // Late child release must do no stale native call.
            owner.Native.Control(state =>
            {
                ot_handle node = otherRoot.Record.Handle, liveLease = lease.Record.Handle;
                uint enabled = 0;
                state.Check(Native.ot_scene_has_measure(state.Pointer, &node, &enabled), "unrelated node remains native-live");
                state.Check(Native.ot_buffer_lease_validate(state.Pointer, &liveLease), "unrelated lease remains native-live"); return 0;
            });
        }
        finally { lease.Dispose(); Wait(owner.Native.State.ThreadExited); }
        Check(otherSession.Record.Retired && otherRoot.Record.Retired && otherDetached.Record.Retired && document.Record.Retired && view.Record.Retired,
            "releasing the unrelated blocker allows final Context bulk retirement");
        ExplicitSessionChildRetirement();
        QualifiedSessionLeaseRetirement();
    }

    private static unsafe void ExplicitSessionChildRetirement()
    {
        using ResourceContext owner = new();
        using Probe first = Probe.Session(owner);
        using Probe second = Probe.Session(owner);
        ot_handle a = first.Identity, b = second.Identity;
        AttachRenderer(owner, a); AttachRenderer(owner, b);
        using Probe child = Probe.Node(owner, a, OT_SCENE_ROOT, 42);
        using Probe unrelated = Probe.Node(owner, b, OT_SCENE_ROOT, 51);
        first.Dispose();
        Check(child.Record.Retired && !unrelated.Record.Retired && !second.Record.Retired,
            "explicit Session release retires only that Session's registered native nodes");
        child.Dispose();
        owner.Native.Invoke(NativeOperation.Read, state =>
        {
            ot_handle node = unrelated.Record.Handle; uint enabled = 0;
            state.Check(Native.ot_scene_has_measure(state.Pointer, &node, &enabled), "other Session's node after explicit release"); return 0;
        });
        int nativeCalls = 0;
        Throws<ArgumentException>(() => owner.Native.CreateResource<Probe>(NativeResourceKind.SceneNode,
            (ot_context* context, ot_handle* result) => { nativeCalls++; return OT_INVALID_ARGUMENT; }, _ => throw new InvalidOperationException("must not publish")));
        Throws<ArgumentException>(() => owner.Native.CreateResource<Probe>(NativeResourceKind.Buffer,
            (ot_context* context, ot_handle* result) => { nativeCalls++; return OT_INVALID_ARGUMENT; }, _ => throw new InvalidOperationException("must not publish"), owningSession: b));
        Check(nativeCalls == 0, "scene ownership metadata is required only for scene nodes and checked before native creation");
    }

    private static unsafe void QualifiedSessionLeaseRetirement()
    {
        using ResourceContext owner = new();
        using Probe session = Probe.Session(owner);
        ot_handle handle = session.Identity;
        AttachRenderer(owner, handle);
        using Probe root = Probe.Node(owner, handle, OT_SCENE_ROOT, 42);
        using Probe lease = owner.Native.CreateResource(NativeResourceKind.BufferLease,
            (ot_context* context, ot_handle* result) =>
            {
                ot_handle value = handle;
                ot_scene_frame_options options = ot_scene_frame_options.Init();
                options.background[3] = 255; options.max_layout_rounds = 8; options.max_host_requests = 65536;
                ot_scene_frame_request request = ot_scene_frame_request.Init();
                ot_scene_frame_geometry geometry = ot_scene_frame_geometry.Init();
                int status = Native.ot_scene_frame_step_with_geometry(context, &value, null, &options, null, 0, &request, &geometry);
                if (status != OT_OK) return status;
                Check(request.kind == OT_SCENE_FRAME_DONE && request.frame_id != 0, "native DONE frame for qualified lease shutdown regression");
                ot_buffer_lease_snapshot snapshot = ot_buffer_lease_snapshot.Init();
                status = Native.ot_scene_frame_acquire_buffer_lease(context, &value, &request, OT_SESSION_BUFFER_NEXT, &snapshot);
                if (status == OT_OK) *result = snapshot.lease;
                return status;
            }, registration => new Probe(owner, registration));
        NativeSessionShutdown shutdown = new(handle);
        owner.Native.Invoke(NativeOperation.Mutation, state =>
        {
            ot_handle value = handle;
            state.Check(Native.ot_session_cancel(state.Pointer, &value), "qualified-lease explicit transport-loss cancellation");
            state.RegisterSession(shutdown); return 0;
        });
        try
        {
            Throws<NativeContextBusyException>(owner.Dispose);
            Check(!session.Record.Retired && !root.Record.Retired && !lease.Record.Retired && !owner.Native.State.IsNativeDestroyed,
                "BUSY Session destruction does not retire parent, node or qualified lease prematurely");
            owner.Native.Control(state =>
            {
                ot_handle value = lease.Record.Handle;
                Check(Native.ot_buffer_lease_validate(state.Pointer, &value) == OT_STALE_LEASE, "cancelled qualified lease is stale but still requires release"); return 0;
            });
        }
        finally { lease.Dispose(); Wait(owner.Native.State.ThreadExited); }
        Check(session.Record.Retired && root.Record.Retired && lease.Record.Retired && shutdown.Cancelled && !shutdown.RestorationCompleted,
            "qualified lease release permits exact Session/node retirement without claiming terminal restoration");
        root.Dispose(); session.Dispose();
    }

    private sealed class MeasureScenario
    {
        internal bool GuardReentry, Throw, InvalidSize;
        internal TaskCompletionSource? Entered, Resume;
        internal int Calls, ForbiddenBodies;
        internal Probe? ProtectedResource;
    }
    [ThreadStatic] private static MeasureScenario? measuring;
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe void Measure(ulong context, uint slot, uint generation, float width, uint wm, float height, uint hm, float* size)
    {
        size[0] = size[1] = 0;
        NativeOwnerState state = NativeOwnerState.Current!;
        try
        {
            using var phase = state.EnterCallback(NativeCallbackPhase.Measure);
            MeasureScenario scenario = measuring!;
            scenario.Calls++;
            if (scenario.GuardReentry)
            {
                state.Invoke(NativeOperation.MeasurementRead, owner =>
                {
                    ot_handle value = new() { context_id = context, slot = slot, generation = generation };
                    uint enabled = 0;
                    owner.Check(Native.ot_scene_has_measure(owner.Pointer, &value, &enabled), "readonly measure query", value);
                    Check(enabled == 1, "header-allowed readonly reentry"); return 0;
                });
                foreach (NativeOperation operation in new[] { NativeOperation.Mutation, NativeOperation.Read, NativeOperation.Measurement, NativeOperation.Diagnostic, NativeOperation.Release, NativeOperation.Control })
                    Throws<InvalidOperationException>(() => state.Invoke(operation, _ => { scenario.ForbiddenBodies++; return 0; }));
                NativeException restricted = state.Error(OT_INVALID_PHASE, "restricted callback failure");
                Check(restricted.Error.LastError is null, "no forbidden error query inside callback");
                if (scenario.ProtectedResource is { } resource)
                    Throws<InvalidOperationException>(resource.Dispose);
            }
            scenario.Entered?.TrySetResult();
            if (scenario.Resume is { } resume) Wait(resume.Task);
            if (scenario.Throw) throw new InvalidOperationException("measure callback failed");
            size[0] = scenario.InvalidSize ? -1 : 3;
            size[1] = scenario.InvalidSize ? -1 : 2;
        }
        catch (Exception error) { state.CaptureCallbackException(error); }
    }

    private readonly record struct Scene(ot_handle Session, ot_handle Root, ot_handle Leaf);
    private static unsafe ot_handle CreateSession(NativeOwnerState state, bool renderer)
    {
        ot_session_options options = ot_session_options.Init();
        options.chunk_size = 4096; options.span_capacity = 128; options.max_bytes = 131072; options.control_capacity = 8192;
        ot_handle session = default;
        state.Check(Native.ot_session_create(state.Pointer, &options, &session), "test Session create");
        if (renderer)
        {
            ot_session_renderer_options attached = ot_session_renderer_options.Init();
            attached.width = 8; attached.height = 6;
            state.Check(Native.ot_session_attach_renderer(state.Pointer, &session, &attached), "test renderer attach", session);
        }
        return session;
    }
    private static unsafe Scene CreateScene(ResourceContext owner) => owner.Native.Invoke(NativeOperation.Mutation, state =>
    {
        ot_handle session = CreateSession(state, true), root = default, leaf = default;
        state.Check(Native.ot_scene_create_node(state.Pointer, &session, OT_SCENE_ROOT, 1, &root), "root create");
        state.Check(Native.ot_scene_create_node(state.Pointer, &session, OT_SCENE_CUSTOM, 2, &leaf), "leaf create");
        state.Check(Native.ot_scene_set_style(state.Pointer, &root, OT_STYLE_ENUM, OT_STYLE_ENUM_ALIGN_ITEMS, OT_EDGE_NONE, OT_UNIT_UNDEFINED, OT_ALIGN_FLEX_START, 0), "root align");
        state.Check(Native.ot_scene_move_node(state.Pointer, &leaf, &root, 0), "leaf attach");
        return new Scene(session, root, leaf);
    });
    private static unsafe void Solve(ResourceContext owner, Scene scene, MeasureScenario scenario, Action? returned = null) => owner.Native.Invoke(NativeOperation.Measurement, state =>
    {
        ot_handle session = scene.Session, root = scene.Root, leaf = scene.Leaf;
        measuring = scenario;
        try
        {
            state.Check(Native.ot_scene_set_measure(state.Pointer, &leaf, &Measure), "measure set");
            int status = Native.ot_scene_measure_layout(state.Pointer, &session, &root);
            returned?.Invoke();
            state.Check(status, "measure layout");
        }
        finally { measuring = null; }
        return 0;
    });

    private static unsafe void CallbacksConcurrencyAndDiagnostics()
    {
        using ResourceContext a = new();
        using ResourceContext b = new();
        using Probe nativeB = Probe.Buffer(b);
        using Probe nativeA = Probe.Buffer(a);
        NativeHandleException managedCross = Throws<NativeHandleException>(() => nativeA.SameContext(nativeB));
        Check(managedCross.Failure == NativeHandleFailure.WrongContext && managedCross.Error.LastError is null, "same canonical owner precheck is typed and never borrows native last_error");
        Scene scene = CreateScene(a);
        MeasureScenario guarded = new() { GuardReentry = true, ProtectedResource = nativeA };
        Solve(a, scene, guarded);
        Check(guarded.Calls > 0 && guarded.ForbiddenBodies == 0 && nativeA.Record.Requested == 0, "measure guard forbids even empty flush/release bodies without claiming a resource");
        nativeA.Resize();

        bool returned = false;
        Throws<InvalidOperationException>(() => Solve(a, scene, new() { Throw = true }, () => returned = true));
        Check(returned, "callback exception reported ONLY after native outer returns");

        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task heldA = Task.Run(() => Solve(a, scene, new() { Entered = entered, Resume = resume }));
        try
        {
            Wait(entered.Task);
            Wait(Task.Run(() => nativeB.Resize(4, 4)));
            Check(!heldA.IsCompleted, "Context B completes a real native operation while A is held in a real measure callback");
        }
        finally { resume.TrySetResult(); Wait(heldA); }

        // Pinned implementation sanitizes these sizes before Yoga, despite the header warning wording.
        // There is no checked public diagnostic injection API: do NOT pretend this proves overflow.
        Solve(a, scene, new() { InvalidSize = true });
        NativeDiagnosticBatch peek = a.DrainDiagnostics(0);
        Check(peek.Records.Count == 0 && peek.Remaining == 0, "real native zero-capacity pressure peek");
        NativeDiagnosticBatch batch = a.DrainDiagnostics();
        Check(batch.Records.Count == 0 && batch.Remaining == 0 && batch.Dropped == peek.Dropped, "real native empty drain/cumulative count");
        ot_diagnostic source = default;
        source.level = 1; source.flags = OT_DIAGNOSTIC_TRUNCATED; source.message_len = 3;
        source.message[0] = 0x61; source.message[1] = 0xe2; source.message[2] = 0x82;
        NativeDiagnostic split = NativeDiagnostic.Copy(source);
        source.message[0] = 0;
        a.Dispose();
        Check(split.Text == "a\ufffd" && split.Flags == OT_DIAGNOSTIC_TRUNCATED && split.Bytes.Span.SequenceEqual(new byte[] { 0x61, 0xe2, 0x82 }), "owned copy survives source mutation/disposal, mid-UTF8 truncation (managed conversion test)");

        // Infrastructure for edit observers/writers: neither can enter any mutating/drain/release path.
        b.Native.Invoke(NativeOperation.Control, state =>
        {
            foreach (NativeCallbackPhase phase in new[] { NativeCallbackPhase.EditObserver, NativeCallbackPhase.Writer })
            {
                using var scope = state.EnterCallback(phase);
                foreach (NativeOperation operation in Enum.GetValues<NativeOperation>())
                    Throws<InvalidOperationException>(() => state.Invoke(operation, _ => 0));
            }
            return 0;
        });
    }

    private static unsafe void SessionShutdown()
    {
        ResourceContext owner = new();
        ot_output_ticket ticket = default;
        NativeSessionShutdown? participant = null;
        ot_handle session = owner.Native.Invoke(NativeOperation.Mutation, state =>
        {
            ot_handle value = CreateSession(state, false);
            byte* bytes = stackalloc byte[] { 65, 66, 67 };
            state.Check(Native.ot_session_write(state.Pointer, &value, bytes, 3), "queued output");
            ot_output_ticket copy = default;
            state.Check(Native.ot_session_read_output(state.Pointer, &value, bytes, 2, &copy), "copied output");
            ticket = copy;
            participant = new(value) { CopiedOutputPending = true };
            state.RegisterSession(participant);
            return value;
        });
        NativeContextBusyException busy = Throws<NativeContextBusyException>(owner.Dispose);
        Check(busy.Blockers.Any(b => b.Cause.Contains("copied output")), "real copied prefix blocks Context destroy and names known cause");
        owner.Native.Control(state =>
        {
            ot_handle value = session;
            state.Check(Native.ot_session_drop_output(state.Pointer, &value), "drop queued output");
            Check(Native.ot_context_destroy(state.Pointer) == OT_CONTEXT_BUSY, "drop_output preserves outstanding copied prefix");
            ot_output_ticket copy = ticket;
            state.Check(Native.ot_session_complete_output(state.Pointer, &value, &copy, 1), "ack actually delivered prefix");
            participant!.CopiedOutputPending = false;
            state.WakeClose();
            return 0;
        });
        Wait(owner.Native.State.ThreadExited);
        owner.Dispose();
        TerminalRestoration();
        ExplicitCancellationAndPumpRules();
    }

    private static unsafe void ExplicitCancellationAndPumpRules()
    {
        ResourceContext owner = new();
        Probe? lease = null;
        NativeSessionShutdown? participant = null;
        owner.Native.Invoke(NativeOperation.Mutation, state =>
        {
            ot_handle session = CreateSession(state, true);
            lease = Probe.SessionLease(owner, session);
            ot_session_terminal_options terminal = ot_session_terminal_options.Init();
            state.Check(Native.ot_session_setup_terminal(state.Pointer, &session, &terminal), "cancel scenario setup");
            ot_session_pump_result result = ot_session_pump_result.Init();
            state.Check(Native.ot_session_pump(state.Pointer, &session, 0, 8, &result), "cancel scenario pump");
            DrainCopied(state, session);
            state.Check(Native.ot_session_cancel(state.Pointer, &session), "explicit transport-loss cancel");
            participant = new(session) { TerminalNeedsRestoration = true };
            state.RegisterSession(participant); return 0;
        });
        Throws<NativeContextBusyException>(owner.Dispose);
        Check(participant!.Cancelled && !participant.RestorationCompleted && participant.TerminalNeedsRestoration && !lease!.Record.Retired,
            "cancel discards output, does NOT claim restoration or release that Session's checked lease");
        owner.Native.Control(state =>
        {
            ot_handle value = lease!.Record.Handle;
            Check(Native.ot_buffer_lease_validate(state.Pointer, &value) == OT_STALE_LEASE, "cancelled/destroyed Session's stale lease still blocks Context close until release"); return 0;
        });
        lease!.Dispose(); Wait(owner.Native.State.ThreadExited); owner.Dispose();

        using ResourceContext clockOwner = new();
        clockOwner.Native.Invoke(NativeOperation.Control, state =>
        {
            ot_handle session = CreateSession(state, false); byte data = 1;
            state.Check(Native.ot_session_write(state.Pointer, &session, &data, 1), "pump clock scenario output");
            NativeSessionShutdown shutdown = new(session);
            Check(shutdown.Advance(state, 100).Again == false, "positive-budget pump output wait");
            shutdown.Advance(state, 100); // Equal is valid both managed and native.
            Throws<InvalidOperationException>(() => shutdown.Advance(state, 99));
            NativeSessionShutdown invalid = new(session, 0);
            Throws<ArgumentOutOfRangeException>(() => invalid.Advance(state, 100));
            state.Check(Native.ot_session_cancel(state.Pointer, &session), "pump clock cleanup");
            shutdown.Advance(state, 101);
            Check(shutdown.Cancelled && !shutdown.RestorationCompleted, "equal/backward pump controller leaves real native usable");
            return 0;
        });
    }

    private sealed class CallbackProbe
    {
        internal ot_handle Expected;
        internal int Calls;
        internal bool Throw;
    }
    [ThreadStatic] private static CallbackProbe? activeCallback;
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Edit(ulong context, uint slot, uint generation, uint events)
    {
        NativeOwnerState state = NativeOwnerState.Current!;
        try
        {
            using var phase = state.EnterCallback(NativeCallbackPhase.EditObserver);
            CallbackProbe probe = activeCallback!; probe.Calls++;
            Check(probe.Expected.context_id == context && probe.Expected.slot == slot && probe.Expected.generation == generation && events != 0, "real edit callback identity");
            Throws<InvalidOperationException>(() => state.Invoke(NativeOperation.Mutation, _ => 0));
            Throws<InvalidOperationException>(() => state.Invoke(NativeOperation.Diagnostic, _ => 0));
            Throws<InvalidOperationException>(() => state.Invoke(NativeOperation.Release, _ => 0));
            if (probe.Throw) throw new InvalidOperationException("edit callback failure");
        }
        catch (Exception error) { state.CaptureCallbackException(error); }
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe long Writer(void* data, byte* bytes, uint count)
    {
        NativeOwnerState state = NativeOwnerState.Current!;
        try
        {
            using var phase = state.EnterCallback(NativeCallbackPhase.Writer);
            CallbackProbe probe = activeCallback!; probe.Calls++;
            Check(data == (void*)0x85 && count > 0 && bytes[0] == 42, "real borrowed writer bytes");
            Throws<InvalidOperationException>(() => state.Invoke(NativeOperation.Mutation, _ => 0));
            Throws<InvalidOperationException>(() => state.Invoke(NativeOperation.Release, _ => 0));
            if (probe.Throw) throw new InvalidOperationException("writer callback failure");
            return count;
        }
        catch (Exception error) { state.CaptureCallbackException(error); return -1; }
    }
    private static unsafe void EditAndWriterCallbacks()
    {
        using ResourceContext owner = new();
        bool editReturned = false;
        CallbackProbe edit = new() { Throw = true };
        Exception editFailure = Throws<Exception>(() => owner.Native.Invoke(NativeOperation.Mutation, state =>
        {
            ot_edit_buffer_options options = ot_edit_buffer_options.Init(); options.width_method = OT_WIDTH_METHOD_UNICODE;
            ot_handle handle = default;
            state.Check(Native.ot_edit_buffer_create(state.Pointer, &options, &handle), "callback editor create");
            edit.Expected = handle;
            state.Check(Native.ot_context_set_edit_event_callback(state.Pointer, &Edit), "observer install");
            activeCallback = edit;
            try
            {
                byte data = 42;
                int status = Native.ot_edit_buffer_set_text(state.Pointer, &handle, &data, 1, 0);
                editReturned = true; state.Check(status, "edit callback mutation");
            }
            finally { activeCallback = null; }
            return 0;
        }));
        Check(editReturned && edit.Calls > 0 && (editFailure is InvalidOperationException || editFailure is AggregateException aggregate
            && aggregate.InnerExceptions.All(error => error is InvalidOperationException)), "all real edit exceptions deferred until native returns");
        owner.Native.Invoke(NativeOperation.Mutation, state => { state.Check(Native.ot_context_set_edit_event_callback(state.Pointer, null), "observer clear"); return 0; });

        bool writerReturned = false;
        CallbackProbe writer = new() { Throw = true };
        ot_handle session = default;
        AggregateException both = Throws<AggregateException>(() => owner.Native.Invoke(NativeOperation.Control, state =>
        {
            ot_handle value = CreateSession(state, false); session = value;
            byte data = 42;
            state.Check(Native.ot_session_write(state.Pointer, &value, &data, 1), "writer setup");
            activeCallback = writer;
            try
            {
                uint written = 0;
                int status = Native.ot_session_drain_output(state.Pointer, &value, 64, &written, (void*)0x85, &Writer);
                writerReturned = true; state.Check(status, "writer delivery", value);
            }
            finally { activeCallback = null; }
            return 0;
        }));
        Check(writerReturned && writer.Calls == 1 && both.InnerExceptions[0] is NativeException native && native.Error.Status == OT_OUTPUT_FAILED
            && both.InnerExceptions[1] is InvalidOperationException, "native writer primary and captured host failure both preserved after return");
        owner.Native.Control(state => { ot_handle value = session; state.Check(Native.ot_session_cancel(state.Pointer, &value), "explicit failed-transport cleanup"); return 0; });
    }

    private static unsafe void TerminalRestoration()
    {
        ManualClock clock = new();
        using ResourceContext owner = new(new(), clock);
        NativeSessionShutdown? participant = null;
        ot_handle session = owner.Native.Invoke(NativeOperation.Mutation, state =>
        {
            ot_handle value = CreateSession(state, true);
            ot_session_terminal_options terminal = ot_session_terminal_options.Init();
            state.Check(Native.ot_session_setup_terminal(state.Pointer, &value, &terminal), "memory transport terminal setup");
            for (int i = 0; i < 64; i++)
            {
                ot_session_pump_result pump = ot_session_pump_result.Init();
                state.Check(Native.ot_session_pump(state.Pointer, &value, state.NowNanoseconds, 8, &pump), "setup pump");
                DrainCopied(state, value);
                if (pump.status == OT_PUMP_IDLE) break;
            }
            participant = new(value) { TerminalNeedsRestoration = true };
            state.RegisterSession(participant);
            return value;
        });
        NativeContextBusyException busy = Throws<NativeContextBusyException>(owner.Dispose);
        Check(busy.Blockers.Any(b => b.Cause.Contains("restoration")), "real unrestored terminal on memory transport reports BUSY");
        // The actual shutdown participant pumps native deadlines; controls only deliver native output.
        for (int i = 0; i < 128 && !owner.Native.State.IsNativeDestroyed; i++)
        {
            try
            {
                var observed = owner.Native.Control(_ => (participant!.NextProgress, participant.PumpStatus));
                switch (observed.PumpStatus)
                {
                    case OT_PUMP_OUTPUT_PENDING:
                        owner.Native.Control(state => { DrainCopied(state, session); state.WakeClose(); return 0; });
                        break;
                    case OT_PUMP_WAIT_UNTIL: clock.AdvanceToNextTimer(); break;
                    case OT_PUMP_AGAIN: break;
                    default: owner.Native.State.WakeClose(); break;
                }
                Wait(Task.WhenAny(observed.NextProgress, owner.Native.State.ThreadExited));
            }
            catch (ObjectDisposedException) when (owner.Native.State.IsNativeDestroyed) { break; }
        }
        Wait(owner.Native.State.ThreadExited);
        Check(participant!.RestorationCompleted && !participant.TerminalNeedsRestoration && !participant.Cancelled && clock.TimerFires > 0, "native deadline-driven terminal restoration, no implicit cancel");
    }

    private static unsafe void DrainCopied(NativeOwnerState state, ot_handle session)
    {
        byte* bytes = stackalloc byte[16384];
        for (int i = 0; i < 64; i++)
        {
            ot_output_ticket ticket = default;
            state.Check(Native.ot_session_read_output(state.Pointer, &session, bytes, 16384, &ticket), "test transport read");
            if (ticket.byte_count == 0) break;
            state.Check(Native.ot_session_complete_output(state.Pointer, &session, &ticket, 1), "test transport delivery ack");
        }
    }

    private static unsafe void ClipboardShutdown()
    {
        ResourceContextOptions options = new() { Clipboard = new() { TimeoutMilliseconds = 30_000 } };
        ResourceContext owner = new(options);
        VerifyServiceCreated(owner);
        Wait(owner.CloseAsync(Guard).AsTask());
        Console.WriteLine("Real clipboard service cleanup passed; no deterministic native-worker BUSY claim.");
        ResourceContext blocked = new(options);
        using Probe buffer = Probe.Buffer(blocked);
        Probe lease = buffer.Lease();
        VerifyServiceCreated(blocked);
        Throws<NativeContextBusyException>(blocked.Dispose);
        blocked.Native.Control(state =>
        {
            byte readiness = Native.ot_clipboard_service_poll_shutdown(state.Pointer);
            Check(readiness == OT_CLIPBOARD_SHUTDOWN_INVALID_HANDLE, "clipboard is destroyed even while a lease blocks Context destroy");
            return 0;
        });
        lease.Dispose();
        Wait(blocked.CloseAsync(Guard).AsTask());
        blocked.Dispose();
        Check(NativeClipboardService.ShutdownRetryMilliseconds(0) == 1 && NativeClipboardService.ShutdownRetryMilliseconds(1) == 2
            && NativeClipboardService.ShutdownRetryMilliseconds(100) == 128, "clipboard scheduled retry backoff policy (controller-only, NOT native BUSY proof)");

        static void VerifyServiceCreated(ResourceContext context)
        {
            // The pin rejects this MIME without needing a live display. A positive timeout still exercises the native service.
            var result = context.Clipboard.ReadAsync(["application/octet-stream"]).WaitAsync(Guard).GetAwaiter().GetResult();
            Check(result.Status == ClipboardHostStatus.Unsupported, "real clipboard operation reaches native backend selection");
            Check(context.Native.Invoke(NativeOperation.Read, state => state.Clipboard.IsCreated), "native clipboard service is live before Context close");
        }
    }

    // Clock/transport are test seams, never native resource or geometry substitutes.
    private sealed class ManualClock : TimeProvider
    {
        private readonly object gate = new();
        private readonly List<ManualTimer> timers = new();
        private long ticks;
        internal int TimerFires;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() { lock (gate) return ticks; }
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch + TimeSpan.FromTicks(GetTimestamp());
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ManualTimer timer = new(this, callback, state);
            lock (gate) timers.Add(timer);
            timer.Change(dueTime, period);
            return timer;
        }
        internal void AdvanceToNextTimer()
        {
            List<ManualTimer> due;
            lock (gate)
            {
                long next = timers.Where(t => t.Due is not null).Select(t => t.Due!.Value).DefaultIfEmpty(long.MaxValue).Min();
                if (next == long.MaxValue) throw new InvalidDataException("Expected a scheduled native deadline");
                ticks = Math.Max(ticks, next);
                due = timers.Where(t => t.Due <= ticks).ToList();
                foreach (ManualTimer timer in due) timer.Due = null;
            }
            foreach (ManualTimer timer in due) { TimerFires++; timer.Fire(); }
        }
        private sealed class ManualTimer(ManualClock clock, TimerCallback callback, object? state) : ITimer
        {
            internal long? Due;
            private bool disposed;
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (clock.gate)
                {
                    if (disposed) return false;
                    if (period != Timeout.InfiniteTimeSpan) throw new InvalidOperationException("Only one-shot timers expected");
                    Due = dueTime == Timeout.InfiniteTimeSpan ? null : checked(clock.ticks + dueTime.Ticks);
                    return true;
                }
            }
            internal void Fire() => callback(state);
            public void Dispose() { lock (clock.gate) { disposed = true; Due = null; } }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
