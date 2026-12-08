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
    public IDisposable RegisterLayer(KeymapLayer<TTarget, TEvent> layer) => RegisterLayer(layer, null);

    internal IDisposable RegisterLayer(KeymapLayer<TTarget, TEvent> layer, IDisposable? lifetime)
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
            try
            {
                compiled = new(layer, ++nextLayerOrder, CompileFields(layer.Fields, layerFields, FieldKind.Layer), CompileAliases(layer.Fields));
            }
            catch (Exception error)
            {
                Report("invalid-layer", "A keymap layer could not be compiled.", error);
                if (lifetime is not null) Release(lifetime);
                return new Subscription(static () => { });
            }
            foreach (KeymapCommand<TTarget, TEvent> command in layer.Commands.ToArray())
            {
                try
                {
                    foreach (KeymapCommand<TTarget, TEvent> definition in ExpandExCommand(command))
                    {
                        CompiledCommand entry = CompileCommand(definition, compiled);
                        if (!compiled.Commands.TryAdd(entry.Info.Name, entry))
                            Report("duplicate-command", $"The layer already defines command '{entry.Info.Name}'.");
                    }
                }
                catch (Exception error) { Report("invalid-command", "A command could not be compiled.", error); }
            }

            foreach (KeymapBinding<TTarget, TEvent> binding in layer.Bindings.ToArray())
            {
                try { PrepareBinding(compiled, binding); }
                catch (Exception error) { Report("invalid-binding", "A key binding could not be compiled.", error); }
            }

            // A host or diagnostic listener can terminate while compilation is running.
            VerifyAlive();
            if (compiled.Definitions.Count == 0 && compiled.Commands.Count == 0)
            {
                compiled.Registered = false;
                if (lifetime is not null) Release(lifetime);
                return new Subscription(static () => { });
            }
            registeredLayers.Add(compiled);
            if (lifetime is not null) AddSubscription(compiled, lifetime);
            RebuildCatalog();
            SubscribeLayer(compiled);
            AnalyzeBindings(compiled);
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

    private void PrepareBinding(CompiledLayer layer, KeymapBinding<TTarget, TEvent> binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        KeySyntax.Parsed[] parsed = binding.Expression is { } text ? ParseBinding(text) :
            [new((binding.Sequence ?? throw new ArgumentException("A binding requires a sequence.")).Select(stroke => new KeySyntax.Part(stroke)).ToArray())];
        if (!Enum.IsDefined(binding.Kind) || binding.Kind == KeymapEventKind.Release && parsed.Any(sequence => sequence.Parts.Length != 1))
            throw new ArgumentException("Release bindings require exactly one stroke and a valid event kind.", nameof(binding));

        string? command = binding.Command is { } name ? ParseCommandInput(name).Raw : null;
        KeymapFieldContext conditions = CompileFields(binding.Fields, bindingFields, FieldKind.Binding);
        HashSet<string> warnings = new(StringComparer.Ordinal);
        foreach (KeySyntax.Parsed sequence in parsed)
        {
            BindingDefinition definition = new(sequence, binding, command, conditions, warnings);
            layer.Definitions.Add(definition);
            CompileDefinition(layer, definition);
        }
    }

    private void BuildBindings(CompiledLayer layer)
    {
        layer.Bindings.Clear();
        layer.Press = new();
        layer.Release = new();
        layer.HasAmbiguity = false;
        foreach (BindingDefinition definition in layer.Definitions) CompileDefinition(layer, definition);
    }

    private void CompileDefinition(CompiledLayer layer, BindingDefinition definition)
    {
        KeyStroke[] strokes = new KeyStroke[definition.Parsed.Parts.Length];
        for (int index = 0; index < strokes.Length; index++)
        {
            KeySyntax.Part part = definition.Parsed.Parts[index];
            if (part.Token is not { } token) strokes[index] = part.Stroke;
            else if (!leaders.TryGetValue(token, out strokes[index]) && definition.MissingTokens.Add(token))
                Report("unknown-token", $"Unknown binding token '<{token}>' in '{definition.Parsed.Display}'.", isError: false, layerOrder: layer.Order);
        }
        if (strokes.Any(stroke => stroke.Name is null)) return;

        AddBinding(layer, definition, new(strokes), definition.Parsed.Display);
        if (strokes.Length == 1 && layer.Aliases?.TryGetValue(strokes[0].Name, out string? alias) == true && alias != strokes[0].Name)
            AddBinding(layer, definition, new(new KeyStroke(alias, strokes[0].Modifiers)), definition.Parsed.Display ?? strokes[0].ToString());
    }

    private void AddBinding(CompiledLayer layer, BindingDefinition definition, KeySequence sequence, string? display)
    {
        KeymapBinding<TTarget, TEvent> binding = definition.Binding;
        SequenceNode root = binding.Kind == KeymapEventKind.Press ? layer.Press : layer.Release;
        if ((definition.Command is not null || binding.Handler is not null) && root.Conflicts(sequence))
        {
            layer.HasAmbiguity = true;
            if (!SupportsAmbiguity)
            {
                Report("ambiguous-binding", $"'{sequence}' conflicts with an earlier exact binding or prefix; configure ambiguity resolution to allow both.");
                return;
            }
        }

        CompiledBinding compiled = new(new(sequence, definition.Command, binding.Handler is not null, binding.Kind,
            binding.PreventDefault, binding.Fallthrough, definition.Conditions.Attributes.AsReadOnly()) { Display = display }, definition);
        layer.Bindings.Add(compiled);
        root.Add(compiled);
    }

    private void RefreshBindings(Func<CompiledLayer, bool> affected)
    {
        using Batch batch = BeginBatch();
        using CallbackScope callbacks = GuardCallbacks();
        CompiledLayer[] changed = registeredLayers.Where(affected).ToArray();
        if (changed.Length == 0) return;
        foreach (CompiledLayer layer in changed)
        {
            if (disposed || host.IsDestroyed) return;
            if (!layer.Registered) continue;
            BuildBindings(layer);
            AnalyzeBindings(layer);
        }
        if (pending?.Cursors.Any(cursor => changed.Contains(cursor.Layer)) == true ||
            deferred?.ExactCandidates.Any(cursor => changed.Contains(cursor.Layer)) == true) ChangePending(null, trace: true);
        stateChanged = true;
    }

    private CompiledCommand CompileCommand(KeymapCommand<TTarget, TEvent> command, CompiledLayer? layer)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Handler);
        string name = NormalizeName(command.Name);
        IReadOnlyDictionary<string, object?> fields = command.Fields is null ? EmptyData :
            new Dictionary<string, object?>(command.Fields, StringComparer.Ordinal).AsReadOnly();
        KeymapFieldContext conditions = CompileFields(fields, commandFields, FieldKind.Command);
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
        Dictionary<string, Action<object?, KeymapFieldContext>> schema, FieldKind kind)
    {
        KeymapFieldContext context = new();
        try
        {
            foreach ((string name, object? value) in source ?? EmptyData)
            {
                try
                {
                    if (schema.TryGetValue(name, out Action<object?, KeymapFieldContext>? compile)) compile(value, context);
                    else if (!CompileAddonField(kind, name, value, context) && kind != FieldKind.Command)
                        Report("unknown-field", $"Unknown {kind.ToString().ToLowerInvariant()} field '{name}'.", isError: false);
                }
                catch (Exception error) { throw new InvalidOperationException($"Field '{name}': {error.Message}", error); }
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
            .Concat(layer.Definitions.SelectMany(binding => binding.Conditions.ReactiveMatchers)).Concat(layer.Conditions.ReactiveMatchers);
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

    private sealed class CompiledLayer(KeymapLayer<TTarget, TEvent> layer, long order, KeymapFieldContext conditions,
        IReadOnlyDictionary<string, string>? aliases)
    {
        internal KeymapLayerInfo<TTarget> Info { get; } = new(layer.Target, layer.TargetMode, layer.Priority, order, conditions.Attributes.AsReadOnly());
        internal IReadOnlyDictionary<string, object?> Fields { get; } = layer.Fields is null ? EmptyData :
            new Dictionary<string, object?>(layer.Fields, StringComparer.Ordinal).AsReadOnly();
        internal TTarget? Target => Info.Target;
        internal KeymapTargetMode TargetMode => Info.TargetMode;
        internal int Priority => Info.Priority;
        internal long Order => Info.Order;
        internal KeymapFieldContext Conditions { get; } = conditions;
        internal IReadOnlyDictionary<string, string>? Aliases { get; } = aliases;
        internal bool Registered { get; set; } = true;
        internal bool HasAmbiguity { get; set; }
        internal Dictionary<string, CompiledCommand> Commands { get; } = new(StringComparer.Ordinal);
        internal List<BindingDefinition> Definitions { get; } = [];
        internal List<CompiledBinding> Bindings { get; } = [];
        internal List<IDisposable> Subscriptions { get; } = [];
        internal SequenceNode Press { get; set; } = new();
        internal SequenceNode Release { get; set; } = new();

        internal bool UsesToken(string name) => Definitions.Any(definition => definition.Parsed.Parts.Any(part => part.Token == name));

        internal SequenceNode GetNode(BindingInfo binding)
        {
            SequenceNode node = binding.Kind == KeymapEventKind.Press ? Press : Release;
            foreach (KeyStroke stroke in binding.Sequence) node = node.Children[stroke];
            return node;
        }
    }

    private sealed record CompiledCommand(CommandInfo Info, KeymapCommandHandler<TTarget, TEvent> Handler,
        KeymapFieldContext Conditions, CompiledLayer? Layer);

    private sealed record BindingDefinition(KeySyntax.Parsed Parsed, KeymapBinding<TTarget, TEvent> Binding,
        string? Command, KeymapFieldContext Conditions, HashSet<string> Warnings)
    {
        internal HashSet<string> MissingTokens { get; } = new(StringComparer.Ordinal);
    }

    private sealed class CompiledBinding(BindingInfo info, BindingDefinition definition)
    {
        internal BindingInfo Info { get; } = info;
        internal BindingDefinition Definition { get; } = definition;
        internal KeymapCommandHandler<TTarget, TEvent>? Handler => Definition.Binding.Handler;
        internal KeymapFieldContext Conditions => Definition.Conditions;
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
