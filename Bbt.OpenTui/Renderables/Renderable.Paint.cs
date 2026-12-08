using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Renderables;

public partial class Renderable
{
    private Action<Renderable, RecordingSurface>? beforeRender, afterRender;
    internal const uint PaintHooks = OT_SCENE_HOOK_RENDER_BEFORE | OT_SCENE_HOOK_RENDER_SELF | OT_SCENE_HOOK_RENDER_AFTER;
    internal uint PaintHookFlags => hookFlags & PaintHooks;

    /// <summary>Record drawing before the node's body, not before the whole subtree. The root cannot register a paint hook.</summary>
    public event Action<Renderable, RecordingSurface> BeforeRender
    {
        add => Mutate(() => ChangePaintHandler(ref beforeRender, beforeRender + value, OT_SCENE_HOOK_RENDER_BEFORE));
        remove => Mutate(() => ChangePaintHandler(ref beforeRender, beforeRender - value, OT_SCENE_HOOK_RENDER_BEFORE));
    }

    /// <summary>Record drawing after the node's body and before its children.</summary>
    public event Action<Renderable, RecordingSurface> AfterRender
    {
        add => Mutate(() => ChangePaintHandler(ref afterRender, afterRender + value, OT_SCENE_HOOK_RENDER_AFTER));
        remove => Mutate(() => ChangePaintHandler(ref afterRender, afterRender - value, OT_SCENE_HOOK_RENDER_AFTER));
    }

    private void ChangePaintHandler(ref Action<Renderable, RecordingSurface>? field,
        Action<Renderable, RecordingSurface>? value, uint bit)
    {
        if (field == value) return;
        CheckNotRoot();
        SetHook(bit, value is not null);
        field = value;
        Context.RequestRender();
    }

    /// <summary>Opt into the recorded body on an existing node. When enabled it replaces the native body.</summary>
    protected void SetRecordedBody(bool enabled) => Mutate(() =>
    {
        CheckNotRoot();
        if (((PaintHookFlags & OT_SCENE_HOOK_RENDER_SELF) != 0) == enabled) return;
        SetHook(OT_SCENE_HOOK_RENDER_SELF, enabled);
        Context.RequestRender();
    });

    /// <summary>Record the node's body when opted in via construction or <see cref="SetRecordedBody"/>.</summary>
    protected virtual void RenderSelf(RecordingSurface surface) { }

    internal void RecordPhase(uint phase, RecordingSurface surface)
    {
        switch (phase)
        {
            case OT_SCENE_RECORD_PHASE_BEFORE: beforeRender?.Invoke(this, surface); break;
            case OT_SCENE_RECORD_PHASE_SELF: RenderSelf(surface); break;
            case OT_SCENE_RECORD_PHASE_AFTER: afterRender?.Invoke(this, surface); break;
            default: throw new ArgumentOutOfRangeException(nameof(phase));
        }
    }

    private void CheckNotRoot()
    {
        if (ReferenceEquals(this, Context.Root)) throw new InvalidOperationException("The scene root does not support custom paint or measurement.");
    }

    internal IReadOnlyList<Renderable> RecordingOwnedChildren => children;
    internal bool RecordingEligibilityArmed => eligibilityArmed;

    internal void CheckRecordingRetirement(NativeOwnerState owner)
    {
        if (disposing || HasDisposingAncestor()) throw new InvalidOperationException("The node's disposal already started.");
        _ = NodeHandle(owner);
    }

    internal ot_handle RetireNativeFromRecording()
    {
        if (children.Count != 0 || registration is null)
            throw new InvalidOperationException("Recording retirement must destroy non-root nodes child first.");
        var handle = registration.Record.Handle;
        registration.RetireFromRecording();
        return handle;
    }

    internal Action SnapshotRetirementNotice(bool hadCapture, bool hadFocus)
    {
        var focusHandlers = hadFocus ? lostFocus : null;
        var attachmentHandlers = attached ? attachmentChanged : null;
        var retired = Retired;
        var previousParent = parent;
        return () =>
        {
            List<Exception> failures = [];
            if (hadCapture) RenderContext.TryCleanup(OnPointerCaptureLost, failures);
            if (focusHandlers is not null)
            {
                FocusChangedEventArgs change = new(this, null, FocusChangeReason.Disposed);
                foreach (EventHandler<FocusChangedEventArgs> handler in focusHandlers.GetInvocationList())
                    RenderContext.TryCleanup(() => handler(this, change), failures);
            }
            if (attachmentHandlers is not null)
            {
                AttachmentChangedEventArgs change = new(this, previousParent, null, AttachmentReason.Disposed, false);
                foreach (EventHandler<AttachmentChangedEventArgs> handler in attachmentHandlers.GetInvocationList())
                    RenderContext.TryCleanup(() => handler(this, change), failures);
            }
            if (retired is not null)
                foreach (Action listener in retired.GetInvocationList()) RenderContext.TryCleanup(listener, failures);
            RenderContext.ThrowCleanup(failures);
        };
    }

