namespace Bbt.OpenTui.Keymap;

public enum KeymapDispatchReason { NoMatch, InterceptConsumed, BindingHandled, BindingRejected, SequencePending, SequenceMiss, SequenceCleared }

public enum KeymapDispatchPhase { SequenceStart, SequenceAdvance, SequenceClear, BindingExecute, BindingReject }
public sealed record KeymapLayerInfo<TTarget>(TTarget? Target, KeymapTargetMode TargetMode, int Priority, long Order,
    IReadOnlyDictionary<string, object?> Attributes) where TTarget : class;

public sealed record KeymapDispatch<TTarget, TEvent>(KeymapDispatchPhase Phase, TEvent? Event, TTarget? Focused,
    KeySequence Sequence, KeymapLayerInfo<TTarget> Layer, BindingInfo? Binding = null)
    where TTarget : class where TEvent : class, IKeymapEvent;

public sealed record KeymapDiagnostic(string Code, string Message, bool IsError, Exception? Exception = null)
{
    public long? LayerOrder { get; init; }
    public BindingInfo? Binding { get; init; }
}

public class KeyInputContext<TTarget, TEvent>
    where TTarget : class where TEvent : class, IKeymapEvent
{
    internal KeyInputContext(Keymap<TTarget, TEvent> keymap, TEvent input)
    {
        Keymap = keymap;
        Event = input;
    }

    public Keymap<TTarget, TEvent> Keymap { get; }
    public TEvent Event { get; }

    public void Consume(bool preventDefault = true, bool stopPropagation = true)
    {
        if (preventDefault) Event.PreventDefault();
        if (stopPropagation) Event.StopPropagation();
    }
}

public sealed class KeyAfterInputContext<TTarget, TEvent> : KeyInputContext<TTarget, TEvent>
    where TTarget : class where TEvent : class, IKeymapEvent
{
    internal KeyAfterInputContext(Keymap<TTarget, TEvent> keymap, TEvent input, TTarget? focused,
        KeymapDispatchReason reason, KeySequence? sequence, KeySequence? pendingSequence) : base(keymap, input)
    {
        Focused = focused;
        Reason = reason;
        Sequence = sequence;
        PendingSequence = pendingSequence;
    }

    public TTarget? Focused { get; }
    public KeymapDispatchReason Reason { get; }
    public bool Handled => Reason is KeymapDispatchReason.InterceptConsumed or KeymapDispatchReason.BindingHandled
        or KeymapDispatchReason.SequencePending or KeymapDispatchReason.SequenceCleared;
    public KeySequence? Sequence { get; }
    public KeySequence? PendingSequence { get; }
}
