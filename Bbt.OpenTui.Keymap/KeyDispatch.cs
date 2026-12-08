namespace Bbt.OpenTui.Keymap;

public sealed partial class Keymap<TTarget, TEvent>
{
    private readonly List<Interceptor<KeyInputContext<TTarget, TEvent>>> beforeInput = [];
    private readonly List<Interceptor<KeyAfterInputContext<TTarget, TEvent>>> afterInput = [];
    private Pending? pending;
    private Deferred? deferred;
    private long pendingRevision;
    private long focusRevision;
    private bool revalidatingPending;

    private bool DispatchInterrupted(bool fromInput) => disposed || host.IsDestroyed || fromInput && host.IsInputInterrupted;

    public IDisposable InterceptBefore(Action<KeyInputContext<TTarget, TEvent>> listener, int priority = 0,
        KeymapEventKind kind = KeymapEventKind.Press) => Intercept(beforeInput, listener, priority, kind);

    public IDisposable InterceptAfter(Action<KeyAfterInputContext<TTarget, TEvent>> listener, int priority = 0,
        KeymapEventKind kind = KeymapEventKind.Press) => Intercept(afterInput, listener, priority, kind);

    private IDisposable Intercept<TContext>(List<Interceptor<TContext>> interceptors, Action<TContext> listener, int priority, KeymapEventKind kind)
    {
        VerifyAlive();
        ArgumentNullException.ThrowIfNull(listener);
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        Interceptor<TContext> entry = new(listener, priority, kind);
        int position = interceptors.FindIndex(other => other.Priority < priority);
        interceptors.Insert(position < 0 ? interceptors.Count : position, entry);
        return new Subscription(() =>
        {
            if (disposed) return;
            VerifyAccess();
            interceptors.Remove(entry);
        });
    }

    public KeySequence? PendingSequence
    {
        get
        {
            VerifyAlive();
            using Batch batch = BeginBatch();
            RevalidatePending();
            return pending?.Sequence;
        }
    }

    public void ClearPendingSequence()
    {
        VerifyAlive();
        using Batch batch = BeginBatch();
        ChangePending(null, trace: true);
    }

    /// <summary>Removes the most recent pending stroke, preserving the still-captured branches.</summary>
    public bool PopPendingSequence()
    {
        VerifyAlive();
        using Batch batch = BeginBatch();
        RevalidatePending();
        if (pending is not { } current) return false;
        if (current.Sequence.Count == 1) ChangePending(null, trace: true);
        else
        {
            Cursor[] cursors = current.Cursors.Select(cursor => cursor.Previous! with { Allowed = cursor.Allowed }).ToArray();
            ChangePending(new(new([.. current.Sequence.Take(current.Sequence.Count - 1)]), cursors, current.Focused));
        }
        return true;
    }

    private void HandleInput(TEvent input)
    {
        VerifyAccess();
        if (DispatchInterrupted(fromInput: true)) return;
        using Batch batch = BeginBatch();
        using CallbackScope callbacks = GuardCallbacks();
        if (input.Kind == KeymapEventKind.Press)
        {
            ExpireDuePending();
            CancelTimeout();
            if (DispatchInterrupted(fromInput: true)) return;
        }

        TTarget? initialFocus = host.Focused;
        Interceptor<KeyAfterInputContext<TTarget, TEvent>>[] after = afterInput.Where(entry => entry.Kind == input.Kind).ToArray();
        KeyInputContext<TTarget, TEvent> context = new(this, input);
        foreach (Interceptor<KeyInputContext<TTarget, TEvent>> intercept in beforeInput.ToArray())
        {
            if (DispatchInterrupted(fromInput: true) || input.PropagationStopped) break;
            if (intercept.Kind == input.Kind) InvokeIntercept(intercept, context);
        }

        if (DispatchInterrupted(fromInput: true)) return;
        Outcome outcome = input.PropagationStopped ? new(KeymapDispatchReason.InterceptConsumed) : DispatchInput(input);
        if (DispatchInterrupted(fromInput: true)) return;
        KeyAfterInputContext<TTarget, TEvent> result = new(this, input, initialFocus, outcome.Reason, outcome.Sequence, pending?.Sequence);
        foreach (Interceptor<KeyAfterInputContext<TTarget, TEvent>> intercept in after)
        {
            if (DispatchInterrupted(fromInput: true)) break;
            InvokeIntercept(intercept, result);
        }
    }

