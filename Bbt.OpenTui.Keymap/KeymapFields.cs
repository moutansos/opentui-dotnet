namespace Bbt.OpenTui.Keymap;

public interface IReactiveKeymapMatcher
{
    bool IsMatch(IReadOnlyDictionary<string, object?> data);
    event Action Changed;
}

/// <summary>Collects the conditions and exported attributes for one compiled definition.</summary>
public sealed class KeymapFieldContext
{
    private bool sealedContext;
    internal Dictionary<string, object?> Requirements { get; } = new(StringComparer.Ordinal);
    internal List<Func<IReadOnlyDictionary<string, object?>, bool>> Matchers { get; } = [];
    internal List<IReactiveKeymapMatcher> ReactiveMatchers { get; } = [];
    internal Dictionary<string, object?> Attributes { get; } = new(StringComparer.Ordinal);

    internal KeymapFieldContext() { }

    public void Require(string name, object? value)
    {
        VerifyOpen();
        Merge(Requirements, name, value, "requirement");
    }

    public void ActiveWhen(Func<IReadOnlyDictionary<string, object?>, bool> matcher)
    {
        VerifyOpen();
        ArgumentNullException.ThrowIfNull(matcher);
        Matchers.Add(matcher);
    }

    public void ActiveWhen(IReactiveKeymapMatcher matcher)
    {
        VerifyOpen();
        ArgumentNullException.ThrowIfNull(matcher);
        ReactiveMatchers.Add(matcher);
        Matchers.Add(matcher.IsMatch);
    }

    public void Attribute(string name, object? value)
    {
        VerifyOpen();
        Merge(Attributes, name, value, "attribute");
    }

    private static void Merge(Dictionary<string, object?> fields, string name, object? value, string kind)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (!fields.TryAdd(name, value) && !SameValue(fields[name], value))
            throw new InvalidOperationException($"Conflicting keymap {kind} for '{name}'.");
    }

    // Reference-valued configuration uses identity; strings and .NET value types use value equality.
    internal static bool SameValue(object? left, object? right) => ReferenceEquals(left, right) ||
        (left is string or ValueType && left.Equals(right));

    internal void Seal() => sealedContext = true;

    private void VerifyOpen()
    {
        if (sealedContext) throw new InvalidOperationException("Field compilation has completed.");
    }
}
