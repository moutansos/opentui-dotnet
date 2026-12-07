using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Plugins;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Renderables;

/// <summary>A native scene container whose children are supplied by a typed Core slot.</summary>
public sealed class SlotRenderable<TContext, TData> : Renderable where TContext : class
{
    private sealed class Mount(SlotRegistry<TContext>.Entry<TData> entry)
    {
        internal SlotRegistry<TContext>.Entry<TData> Entry { get; } = entry;
        internal string Id => Entry.Registration.Id;
        internal Output[] Output { get; set; } = [];
        internal long DataVersion { get; set; } = -1;
        internal bool Active { get; set; }
        internal bool Rendering { get; set; }
        internal bool Ending { get; set; }
        internal bool Released { get; set; }
    }

    private sealed class Output(Renderable node, bool hostOwned, string? pluginId)
    {
        internal Renderable Node { get; } = node;
        internal bool HostOwned { get; } = hostOwned;
        internal string? PluginId { get; } = pluginId;
    }

    private readonly Dictionary<SlotRegistry<TContext>.Registration, Mount> mounts = [];
    private readonly List<Output> retiring = [];
    private readonly Func<Renderable[]>? fallback;
    private readonly Func<PluginError, TContext, Renderable[]>? failurePlaceholder;
    private Output[]? fallbackOutput;
    private TData data;
    private SlotMode mode;
    private long dataVersion;
    private bool refreshing, refreshRequested, stopping;

    public SlotRenderable(RenderContext scene, SlotRegistry<TContext> registry, SlotKey<TData> slot, TData data,
        SlotMode mode = SlotMode.Append, Func<Renderable[]>? fallback = null,
        Func<PluginError, TContext, Renderable[]>? failurePlaceholder = null, string? id = null, LayoutOptions? layout = null)
        : base(Validate(scene, registry, slot, mode), id, OT_SCENE_BOX, initialLayout: layout)
    {
        Registry = registry;
        Slot = slot;
        this.data = data;
        this.mode = mode;
        this.fallback = fallback;
        this.failurePlaceholder = failurePlaceholder;
        try
        {
            Mutate(() =>
            {
                registry.AddMount(RegistryChanged, RegistryRetiring);
                RefreshCore();
            });
        }
        catch (Exception primary)
        {
            try { Dispose(); }
            catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
    }

    public SlotRegistry<TContext> Registry { get; }
    public SlotKey<TData> Slot { get; }

    public SlotMode Mode
    {
        get => Read(() => mode);
        set => Mutate(() =>
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (mode == value) return;
            mode = value;
            RefreshCore();
        });
    }

    /// <summary>Assigning data reevaluates active renderers, even when assigning the same reference.</summary>
    public TData Data
    {
        get => Read(() => data);
        set => Mutate(() =>
        {
            data = value;
            dataVersion++;
            RefreshCore();
        });
    }

    /// <summary>Reconciles registry changes without recreating contributions whose data stayed the same.</summary>
    public void Refresh() => Mutate(RefreshCore);

    protected override bool CanHaveChildren => false;
    internal override bool CanRetireFromRecording => false;

