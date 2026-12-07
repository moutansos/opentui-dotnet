namespace Bbt.OpenTui.Keymap;

public sealed partial class Keymap<TTarget, TEvent>
{
    private readonly Dictionary<string, Action<object?, KeymapFieldContext>> layerFields = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Action<object?, KeymapFieldContext>> bindingFields = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Action<object?, KeymapFieldContext>> commandFields = new(StringComparer.Ordinal);

    public IDisposable RegisterLayerField<T>(string name, Action<T, KeymapFieldContext> compile) => RegisterField(layerFields, name, compile);
    public IDisposable RegisterBindingField<T>(string name, Action<T, KeymapFieldContext> compile) => RegisterField(bindingFields, name, compile);
    public IDisposable RegisterCommandField<T>(string name, Action<T, KeymapFieldContext> compile) => RegisterField(commandFields, name, compile);

    private IDisposable RegisterField<T>(Dictionary<string, Action<object?, KeymapFieldContext>> schema,
        string name, Action<T, KeymapFieldContext> compile)
    {
        VerifyStructure();
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(compile);
        schema.Add(name, (value, context) =>
        {
            if (value is T typed) compile(typed, context);
            else if (value is null && default(T) is null) compile(default!, context);
            else throw new ArgumentException($"Field '{name}' expects {typeof(T).Name}.");
        });
        return new Subscription(() =>
        {
            if (disposed) return;
            VerifyStructure();
            schema.Remove(name);
        });
    }

    /// <summary>Compiles a snapshot of the layer. Higher priority and then newer registrations win.</summary>
    public IDisposable RegisterLayer(KeymapLayer<TTarget, TEvent> layer)
    {
        VerifyStructure();
        ArgumentNullException.ThrowIfNull(layer);
        ArgumentNullException.ThrowIfNull(layer.Commands);
        ArgumentNullException.ThrowIfNull(layer.Bindings);
        if (!Enum.IsDefined(layer.TargetMode) || layer.Target is null && layer.TargetMode != KeymapTargetMode.FocusWithin)
            throw new ArgumentException("A valid focus mode and local target are required for a focus-only layer.", nameof(layer));
        if (layer.Target is { } target && host.IsTargetDestroyed(target))
            throw new ArgumentException("Cannot register a layer for a destroyed target.", nameof(layer));

        using Batch batch = BeginBatch();
        CompiledLayer compiled;
        dispatchDepth++;
        try
        {
            try { compiled = new(layer, ++nextLayerOrder, CompileFields(layer.Fields, layerFields, "layer")); }
            catch (Exception error)
            {
                Report("invalid-layer", "A keymap layer could not be compiled.", error);
                return new Subscription(static () => { });
            }
            foreach (KeymapCommand<TTarget, TEvent> command in layer.Commands.ToArray())
            {
                try
                {
                    CompiledCommand entry = CompileCommand(command, compiled);
                    if (!compiled.Commands.TryAdd(entry.Info.Name, entry))
                        Report("duplicate-command", $"The layer already defines command '{entry.Info.Name}'.");
                }
                catch (Exception error) { Report("invalid-command", "A command could not be compiled.", error); }
            }

            foreach (KeymapBinding<TTarget, TEvent> binding in layer.Bindings.ToArray())
            {
                try { CompileBinding(compiled, binding); }
                catch (Exception error) { Report("invalid-binding", "A key binding could not be compiled.", error); }
            }

            // A host or diagnostic listener can terminate while compilation is running.
            VerifyAlive();
            if (compiled.Bindings.Count == 0 && compiled.Commands.Count == 0)
            {
                compiled.Registered = false;
                return new Subscription(static () => { });
            }
            registeredLayers.Add(compiled);
            RebuildCatalog();
            SubscribeLayer(compiled);
            RevalidatePending();
            stateChanged = true;
        }
        finally { dispatchDepth--; }

        return new Subscription(() =>
        {
            if (disposed || !compiled.Registered) return;
            VerifyStructure();
            RemoveLayer(compiled);
        });
    }

