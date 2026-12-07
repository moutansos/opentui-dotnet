using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Plugins;

/// <summary>Tracks typed plugin contributions for one scene. Callbacks run on that scene's owner thread.</summary>
public sealed class SlotRegistry<TContext> : IDisposable where TContext : class
{
    internal sealed class Registration(SlotPlugin<TContext> plugin, long sequence)
    {
        internal string Id { get; } = plugin.Id;
        internal Action<TContext, RenderContext>? Setup { get; } = plugin.Setup;
        internal Action? Dispose { get; } = plugin.Dispose;
        internal Dictionary<object, object> Contributions { get; } = new(plugin.Contributions);
        internal long Sequence { get; } = sequence;
        internal int Order { get; set; } = plugin.Order;
        internal bool SetupStarted { get; set; }
        internal Exception? SetupFailure { get; set; }
        internal bool Ready { get; set; }
    }

    internal readonly record struct Entry<TData>(Registration Registration, CoreSlotRenderer<TContext, TData> Render,
        CoreManagedSlot<TContext, TData>? Managed);

    private readonly Dictionary<string, Registration> registrations = new(StringComparer.Ordinal);
    private readonly HashSet<string> retiringIds = new(StringComparer.Ordinal);
    private readonly Queue<Registration> retired = [];
    private readonly Queue<Registration> pendingSetup = [];
    private readonly Dictionary<Action, Action<Registration>> mounts = [];
    private readonly int maxPluginErrors;
    private volatile IReadOnlyList<PluginError> errors = Array.Empty<PluginError>();
    private volatile bool disposed;
    private bool flushing, changed;
    private int depth;
    private long sequence;
    internal long Version { get; private set; }

    private SlotRegistry(RenderContext scene, string key, TContext context, int maxPluginErrors)
    {
        Scene = scene;
        Key = key;
        Context = context;
        this.maxPluginErrors = maxPluginErrors;
    }

    public RenderContext Scene { get; }
    public string Key { get; }
    public TContext Context { get; }
    public bool IsDisposed => disposed || Scene.IsDisposed || Scene.IsOwnerTeardown;

    /// <summary>An immutable, bounded snapshot. It remains readable after disposal.</summary>
    public IReadOnlyList<PluginError> PluginErrors => errors;
    public event EventHandler<PluginError>? PluginFailed;
    public event EventHandler? Changed;

