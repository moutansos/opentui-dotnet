namespace Bbt.OpenTui.Keymap;

public enum KeymapTargetMode { FocusWithin, Focus }

public sealed record KeymapLayer<TTarget, TEvent> where TTarget : class where TEvent : class, IKeymapEvent
{
    public TTarget? Target { get; init; }
    public KeymapTargetMode TargetMode { get; init; }
    public int Priority { get; init; }
    public IReadOnlyList<KeymapBinding<TTarget, TEvent>> Bindings { get; init; } = [];
    public IReadOnlyList<KeymapCommand<TTarget, TEvent>> Commands { get; init; } = [];
    public IReadOnlyDictionary<string, object?>? Fields { get; init; }
}

public delegate CommandStatus KeymapCommandHandler<TTarget, TEvent>(CommandContext<TTarget, TEvent> context)
    where TTarget : class where TEvent : class, IKeymapEvent;

/// <summary>A press/release binding. A binding without a handler or command can describe a prefix.</summary>
public sealed record KeymapBinding<TTarget, TEvent>
    where TTarget : class where TEvent : class, IKeymapEvent
{
    public KeymapBinding(KeySequence Sequence) => this.Sequence = Sequence;
    public KeymapBinding(KeySequence sequence, string command) : this(sequence) => Command = command;
    public KeymapBinding(KeySequence sequence, KeymapCommandHandler<TTarget, TEvent> handler) : this(sequence) => Handler = handler;

    private KeymapBinding(string expression, string? command, KeymapCommandHandler<TTarget, TEvent>? handler)
    {
        ArgumentException.ThrowIfNullOrEmpty(expression);
        Expression = expression;
        Command = command;
        Handler = handler;
    }

    /// <summary>Creates a binding using the parser addons installed on the keymap at registration.</summary>
    public static KeymapBinding<TTarget, TEvent> FromText(string expression, string? command = null) => new(expression, command, null);
    public static KeymapBinding<TTarget, TEvent> FromText(string expression, KeymapCommandHandler<TTarget, TEvent> handler) => new(expression, null, handler);

    public KeySequence? Sequence { get; init; }
    public string? Expression { get; }
    public void Deconstruct(out KeySequence? Sequence) => Sequence = this.Sequence;

    public string? Command { get; }
    public KeymapCommandHandler<TTarget, TEvent>? Handler { get; }
    public KeymapEventKind Kind { get; init; }
    public bool PreventDefault { get; init; } = true;
    public bool Fallthrough { get; init; }
    public IReadOnlyDictionary<string, object?>? Fields { get; init; }
}

public sealed record KeymapCommand<TTarget, TEvent>(string Name, KeymapCommandHandler<TTarget, TEvent> Handler)
    where TTarget : class where TEvent : class, IKeymapEvent
{
    public string? Namespace { get; init; }
    public IReadOnlyDictionary<string, object?>? Fields { get; init; }
}

public enum CommandStatus { Handled, Rejected, InvalidArguments, NotFound, Inactive, Disabled, Error }

public sealed record CommandContext<TTarget, TEvent>(Keymap<TTarget, TEvent> Keymap, TEvent Event, TTarget? Focused,
    TTarget? Target, IReadOnlyDictionary<string, object?> Data, CommandInfo? Command, object? Input, object? Payload)
    where TTarget : class where TEvent : class, IKeymapEvent;

/// <summary>Explicit focus override; a null Target means no focus.</summary>
public readonly record struct KeymapFocus<TTarget>(TTarget? Target) where TTarget : class;

public sealed record CommandOptions<TTarget, TEvent> where TTarget : class where TEvent : class, IKeymapEvent
{
    public TEvent? Event { get; init; }
    public KeymapFocus<TTarget>? Focus { get; init; }
    public TTarget? Target { get; init; }
    public object? Payload { get; init; }
}

public sealed record CommandResult(CommandStatus Status, CommandInfo? Command = null)
{
    public bool Handled => Status == CommandStatus.Handled;
}

public enum CommandVisibility { Reachable, Active, Registered }

public sealed record CommandQuery<TTarget> where TTarget : class
{
    public CommandVisibility Visibility { get; init; }
    public KeymapFocus<TTarget>? Focus { get; init; }
    public IReadOnlyCollection<string>? Namespaces { get; init; }
    public string? Search { get; init; }
    public IReadOnlyList<string>? SearchIn { get; init; }
    public Func<CommandInfo, bool>? Filter { get; init; }
    public int? Limit { get; init; }
}

public sealed record CommandInfo(string Name, string? Namespace, IReadOnlyDictionary<string, object?> Fields,
    IReadOnlyDictionary<string, object?> Attributes)
{
    /// <summary>Looks up query fields; a declared field takes precedence over a compiled attribute.</summary>
    public object? GetField(string name) => name switch
    {
        "name" => Name,
        "namespace" => Namespace,
        _ => Fields.TryGetValue(name, out object? value) ? value : Attributes.GetValueOrDefault(name),
    };
}

public sealed record BindingInfo(KeySequence Sequence, string? Command, bool IsInline, KeymapEventKind Kind,
    bool PreventDefault, bool Fallthrough, IReadOnlyDictionary<string, object?> Attributes, CommandInfo? CommandInfo = null)
{
    public string? Display { get; init; }
}

public sealed record CommandEntry(CommandInfo Command, IReadOnlyList<BindingInfo> Bindings);

public sealed record ActiveKey(KeyStroke Stroke, bool Continues, IReadOnlyList<BindingInfo> Bindings);

public sealed record CommandResolutionContext<TTarget>(string Name, TTarget? Focused, CommandVisibility Visibility,
    IReadOnlyDictionary<string, object?> Data, object? Payload) where TTarget : class;

public sealed record CommandResolution<TTarget, TEvent>(KeymapCommand<TTarget, TEvent> Command)
    where TTarget : class where TEvent : class, IKeymapEvent
{
    public TTarget? Target { get; init; }
    public object? Input { get; init; }
    public object? Payload { get; init; }
}

public sealed record KeymapOptions
{
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>Opt in to timed exact-vs-prefix resolution. Without a timeout or resolver, ambiguous same-layer bindings are diagnosed.</summary>
    public TimeSpan? AmbiguityTimeout { get; init; }

    /// <summary>Optional owner-side ambiguity policy; when omitted the timeout is used.</summary>
    public Func<KeySequence, AmbiguityDecision>? ResolveAmbiguity { get; init; }
}

public enum AmbiguityDecision { WaitForTimeout, RunExact, Continue, Clear }
