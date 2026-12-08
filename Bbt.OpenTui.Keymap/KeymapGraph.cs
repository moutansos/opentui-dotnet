namespace Bbt.OpenTui.Keymap;

[Flags]
public enum KeymapInactiveReason
{
    None = 0, Focus = 1, LayerDisabled = 2, BindingDisabled = 4, CommandDisabled = 8,
    CommandUnresolved = 16, CommandOutOfScope = 32, Shadowed = 64, NoAction = 128,
}

public sealed record KeymapGraphSnapshot<TTarget>(TTarget? Focused, KeySequence? PendingSequence,
    IReadOnlyList<ActiveKey> ActiveKeys, IReadOnlyList<KeymapLayerSnapshot<TTarget>> Layers) where TTarget : class;

public sealed record KeymapLayerSnapshot<TTarget>(KeymapLayerInfo<TTarget> Layer, bool InScope, bool Enabled,
    IReadOnlyDictionary<string, object?> Fields, IReadOnlyList<KeymapCommandSnapshot> Commands,
    IReadOnlyList<KeymapBindingSnapshot> Bindings, IReadOnlyList<KeymapSequenceNodeSnapshot> Nodes,
    IReadOnlyList<UnresolvedKeymapBinding> UnresolvedBindings) where TTarget : class
{
    public bool Active => InScope && Enabled;
}

public sealed record KeymapCommandSnapshot(CommandInfo Command, KeymapInactiveReason Reasons)
{
    public bool Active => (Reasons & ~KeymapInactiveReason.Shadowed) == 0;
    public bool Reachable => Reasons == 0;
}

public sealed record KeymapBindingSnapshot(BindingInfo Binding, KeymapInactiveReason Reasons)
{
    public bool Active => (Reasons & ~KeymapInactiveReason.Shadowed) == 0;
    public bool Reachable => Reasons == 0;
}

/// <summary>Parent and exact-binding indices refer to the containing layer's node and binding lists.</summary>
public sealed record KeymapSequenceNodeSnapshot(int? ParentIndex, KeymapEventKind Kind, KeySequence? Sequence,
    bool Active, bool Reachable, bool Pending, bool PendingPath, IReadOnlyList<int> ExactBindings);

public sealed record UnresolvedKeymapBinding(string Expression, KeymapEventKind Kind, IReadOnlyList<string> MissingTokens);

public sealed partial class Keymap<TTarget, TEvent>
{
    private void AnalyzeBindings(CompiledLayer layer)
    {
        if (!HasAddon(Addon.DeadWarnings) && !HasAddon(Addon.UnresolvedWarnings)) return;
        FocusScope scope = GetScope();
        foreach (CompiledBinding binding in layer.Bindings)
        {
            BindingInfo info = binding.Info;
            string display = info.Display ?? info.Sequence.ToString();
            if (HasAddon(Addon.DeadWarnings) && !binding.Executable)
            {
                SequenceNode node = layer.GetNode(info);
                if (info.Kind == KeymapEventKind.Release || !node.Exact.Concat(node.Longer).Any(candidate => candidate.Executable))
                    Warn("dead-binding", $"Binding '{display}' has no action or continuation in its layer.");
            }

            if (HasAddon(Addon.UnresolvedWarnings) && info.Command is { } name && FindCommand(name, scope, CommandVisibility.Registered) is null)
                Warn("unresolved-command", $"Command '{name}' for binding '{display}' is not registered or resolved.");

            void Warn(string code, string message)
            {
                if (binding.Definition.Warnings.Add(code))
                    Report(code, message, isError: false, layerOrder: layer.Order, binding: info);
            }
        }
    }

