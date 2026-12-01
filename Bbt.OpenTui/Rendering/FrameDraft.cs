using Bbt.OpenTui.Interop;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Rendering;

/// <summary>A retained native DONE ticket. Commit consumes it on every outcome; an ot_status
/// error leaves it available for retry. Disposal cancels. No borrowed storage crosses await.</summary>
public sealed class FrameDraft : IDisposable
{
    private readonly NativeSession session;
    private readonly ot_scene_frame_request request; // Whole ticket, never reconstructed/truncated.
    private readonly uint epoch;
    private bool consumed;
    public FrameDrawingSurface Surface { get; }
    internal ResourceContext ResourceContext => session.ResourceContext;
    internal (ulong LayoutEpoch, uint StorageEpoch) GeometryStamp => (request.layout_epoch, epoch);
    internal FrameDraft(NativeSession session, ot_scene_frame_request request, uint epoch)
    { this.session = session; this.request = request; this.epoch = epoch; Surface = new(this); }

    internal T Use<T>(Func<NativeOwnerState, ot_handle, ot_scene_frame_request, T> action) => session.Invoke(core =>
    {
        ObjectDisposedException.ThrowIf(consumed, this);
        return core.UseDraft(request, epoch, action);
    });
    /// <summary>Copy the candidate, not presentation. CURRENT is encoder comparison state and
    /// deliberately has no legacy CurrentBuffer alias.</summary>
    public CellFrame Capture() => session.Invoke(core =>
    {
        ObjectDisposedException.ThrowIf(consumed, this);
        return core.CaptureDraft(ResourceContext, request, epoch);
    });
    public CellFrame CaptureEncoderComparison() => Use((owner, handle, ticket) =>
        BufferCapture.Copy(owner, handle, session.WidthMethod, true, frame: ticket, which: OT_SESSION_BUFFER_CURRENT));
    /// <summary>Copy this exact candidate into owned same-sized, same-Context storage without presenting it.</summary>
    public unsafe void CopyTo(OptimizedBuffer target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!ReferenceEquals(target.ResourceContext, ResourceContext))
            throw ResourceContext.Native.State.Error(OT_WRONG_CONTEXT, "frame copy Context", query: false);
        Use((owner, sessionHandle, frame) => target.Use(NativeOperation.Mutation, (_, buffer) =>
        {
            ot_handle session = sessionHandle;
            ot_scene_frame_request ticket = frame;
            owner.Check(Native.ot_scene_frame_copy_buffer(owner.Pointer, &session, &ticket, &buffer), "ot_scene_frame_copy_buffer", buffer);
            return 0;
        }));
    }
    /// <summary>Submits this draft. Host reservation rejects a low-level commit without consuming the draft.</summary>
    public FrameSubmission Commit(bool force = false) => CommitCore(force, scene: false);
    internal FrameSubmission CommitScene(bool force, ot_split_snapshot[]? snapshots = null, uint pinned = 0) =>
        CommitCore(force, scene: true, snapshots, pinned);

    private FrameSubmission CommitCore(bool force, bool scene, ot_split_snapshot[]? snapshots = null, uint pinned = 0) => session.Invoke(core =>
    {
        ObjectDisposedException.ThrowIf(consumed, this);
        // Check on the same owner turn as commit. Startup follows any commit admitted
        // before reservation; a draft still retained when startup runs blocks the host.
        if (scene ? !session.PreparingScene : session.Hosted || session.PreparingScene)
            throw new InvalidOperationException("The scene owns frame submission during this operation.");
        FrameSubmission result = core.Commit(ResourceContext, request, epoch, force, snapshots, pinned);
        consumed = true;
        return result;
    });
    public void Dispose()
    {
        if (consumed || session.IsDestroyed) { consumed = true; GC.SuppressFinalize(this); return; }
        try { session.Control(core => { if (!consumed) { core.CancelDraft(request); consumed = true; } return 0; }); }
        catch (ObjectDisposedException) when (session.IsDestroyed) { consumed = true; }
        GC.SuppressFinalize(this);
    }
    // Post only. This independent closure contains a copied ticket + state, not this facade.
    ~FrameDraft() { if (!consumed) session.PostCancel(request); }
}

/// <summary>Scoped checked drawing into one DONE draft. It cannot own/destroy/resize Session buffers.
/// All operations reject after consumption, cancellation, resize, or owner destruction.</summary>
public sealed partial class FrameDrawingSurface
{
    private readonly FrameDraft draft;
    private readonly NativeOwnerState? callbackOwner;
    private bool revoked;

    internal FrameDrawingSurface(FrameDraft draft, NativeOwnerState? callbackOwner = null)
    { this.draft = draft; this.callbackOwner = callbackOwner; }

    internal void Revoke() => revoked = true;