    private void InvokeIntercept<TContext>(Interceptor<TContext> intercept, TContext context)
    {
        try { intercept.Listener(context); }
        catch (Exception error) { Report("key-interceptor", "A keymap interceptor failed.", error); }
    }

    private Outcome DispatchInput(TEvent input)
    {
        bool press = input.Kind == KeymapEventKind.Press;
        if (press) RevalidatePending();
        if (DispatchInterrupted(fromInput: true)) return default;
        FocusScope scope = GetScope();
        Pending? current = press ? pending : null;
        long revision = focusRevision;
        Outcome outcome = default;
        foreach (KeyStroke stroke in MatchStrokes(input))
        {
            Cursor[] cursors = (current is null ? RootMatches(stroke, input.Kind) : Advance(current.Cursors, stroke)).ToArray();
            if (cursors.Length == 0) continue;
            if (current is not null && !cursors.Any(cursor => IsLayerActive(cursor.Layer, scope) &&
                cursor.Node.Exact.Concat(cursor.Node.Longer).Any(binding => cursor.Allows(binding) && IsBindingVisible(binding, scope)))) continue;

            KeySequence sequence = current is null ? new(stroke) : new([.. current.Sequence, stroke]);
            Outcome match = DispatchMatches(cursors, sequence, input, scope, current, revision);
            outcome = Prefer(outcome, match);
            if ((press ? match.Handled : match.Stop) || current is not null || DispatchInterrupted(fromInput: true)) return outcome;
        }

        if (current is null) return outcome;
        if (ReferenceEquals(pending, current)) ChangePending(null, input, trace: true);
        return new(KeymapDispatchReason.SequenceMiss, current.Sequence);
    }

    private IEnumerable<KeyStroke> MatchStrokes(TEvent input)
    {
        KeyStroke primary = input.Stroke;
        yield return primary;
        KeyStroke[] fallback;
        try { fallback = host.GetFallbackStrokes(input).Distinct().ToArray(); }
        catch (Exception error)
        {
            Report("event-match", "The host could not resolve fallback strokes.", error);
            yield break;
        }
        foreach (KeyStroke stroke in fallback)
            if (!string.IsNullOrEmpty(stroke.Name) && stroke != primary) yield return stroke;
    }

    private IEnumerable<Cursor> RootMatches(KeyStroke stroke, KeymapEventKind kind)
    {
        foreach (CompiledLayer layer in sortedLayers)
        {
            SequenceNode root = kind == KeymapEventKind.Press ? layer.Press : layer.Release;
            if (root.Children.TryGetValue(stroke, out SequenceNode? child)) yield return new(layer, child);
        }
    }

    private static IEnumerable<Cursor> Advance(Cursor[] cursors, KeyStroke stroke)
    {
        foreach (Cursor cursor in cursors)
            if (cursor.Node.Children.TryGetValue(stroke, out SequenceNode? child))
                yield return new(cursor.Layer, child, cursor.Allowed, cursor);
    }