    /// <summary>Projects the compiled graph without changing focus. Reachability is static; handlers may reject at runtime.</summary>
    public KeymapGraphSnapshot<TTarget> GetGraphSnapshot(KeymapFocus<TTarget>? focus = null, bool includeTargets = true)
    {
        VerifyAlive();
        using Batch batch = BeginBatch();
        using CallbackScope callbacks = GuardCallbacks();
        bool useCurrentFocus = focus is null || ReferenceEquals(focus.Value.Target, host.Focused);
        if (useCurrentFocus) RevalidatePending();
        FocusScope scope = GetScope(focus);
        Pending? projectedPending = useCurrentFocus && ReferenceEquals(scope.Focused, pending?.Focused) ? pending : null;
        HashSet<string> reachableCommands = new(StringComparer.Ordinal);
        Dictionary<string, (CommandInfo? Active, KeymapInactiveReason Reason)> resolutions = new(StringComparer.Ordinal);
        CompiledLayer[] layerOrder = sortedLayers;
        var layerStates = layerOrder.ToDictionary(layer => layer, layer =>
        {
            bool inScope = InScope(layer, scope.Focused, scope.Path);
            bool enabled = Matches(layer.Conditions);
            KeymapInactiveReason reason = (inScope ? 0 : KeymapInactiveReason.Focus) | (enabled ? 0 : KeymapInactiveReason.LayerDisabled);
            return (InScope: inScope, Enabled: enabled, Reason: reason);
        });
        var bindingStates = layerOrder.SelectMany(layer => layer.Bindings.Select(binding => (Binding: binding,
            Snapshot: InspectBinding(layer, binding, layerStates[layer].Reason)))).ToDictionary(entry => entry.Binding, entry => entry.Snapshot);
        HashSet<CompiledBinding> reachable = GetReachableGraphBindings(
            layerOrder.Where(layer => layerStates[layer].Reason == 0), binding => bindingStates[binding].Active);

        List<KeymapLayerSnapshot<TTarget>> layers = [];
        foreach (CompiledLayer layer in layerOrder)
        {
            var (inScope, enabled, layerReason) = layerStates[layer];
            KeymapCommandSnapshot[] commands = layer.Commands.Values.Select(command =>
            {
                KeymapInactiveReason reason = layerReason;
                if (!Matches(command.Conditions)) reason |= KeymapInactiveReason.CommandDisabled;
                if (reason == 0 && !reachableCommands.Add(command.Info.Name)) reason = KeymapInactiveReason.Shadowed;
                return new KeymapCommandSnapshot(command.Info, reason);
            }).ToArray();

            KeymapBindingSnapshot[] bindings = layer.Bindings.Select(binding =>
            {
                KeymapBindingSnapshot snapshot = bindingStates[binding];
                return snapshot.Active && !reachable.Contains(binding) ? snapshot with { Reasons = KeymapInactiveReason.Shadowed } : snapshot;
            }).ToArray();

            UnresolvedKeymapBinding[] unresolved = layer.Definitions.Select(definition => new UnresolvedKeymapBinding(
                definition.Parsed.Display ?? "", definition.Binding.Kind, Array.AsReadOnly(definition.Parsed.Parts
                    .Select(part => part.Token).OfType<string>().Distinct().Where(token => !leaders.ContainsKey(token)).ToArray())))
                .Where(binding => binding.MissingTokens.Count != 0).ToArray();
            layers.Add(new(includeTargets ? layer.Info : layer.Info with { Target = null }, inScope, enabled,
                layer.Fields, Array.AsReadOnly(commands), Array.AsReadOnly(bindings),
                SnapshotNodes(layer, bindings, projectedPending, layerReason == 0), Array.AsReadOnly(unresolved)));
        }
        return new(includeTargets ? scope.Focused : null, projectedPending?.Sequence, GetActiveKeys(scope, projectedPending), layers.AsReadOnly());

        KeymapBindingSnapshot InspectBinding(CompiledLayer layer, CompiledBinding binding, KeymapInactiveReason reason)
        {
            BindingInfo info = binding.Info;
            if (!Matches(binding.Conditions)) reason |= KeymapInactiveReason.BindingDisabled;
            if (info.Command is { } name)
            {
                if (!resolutions.TryGetValue(name, out var resolution))
                    resolutions.Add(name, resolution = ExplainCommand(name, scope));
                reason |= resolution.Reason;
                info = info with { CommandInfo = resolution.Active };
            }
            else if (!binding.Executable)
            {
                SequenceNode node = layer.GetNode(info);
                if (info.Kind == KeymapEventKind.Release || !node.Exact.Concat(node.Longer).Any(candidate =>
                    candidate.Executable && IsBindingVisible(candidate, scope))) reason |= KeymapInactiveReason.NoAction;
            }
            return new(info, reason);
        }
    }