    private void CompileBinding(CompiledLayer layer, KeymapBinding<TTarget, TEvent> binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(binding.Sequence);
        if (!Enum.IsDefined(binding.Kind) || binding.Kind == KeymapEventKind.Release && binding.Sequence.Count != 1)
            throw new ArgumentException("Release bindings require exactly one stroke and a valid event kind.", nameof(binding));

        string? command = binding.Command is { } name ? NormalizeName(name) : null;
        bool executable = command is not null || binding.Handler is not null;
        SequenceNode root = binding.Kind == KeymapEventKind.Press ? layer.Press : layer.Release;
        if (options.AmbiguityTimeout is null && options.ResolveAmbiguity is null && executable && root.Conflicts(binding.Sequence))
        {
            Report("ambiguous-binding", $"'{binding.Sequence}' conflicts with an earlier exact binding or prefix; configure ambiguity resolution to allow both.");
            return;
        }

        KeymapFieldContext conditions = CompileFields(binding.Fields, bindingFields, "binding");
        CompiledBinding compiled = new(new(binding.Sequence, command, binding.Handler is not null, binding.Kind,
            binding.PreventDefault, binding.Fallthrough, conditions.Attributes.AsReadOnly()), binding.Handler, conditions);
        layer.Bindings.Add(compiled);
        root.Add(compiled);
    }

