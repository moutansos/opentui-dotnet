namespace Bbt.OpenTui.Keymap;

/// <summary>Compiles and dispatches layered key bindings. Construct, use and dispose on the host owner.</summary>
public sealed partial class Keymap<TTarget, TEvent> : IDisposable
    where TTarget : class where TEvent : class, IKeymapEvent
{
    private static readonly IReadOnlyDictionary<string, object?> EmptyData =
        new Dictionary<string, object?>(StringComparer.Ordinal).AsReadOnly();

    private readonly IKeymapHost<TTarget, TEvent> host;
    private readonly KeymapOptions options;
    private readonly List<IDisposable> hostSubscriptions = [];
    private readonly List<CompiledLayer> registeredLayers = [];
    private CompiledLayer[] sortedLayers = [];
    private IReadOnlyDictionary<string, object?> data = EmptyData;
    private long nextLayerOrder;
    private bool disposed;
    private int batchDepth;
    private int dispatchDepth;
    private bool notifyingState;
    private bool stateChanged;

    public Keymap(IKeymapHost<TTarget, TEvent> host, KeymapOptions? options = null)
    {
        this.host = host ?? throw new ArgumentNullException(nameof(host));
        this.options = options ?? new();
        ArgumentNullException.ThrowIfNull(this.options.TimeProvider);
        if (this.options.AmbiguityTimeout is { } timeout) ValidateTimerInterval(timeout, nameof(options));
        VerifyAlive();

        try
        {
            AddHostSubscription(host.SubscribeDestroyed(Dispose));
            VerifyAlive();
            AddHostSubscription(host.SubscribeFocusChanged(FocusChanged));
            VerifyAlive();
            AddHostSubscription(host.SubscribeInput(HandleInput));
            VerifyAlive();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void AddHostSubscription(IDisposable? subscription)
    {
        if (subscription is null) return;
        if (disposed) Release(subscription);
        else hostSubscriptions.Add(subscription);
    }

    public event Action? StateChanged;
    public event Action<KeySequence?>? PendingSequenceChanged;
    public event Action<KeymapDispatch<TTarget, TEvent>>? Dispatched;
    public event Action<KeymapDiagnostic>? Diagnostic;

    /// <summary>An immutable top-level snapshot. Values retain their application identity.</summary>
    public IReadOnlyDictionary<string, object?> Data { get { VerifyAccess(); return data; } }

    public void SetData(string name, object? value)
    {
        VerifyAlive();
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (data.TryGetValue(name, out object? previous) && KeymapFieldContext.SameValue(previous, value)) return;
        SetData(new Dictionary<string, object?>(data, StringComparer.Ordinal) { [name] = value });
    }

    public bool RemoveData(string name)
    {
        VerifyAlive();
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (!data.ContainsKey(name)) return false;
        Dictionary<string, object?> next = new(data, StringComparer.Ordinal);
        next.Remove(name);
        SetData(next);
        return true;
    }

    private void SetData(Dictionary<string, object?> next)
    {
        using Batch batch = BeginBatch();
        data = next.AsReadOnly();
        RevalidatePending();
        stateChanged = true;
    }

    public void Dispose()
    {
        VerifyAccess();
        if (disposed) return;
        disposed = true;
        using Batch batch = BeginBatch();
        ChangePending(null);
        foreach (CompiledLayer layer in registeredLayers.ToArray()) ReleaseLayer(layer);
        registeredLayers.Clear();
        sortedLayers = [];
        commandChains.Clear();
        commandResolvers.Clear();
        beforeInput.Clear();
        afterInput.Clear();
        layerFields.Clear();
        bindingFields.Clear();
        commandFields.Clear();
        addons.Clear();
        leaders.Clear();
        leaderTimers.Clear();
        foreach (IDisposable subscription in hostSubscriptions) Release(subscription);
        hostSubscriptions.Clear();
        StateChanged = null;
        PendingSequenceChanged = null;
        Dispatched = null;
        Diagnostic = null;
        stateChanged = false;
    }

    private void VerifyAccess()
    {
        if (!host.CheckAccess()) throw new InvalidOperationException("Keymap operations require the host owner thread.");
    }

    private void VerifyAlive()
    {
        VerifyAccess();
        ObjectDisposedException.ThrowIf(disposed || host.IsDestroyed, this);
    }

    private void VerifyStructure()
    {
        VerifyAlive();
        if (dispatchDepth != 0) throw new InvalidOperationException("Keymap structure cannot change during dispatch or compilation.");
    }

    private void OnOwner(Action action)
    {
        if (host.CheckAccess()) action();
        else host.TryPost(action);
    }

    private void FocusChanged()
    {
        VerifyAccess();
        if (disposed) return;
        using Batch batch = BeginBatch();
        focusRevision++;
        ChangePending(null, trace: true);
        stateChanged = true;
    }

    private void Release(IDisposable subscription)
    {
        try { subscription.Dispose(); }
        catch (Exception error) { Report("subscription-release", "A keymap subscription failed to release.", error); }
    }

    private void Report(string code, string message, Exception? error = null, bool isError = true,
        long? layerOrder = null, BindingInfo? binding = null)
    {
        if (Diagnostic is not { } listeners) return;
        KeymapDiagnostic diagnostic = new(code, message, isError, error) { LayerOrder = layerOrder, Binding = binding };
        foreach (Action<KeymapDiagnostic> listener in listeners.GetInvocationList())
        {
            try { listener(diagnostic); }
            catch (Exception) { /* A diagnostic listener cannot interrupt engine cleanup or dispatch. */ }
        }
    }

    private void Notify<T>(Action<T>? listeners, T value, string code, Func<bool>? stillCurrent = null)
    {
        if (listeners is null) return;
        foreach (Action<T> listener in listeners.GetInvocationList())
        {
            if (stillCurrent?.Invoke() == false) break;
            try { listener(value); }
            catch (Exception error) { Report(code, "A keymap listener failed.", error); }
        }
    }

    private Batch BeginBatch()
    {
        batchDepth++;
        return new(this);
    }

    private void EndBatch()
    {
        if (--batchDepth != 0 || notifyingState) return;
        notifyingState = true;
        try
        {
            for (int iterations = 0; stateChanged; iterations++)
            {
                stateChanged = false;
                if (iterations == 1000)
                {
                    Report("state-feedback", "Keymap state listeners did not settle.");
                    stateChanged = false;
                    break;
                }

                if (StateChanged is not { } listeners) break;
                foreach (Action listener in listeners.GetInvocationList())
                {
                    try { listener(); }
                    catch (Exception error) { Report("state-listener", "A keymap state listener failed.", error); }
                }
            }
        }
        finally { notifyingState = false; }
    }

    private readonly struct Batch(Keymap<TTarget, TEvent> keymap) : IDisposable
    {
        public void Dispose() => keymap.EndBatch();
    }

    private sealed class Subscription(Action unsubscribe) : IDisposable
    {
        private Action? unsubscribe = unsubscribe;

        public void Dispose()
        {
            if (unsubscribe is not { } action) return;
            unsubscribe = null;
            try { action(); }
            catch { unsubscribe = action; throw; }
        }
    }
}