    /// <summary>Reuses a scene/key pair only with the original context object and context type.</summary>
    public static SlotRegistry<TContext> Create(RenderContext scene, string key, TContext context, int maxPluginErrors = 100)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentOutOfRangeException.ThrowIfNegative(maxPluginErrors);
        return scene.Mutate(() =>
        {
            ObjectDisposedException.ThrowIf(scene.IsOwnerTeardown, scene);
            if (scene.FindSlotRegistry(key) is { } existing)
            {
                if (existing is SlotRegistry<TContext> registry && ReferenceEquals(registry.Context, context)) return registry;
                throw new InvalidOperationException($"Slot registry '{key}' already uses a different host context or context type.");
            }

            SlotRegistry<TContext> created = new(scene, key, context, maxPluginErrors);
            scene.AddSlotRegistry(key, created, created.Close, created.Discard);
            return created;
        });
    }

    /// <summary>Registers the plugin and returns an idempotent lease for this specific registration.
    /// A replacement waits to set up until the previous registration with the same ID finishes disposal.</summary>
    public IDisposable Register(SlotPlugin<TContext> plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return Scene.Mutate(() =>
        {
            CheckOpen();
            if (registrations.ContainsKey(plugin.Id))
                throw new InvalidOperationException($"Plugin '{plugin.Id}' is already registered or setting up.");

            Registration entry = new(plugin, sequence++);
            registrations.Add(entry.Id, entry);
            Run(() =>
            {
                if (retiringIds.Contains(entry.Id)) pendingSetup.Enqueue(entry);
                else Setup(entry);
            });
            return new Lease(this, entry.Id, entry.Sequence);
        });
    }

    private void Setup(Registration entry)
    {
        entry.SetupStarted = true;
        try { entry.Setup?.Invoke(Context, Scene); }
        catch (Exception error)
        {
            entry.SetupFailure = error;
            Remove(entry);
            return;
        }

        if (!Contains(entry)) return;
        entry.Ready = true;
        MarkChanged();
    }

    public bool Unregister(string id) => Scene.Mutate(() =>
    {
        CheckOpen();
        bool removed = false;
        Run(() => { if (registrations.TryGetValue(id, out var entry)) removed = Remove(entry); });
        return removed;
    });

    public bool UpdateOrder(string id, int order) => Scene.Mutate(() =>
    {
        CheckOpen();
        if (!registrations.TryGetValue(id, out var entry)) return false;
        Run(() =>
        {
            if (entry.Order == order) return;
            entry.Order = order;
            if (entry.Ready) MarkChanged();
        });
        return true;
    });

    public void Clear() => Scene.Mutate(() => { CheckOpen(); Run(RemoveAll); });

    /// <summary>Defers slot reconciliation and change notification until the outer batch finishes.</summary>
    public void Batch(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        Scene.Mutate(() => { CheckOpen(); Run(action); });
    }

    public IReadOnlyList<ResolvedSlot<TContext, TData>> Resolve<TData>(SlotKey<TData> slot)
    {
        ArgumentNullException.ThrowIfNull(slot);
        return Scene.Read(() =>
        {
            CheckOpen();
            return Array.AsReadOnly(Entries(slot).Select(entry =>
                new ResolvedSlot<TContext, TData>(entry.Registration.Id, entry.Render)).ToArray());
        });
    }

    public void ClearPluginErrors() => Scene.Mutate(() => errors = Array.Empty<PluginError>());

    internal Entry<TData>[] Entries<TData>(SlotKey<TData> slot) => registrations.Values
        .Where(entry => entry.Ready && entry.Contributions.ContainsKey(slot))
        .OrderBy(entry => entry.Order).ThenBy(entry => entry.Sequence)
        .Select(entry => entry.Contributions[slot] is CoreManagedSlot<TContext, TData> managed
            ? new Entry<TData>(entry, managed.Render, managed)
            : new Entry<TData>(entry, (CoreSlotRenderer<TContext, TData>)entry.Contributions[slot], null))
        .ToArray();

    internal bool Contains(Registration entry) => registrations.TryGetValue(entry.Id, out var current) && ReferenceEquals(entry, current);
    internal void AddMount(Action refresh, Action<Registration> retire) { CheckOpen(); mounts.Add(refresh, retire); }
    internal void RemoveMount(Action refresh) => mounts.Remove(refresh);

    internal PluginError Report(string? pluginId, string? slot, PluginErrorPhase phase, PluginErrorSource source, Exception error)
    {
        PluginError failure = new(pluginId, slot, phase, source, error, Scene.ResourceContext.Native.State.Clock.GetUtcNow());
        if (maxPluginErrors > 0) errors = Array.AsReadOnly(errors.TakeLast(maxPluginErrors - 1).Append(failure).ToArray());
        if (PluginFailed is { } handlers)
            foreach (EventHandler<PluginError> handler in handlers.GetInvocationList())
                Observe(() => handler(this, failure));
        return failure;
    }

    internal void Run(Action action)
    {
        depth++;
        try { action(); }
        finally
        {
            depth--;
            if (depth == 0 && !flushing) Flush();
        }
    }

    private bool HasPendingChanges => changed || retired.Count != 0 || pendingSetup.Count != 0;

    private void Flush()
    {
        flushing = true;
        try
        {
            while (HasPendingChanges)
            {
                if (SettleChanges() && Changed is { } handlers)
                    foreach (EventHandler handler in handlers.GetInvocationList()) Observe(() => handler(this, EventArgs.Empty));
            }
        }
        finally
        {
            flushing = false;
            if (disposed) { mounts.Clear(); Changed = null; PluginFailed = null; }
        }
    }

    private bool SettleChanges()
    {
        // Each mount guards its composite update. Registry lifecycle callbacks may measure
        // the scene between updates; settle the final mounts before notifying Changed.
        bool notify = false;
        while (true)
        {
            while (retired.TryDequeue(out var removal)) Retire(removal);
            if (pendingSetup.TryDequeue(out var pending))
            {
                if (Contains(pending)) Setup(pending);
                continue;
            }

            if (!changed) return notify;
            changed = false;
            notify = true;
            foreach (Action refresh in mounts.Keys.ToArray()) refresh();
        }
    }

    private void Retire(Registration entry)
    {
        // Detach a removed registration everywhere before releasing plugin-wide resources.
        // Leave fallback and new placements to the final refresh so a replacement publishes once.
        if (entry.Ready)
            foreach (Action<Registration> retire in mounts.Values.ToArray()) retire(entry);

        Exception? disposalFailure = null;
        try { entry.Dispose?.Invoke(); }
        catch (Exception error) { disposalFailure = error; }
        finally { retiringIds.Remove(entry.Id); }

        // Publishing after rollback lets an error observer register a healthy replacement.
        if (entry.SetupFailure is { } setupFailure)
            Report(entry.Id, null, PluginErrorPhase.Setup, PluginErrorSource.Registry, setupFailure);
        if (disposalFailure is not null)
            Report(entry.Id, null, PluginErrorPhase.Dispose, PluginErrorSource.Registry, disposalFailure);
    }

    private static void Observe(Action callback)
    {
        try { callback(); }
        catch (Exception) { /* An observer must not interrupt other listeners or plugin cleanup. */ }
    }

    private bool Remove(Registration entry)
    {
        if (!Contains(entry)) return false;
        registrations.Remove(entry.Id);
        if (entry.SetupStarted)
        {
            retiringIds.Add(entry.Id);
            retired.Enqueue(entry);
        }
        if (entry.Ready) MarkChanged();
        return true;
    }

    private void RemoveAll()
    {
        foreach (Registration entry in registrations.Values.OrderBy(entry => entry.Sequence).ToArray()) Remove(entry);
    }

    private void MarkChanged()
    {
        Version++;
        changed = true;
    }

    private void CheckOpen() => ObjectDisposedException.ThrowIf(IsDisposed, this);

    public void Dispose()
    {
        if (IsDisposed) return;
        Scene.Mutate(Close);
    }

    private void Close()
    {
        if (disposed) return;
        disposed = true;
        Scene.RemoveSlotRegistry(Key, this);
        Run(RemoveAll);
    }

    private void Discard()
    {
        disposed = true;
        registrations.Clear();
        retired.Clear();
        pendingSetup.Clear();
        retiringIds.Clear();
        mounts.Clear();
        Changed = null;
        PluginFailed = null;
    }

    private sealed class Lease(SlotRegistry<TContext> registry, string id, long sequence) : IDisposable
    {
        private SlotRegistry<TContext>? owner = registry;

        public void Dispose()
        {
            if (Volatile.Read(ref owner) is not { IsDisposed: false } current) return;
            current.Scene.Mutate(() => current.Run(() =>
            {
                if (current.registrations.TryGetValue(id, out var entry) && entry.Sequence == sequence) current.Remove(entry);
                Volatile.Write(ref owner, null);
            }));
        }
    }
}
