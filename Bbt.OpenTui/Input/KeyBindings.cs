using System.Diagnostics.CodeAnalysis;

namespace Bbt.OpenTui.Input;

/// <summary>One key chord bound to a widget action. <see cref="Key"/> is a <see cref="KeyEventArgs.Key"/> name
/// (<c>enter</c>, <c>up</c>, <c>j</c>) or an alias of one, compared case-sensitively. <see cref="Modifiers"/> must equal
/// the event's modifiers exactly; lock keys are not modifiers. Uppercase letters arrive as the lower-case name plus Shift.</summary>
public sealed record KeyBinding<TAction> where TAction : notnull
{
    private const KeyModifiers AllModifiers = KeyModifiers.Shift | KeyModifiers.Alt | KeyModifiers.Control
        | KeyModifiers.Super | KeyModifiers.Hyper | KeyModifiers.Meta;

    public KeyBinding(string key, TAction action) : this(key, KeyModifiers.None, action) { }

    public KeyBinding(string key, KeyModifiers modifiers, TAction action)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(action);
        if ((modifiers & ~AllModifiers) != 0) throw new ArgumentOutOfRangeException(nameof(modifiers));
        Key = key;
        Modifiers = modifiers;
        Action = action;
    }

    public string Key { get; }
    public KeyModifiers Modifiers { get; }
    public TAction Action { get; }
}

/// <summary>Key-name aliases shared by widget key maps. Each entry maps a name to its canonical
/// <see cref="KeyEventArgs.Key"/> name, so <c>return</c> binds Enter and keypad Enter matches an <c>enter</c> binding.</summary>
public static class KeyAliases
{
    /// <summary>Upstream's default table, adapted to managed key names: <c>return</c> and <c>kpenter</c> become <c>enter</c>,
    /// <c>esc</c> becomes <c>escape</c>, and keypad keys become their main-keyboard names (<c>kp5</c> to <c>5</c>, <c>kpup</c> to <c>up</c>).</summary>
    public static IReadOnlyDictionary<string, string> Default { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["return"] = "enter", ["esc"] = "escape", ["kpenter"] = "enter",
        ["kp0"] = "0", ["kp1"] = "1", ["kp2"] = "2", ["kp3"] = "3", ["kp4"] = "4",
        ["kp5"] = "5", ["kp6"] = "6", ["kp7"] = "7", ["kp8"] = "8", ["kp9"] = "9",
        ["kpdecimal"] = ".", ["kpdivide"] = "/", ["kpmultiply"] = "*", ["kpminus"] = "-", ["kpplus"] = "+",
        ["kpequal"] = "=", ["kpseparator"] = ",",
        ["kpleft"] = "left", ["kpright"] = "right", ["kpup"] = "up", ["kpdown"] = "down",
        ["kppageup"] = "pageup", ["kppagedown"] = "pagedown", ["kphome"] = "home", ["kpend"] = "end",
        ["kpinsert"] = "insert", ["kpdelete"] = "delete",
    }.AsReadOnly();
}

/// <summary>Resolves keys to actions from explicit defaults, overrides and aliases. A map is immutable: build a new one to change it.
/// Binding names and event key names both pass through one alias lookup before matching. Later bindings replace earlier
/// ones for the same chord, so an override replaces the default it collides with while every other default stays.</summary>
public sealed class KeyBindingMap<TAction> where TAction : notnull
{
    private readonly Dictionary<(string Key, KeyModifiers Modifiers), TAction> actions = [];

    /// <param name="defaults">The widget's default bindings.</param>
    /// <param name="overrides">Application bindings, applied after the defaults.</param>
    /// <param name="aliases">Custom aliases merged over <see cref="KeyAliases.Default"/>. Map a name to itself to disable a default alias.</param>
    public KeyBindingMap(IEnumerable<KeyBinding<TAction>> defaults, IEnumerable<KeyBinding<TAction>>? overrides = null,
        IReadOnlyDictionary<string, string>? aliases = null)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        Dictionary<string, string> merged = new(KeyAliases.Default, StringComparer.Ordinal);
        foreach ((string name, string target) in aliases ?? new Dictionary<string, string>())
        {
            ArgumentException.ThrowIfNullOrEmpty(name, nameof(aliases));
            ArgumentException.ThrowIfNullOrEmpty(target, nameof(aliases));
            merged[name] = target;
        }
        Aliases = merged.AsReadOnly();

        List<KeyBinding<TAction>> bindings = [];
        Dictionary<(string, KeyModifiers), int> positions = [];
        void Bind(IEnumerable<KeyBinding<TAction>> source, string parameter)
        {
            foreach (KeyBinding<TAction> binding in source)
            {
                if (binding is null) throw new ArgumentException("Key bindings cannot be null.", parameter);
                (string, KeyModifiers) chord = (Canonical(binding.Key), binding.Modifiers);
                if (positions.TryGetValue(chord, out int position)) bindings[position] = binding;
                else
                {
                    positions[chord] = bindings.Count;
                    bindings.Add(binding);
                }
                actions[chord] = binding.Action;
            }
        }
        Bind(defaults, nameof(defaults));
        if (overrides is not null) Bind(overrides, nameof(overrides));
        Bindings = bindings.AsReadOnly();
    }

    /// <summary>The effective bindings in first-bound order. A replaced chord keeps its position and holds the later binding.</summary>
    public IReadOnlyList<KeyBinding<TAction>> Bindings { get; }

    /// <summary>The merged alias table this map applies.</summary>
    public IReadOnlyDictionary<string, string> Aliases { get; }

    /// <summary>Resolves a pressed key. The caller decides which event kinds act; releases are not filtered here.</summary>
    public bool TryGetAction(KeyEventArgs key, [MaybeNullWhen(false)] out TAction action)
    {
        ArgumentNullException.ThrowIfNull(key);
        return TryGetAction(key.Key, key.Modifiers, out action);
    }

    public bool TryGetAction(string key, KeyModifiers modifiers, [MaybeNullWhen(false)] out TAction action)
    {
        ArgumentNullException.ThrowIfNull(key);
        return actions.TryGetValue((Canonical(key), modifiers), out action);
    }

    /// <summary>The canonical name for <paramref name="key"/> after one alias lookup.</summary>
    public string Canonical(string key) => Aliases.TryGetValue(key, out string? target) ? target : key;
}