    private CompiledCommand CompileCommand(KeymapCommand<TTarget, TEvent> command, CompiledLayer? layer)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Handler);
        string name = NormalizeName(command.Name);
        IReadOnlyDictionary<string, object?> fields = command.Fields is null ? EmptyData :
            new Dictionary<string, object?>(command.Fields, StringComparer.Ordinal).AsReadOnly();
        KeymapFieldContext conditions = CompileFields(fields, commandFields, null);
        if (layer is null && conditions.ReactiveMatchers.Count != 0)
            throw new InvalidOperationException($"Resolver command '{name}' cannot use reactive matchers; register it in a layer instead.");
        return new(new(name, command.Namespace, fields, conditions.Attributes.AsReadOnly()), command.Handler, conditions, layer);
    }

    private static string NormalizeName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        string trimmed = name.Trim();
        if (trimmed.Length == 0 || trimmed.Any(char.IsWhiteSpace))
            throw new ArgumentException("Command names must be non-empty and contain no whitespace.", nameof(name));
        return trimmed;
    }

    private KeymapFieldContext CompileFields(IReadOnlyDictionary<string, object?>? source,
        Dictionary<string, Action<object?, KeymapFieldContext>> schema, string? warnUnknown)
    {
        KeymapFieldContext context = new();
        try
        {
            foreach ((string name, object? value) in source ?? EmptyData)
            {
                if (schema.TryGetValue(name, out Action<object?, KeymapFieldContext>? compile))
                {
                    try { compile(value, context); }
                    catch (Exception error) { throw new InvalidOperationException($"Field '{name}': {error.Message}", error); }
                }
                else if (warnUnknown is not null) Report("unknown-field", $"Unknown {warnUnknown} field '{name}'.", isError: false);
            }
            return context;
        }
        finally { context.Seal(); }
    }

    private void SubscribeLayer(CompiledLayer layer)
    {
        if (layer.Target is { } target)
        {
            try
            {
                if (host.SubscribeTargetDestroyed(target, () => RemoveLayer(layer)) is { } subscription)
                    AddSubscription(layer, subscription);
            }
            catch (Exception error) { Report("target-subscribe", "A target lifetime subscription failed.", error); }
        }

        IEnumerable<IReactiveKeymapMatcher> matchers = layer.Commands.Values.SelectMany(command => command.Conditions.ReactiveMatchers)
            .Concat(layer.Bindings.SelectMany(binding => binding.Conditions.ReactiveMatchers)).Concat(layer.Conditions.ReactiveMatchers);
        foreach (IReactiveKeymapMatcher matcher in matchers.Distinct<IReactiveKeymapMatcher>(ReferenceEqualityComparer.Instance))
        {
            if (!layer.Registered) break;
            void Changed() => OnOwner(() =>
            {
                if (disposed || host.IsDestroyed || !layer.Registered) return;
                using Batch batch = BeginBatch();
                RevalidatePending();
                stateChanged = true;
            });
            try
            {
                matcher.Changed += Changed;
                AddSubscription(layer, new Subscription(() => matcher.Changed -= Changed));
            }
            catch (Exception error) { Report("matcher-subscribe", "A reactive keymap matcher failed to subscribe.", error); }
        }
    }

    private void AddSubscription(CompiledLayer layer, IDisposable subscription)
    {
        if (layer.Registered) layer.Subscriptions.Add(subscription);
        else Release(subscription);
    }

    private void RemoveLayer(CompiledLayer layer)
    {
        VerifyAccess();
        if (!registeredLayers.Remove(layer)) return;
        using Batch batch = BeginBatch();
        RebuildCatalog();
        ReleaseLayer(layer);
        RevalidatePending();
        stateChanged = true;
    }

    private void ReleaseLayer(CompiledLayer layer)
    {
        layer.Registered = false;
        foreach (IDisposable subscription in layer.Subscriptions) Release(subscription);
        layer.Subscriptions.Clear();
    }

    private bool Matches(KeymapFieldContext conditions, IReadOnlyDictionary<string, object?>? snapshot = null)
    {
        snapshot ??= data;
        foreach ((string name, object? required) in conditions.Requirements)
            if (!snapshot.TryGetValue(name, out object? value) || !KeymapFieldContext.SameValue(required, value)) return false;

        try { return conditions.Matchers.All(matcher => matcher(snapshot)); }
        catch (Exception error)
        {
            Report("matcher-error", "A keymap condition failed.", error);
            return false;
        }
    }

    private HashSet<TTarget> FocusPath(TTarget? focused)
    {
        HashSet<TTarget> path = new(ReferenceEqualityComparer.Instance);
        for (TTarget? target = focused ?? host.Root; target is not null && path.Add(target); target = host.GetParent(target)) { }
        return path;
    }

    private bool IsLayerLive(CompiledLayer layer) => layer.Registered &&
        (layer.Target is not { } target || !host.IsTargetDestroyed(target));

    private bool InScope(CompiledLayer layer, TTarget? focused, HashSet<TTarget> path) => IsLayerLive(layer) &&
        (layer.Target is not { } target || (layer.TargetMode == KeymapTargetMode.Focus ? ReferenceEquals(focused, target) : path.Contains(target)));

    private sealed class CompiledLayer(KeymapLayer<TTarget, TEvent> layer, long order, KeymapFieldContext conditions)
    {
        internal KeymapLayerInfo<TTarget> Info { get; } = new(layer.Target, layer.TargetMode, layer.Priority, order, conditions.Attributes.AsReadOnly());
        internal TTarget? Target => Info.Target;
        internal KeymapTargetMode TargetMode => Info.TargetMode;
        internal int Priority => Info.Priority;
        internal long Order => Info.Order;
        internal KeymapFieldContext Conditions { get; } = conditions;
        internal bool Registered { get; set; } = true;
        internal Dictionary<string, CompiledCommand> Commands { get; } = new(StringComparer.Ordinal);
        internal List<CompiledBinding> Bindings { get; } = [];
        internal List<IDisposable> Subscriptions { get; } = [];
        internal SequenceNode Press { get; } = new();
        internal SequenceNode Release { get; } = new();
    }

    private sealed record CompiledCommand(CommandInfo Info, KeymapCommandHandler<TTarget, TEvent> Handler,
        KeymapFieldContext Conditions, CompiledLayer? Layer);

    private sealed class CompiledBinding(BindingInfo info, KeymapCommandHandler<TTarget, TEvent>? handler, KeymapFieldContext conditions)
    {
        internal BindingInfo Info { get; } = info;
        internal KeymapCommandHandler<TTarget, TEvent>? Handler { get; } = handler;
        internal KeymapFieldContext Conditions { get; } = conditions;
        internal bool Executable => Handler is not null || Info.Command is not null;
    }

    private sealed class SequenceNode
    {
        internal Dictionary<KeyStroke, SequenceNode> Children { get; } = [];
        internal List<CompiledBinding> Exact { get; } = [];
        internal List<CompiledBinding> Longer { get; } = [];

        internal bool Conflicts(KeySequence sequence)
        {
            SequenceNode node = this;
            foreach (KeyStroke stroke in sequence)
            {
                if (node.Exact.Any(binding => binding.Executable)) return true;
                if (!node.Children.TryGetValue(stroke, out SequenceNode? child)) return false;
                node = child;
            }
            return node.Longer.Any(binding => binding.Executable);
        }

        internal void Add(CompiledBinding binding)
        {
            SequenceNode node = this;
            foreach (KeyStroke stroke in binding.Info.Sequence)
            {
                node.Longer.Add(binding);
                if (!node.Children.TryGetValue(stroke, out SequenceNode? child)) node.Children.Add(stroke, child = new());
                node = child;
            }
            node.Exact.Add(binding);
        }
    }
}
