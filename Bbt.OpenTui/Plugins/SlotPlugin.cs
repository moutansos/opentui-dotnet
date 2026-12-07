using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Plugins;

/// <summary>A slot name and its data contract. Keys with the same name and data type identify the same slot.</summary>
public sealed record SlotKey<TData>
{
    public SlotKey(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    public string Name { get; }
}

public enum SlotMode { Append, Replace, SingleWinner }

public delegate Renderable CoreSlotRenderer<in TContext, in TData>(TContext context, TData data);

/// <summary>A contribution whose renderable remains plugin-owned. Hooks apply to each mount that uses it.</summary>
public sealed record CoreManagedSlot<TContext, TData>(CoreSlotRenderer<TContext, TData> Render)
{
    public Action<TContext>? OnActivate { get; init; }
    public Action<TContext>? OnDeactivate { get; init; }
    public Action<TContext>? OnDispose { get; init; }
}

/// <summary>Builds a plugin definition. Registration snapshots its contributions.</summary>
public sealed class SlotPlugin<TContext> where TContext : class
{
    internal readonly Dictionary<object, object> Contributions = [];

    public SlotPlugin(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Id = id;
    }

    public string Id { get; }
    public int Order { get; init; }
    public Action<TContext, RenderContext>? Setup { get; init; }
    public Action? Dispose { get; init; }

    /// <summary>Contribute a renderable whose ownership transfers to the slot.</summary>
    public SlotPlugin<TContext> Add<TData>(SlotKey<TData> slot, CoreSlotRenderer<TContext, TData> render)
    {
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(render);
        Contributions.Add(slot, render);
        return this;
    }

    /// <summary>Contribute a renderable that the slot borrows until deactivation.</summary>
    public SlotPlugin<TContext> Add<TData>(SlotKey<TData> slot, CoreManagedSlot<TContext, TData> contribution)
    {
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(contribution);
        ArgumentNullException.ThrowIfNull(contribution.Render);
        Contributions.Add(slot, contribution);
        return this;
    }
}

public sealed record ResolvedSlot<TContext, TData>(string PluginId, CoreSlotRenderer<TContext, TData> Render);

public enum PluginErrorPhase { Setup, Render, Dispose, ErrorPlaceholder, Reconcile }
public enum PluginErrorSource { Registry, Core }

public sealed record PluginError(string? PluginId, string? Slot, PluginErrorPhase Phase, PluginErrorSource Source,
    Exception Error, DateTimeOffset Timestamp);

/// <summary>Creates or reuses the default Core registry for a scene. Slot names are supplied by the application.</summary>
public static class CoreSlots
{
    public static SlotRegistry<TContext> CreateRegistry<TContext>(RenderContext scene, TContext context,
        int maxPluginErrors = 100) where TContext : class =>
        SlotRegistry<TContext>.Create(scene, "core:slot-registry", context, maxPluginErrors);
}