    internal void UnlinkRecordedRetirement()
    {
        if (parent is { } previous) previous.children.RemoveAt(previous.ChildIndex(this));
        parent = null;
        attached = false;
        eligibilityArmed = false;
        attachmentRevision++;
        eligibilityEpoch++;
        Context.MarkPlacementChanged();
        disposed = true;
        paintBox = default;
        ClearHandlers();
    }

    internal void FinishRecordedRetirement()
    {
        List<Exception> failures = [];
        RenderContext.TryCleanup(DisposeResources, failures);
        // Normally already released before playback; retain independent cleanup even if that step failed.
        if (this is BufferedRenderable buffered) RenderContext.TryCleanup(buffered.ReleaseSurface, failures);
        RenderContext.ThrowCleanup(failures);
    }

    private sealed class NodeLifetime : NativeRetirementState
    {
        internal Func<float, MeasureMode, float, MeasureMode, LayoutSize>? Provider;
        internal NativeRetirementState? Additional;

        internal override void Retire()
        {
            Provider = null;
            NativeRetirementState? additional = Additional;
            Additional = null;
            additional?.Retire();
        }
    }

    // Native holds one static entry point and a checked identity, never a rooted application delegate.
    // The owner ledger has a weak link to this node-owned state; successful retirement clears it.
    private readonly NodeLifetime nativeLifetime = new();

    // Built-in cleanup for the exact native node, including Context close without managed scene disposal.
    // Like all ledger retirement observers, this must do only managed cleanup and never call application code.
    private protected NativeRetirementState? NativeRetirement
    {
        get => nativeLifetime.Additional;
        set => nativeLifetime.Additional = value;
    }

    /// <summary>Set (or clear) the single provider on a leaf. Clearing does not restore native text measurement.
    /// A provider runs synchronously on the owner and may only read completed scene data.</summary>
    public unsafe void SetMeasureProvider(Func<float, MeasureMode, float, MeasureMode, LayoutSize>? provider) => Mutate(() =>
    {
        CheckNotRoot();
        if (provider is not null && children.Count != 0) throw new InvalidOperationException("Measurement requires a leaf node.");
        NativeOwnerState owner = Context.ResourceContext.Native.State;
        ot_handle node = NodeHandle(owner);
        owner.Check(Native.ot_scene_set_measure(owner.Pointer, &node, provider is null ? null : &Measure), "ot_scene_set_measure", node);
        nativeLifetime.Provider = provider;
        Context.RequestRender();
    });

    /// <summary>Whether native has a registered provider. Includes built-in providers.</summary>
    public unsafe bool HasMeasureProvider => Read(() =>
    {
        NativeOwnerState owner = Context.ResourceContext.Native.State;
        ot_handle node = NodeHandle(owner);
        uint enabled = 0;
        owner.Check(Native.ot_scene_has_measure(owner.Pointer, &node, &enabled), "ot_scene_has_measure", node);
        return enabled != 0;
    });

    /// <summary>Invalidate the cached custom measurement and request a frame. No-op without a custom provider.</summary>
    public unsafe void InvalidateIntrinsicSize() => Mutate(() =>
    {
        if (nativeLifetime.Provider is null) return;
        NativeOwnerState owner = Context.ResourceContext.Native.State;
        ot_handle node = NodeHandle(owner);
        owner.Check(Native.ot_scene_mark_dirty(owner.Pointer, &node), "ot_scene_mark_dirty", node);
        Context.RequestRender();
    });

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe void Measure(ulong contextId, uint slot, uint generation, float width, uint widthMode,
        float height, uint heightMode, float* result)
    {
        NativeOwnerState? owner = NativeOwnerState.Current;
        if (owner is null || owner.SuppressMeasurementCallbacks) return; // Native initializes both dimensions to NaN (fallback + cache retry).
        try
        {
            using var scope = owner.EnterCallback(NativeCallbackPhase.Measure);
            var identity = new ot_handle { context_id = contextId, slot = slot, generation = generation };
            var provider = owner.FindRetirement<NodeLifetime>(identity)?.Provider ??
                throw new InvalidDataException("Native measurement did not name a live managed provider.");
            LayoutSize size = provider(width, (MeasureMode)widthMode, height, (MeasureMode)heightMode);
            result[0] = size.Width;
            result[1] = size.Height;
        }
        catch (Exception error) { owner.CaptureCallbackException(error); }
    }
}
