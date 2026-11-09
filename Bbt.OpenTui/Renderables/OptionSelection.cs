using System.Collections.ObjectModel;

namespace Bbt.OpenTui.Renderables;

/// <summary>The shared list/tab index, replacement and centred-window policy. Widgets own notification and invalidation.</summary>
internal sealed class OptionSelection<TValue>
{
    internal ReadOnlyCollection<SelectOption<TValue>> Options { get; private set; } = ReadOnlyCollection<SelectOption<TValue>>.Empty;
    internal int Index { get; private set; }
    internal SelectOption<TValue>? Current => Options.Count > 0 ? Options[Index] : null;

    internal SelectionChangedEventArgs<TValue>? Replace(IReadOnlyList<SelectOption<TValue>> value)
    {
        ArgumentNullException.ThrowIfNull(value);
        SelectOption<TValue>[] copy = [.. value];
        if (copy.Any(option => option is null)) throw new ArgumentException("Options cannot contain null.", nameof(value));
        SelectOption<TValue>? previous = Current;
        Options = Array.AsReadOnly(copy);
        return Change(Clamp(Index), previous);
    }

    internal SelectionChangedEventArgs<TValue>? Select(int index) => Change(Clamp(index), Current);

    internal SelectionChangedEventArgs<TValue>? Move(long steps, bool wrap)
    {
        long target = Index + steps;
        int index = target < 0 ? wrap && Options.Count > 0 ? Options.Count - 1 : 0
            : target >= Options.Count ? wrap ? 0 : Math.Max(0, Options.Count - 1) : (int)target;
        return Select(index);
    }

    internal int WindowOffset(int visible) => Math.Max(0, Math.Min(Index - visible / 2, Options.Count - visible));

    private int Clamp(int index) => Options.Count == 0 ? 0 : Math.Clamp(index, 0, Options.Count - 1);

    private SelectionChangedEventArgs<TValue>? Change(int index, SelectOption<TValue>? previousOption)
    {
        int previous = Index;
        Index = index;
        return index == previous && Equals(previousOption, Current) ? null : new(previous, index, Current);
    }
}
