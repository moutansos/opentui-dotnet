using System.Globalization;
using System.Numerics;

namespace Bbt.OpenTui.Keymap;

public sealed partial class Keymap<TTarget, TEvent>
{
    private Dictionary<string, List<CompiledCommand>> commandChains = new(StringComparer.Ordinal);
    private readonly List<Resolver> commandResolvers = [];

    private void RebuildCatalog()
    {
        sortedLayers = registeredLayers.OrderByDescending(layer => layer.Priority).ThenByDescending(layer => layer.Order).ToArray();
        Dictionary<string, List<CompiledCommand>> chains = new(StringComparer.Ordinal);
        foreach (CompiledLayer layer in sortedLayers)
        {
            foreach ((string name, CompiledCommand command) in layer.Commands)
            {
                if (!chains.TryGetValue(name, out List<CompiledCommand>? chain)) chains.Add(name, chain = []);
                chain.Add(command);
            }
        }
        commandChains = chains;
    }

    /// <summary>Adds a side-effect-free fallback resolver. Its candidate is selected with the named invocation's initial state.
    /// Newest prepended resolver runs first.</summary>
    public IDisposable RegisterCommandResolver(Func<CommandResolutionContext<TTarget>, CommandResolution<TTarget, TEvent>?> resolve,
        bool prepend = false)
    {
        VerifyStructure();
        ArgumentNullException.ThrowIfNull(resolve);
        Resolver resolver = new(resolve);
        if (prepend) commandResolvers.Insert(0, resolver);
        else commandResolvers.Add(resolver);
        InvalidateCommands();
        return new Subscription(() =>
        {
            if (disposed) return;
            VerifyStructure();
            commandResolvers.Remove(resolver);
            InvalidateCommands();
        });
    }

    private void InvalidateCommands()
    {
        using Batch batch = BeginBatch();
        using CallbackScope callbacks = GuardCallbacks();
        RevalidatePending();
        stateChanged = true;
    }

    /// <summary>Runs registered commands by precedence, ignoring focus and conditions.</summary>
    public CommandResult RunCommand(string name, CommandOptions<TTarget, TEvent>? invocation = null) =>
        InvokeCommand(name, invocation, CommandVisibility.Registered);

    /// <summary>Runs commands that are active for the selected focus and current runtime data.</summary>
    public CommandResult DispatchCommand(string name, CommandOptions<TTarget, TEvent>? invocation = null) =>
        InvokeCommand(name, invocation, CommandVisibility.Active);

    private CommandResult InvokeCommand(string name, CommandOptions<TTarget, TEvent>? invocation, CommandVisibility visibility)
    {
        VerifyAlive();
        using Batch batch = BeginBatch();
        using CallbackScope callbacks = GuardCallbacks();
        FocusScope scope = GetScope(invocation?.Focus);
        return ExecuteNamed(name, invocation?.Event, scope, visibility,
            invocation?.Target, null, invocation?.Payload, out _, out _);
    }

