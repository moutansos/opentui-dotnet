using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Bbt.OpenTui.Interop;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Layout;

/// <summary>Owns an isolated Yoga config and all its nodes, including detached nodes.</summary>
public sealed unsafe class LayoutTree : IDisposable
{
    // Only the synchronous native call boundary roots the facade on its owner thread.
    [ThreadStatic] private static LayoutTree? activeTree;
    private readonly YogaOwner owner;
    private readonly Dictionary<nint, LayoutNode> nodes = [];
    private List<ExceptionDispatchInfo>? callbackErrors;
    private HashSet<LayoutNode>? failedMeasurements;
    private bool rollingBackChild;

    public LayoutNode Root { get; }

    public LayoutTree() : this(new LayoutTreeOptions()) { }

    public LayoutTree(LayoutTreeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        LayoutOptions.ValidateSize(options.PointScaleFactor);
        ValidateErrata(options.Errata);
        CheckDispatch();
        owner = new(options);
        try { Root = CreateNode(); }
        catch (Exception primary)
        {
            try { owner.Close(); }
            catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
    }

    public float PointScaleFactor
    {
        get => Invoke(false, () => Native.yogaConfigGetPointScaleFactor(owner.Config));
        set
        {
            LayoutOptions.ValidateSize(value);
            Mutate(() => Check(Native.yogaConfigSetPointScaleFactorChecked(owner.Config, value)));
        }
    }

    public LayoutErrata Errata
    {
        get => Invoke(false, () => (LayoutErrata)Native.yogaConfigGetErrata(owner.Config));
        set
        {
            ValidateErrata(value);
            Mutate(() => Check(Native.yogaConfigSetErrataChecked(owner.Config, (uint)value)));
        }
    }

    private static void ValidateErrata(LayoutErrata value)
    {
        const LayoutErrata named = LayoutErrata.StretchFlexBasis | LayoutErrata.AbsolutePositionWithoutInsetsExcludesPadding
            | LayoutErrata.AbsolutePercentAgainstInnerSize;
        if (value is not (LayoutErrata.All or LayoutErrata.Classic) && (value & ~named) != 0)
            throw new ArgumentOutOfRangeException(nameof(value));
    }

    public bool IsExperimentalFeatureEnabled(LayoutExperimentalFeature feature)
    {
        if (!Enum.IsDefined(feature)) throw new ArgumentOutOfRangeException(nameof(feature));
        return Invoke(false, () =>
        {
            uint value;
            Check(Native.yogaConfigIsExperimentalFeatureEnabledChecked(owner.Config, (uint)feature, &value));
            return value != 0;
        });
    }

    public void SetExperimentalFeatureEnabled(LayoutExperimentalFeature feature, bool enabled)
    {
        if (!Enum.IsDefined(feature)) throw new ArgumentOutOfRangeException(nameof(feature));
        Mutate(() => Check(Native.yogaConfigSetExperimentalFeatureEnabledChecked(owner.Config, (uint)feature, Flag(enabled))));
    }

    public LayoutNode CreateNode() => Invoke(true, CreateNodeCore);

    private LayoutNode CreateNodeCore()
    {
        nodes.EnsureCapacity(checked(nodes.Count + 1));
        LayoutNode node = new(this);
        nint address = owner.CreateNode();
        node.Initialize(address);
        nodes.Add(address, node);
        return node;
    }

    public void Calculate(float width, float height) => Calculate(width, height, LayoutDirection.LeftToRight);

    public void Calculate(float width, float height, LayoutDirection direction)
    {
        LayoutOptions.ValidateSize(width);
        LayoutOptions.ValidateSize(height);
        if (!Enum.IsDefined(direction)) throw new ArgumentOutOfRangeException(nameof(direction));
        Mutate(() =>
        {
            try
            {
                Check(Native.yogaNodeCalculateLayoutChecked(Root.Pointer, width, height, (uint)direction));
                // Yoga returned normally with the managed fallback. Invalidate the failed sizes so
                // retrying the same solve can call the same provider without replacing it.
                if (failedMeasurements is { } failed)
                    foreach (LayoutNode node in failed) node.MarkDirtyCore();
            }
            finally { failedMeasurements = null; }
        });
    }

    internal LayoutNode NodeAt(ot_yoga_node* pointer) => nodes[(nint)pointer];

    internal void Free(ot_yoga_node* pointer)
    {
        owner.FreeNode((nint)pointer);
        nodes.Remove((nint)pointer);
    }

    internal void RollBackUnpublishedChild(LayoutNode child)
    {
        // Checked detach invalidates layout. Even if it fails, checked single-node free
        // independently unlinks the leaf in Yoga and keeps the config's ledger consistent.
        rollingBackChild = true;
        try
        {
            ot_yoga_node* node = child.Pointer;
            ot_yoga_node* parent = Native.yogaNodeGetParent(node);
            ExceptionDispatchInfo? detachError = null;
            try { if (parent != null) Check(Native.yogaNodeRemoveChildChecked(parent, node)); }
            catch (Exception error) { detachError = ExceptionDispatchInfo.Capture(error); }

            try { Free(node); child.Forget(); }
            catch (Exception error) when (detachError is not null) { throw new AggregateException(detachError.SourceException, error); }
            detachError?.Throw();
        }
        finally { rollingBackChild = false; }
    }

    internal static uint Flag(bool value) => value ? 1u : 0u;

    internal static void Check(uint status, [CallerArgumentExpression(nameof(status))] string call = "")
    {
        if (status == OT_YOGA_OK) return;
        string operation = call.Split('(', 2)[0];
        throw new InvalidOperationException($"{operation} returned Yoga status {(NativeYogaStatus)status} ({status}).");
    }

    internal bool IsClosed => owner.IsClosed;
    internal bool IsClosingOrClosed => owner.IsClosingOrClosed;

    internal T Invoke<T>(bool mutation, Func<T> action)
    {
        if (activeTree == this)
        {
            if (mutation && NativeRuntime.InStandaloneLayoutCallback)
                throw new InvalidOperationException("Layout cannot be mutated, recalculated or disposed during a Yoga callback.");
            return action();
        }

        CheckDispatch();
        return owner.Invoke(() =>
        {
            activeTree = this;
            T result = default!;
            ExceptionDispatchInfo? primary = null;
            try { result = action(); }
            catch (Exception error) { primary = ExceptionDispatchInfo.Capture(error); }
            finally { activeTree = null; }

            ThrowCallbackErrors(primary);
            return result;
        });
    }

    internal void ThrowCallbackErrors(ExceptionDispatchInfo? primary = null)
    {
        List<ExceptionDispatchInfo>? errors = callbackErrors;
        callbackErrors = null;
        if (errors is null) { primary?.Throw(); return; }
        if (primary is not null) errors.Insert(0, primary);
        if (errors.Count == 1) errors[0].Throw();
        throw new AggregateException(errors.Select(error => error.SourceException));
    }

    internal void Mutate(Action action) => Invoke(true, () => { action(); return true; });

    private static void CheckDispatch()
    {
        if (activeTree is not null || NativeOwnerState.Current is not null)
            throw new InvalidOperationException("Synchronous dispatch between native owners is forbidden.");
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    internal static void Measure(void* pointer, float width, uint widthMode, float height, uint heightMode)
    {
        if (activeTree is not { } tree) return;
        NativeRuntime.InStandaloneLayoutCallback = true;
        LayoutNode? node = null;
        try
        {
            node = tree.NodeAt((ot_yoga_node*)pointer);
            if (tree.failedMeasurements?.Contains(node) == true)
            {
                Native.yogaStoreMeasureResult(tree.owner.Config, 0, 0);
                return;
            }
            LayoutSize size = node.MeasureCore(width, (MeasureMode)widthMode, height, (MeasureMode)heightMode);
            LayoutOptions.ValidateSize(size.Width);
            LayoutOptions.ValidateSize(size.Height);
            Native.yogaStoreMeasureResult(tree.owner.Config, size.Width, size.Height);
        }
        catch (Exception error)
        {
            (tree.callbackErrors ??= []).Add(ExceptionDispatchInfo.Capture(error));
            if (node is not null) (tree.failedMeasurements ??= []).Add(node);
            Native.yogaStoreMeasureResult(tree.owner.Config, 0, 0);
        }
        finally { NativeRuntime.InStandaloneLayoutCallback = false; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    internal static void Dirtied(void* pointer)
    {
        if (activeTree is not { } tree || tree.rollingBackChild) return;
        NativeRuntime.InStandaloneLayoutCallback = true;
        try { tree.NodeAt((ot_yoga_node*)pointer).NotifyDirtied(); }
        catch (Exception error) { (tree.callbackErrors ??= []).Add(ExceptionDispatchInfo.Capture(error)); }
        finally { NativeRuntime.InStandaloneLayoutCallback = false; }
    }

    public void Dispose()
    {
        if (owner.IsClosed) return;
        CheckDispatch();
        owner.Close();
        lock (nodes)
        {
            foreach (LayoutNode node in nodes.Values) node.Forget();
            nodes.Clear();
        }
        GC.SuppressFinalize(this);
    }

    ~LayoutTree() => owner?.Abandon();
}
