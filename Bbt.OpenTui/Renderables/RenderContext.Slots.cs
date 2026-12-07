namespace Bbt.OpenTui.Renderables;

public sealed partial class RenderContext
{
    private readonly Dictionary<string, (object Registry, Action Close, Action Discard)> slotRegistries = new(StringComparer.Ordinal);

    internal object? FindSlotRegistry(string key) => slotRegistries.TryGetValue(key, out var entry) ? entry.Registry : null;

    internal void AddSlotRegistry(string key, object registry, Action close, Action discard) =>
        slotRegistries.Add(key, (registry, close, discard));

    internal void RemoveSlotRegistry(string key, object registry)
    {
        if (ReferenceEquals(FindSlotRegistry(key), registry)) slotRegistries.Remove(key);
    }
}