    private static RenderContext Validate(RenderContext scene, SlotRegistry<TContext> registry, SlotKey<TData> slot, SlotMode mode)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(slot);
        if (!ReferenceEquals(scene, registry.Scene)) throw new ArgumentException("The registry belongs to a different scene.", nameof(registry));
        ObjectDisposedException.ThrowIf(registry.IsDisposed, registry);
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        return scene;
    }

    private void RegistryChanged()
    {
        if (stopping || Context.IsOwnerTeardown) return;
        TryReconcile(null, RefreshCore);
    }

    private void RegistryRetiring(SlotRegistry<TContext>.Registration registration)
    {
        if (mounts.Remove(registration, out var mount)) EndMount(mount, remove: true);
    }

    private void RefreshCore()
    {
        refreshRequested = true;
        if (refreshing || stopping || IsDisposingBranch) return;

        Registry.Run(() =>
        {
            refreshing = true;
            try
            {
                while (refreshRequested && !stopping && !IsDisposingBranch)
                {
                    refreshRequested = false;
                    Context.Session.UpdateCompositeTree(Apply);
                }
            }
            finally { refreshing = false; }
        });
    }

    private void Apply()
    {
        long version = Registry.Version;
        bool Superseded()
        {
            refreshRequested |= version != Registry.Version;
            return stopping || IsDisposingBranch || refreshRequested;
        }

        DrainRetirements();
        if (Superseded()) return;

        var entries = Registry.Entries(Slot);
        var selected = mode == SlotMode.SingleWinner && entries.Length > 1 ? entries[..1] : entries;
        var wanted = selected.Select(entry => entry.Registration).ToHashSet();
        foreach (var pair in mounts.ToArray())
        {
            if (wanted.Contains(pair.Key)) continue;
            bool remove = pair.Value.Entry.Managed is null || !Registry.Contains(pair.Key);
            if (remove) mounts.Remove(pair.Key);
            EndMount(pair.Value, remove);
            if (Superseded()) return;
        }

        List<Mount> active = [];
        foreach (var entry in selected)
        {
            if (!mounts.TryGetValue(entry.Registration, out var mount))
                mounts.Add(entry.Registration, mount = new(entry));
            if (mount.DataVersion != dataVersion) RenderMount(mount);
            if (Superseded()) return;
            active.Add(mount);
        }

        int index = 0;
        if (mode == SlotMode.Append)
        {
            Place(EnsureFallback(), ref index, Superseded);
            if (Superseded()) return;
        }
        foreach (Mount mount in active)
        {
            Place(mount.Output, ref index, Superseded);
            if (Superseded()) return;
        }

        if (mode != SlotMode.Append)
        {
            if (index == 0) Place(EnsureFallback(), ref index, Superseded);
            else if (fallbackOutput is { } cached)
                foreach (Output output in cached)
                {
                    if (Superseded()) return;
                    TryReconcile(null, () => DetachSlotChild(output.Node, release: false));
                }
            if (Superseded()) return;
        }

        foreach (Mount mount in active)
        {
            if (mount.Active) continue;
            mount.Active = true;
            CallHook(mount, mount.Entry.Managed?.OnActivate, PluginErrorPhase.Setup);
            if (Superseded()) return;
        }
    }

    private void Place(Output[] outputs, ref int index, Func<bool> superseded)
    {
        foreach (Output output in outputs)
        {
            if (superseded()) return;
            int position = index;
            if (!ReferenceEquals(StructuralChildAt(position), output.Node))
                TryReconcile(output.PluginId, () => AddStructuralChild(output.Node, position));
            if (ReferenceEquals(output.Node.StructuralParent, this)) index++;
        }
    }

    private void RenderMount(Mount mount)
    {
        Output[] next = [];
        mount.DataVersion = dataVersion;
        mount.Rendering = true;
        try
        {
            try
            {
                Renderable result = mount.Entry.Render(Registry.Context, data);
                next = Claim([result], mount.Entry.Managed is null, mount.Id, mount.Output);
            }
            catch (Exception error)
            {
                var failure = Report(mount.Id, PluginErrorPhase.Render, error);
                if (!stopping && Registry.Contains(mount.Entry.Registration) && failurePlaceholder is not null)
                {
                    try { next = Claim(failurePlaceholder(failure, Registry.Context), hostOwned: true, mount.Id, mount.Output); }
                    catch (Exception placeholderError) { Report(mount.Id, PluginErrorPhase.ErrorPlaceholder, placeholderError); }
                }
            }

            if (stopping || !Registry.Contains(mount.Entry.Registration)) Retire(next);
            else
            {
                Output[] previous = mount.Output;
                mount.Output = next;
                Retire(previous.Where(output => !next.Contains(output)));
            }
        }
        finally
        {
            mount.Rendering = false;
            if (stopping) ReleaseHook(mount);
        }
    }

    private Output[] EnsureFallback()
    {
        if (fallbackOutput is { } cached) return cached;
        Output[] created = fallback is null ? [] : Claim(fallback(), hostOwned: true, pluginId: null);
        if (!stopping) return fallbackOutput = created;
        Retire(created);
        return [];
    }

    private Output[] Claim(Renderable[] nodes, bool hostOwned, string? pluginId, Output[]? previous = null)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        List<Output> accepted = [];
        List<Output> newlyClaimed = [];
        List<Exception> failures = [];
        foreach (Renderable node in nodes)
        {
            try
            {
                ArgumentNullException.ThrowIfNull(node);
                if (accepted.Any(output => ReferenceEquals(output.Node, node)))
                    throw new InvalidOperationException("A slot factory returned the same node more than once.");
                Output? output = previous?.FirstOrDefault(output => output.HostOwned == hostOwned && ReferenceEquals(output.Node, node));
                if (output is null)
                {
                    ClaimSlotChild(node);
                    output = new(node, hostOwned, pluginId);
                    newlyClaimed.Add(output);
                }
                accepted.Add(output);
            }
            catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count > 0)
        {
            Retire(newlyClaimed);
            RenderContext.ThrowCleanup(failures);
        }
        return accepted.ToArray();
    }

    private void EndMount(Mount mount, bool remove)
    {
        if (mount.Ending) return;
        bool wasActive = mount.Active;
        mount.Active = false;
        mount.DataVersion = -1;
        mount.Ending = true;
        try
        {
            Output[] previous = mount.Output;
            mount.Output = [];
            Retire(previous);
            if (wasActive) CallHook(mount, mount.Entry.Managed?.OnDeactivate, PluginErrorPhase.Dispose);
        }
        finally
        {
            mount.Ending = false;
            if (remove || stopping) ReleaseHook(mount);
        }
    }

    private void ReleaseHook(Mount mount)
    {
        if (mount.Released || mount.Rendering || mount.Ending) return;
        mount.Released = true;
        CallHook(mount, mount.Entry.Managed?.OnDispose, PluginErrorPhase.Dispose);
    }

    private void CallHook(Mount mount, Action<TContext>? hook, PluginErrorPhase phase)
    {
        try { hook?.Invoke(Registry.Context); }
        catch (Exception error) { Report(mount.Id, phase, error); }
    }

    private void Retire(IEnumerable<Output> outputs)
    {
        retiring.AddRange(outputs);
        DrainRetirements();
    }

    private void DrainRetirements()
    {
        foreach (Output output in retiring.ToArray())
        {
            if (!retiring.Remove(output) || !OwnsSlotChild(output.Node)) continue;
            if (output.HostOwned) TryReconcile(output.PluginId, output.Node.DisposeFromContext);
            else TryReconcile(output.PluginId, () => DetachSlotChild(output.Node, release: true));
            // A failed native move or release keeps its placement lease for a later retry.
            if (OwnsSlotChild(output.Node)) retiring.Add(output);
        }
    }

    private void TryReconcile(string? pluginId, Action action)
    {
        try { action(); }
        catch (Exception error) { Report(pluginId, PluginErrorPhase.Reconcile, error); }
    }

    private PluginError Report(string? pluginId, PluginErrorPhase phase, Exception error) =>
        Registry.Report(pluginId, Slot.Name, phase, PluginErrorSource.Core, error);

    private protected override void BeforeDisposeChildren() => Registry.Run(() => Context.Session.UpdateCompositeTree(Stop));

    private void Stop()
    {
        if (!stopping)
        {
            stopping = true;
            Registry.RemoveMount(RegistryChanged);
            var previous = mounts.Values.ToArray();
            mounts.Clear();
            foreach (Mount mount in previous) EndMount(mount, remove: true);
            Output[]? savedFallback = fallbackOutput;
            fallbackOutput = null;
            if (savedFallback is not null) Retire(savedFallback);
        }
        DrainRetirements();
        if (retiring.Any(output => !output.HostOwned && ReferenceEquals(output.Node.StructuralParent, this)))
            throw new InvalidOperationException("A borrowed slot node could not be detached. Retry disposal.");
    }
}