    private HashSet<CompiledBinding> GetReachableGraphBindings(IEnumerable<CompiledLayer> activeLayers, Func<CompiledBinding, bool> visible)
    {
        HashSet<CompiledBinding> reachable = [];
        Stack<(List<SequenceNode> Nodes, bool Press, bool Continuing)> work = new();
        CompiledLayer[] layers = activeLayers.ToArray();
        PushChildren(layers.Select(layer => layer.Press), press: true, continuing: false);
        PushChildren(layers.Select(layer => layer.Release), press: false, continuing: false);
        while (work.TryPop(out var step))
        {
            bool handled = false;
            for (int index = 0; index < step.Nodes.Count; index++)
            {
                SequenceNode node = step.Nodes[index];
                bool capture = step.Press && !(step.Continuing && handled) && CanContinue(node);
                if (capture)
                {
                    SequenceNode[] captured = step.Nodes.Skip(index).Where(CanContinue).ToArray();
                    foreach (SequenceNode capturedNode in captured)
                        foreach (CompiledBinding label in capturedNode.Exact.Where(binding => !binding.Executable && visible(binding)))
                            reachable.Add(label);
                    PushChildren(captured, press: true, continuing: true);
                    // An exact match at the capturing node permits disambiguation. Show both
                    // outcomes without invoking the app's policy or assuming a handler rejects.
                    if (!SupportsAmbiguity || !node.Exact.Any(binding => binding.Executable && visible(binding))) break;
                }

                bool stopped = false;
                foreach (CompiledBinding binding in node.Exact.Where(visible))
                {
                    reachable.Add(binding);
                    if (!binding.Executable) continue;
                    handled = true;
                    if (!binding.Info.Fallthrough) { stopped = true; break; }
                }
                if (stopped) break;
            }
        }
        return reachable;

        bool CanContinue(SequenceNode node) => node.Longer.Any(binding => binding.Executable && visible(binding));

        void PushChildren(IEnumerable<SequenceNode> nodes, bool press, bool continuing)
        {
            Dictionary<KeyStroke, List<SequenceNode>> byStroke = [];
            foreach (SequenceNode node in nodes)
                foreach ((KeyStroke stroke, SequenceNode child) in node.Children)
                {
                    if (!byStroke.TryGetValue(stroke, out List<SequenceNode>? matches)) byStroke.Add(stroke, matches = []);
                    matches.Add(child);
                }
            foreach (List<SequenceNode> matches in byStroke.Values) work.Push((matches, press, continuing));
        }
    }

    private (CommandInfo?, KeymapInactiveReason) ExplainCommand(string name, FocusScope scope)
    {
        CommandInfo? active = FindCommand(name, scope, CommandVisibility.Active, out CommandInput input);
        if (active is not null) return (active, KeymapInactiveReason.None);
        if (input.Name is not null && commandChains.TryGetValue(input.Name, out List<CompiledCommand>? chain))
            return (null, chain.Any(command => InScope(command.Layer!, scope.Focused, scope.Path))
                ? KeymapInactiveReason.CommandDisabled : KeymapInactiveReason.CommandOutOfScope);
        return (null, FindCommand(name, scope, CommandVisibility.Registered) is null
            ? KeymapInactiveReason.CommandUnresolved : KeymapInactiveReason.CommandDisabled);
    }

    private static IReadOnlyList<KeymapSequenceNodeSnapshot> SnapshotNodes(CompiledLayer layer,
        KeymapBindingSnapshot[] bindings, Pending? snapshotPending, bool layerActive)
    {
        List<KeymapSequenceNodeSnapshot> nodes = [];
        Dictionary<CompiledBinding, int> indices = new();
        for (int index = 0; index < layer.Bindings.Count; index++) indices.Add(layer.Bindings[index], index);
        HashSet<SequenceNode> pendingPath = [];
        Cursor? captured = snapshotPending?.Cursors.FirstOrDefault(cursor => ReferenceEquals(cursor.Layer, layer));
        SequenceNode? pendingNode = captured?.Node;
        for (Cursor? cursor = captured; cursor is not null; cursor = cursor.Previous) pendingPath.Add(cursor.Node);
        if (pendingNode is not null) pendingPath.Add(layer.Press);

        AddTree(layer.Press, KeymapEventKind.Press);
        AddTree(layer.Release, KeymapEventKind.Release);
        return nodes.AsReadOnly();

        void AddTree(SequenceNode root, KeymapEventKind kind)
        {
            Stack<(SequenceNode Node, int? Parent, KeySequence? Sequence)> remaining = new();
            remaining.Push((root, null, null));
            while (remaining.TryPop(out var next))
            {
                int index = nodes.Count;
                var exact = next.Node.Exact.Select(binding => indices[binding]).ToArray();
                var descendants = next.Node.Exact.Concat(next.Node.Longer);
                nodes.Add(new(next.Parent, kind, next.Sequence,
                    next.Parent is null ? layerActive : descendants.Any(binding => bindings[indices[binding]].Active),
                    descendants.Any(binding => bindings[indices[binding]].Reachable),
                    ReferenceEquals(next.Node, pendingNode), pendingPath.Contains(next.Node), Array.AsReadOnly(exact)));
                foreach ((KeyStroke stroke, SequenceNode child) in next.Node.Children.Reverse())
                    remaining.Push((child, index, next.Sequence is null ? new(stroke) : new([.. next.Sequence, stroke])));
            }
        }
    }

}
