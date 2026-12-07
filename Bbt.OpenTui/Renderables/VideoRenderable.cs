using System.Text;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Renderables;

/// <summary>File metadata. A zero duration or frame rate means unknown. HasAudio describes the file.</summary>
public sealed record VideoMetadata(uint Width, uint Height, double FramesPerSecond, TimeSpan Duration, bool HasAudio);

/// <summary>Native player state. FrameTime refers to the decoded frame, which may not yet have presented.</summary>
public readonly record struct VideoPlaybackState(TimeSpan CurrentTime, TimeSpan? FrameTime, bool IsPlaying, bool HasEnded,
    bool IsBuffering, bool IsAudioClockActive, bool HasFrame, bool HasFailed, uint QualityTier);

/// <summary>A failed open, playback command, or decode. NativeError is available for a failed checked call.</summary>
public sealed record VideoError(string Source, string Detail, NativeErrorInfo? NativeError = null);

/// <summary>Plays a local MP4 in a native scene node, with optional audio. All events run on the scene's owner.</summary>
public sealed unsafe class VideoRenderable(RenderContext context, string? id = null) : Renderable(context, id, OT_SCENE_VIDEO)
{
    private string? source;
    private VideoMetadata? metadata;
    private ImageFit fit;
    private ImageCrop? crop;
    private bool autoplay, loop, muted;
    private bool audioEnabled = true;
    private float volume = 1;
    private TimeSpan avSyncOffset;
    private int maxFps = 30;
    private bool playRequested, pacePlayback, endReported, failureReported;
    private TimeSpan lastReportedTime;
    private ulong playbackVersion;
    private TimeDelivery? activeTime;
    private IDisposable? tick;

    private sealed class TimeDelivery(VideoMetadata player, TimeSpan position)
    {
        internal VideoMetadata Player { get; } = player;
        internal TimeSpan Position { get; } = position;
        internal bool IsCurrentPosition { get; set; } = true;
        internal ulong? PendingTerminalVersion { get; set; }
    }

    public event EventHandler<VideoMetadata>? Ready;
    public event EventHandler? Played;
    public event EventHandler? Paused;
    public event EventHandler<TimeSpan>? Seeked;
    public event EventHandler<TimeSpan>? TimeUpdated;
    public event EventHandler? Ended;
    public event EventHandler<VideoError>? Error;

    /// <summary>The last requested path, including after a failed open; null after Close.</summary>
    public string? Source => Read(() => source);
    public VideoMetadata? Metadata => Read(() => metadata);
    public bool IsReady => Read(() => metadata is not null);
    public TimeSpan Duration => Read(() => metadata?.Duration ?? TimeSpan.Zero);

    /// <summary>Reads native state and advances the native media clock, even if the node is not being painted.</summary>
    public VideoPlaybackState State => Mutate(ReadState);
    public bool IsPlaying => Mutate(() => playRequested || ReadState().IsPlaying);
    public bool IsPaused => !IsPlaying;
    public bool HasEnded => State.HasEnded;
    public TimeSpan CurrentTime { get => State.CurrentTime; set => Seek(value); }

    /// <summary>Native detail, if any. This can include a non-fatal audio fault while video continues.</summary>
    public string? LastError => Mutate(() => source is null ? null : ReadError());