    private CommandResult ExecuteNamed(string name, TEvent? input, FocusScope scope, CommandVisibility visibility,
        TTarget? targetOverride, TTarget? bindingTarget, object? payload, out bool invoked, out bool resolutionFailed, bool fromInput = false)
    {
        invoked = false;
        resolutionFailed = false;
        CommandInput commandInput;
        try { commandInput = ParseCommandInput(name); }
        catch (ArgumentException) { return new(CommandStatus.InvalidArguments); }
        input ??= host.CreateCommandEvent();
        name = commandInput.Name;
        payload = commandInput.WrapPayload(payload);
        IReadOnlyDictionary<string, object?> snapshot = data;
        List<CompiledCommand> candidates = [];
        CommandResult? inactive = null, disabled = null, rejected = null;
        if (commandChains.TryGetValue(name, out List<CompiledCommand>? chain))
        {
            foreach (CompiledCommand command in chain)
            {
                if (DispatchInterrupted(fromInput)) break;
                CompiledLayer layer = command.Layer!;
                if (visibility != CommandVisibility.Registered)
                {
                    if (!InScope(layer, scope.Focused, scope.Path))
                    {
                        inactive ??= new(CommandStatus.Inactive, command.Info);
                        continue;
                    }
                    if (!Matches(layer.Conditions, snapshot) || !Matches(command.Conditions, snapshot))
                    {
                        disabled ??= new(CommandStatus.Disabled, command.Info);
                        continue;
                    }
                }

                candidates.Add(command);
            }
        }

        // Resolve now so a rejected handler cannot change eligibility; report fallback errors only if reached.
        ResolvedCommand? resolved = ResolveFallback(name, scope, visibility, snapshot, payload, out List<Exception>? errors, fromInput);
        foreach (CompiledCommand command in candidates)
        {
            if (DispatchInterrupted(fromInput)) break;
            CompiledLayer layer = command.Layer!;
            // Conditions and focus are frozen, but the original registration and its target must still be live.
            if (!IsLayerLive(layer))
            {
                inactive ??= new(CommandStatus.Inactive, command.Info);
                continue;
            }
            invoked = true;
            CommandResult result = Execute(command.Handler, input, scope.Focused, targetOverride ?? layer.Target ?? bindingTarget,
                snapshot, command.Info, commandInput.Raw, payload, fromInput);
            if (result.Status is CommandStatus.Handled or CommandStatus.Error) return result;
            rejected = result;
        }

        if (DispatchInterrupted(fromInput)) return rejected ?? new(CommandStatus.Inactive);
        resolutionFailed = ReportResolverErrors(name, errors);
        if (resolved is not null)
        {
            invoked = true;
            CommandResult result = Execute(resolved.Command.Handler, input, scope.Focused, targetOverride ?? resolved.Target ?? bindingTarget,
                snapshot, resolved.Command.Info, resolved.Input ?? commandInput.Raw, resolved.Payload ?? payload, fromInput);
            if (result.Status is CommandStatus.Handled or CommandStatus.Error)
            {
                resolutionFailed = false;
                return result;
            }
            rejected = result;
        }

        return resolutionFailed ? new(CommandStatus.Error, rejected?.Command) : rejected ?? disabled ?? inactive ?? new(CommandStatus.NotFound);
    }

    private CommandResult Execute(KeymapCommandHandler<TTarget, TEvent> handler, TEvent input, TTarget? focused,
        TTarget? target, IReadOnlyDictionary<string, object?> snapshot, CommandInfo? command, object? invocationInput, object? payload,
        bool fromInput = false)
    {
        if (DispatchInterrupted(fromInput)) return new(CommandStatus.Inactive, command);
        try
        {
            CommandStatus status = handler(new(this, input, focused, target, snapshot, command, invocationInput, payload));
            if (!Enum.IsDefined(status)) throw new InvalidOperationException("The command returned an invalid status.");
            return new(status, command);
        }
        catch (Exception error)
        {
            Report("command-error", $"Command '{command?.Name ?? "<inline>"}' failed.", error);
            return new(CommandStatus.Error, command);
        }
    }

    private ResolvedCommand? ResolveFallback(string name, FocusScope scope, CommandVisibility visibility,
        IReadOnlyDictionary<string, object?> snapshot, object? payload, out List<Exception>? errors, bool fromInput = false)
    {
        errors = null;
        CommandResolutionContext<TTarget> context = new(name, scope.Focused, visibility, snapshot, payload);
        foreach (Resolver resolver in commandResolvers.ToArray())
        {
            if (DispatchInterrupted(fromInput)) break;
            try
            {
                if (resolver.Resolve(context) is not { } result) continue;
                CompiledCommand command = CompileCommand(result.Command, null);
                if (visibility == CommandVisibility.Registered || Matches(command.Conditions, snapshot))
                    return new(command, result.Target, result.Input, result.Payload);
            }
            catch (Exception error)
            {
                (errors ??= []).Add(error);
            }
        }
        return null;
    }

    private bool ReportResolverErrors(string name, List<Exception>? errors)
    {
        if (errors is null) return false;
        foreach (Exception error in errors) Report("command-resolver", $"A resolver for '{name}' failed.", error);
        return true;
    }