    private Outcome DispatchMatches(Cursor[] cursors, KeySequence sequence, TEvent input, FocusScope scope,
        Pending? current, long revision, bool firstExactOnly = false)
    {
        Outcome outcome = default;
        KeySequence? expectedPending = current?.Sequence;
        bool continuing = sequence.Count > 1;
        for (int index = 0; index < cursors.Length && !DispatchInterrupted(fromInput: true); index++)
        {
            Cursor cursor = cursors[index];
            if (!IsLayerActive(cursor.Layer, scope)) continue;
            if ((!firstExactOnly || index > 0) && input.Kind == KeymapEventKind.Press && revision == focusRevision &&
                ReferenceEquals(pending?.Sequence, expectedPending) && (!continuing || !outcome.Handled) && Capture(cursor, scope) is { } first)
            {
                bool ambiguous = cursor.Node.Exact.Any(binding => binding.Executable && cursor.Allows(binding) && IsBindingVisible(binding, scope));
                AmbiguityDecision decision = ambiguous ? DecideAmbiguity(sequence) : AmbiguityDecision.Continue;
                if (DispatchInterrupted(fromInput: true) || revision != focusRevision || !ReferenceEquals(pending?.Sequence, expectedPending)) return outcome;
                if (decision == AmbiguityDecision.Clear)
                {
                    Consume(input);
                    ChangePending(null);
                    Trace(KeymapDispatchPhase.SequenceClear, input, scope.Focused, sequence, cursor.Layer);
                    return new(KeymapDispatchReason.SequenceCleared, sequence);
                }
                if (decision != AmbiguityDecision.RunExact)
                {
                    List<Cursor> continuations = [first];
                    for (int next = index + 1; next < cursors.Length; next++)
                        if (IsLayerActive(cursors[next].Layer, scope) && Capture(cursors[next], scope) is { } continuation)
                            continuations.Add(continuation);

                    if (DispatchInterrupted(fromInput: true) || revision != focusRevision || !ReferenceEquals(pending?.Sequence, expectedPending)) return outcome;
                    Pending held = new(sequence, [.. continuations], scope.Focused);
                    Consume(input);
                    ChangePending(held, input, trace: true);
                    if (decision == AmbiguityDecision.WaitForTimeout && ReferenceEquals(pending, held) && !DispatchInterrupted(fromInput: true))
                        StartTimeout(held, cursors[index..], input, revision);
                    return new(KeymapDispatchReason.SequencePending, sequence);
                }

                // Exact disambiguation owns the old prefix. Retire it before the command can dispatch another key.
                ChangePending(null, input, trace: true, completed: sequence);
                expectedPending = null;
            }

            foreach (CompiledBinding binding in cursor.Node.Exact)
            {
                if (DispatchInterrupted(fromInput: true)) break;
                if (!cursor.Allows(binding) || !binding.Executable || !IsLayerActive(cursor.Layer, scope) || !Matches(binding.Conditions)) continue;
                bool invoked = true, resolutionFailed = false;
                CommandResult result = binding.Handler is { } inline
                    ? Execute(inline, input, scope.Focused, cursor.Layer.Target, data, null, null, null, fromInput: true)
                    : ExecuteNamed(binding.Info.Command!, input, scope, CommandVisibility.Active, null, cursor.Layer.Target, null,
                        out invoked, out resolutionFailed, fromInput: true);
                if (!invoked) continue;
                bool handled = !resolutionFailed && result.Status is CommandStatus.Handled or CommandStatus.Error;
                outcome = Prefer(outcome, new(handled ? KeymapDispatchReason.BindingHandled : KeymapDispatchReason.BindingRejected, sequence));
                if (handled && binding.Info.PreventDefault) Consume(input);
                Trace(handled ? KeymapDispatchPhase.BindingExecute : KeymapDispatchPhase.BindingReject, input, scope.Focused,
                    sequence, cursor.Layer, binding.Info with { CommandInfo = result.Command });
                if (handled && !binding.Info.Fallthrough) return Finish(outcome with { Stop = true });
            }
        }

        return Finish(outcome);

        Outcome Finish(Outcome result)
        {
            if (expectedPending is not null && ReferenceEquals(pending?.Sequence, expectedPending))
                ChangePending(null, input, trace: true, completed: sequence);
            return result;
        }
    }

    private Cursor? Capture(Cursor cursor, FocusScope scope)
    {
        HashSet<CompiledBinding> longer = cursor.Node.Longer.Where(binding => binding.Executable && cursor.Allows(binding) && IsBindingVisible(binding, scope)).ToHashSet();
        return longer.Count == 0 ? null : cursor with { Allowed = longer };
    }

    private void RevalidatePending()
    {
        if (revalidatingPending || pending is not { } current || disposed || host.IsDestroyed) return;
        using CallbackScope callbacks = GuardCallbacks();
        revalidatingPending = true;
        try { RevalidatePending(current); }
        finally { revalidatingPending = false; }
    }

    private void RevalidatePending(Pending current)
    {
        FocusScope scope = GetScope();
        List<Cursor> remaining = [];
        bool changed = false;
        foreach (Cursor cursor in current.Cursors)
        {
            Cursor? next = IsLayerActive(cursor.Layer, scope) ? Capture(cursor, scope) : null;
            if (next is not null) remaining.Add(next);
            changed |= next?.Allowed?.Count != cursor.Allowed?.Count;
        }

        if (!ReferenceEquals(pending, current)) return;
        if (!ReferenceEquals(scope.Focused, current.Focused) || remaining.Count == 0) ChangePending(null, trace: true);
        else if (changed) ChangePending(current with { Cursors = [.. remaining] });
    }