    private T Use<T>(Func<NativeOwnerState, ot_handle, ot_scene_frame_request, T> action)
    {
        callbackOwner?.VerifyOwner();
        ObjectDisposedException.ThrowIf(revoked, this);
        return draft.Use(action);
    }

    public unsafe void Clear(Color background) => Use((owner, target, frame) =>
    { OptimizedBuffer.ClearCore(owner, target, &frame, background); return 0; });
    public unsafe void DrawText(string text, int x, int y, Color foreground, Color? background = null, TextAttributes attributes = TextAttributes.None)
    {
        byte[] bytes = OptimizedBuffer.Encode(text, nameof(text));
        Use((owner, target, frame) => { OptimizedBuffer.TextCore(owner, target, &frame, bytes, x, y, foreground, background, attributes); return 0; });
    }
    public unsafe void FillRect(int x, int y, int width, int height, Color background)
    {
        Rectangle(x, y, width, height);
        Use((owner, target, frame) => { OptimizedBuffer.FillCore(owner, target, &frame, x, y, width, height, background); return 0; });
    }
    public void Compose(OptimizedBuffer source, int x, int y) => Compose(source, x, y, 0, 0);

    /// <summary>Compose a same-Context source region into this draft. Omitted extents use the remaining source.</summary>
    public unsafe void Compose(OptimizedBuffer source, int x, int y, int sourceX = 0, int sourceY = 0,
        int? sourceWidth = null, int? sourceHeight = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!ReferenceEquals(source.ResourceContext, draft.ResourceContext))
            throw draft.ResourceContext.Native.State.Error(OT_WRONG_CONTEXT, "frame composition Context", query: false);
        var draw = OptimizedBuffer.ComposeRecord(x, y, sourceX, sourceY, sourceWidth, sourceHeight);
        Use((owner, target, frame) => source.Use(NativeOperation.Read, (sourceOwner, sourceHandle) =>
        {
            if (!ReferenceEquals(owner, sourceOwner)) throw owner.Error(OT_WRONG_CONTEXT, "frame composition Context", sourceHandle, query: false);
            ot_scene_frame_request ticket = frame;
            OptimizedBuffer.ComposeCore(owner, target, &ticket, draw, sourceHandle);
            return 0;
        }));
    }
    public void PushClip(int x, int y, int width, int height) { Rectangle(x, y, width, height); Stack(OT_BUFFER_STACK_PUSH_SCISSOR, x, y, width, height); }
    public void PopClip() => Stack(OT_BUFFER_STACK_POP_SCISSOR);
    public void ClearClips() => Stack(OT_BUFFER_STACK_CLEAR_SCISSORS);
    public void PushOpacity(float opacity)
    {
        if (!float.IsFinite(opacity)) throw new ArgumentOutOfRangeException(nameof(opacity));
        Stack(OT_BUFFER_STACK_PUSH_OPACITY, opacity: opacity);
    }
    public void PopOpacity() => Stack(OT_BUFFER_STACK_POP_OPACITY);
    public void ClearOpacity() => Stack(OT_BUFFER_STACK_CLEAR_OPACITY);
    public float Opacity => Stack(OT_BUFFER_STACK_GET_OPACITY);
    public void WithClip(int x, int y, int width, int height, Action<FrameDrawingSurface> draw) =>
        Scoped(() => PushClip(x, y, width, height), PopClip, draw);
    public void WithOpacity(float opacity, Action<FrameDrawingSurface> draw) => Scoped(() => PushOpacity(opacity), PopOpacity, draw);
    private void Scoped(Action push, Action pop, Action<FrameDrawingSurface> draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        Use((_, _, _) => { OptimizedBuffer.RunScope(push, pop, () => draw(this)); return 0; });
    }
    public void DrawBox(int x, int y, int width, int height, Color border, Color background, bool fill = true, string? title = null) =>
        DrawBox(x, y, width, height, new BoxDrawingOptions { Border = BorderSides.All, BorderColor = border, BackgroundColor = background, ShouldFill = fill, Title = title });
    public unsafe void DrawBox(int x, int y, int width, int height, BoxDrawingOptions options)
    {
        var titles = OptimizedBuffer.PrepareBox(x, y, width, height, options);
        Use((owner, target, frame) =>
        { OptimizedBuffer.BoxCore(owner, target, &frame, x, y, width, height, options, titles.Top, titles.Bottom); return 0; });
    }
    private unsafe float Stack(uint operation, int x = 0, int y = 0, int width = 0, int height = 0, float opacity = 1) =>
        Use((owner, target, frame) => OptimizedBuffer.StackCore(owner, target, &frame, operation, x, y, width, height, opacity));
    private static void Rectangle(int x, int y, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width); ArgumentOutOfRangeException.ThrowIfNegative(height);
        _ = checked(x + width); _ = checked(y + height);
    }
}