    private CommandInfo? FindCommand(string name, FocusScope scope, CommandVisibility visibility)
    {
        return FindCommand(name, scope, visibility, out _);
    }

    private CommandInfo? FindCommand(string name, FocusScope scope, CommandVisibility visibility, out CommandInput input)
    {
        try { input = ParseCommandInput(name); }
        catch (ArgumentException) { input = default; return null; }
        name = input.Name;
        if (commandChains.TryGetValue(name, out List<CompiledCommand>? chain))
        {
            foreach (CompiledCommand command in chain)
                if (visibility == CommandVisibility.Registered || IsCommandActive(command, scope)) return command.Info;
        }
        ResolvedCommand? resolved = ResolveFallback(name, scope, visibility, data, input.WrapPayload(null), out List<Exception>? errors);
        ReportResolverErrors(name, errors);
        return resolved?.Command.Info;
    }

    private bool IsCommandActive(CompiledCommand command, FocusScope scope) => command.Layer is { } layer &&
        IsLayerActive(layer, scope) && Matches(command.Conditions);

    private bool IsLayerActive(CompiledLayer layer, FocusScope scope) => InScope(layer, scope.Focused, scope.Path) && Matches(layer.Conditions);

    private bool IsBindingVisible(CompiledBinding binding, FocusScope scope) => Matches(binding.Conditions) &&
        (binding.Info.Command is not { } name || FindCommand(name, scope, CommandVisibility.Active) is not null);

    private FocusScope GetScope(KeymapFocus<TTarget>? focus = null)
    {
        TTarget? focused = focus is { } explicitFocus ? explicitFocus.Target : host.Focused;
        return new(focused, FocusPath(focused));
    }

    /// <summary>Queries registered command records. Reachable keeps the first active candidate per name.</summary>
    public IReadOnlyList<CommandInfo> GetCommands(CommandQuery<TTarget>? query = null)
    {
        VerifyAlive();
        using Batch batch = BeginBatch();
        using CallbackScope callbacks = GuardCallbacks();
        query ??= new();
        return Array.AsReadOnly(QueryCommands(query, GetScope(query.Focus)).ToArray());
    }

    public IReadOnlyList<CommandEntry> GetCommandEntries(CommandQuery<TTarget>? query = null)
    {
        VerifyAlive();
        using Batch batch = BeginBatch();
        using CallbackScope callbacks = GuardCallbacks();
        query ??= new();
        FocusScope scope = GetScope(query.Focus);
        CommandInfo[] commands = QueryCommands(query, scope).ToArray();
        IReadOnlyDictionary<string, IReadOnlyList<BindingInfo>> bindings = GroupBindings(commands.Select(command => command.Name), query.Visibility, scope);
        return Array.AsReadOnly(commands.Select(command => new CommandEntry(command, Array.AsReadOnly(bindings[command.Name]
            .Select(binding => binding with { CommandInfo = command }).ToArray()))).ToArray());
    }

    public IReadOnlyDictionary<string, IReadOnlyList<BindingInfo>> GetCommandBindings(IEnumerable<string> names,
        CommandVisibility visibility = CommandVisibility.Reachable, KeymapFocus<TTarget>? focus = null)
    {
        VerifyAlive();
        ArgumentNullException.ThrowIfNull(names);
        using Batch batch = BeginBatch();
        using CallbackScope callbacks = GuardCallbacks();
        return GroupBindings(names.Select(NormalizeName), visibility, GetScope(focus));
    }

    private IEnumerable<CommandInfo> QueryCommands(CommandQuery<TTarget> query, FocusScope scope)
    {
        if (query.Limit <= 0) yield break;
        int remaining = query.Limit ?? int.MaxValue;
        string? search = query.Search?.Trim();
        IReadOnlyList<string> searchIn = query.SearchIn is { Count: > 0 } ? query.SearchIn : ["name"];
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (CompiledLayer layer in QueryLayers(query.Visibility))
        {
            if (query.Visibility != CommandVisibility.Registered && !IsLayerActive(layer, scope)) continue;
            foreach (CompiledCommand command in layer.Commands.Values)
            {
                CommandInfo info = command.Info;
                if (query.Visibility != CommandVisibility.Registered && !Matches(command.Conditions)) continue;
                if (query.Visibility == CommandVisibility.Reachable && !seen.Add(info.Name)) continue;
                if (query.Namespaces is { } namespaces && (info.Namespace is null || !namespaces.Contains(info.Namespace))) continue;
                if (!string.IsNullOrEmpty(search) && !searchIn.Any(field => MatchesSearch(info.GetField(field), search))) continue;
                if (!MatchesFilter(query, info)) continue;
                yield return info;
                if (--remaining == 0) yield break;
            }
        }
    }