    private void ChangePending(Pending? next, TEvent? input = null, bool trace = false, KeySequence? completed = null)
    {
        Pending? previous = pending;
        if (ReferenceEquals(previous, next)) return;
        pending = next;
        long revision = ++pendingRevision;
        CancelTimeout();
        stateChanged = true;
        bool IsCurrent() => pendingRevision == revision;
        if (!IsCurrent()) return;
        if (trace && next is not null)
            Trace(previous is null ? KeymapDispatchPhase.SequenceStart : KeymapDispatchPhase.SequenceAdvance,
                input, next.Focused, next.Sequence, next.Cursors[0].Layer, stillCurrent: IsCurrent);
        else if (trace && previous is not null)
            Trace(KeymapDispatchPhase.SequenceClear, input, previous.Focused, completed ?? previous.Sequence, previous.Cursors[0].Layer,
                stillCurrent: IsCurrent);
        Notify(PendingSequenceChanged, next?.Sequence, "pending-listener", IsCurrent);
        foreach (LeaderTimer timer in leaderTimers.ToArray())
        {
            if (!IsCurrent()) break;
            timer.Sync(next?.Sequence);
        }
    }

    private AmbiguityDecision DecideAmbiguity(KeySequence sequence)
    {
        try
        {
            AmbiguityDecision decision = options.ResolveAmbiguity?.Invoke(sequence) ?? AmbiguityDecision.WaitForTimeout;
            if (!Enum.IsDefined(decision)) throw new InvalidOperationException("Invalid ambiguity decision.");
            return decision == AmbiguityDecision.WaitForTimeout && AmbiguityTimeout is null ? AmbiguityDecision.Continue : decision;
        }
        catch (Exception error)
        {
            Report("ambiguity-resolver", "The ambiguity resolver failed; the sequence remains pending.", error);
            return AmbiguityDecision.Continue;
        }
    }

    private void StartTimeout(Pending held, Cursor[] exactCandidates, TEvent input, long revision)
    {
        Deferred work = new(held, exactCandidates, input, revision, options.TimeProvider.GetTimestamp(), AmbiguityTimeout!.Value);
        deferred = work;
        try
        {
            ITimer timer = options.TimeProvider.CreateTimer(_ => OnOwner(() => OnAmbiguityTimer(work)), null, work.Timeout, Timeout.InfiniteTimeSpan);
            if (ReferenceEquals(deferred, work)) work.Timer = timer;
            else Release(timer);
        }
        catch (Exception error)
        {
            if (ReferenceEquals(deferred, work)) CancelTimeout();
            Report("ambiguity-timer", "The ambiguity timer could not be started.", error);
        }
    }

    private void ExpireDuePending()
    {
        if (pending is not { } current || (deferred is null && leaderTimers.Count == 0) || DispatchInterrupted(fromInput: true)) return;
        long now = options.TimeProvider.GetTimestamp();
        Deferred? ambiguity = deferred;
        TimeSpan? ambiguityRemaining = ambiguity is null ? null : ambiguity.Timeout - options.TimeProvider.GetElapsedTime(ambiguity.Started, now);
        // When both timers are overdue (e.g. a busy owner), honor their deadlines,
        // independent of which producer managed to post a turn first.
        foreach (LeaderTimer leader in leaderTimers)
        {
            if (leader.Remaining(current.Sequence, now) is { } remaining && remaining <= TimeSpan.Zero &&
                (ambiguityRemaining is null || remaining <= ambiguityRemaining))
            {
                ClearPendingSequence();
                return;
            }
        }
        if (ambiguity is not null && ambiguityRemaining <= TimeSpan.Zero) CompleteTimeout(ambiguity);
    }

    private void OnAmbiguityTimer(Deferred work)
    {
        if (DispatchInterrupted(fromInput: true) || !ReferenceEquals(deferred, work)) return;
        ExpireDuePending();
        if (!ReferenceEquals(deferred, work)) return;
        TimeSpan remaining = work.Timeout - options.TimeProvider.GetElapsedTime(work.Started);
        try { work.Timer?.Change(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, Timeout.InfiniteTimeSpan); }
        catch (Exception error)
        {
            CancelTimeout();
            Report("ambiguity-timer", "The ambiguity timer could not be rearmed.", error);
        }
    }

    private void CompleteTimeout(Deferred work)
    {
        VerifyAccess();
        if (DispatchInterrupted(fromInput: true) || !ReferenceEquals(deferred, work)) return;
        using Batch batch = BeginBatch();
        using CallbackScope callbacks = GuardCallbacks();
        RevalidatePending();
        if (!ReferenceEquals(deferred, work)) return;
        ChangePending(null, work.Input, trace: true);
        if (DispatchInterrupted(fromInput: true) || focusRevision != work.FocusRevision || pending is not null) return;
        DispatchMatches(work.ExactCandidates, work.Pending.Sequence, work.Input, GetScope(), null, work.FocusRevision, firstExactOnly: true);
    }

