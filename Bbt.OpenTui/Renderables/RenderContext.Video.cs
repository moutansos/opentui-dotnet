namespace Bbt.OpenTui.Renderables;

public sealed partial class RenderContext
{
    private readonly HashSet<VideoRenderable> videos = [];

    internal Func<int, IDisposable>? PaceVideo { get; private set; }

    internal void AttachVideoClock(Func<int, IDisposable> pace)
    {
        PaceVideo = pace;
        foreach (VideoRenderable video in videos) video.RefreshTick();
    }

    internal void DetachVideoClock()
    {
        PaceVideo = null;
        foreach (VideoRenderable video in videos) video.DropHostTick();
    }

    internal void TrackVideo(VideoRenderable video) => videos.Add(video);

    internal void UntrackVideo(VideoRenderable video) => videos.Remove(video);

    internal VideoRenderable[]? SnapshotVideos() => videos.Count == 0 ? null : videos.ToArray();

    internal bool CanObserveVideos => !IsDisposed && Session.AcceptsSceneOperations && Session.OutputFailure is null;

    internal void ObserveVideos()
    {
        // Handlers may close, reopen, or dispose any video in the scene. Each node checks
        // that it still has a player before reading it.
        if (SnapshotVideos() is not { } current) return;
        foreach (VideoRenderable video in current)
        {
            if (!CanObserveVideos) break;
            using IEnumerator<object?>? observation = video.ObservePlayback();
            while (CanObserveVideos && observation?.MoveNext() == true) { }
        }
    }
}