    public ImageFit Fit
    {
        get => Read(() => fit);
        set => Mutate(() =>
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (fit == value) return;
            SetFit(value);
            fit = value;
            Context.Invalidate();
        });
    }

    /// <summary>Source pixel region. Null or a region outside the current source shows the whole frame.</summary>
    public ImageCrop? Crop
    {
        get => Read(() => crop);
        set => Mutate(() =>
        {
            if (crop == value) return;
            SceneImage.SetCrop(this, value);
            crop = value;
            Context.Invalidate();
        });
    }

    /// <summary>Play each source when it opens, after Ready handlers have run.</summary>
    public bool Autoplay { get => Read(() => autoplay); set => Mutate(() => { autoplay = value; }); }

    /// <summary>Use the player's private audio engine. Changing this reopens the current source from the start.</summary>
    public bool AudioEnabled
    {
        get => Read(() => audioEnabled);
        set => Mutate(() =>
        {
            if (audioEnabled == value) return;
            if (source is { } path && metadata is not null) OpenCore(path, value);
            else audioEnabled = value;
        });
    }

    public bool Loop
    {
        get => Read(() => loop);
        set => Mutate(() => SetOption(ref loop, value, Bit(value), Native.ot_video_set_loop, nameof(Native.ot_video_set_loop)));
    }

    public bool Muted
    {
        get => Read(() => muted);
        set => Mutate(() => SetOption(ref muted, value, Bit(value), Native.ot_video_set_muted, nameof(Native.ot_video_set_muted)));
    }

    public float Volume
    {
        get => Read(() => volume);
        set => Mutate(() =>
        {
            if (!float.IsFinite(value) || value < 0) throw new ArgumentOutOfRangeException(nameof(value));
            SetOption(ref volume, value, value, Native.ot_video_set_volume, nameof(Native.ot_video_set_volume));
        });
    }

    /// <summary>From -60 to +60 seconds. Positive values show frames earlier relative to the audio.</summary>
    public TimeSpan AvSyncOffset
    {
        get => Read(() => avSyncOffset);
        set => Mutate(() =>
        {
            if (value < TimeSpan.FromSeconds(-60) || value > TimeSpan.FromSeconds(60))
                throw new ArgumentOutOfRangeException(nameof(value));
            SetOption(ref avSyncOffset, value, ToMicroseconds(value), Native.ot_video_set_av_sync_offset,
                nameof(Native.ot_video_set_av_sync_offset));
        });
    }

    /// <summary>Native presentation rate cap (1–120 FPS, default 30). Also paces playback frame requests.</summary>
    public int MaxFps
    {
        get => Read(() => maxFps);
        set => Mutate(() =>
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 120);
            if (maxFps == value) return;
            SetOption(ref maxFps, value, (uint)value, Native.ot_video_set_max_fps, nameof(Native.ot_video_set_max_fps));
            RefreshTick();
        });
    }

    /// <summary>Synchronously replaces the player; null or empty closes it. A media failure raises Error and returns false.</summary>
    public bool Open(string? path) => Mutate(() =>
    {
        if (!string.IsNullOrEmpty(path)) return OpenCore(path, audioEnabled);
        CloseCore();
        return true;
    });

    /// <summary>Closes the player and clears pending playback. Options are retained for the next open.</summary>
    public void Close() => Mutate(CloseCore);

    public void Play() => Mutate(PlayCore);

    public void Pause() => Mutate(() =>
    {
        playRequested = false;
        VideoPlaybackState state = ReadState();
        if (!state.IsPlaying) return;
        PauseNative();
        state = ReadState();
        if (state.HasEnded)
        {
            foreach (object? _ in ObservePlayback(state)) { }
            return;
        }
        SetPacing(false);
        Context.Invalidate();
        ulong version = ++playbackVersion;
        activeTime = null;
        Notify(Paused, version);
        PublishTime(state.CurrentTime, version);
    });

    /// <summary>Seeks synchronously, clamping to the native duration. A painted, paused player also attempts to decode its preview during the call.</summary>
    public void Seek(TimeSpan time) => Mutate(() =>
    {
        if (metadata is null) return;
        ulong version = ++playbackVersion;
        try { SeekNative(time); }
        catch (NativeException error) when (error.Error.Status == OT_VIDEO_FAILED) { ReportControlFailure(error); return; }
        endReported = failureReported = false;
        VideoPlaybackState state = ReadState();
        // Seeked can supersede this seek before a new time update starts. Remaining
        // listeners of the in-flight update may still see it if we return to its position.
        if (activeTime is { } delivery) delivery.IsCurrentPosition = state.CurrentTime == delivery.Position;
        // A seek can recover an active player, or clear the previous end without resuming it.
        SetPacing(state.IsPlaying);
        Context.Invalidate();
        Notify(Seeked, state.CurrentTime, version);
        PublishTime(state.CurrentTime, version);
    });

    private bool OpenCore(string path, bool enableAudio)
    {
        if (path.Contains('\0')) throw new ArgumentException("The video path cannot contain NUL.", nameof(path));
        bool resume = playRequested || ReadState().IsPlaying;
        // Close explicitly before replacing: an open may fail either at admission (leaving the player)
        // or in allocation or decoding (after dropping it). Once close succeeds there is no ambiguity.
        CloseCore();
        audioEnabled = enableAudio;
        source = path;
        ot_video_info info;
        try { info = OpenNative(path); }
        catch (NativeException error) when (error.Error.Status == OT_VIDEO_FAILED)
        {
            ReportControlFailure(error);
            return false;
        }
        VideoMetadata opened;
        try
        {
            opened = new(info.width, info.height, info.fps_den == 0 ? 0 : (double)info.fps_num / info.fps_den,
                ToTimeSpan(info.duration_us), info.has_audio != 0);
            ApplyOptions();
        }
        catch (Exception primary)
        {
            try { CloseCore(); }
            catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
        metadata = opened;
        playRequested = resume || autoplay;
        Context.TrackVideo(this);
        Context.Invalidate();
        try
        {
            foreach (EventHandler<VideoMetadata> listener in Delegate.EnumerateInvocationList(Ready))
            {
                if (!IsCurrentPlayer(opened)) break;
                listener(this, opened);
            }
        }
        catch
        {
            if (IsCurrentPlayer(opened)) playRequested = false;
            throw;
        }
        if (IsCurrentPlayer(opened) && playRequested) PlayCore();
        return true;
    }

    private void CloseCore()
    {
        if (source is not null) OpenNative(null);
        playbackVersion++;
        activeTime = null;
        playRequested = false;
        if (source is null) return;
        source = null;
        metadata = null;
        endReported = failureReported = false;
        lastReportedTime = TimeSpan.Zero;
        SetPacing(false);
        Context.UntrackVideo(this);
        Context.Invalidate();
    }

    private void PlayCore()
    {
        if (metadata is null)
        {
            playRequested = true;
            if (source is { } path) OpenCore(path, audioEnabled);
            return;
        }
        playRequested = false;
        if (ReadState().IsPlaying) return;
        ulong version = ++playbackVersion;
        activeTime = null;
        try { PlayNative(); }
        catch (NativeException error) when (error.Error.Status == OT_VIDEO_FAILED) { ReportControlFailure(error); return; }
        endReported = failureReported = false;
        SetPacing(true);
        Context.Invalidate();
        Notify(Played, version);
    }

    private bool IsCurrent(ulong version) => !IsDisposed && playbackVersion == version;
    // A seek in Ready changes playback state but keeps the player that raised Ready.
    private bool IsCurrentPlayer(VideoMetadata opened) => !IsDisposed && ReferenceEquals(metadata, opened);

    private void Notify(EventHandler? handlers, ulong version)
    {
        foreach (EventHandler listener in Delegate.EnumerateInvocationList(handlers))
        {
            if (!IsCurrent(version)) break;
            listener(this, EventArgs.Empty);
        }
    }

    private void Notify<T>(EventHandler<T>? handlers, T value, ulong version)
    {
        foreach (EventHandler<T> listener in Delegate.EnumerateInvocationList(handlers))
        {
            if (!IsCurrent(version)) break;
            listener(this, value);
        }
    }

    private void PublishTime(TimeSpan time, ulong version)
    {
        foreach (object? _ in NotifyTime(time, version)) { }
    }

    private IEnumerable<object?> NotifyTime(TimeSpan time, ulong version)
    {
        if (!IsCurrent(version) || lastReportedTime == time) yield break;
        lastReportedTime = time;
        TimeDelivery delivery = new(metadata!, time);
        if (activeTime is { } previous)
        {
            delivery.PendingTerminalVersion = previous.PendingTerminalVersion;
            previous.PendingTerminalVersion = null;
        }
        activeTime = delivery;
        try
        {
            foreach (EventHandler<TimeSpan> listener in Delegate.EnumerateInvocationList(TimeUpdated))
            {
                if (!ReferenceEquals(activeTime, delivery) || !delivery.IsCurrentPosition || !IsCurrentPlayer(delivery.Player)) break;
                listener(this, time);
                yield return null;
            }
        }
        finally { if (ReferenceEquals(activeTime, delivery)) activeTime = null; }

        if (delivery.PendingTerminalVersion is { } terminalVersion && IsCurrent(terminalVersion) &&
            IsCurrentPlayer(delivery.Player) && Context.CanObserveVideos)
            foreach (object? notification in ObservePlayback(ReadState())) yield return notification;
    }

    private void ReportControlFailure(NativeException error)
    {
        failureReported = true;
        activeTime = null;
        SetPacing(false);
        Context.Invalidate();
        if (Error is { } handlers) Notify(handlers, new(source!, ReadError() ?? error.Message, error.Error), playbackVersion);
    }

    internal IEnumerator<object?>? ObservePlayback() => !IsDisposed && metadata is not null ? ObservePlayback(ReadState()).GetEnumerator() : null;

    // Each yield marks one delivered listener. The host checks for interruption before
    // advancing the iterator and can retain its place across a pause.
    private IEnumerable<object?> ObservePlayback(VideoPlaybackState state)
    {
        SetPacing(state.IsPlaying);
        ulong version = playbackVersion;
        // An unhosted listener can render again. Coalesce the nested observation;
        // a terminal state must wait until the active time listeners finish.
        if (activeTime is { } delivery && IsCurrentPlayer(delivery.Player))
        {
            if (state.HasEnded || state.HasFailed) delivery.PendingTerminalVersion = version;
            yield break;
        }
        if (state.HasFailed)
        {
            if (!failureReported)
            {
                failureReported = true;
                if (Error is { } handlers)
                {
                    VideoError error = new(source!, ReadError() ?? "Video playback failed.");
                    foreach (EventHandler<VideoError> listener in Delegate.EnumerateInvocationList(handlers))
                    {
                        if (!IsCurrent(version)) yield break;
                        listener(this, error);
                        yield return null;
                    }
                }
            }
            yield break;
        }
        if (!state.IsPlaying && (!state.HasEnded || endReported)) yield break;
        foreach (object? notification in NotifyTime(state.CurrentTime, version)) yield return notification;
        if (!state.HasEnded || endReported || failureReported || !IsCurrent(version)) yield break;
        endReported = true;
        foreach (EventHandler listener in Delegate.EnumerateInvocationList(Ended))
        {
            if (!IsCurrent(version)) yield break;
            listener(this, EventArgs.Empty);
            yield return null;
        }
    }

    private void SetPacing(bool value)
    {
        if (pacePlayback == value) return;
        pacePlayback = value;
        RefreshTick();
    }

    // The shared clock supplies frame demand only. State is sampled once the native frame attempt
    // retires, including failures from a paused paint. No tick runs native calls during a pending draft.
    internal void RefreshTick()
    {
        tick?.Dispose();
        tick = pacePlayback ? Context.PaceVideo?.Invoke(maxFps) : null;
    }

    internal void DropHostTick() => tick = null; // The retiring host clears the clock's registrations.

    protected override void DisposeResources()
    {
        // The base node release has already destroyed the player and joined its native workers.
        Context.UntrackVideo(this);
        SetPacing(false);
        Ready = null;
        Played = Paused = Ended = null;
        Seeked = TimeUpdated = null;
        Error = null;
    }

    private static uint Bit(bool value) => value ? 1u : 0u;
    private static long ToMicroseconds(TimeSpan time) => time.Ticks / TimeSpan.TicksPerMicrosecond;
    private static TimeSpan ToTimeSpan(long us) => TimeSpan.FromMicroseconds(us);

    private NativeOwnerState Owner => Context.ResourceContext.Native.State;

    private void SetFit(ImageFit value)
    {
        NativeOwnerState owner = Owner;
        ot_handle node = NodeHandle(owner);
        Context.Session.SceneProperties.Flush();
        owner.Check(Native.ot_scene_set_video(owner.Pointer, &node, (uint)value, null), nameof(Native.ot_scene_set_video), node);
    }

    private ot_video_info OpenNative(string? path)
    {
        byte[]? bytes = path is null ? null : Encoding.UTF8.GetBytes(path);
        NativeOwnerState owner = Owner;
        ot_handle node = NodeHandle(owner);
        ot_video_info info = default;
        fixed (byte* data = bytes)
            owner.Check(Native.ot_video_open(owner.Pointer, &node, data, (uint)(bytes?.Length ?? 0),
                audioEnabled ? 0 : OT_VIDEO_OPEN_NO_AUDIO, &info), nameof(Native.ot_video_open), node);
        return info;
    }

    private void PlayNative()
    {
        NativeOwnerState owner = Owner;
        ot_handle node = NodeHandle(owner);
        owner.Check(Native.ot_video_play(owner.Pointer, &node), nameof(Native.ot_video_play), node);
    }

    private void PauseNative()
    {
        NativeOwnerState owner = Owner;
        ot_handle node = NodeHandle(owner);
        owner.Check(Native.ot_video_pause(owner.Pointer, &node), nameof(Native.ot_video_pause), node);
    }

    private void SeekNative(TimeSpan time) => SetNative(Native.ot_video_seek, ToMicroseconds(time), nameof(Native.ot_video_seek));

    private VideoPlaybackState ReadState()
    {
        if (metadata is null) return default;
        NativeOwnerState owner = Owner;
        ot_handle node = NodeHandle(owner);
        ot_video_state state = default;
        owner.Check(Native.ot_video_get_state(owner.Pointer, &node, &state), nameof(Native.ot_video_get_state), node);
        uint flags = state.flags;
        bool Has(uint flag) => (flags & flag) != 0;
        bool hasFrame = Has(OT_VIDEO_HAS_FRAME);
        return new(ToTimeSpan(state.current_time_us), hasFrame && state.frame_pts_us >= 0 ? ToTimeSpan(state.frame_pts_us) : null,
            Has(OT_VIDEO_PLAYING), Has(OT_VIDEO_ENDED), Has(OT_VIDEO_BUFFERING), Has(OT_VIDEO_AUDIO), hasFrame,
            Has(OT_VIDEO_ERROR), state.quality_tier);
    }

    private string? ReadError()
    {
        NativeOwnerState owner = Owner;
        ot_handle node = NodeHandle(owner);
        // All error buffers in this pin are at most 256 bytes. Read in one call so an audio
        // failure published by the native audio worker cannot race a size query and copy.
        const uint capacity = 256;
        byte* bytes = stackalloc byte[(int)capacity];
        uint count = 0;
        owner.Check(Native.ot_video_get_error(owner.Pointer, &node, bytes, capacity, &count), nameof(Native.ot_video_get_error), node);
        return count == 0 ? null : Encoding.UTF8.GetString(bytes, checked((int)count));
    }

    private delegate int VideoSetter<T>(ot_context* owner, ot_handle* node, T value);

    private void SetNative<T>(VideoSetter<T> setter, T value, string operation)
    {
        NativeOwnerState owner = Owner;
        ot_handle node = NodeHandle(owner);
        owner.Check(setter(owner.Pointer, &node, value), operation, node);
    }

    private void SetOption<T, TNative>(ref T field, T value, TNative nativeValue, VideoSetter<TNative> setter, string operation)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        if (metadata is not null) SetNative(setter, nativeValue, operation);
        field = value;
        Context.Invalidate();
    }

    private void ApplyOptions()
    {
        SetNative(Native.ot_video_set_loop, Bit(loop), nameof(Native.ot_video_set_loop));
        SetNative(Native.ot_video_set_muted, Bit(muted), nameof(Native.ot_video_set_muted));
        SetNative(Native.ot_video_set_volume, volume, nameof(Native.ot_video_set_volume));
        SetNative(Native.ot_video_set_av_sync_offset, ToMicroseconds(avSyncOffset), nameof(Native.ot_video_set_av_sync_offset));
        SetNative(Native.ot_video_set_max_fps, (uint)maxFps, nameof(Native.ot_video_set_max_fps));
    }
}