    private void CancelTimeout()
    {
        Deferred? work = deferred;
        deferred = null;
        if (work?.Timer is { } timer) Release(timer);
    }

    /// <summary>Describes reachable next press strokes under the current focus and pending sequence.</summary>
    public IReadOnlyList<ActiveKey> GetActiveKeys()
    {
        VerifyAlive();
        using Batch batch = BeginBatch();
        using CallbackScope callbacks = GuardCallbacks();
        RevalidatePending();
        return GetActiveKeys(GetScope(), pending);
    }

    private IReadOnlyList<ActiveKey> GetActiveKeys(FocusScope scope, Pending? projectedPending)
    {
        IEnumerable<Cursor> cursors = projectedPending?.Cursors ?? sortedLayers.Select(layer => new Cursor(layer, layer.Press)).ToArray();
        Dictionary<KeyStroke, (bool Continues, List<BindingInfo> Bindings)> keys = [];
        HashSet<KeyStroke> stopped = [];
        foreach (Cursor cursor in cursors)
        {
            if (!IsLayerActive(cursor.Layer, scope)) continue;
            foreach ((KeyStroke stroke, SequenceNode child) in cursor.Node.Children)
            {
                if (stopped.Contains(stroke)) continue;
                bool continues = Capture(cursor with { Node = child }, scope) is not null;
                List<BindingInfo> exact = [];
                foreach (CompiledBinding binding in child.Exact)
                {
                    if (!cursor.Allows(binding) || !Matches(binding.Conditions)) continue;
                    CommandInfo? command = binding.Info.Command is { } name ? FindCommand(name, scope, CommandVisibility.Active) : null;
                    if (binding.Info.Command is not null && command is null) continue;
                    exact.Add(binding.Info with { CommandInfo = command });
                    if (binding.Executable && !binding.Info.Fallthrough)
                    {
                        stopped.Add(stroke);
                        break;
                    }
                }
                if (!continues && exact.Count == 0) continue;
                if (keys.TryGetValue(stroke, out var existing))
                {
                    existing.Bindings.AddRange(exact);
                    exact = existing.Bindings;
                }
                keys[stroke] = (continues, exact);
                if (continues) stopped.Add(stroke);
            }
        }
        return Array.AsReadOnly(keys.Select(key => new ActiveKey(key.Key, key.Value.Continues, key.Value.Bindings.AsReadOnly())).ToArray());
    }

    private static Outcome Prefer(Outcome current, Outcome next) => next.Handled || current.Reason == KeymapDispatchReason.NoMatch ? next : current;

    private static void Consume(TEvent input)
    {
        input.PreventDefault();
        input.StopPropagation();
    }

    private void Trace(KeymapDispatchPhase phase, TEvent? input, TTarget? focused, KeySequence sequence, CompiledLayer layer,
        BindingInfo? binding = null, Func<bool>? stillCurrent = null) =>
        Notify(Dispatched, new(phase, input, focused, sequence, layer.Info, binding), "dispatch-listener", stillCurrent);

    private sealed record Cursor(CompiledLayer Layer, SequenceNode Node, HashSet<CompiledBinding>? Allowed = null, Cursor? Previous = null)
    {
        internal bool Allows(CompiledBinding binding) => Allowed?.Contains(binding) ?? true;
    }

    private sealed record Pending(KeySequence Sequence, Cursor[] Cursors, TTarget? Focused);

    private sealed record Deferred(Pending Pending, Cursor[] ExactCandidates, TEvent Input, long FocusRevision, long Started, TimeSpan Timeout)
    {
        internal ITimer? Timer { get; set; }
    }

    private sealed class Interceptor<TContext>(Action<TContext> listener, int priority, KeymapEventKind kind)
    {
        internal Action<TContext> Listener { get; } = listener;
        internal int Priority { get; } = priority;
        internal KeymapEventKind Kind { get; } = kind;
    }

    private readonly record struct Outcome(KeymapDispatchReason Reason, KeySequence? Sequence = null, bool Stop = false)
    {
        internal bool Handled => Reason is KeymapDispatchReason.BindingHandled or KeymapDispatchReason.SequencePending or KeymapDispatchReason.SequenceCleared;
    }
}