    private static bool MatchesSearch(object? value, string search, HashSet<Array>? path = null)
    {
        if (value is Array array)
        {
            path ??= new(ReferenceEqualityComparer.Instance);
            if (!path.Add(array)) return false;
            try
            {
                foreach (object? item in array)
                    if (MatchesSearch(item, search, path)) return true;
                return false;
            }
            finally { path.Remove(array); }
        }

        string? text = value switch
        {
            string literal => literal,
            bool boolean => boolean ? "true" : "false",
            sbyte or byte or short or ushort or int or uint or long or ulong or nint or nuint or Int128 or UInt128 or
                Half or float or double or decimal or BigInteger => ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture),
            _ => null,
        };
        return text?.Contains(search, StringComparison.OrdinalIgnoreCase) == true;
    }

    private bool MatchesFilter(CommandQuery<TTarget> query, CommandInfo info)
    {
        try { return query.Filter?.Invoke(info) ?? true; }
        catch (Exception error)
        {
            Report("command-query-filter", "A command query filter failed.", error);
            return false;
        }
    }

    private CompiledLayer[] QueryLayers(CommandVisibility visibility) => visibility switch
    {
        CommandVisibility.Registered => registeredLayers.ToArray(),
        CommandVisibility.Active or CommandVisibility.Reachable => sortedLayers,
        _ => throw new ArgumentOutOfRangeException(nameof(visibility)),
    };

    private IReadOnlyDictionary<string, IReadOnlyList<BindingInfo>> GroupBindings(IEnumerable<string> names, CommandVisibility visibility, FocusScope scope)
    {
        Dictionary<string, List<BindingInfo>> groups = new(StringComparer.Ordinal);
        foreach (string name in names) groups.TryAdd(name, []);
        foreach (CompiledLayer layer in QueryLayers(visibility))
        {
            if (visibility != CommandVisibility.Registered && !IsLayerActive(layer, scope)) continue;
            foreach (CompiledBinding binding in layer.Bindings)
            {
                if (binding.Info.Command is not { } name) continue;
                CommandInput input;
                try { input = ParseCommandInput(name); }
                catch (ArgumentException) { continue; }
                if (!groups.TryGetValue(input.Name, out List<BindingInfo>? group)) continue;
                CommandInfo? command = FindCommand(name, scope, visibility);
                if (visibility != CommandVisibility.Registered && (command is null || !Matches(binding.Conditions))) continue;
                group.Add(binding.Info with { CommandInfo = command });
            }
        }
        return groups.ToDictionary(entry => entry.Key, entry => (IReadOnlyList<BindingInfo>)entry.Value.AsReadOnly(), StringComparer.Ordinal).AsReadOnly();
    }

    private CallbackScope GuardCallbacks()
    {
        dispatchDepth++;
        return new(this);
    }

    private readonly struct CallbackScope(Keymap<TTarget, TEvent> keymap) : IDisposable
    {
        public void Dispose() => keymap.dispatchDepth--;
    }

    private sealed class Resolver(Func<CommandResolutionContext<TTarget>, CommandResolution<TTarget, TEvent>?> resolve)
    {
        internal Func<CommandResolutionContext<TTarget>, CommandResolution<TTarget, TEvent>?> Resolve { get; } = resolve;
    }

    private sealed record ResolvedCommand(CompiledCommand Command, TTarget? Target, object? Input, object? Payload);
    private sealed record FocusScope(TTarget? Focused, HashSet<TTarget> Path);
}
