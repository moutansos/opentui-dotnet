namespace Bbt.OpenTui.Renderables;

/// <summary>Paint-order hit regions for one context. A frame builds the next grid; it replaces the
/// committed grid only when that frame is presented. A skipped commit keeps the previous grid,
/// because native <c>checkHit</c> likewise reads the last swapped grid and an injected skip never swaps it.</summary>
internal sealed class HitGrid
{
    private readonly List<Region> building = [];
    private readonly Stack<CellRect> clips = [];
    private Region[] committed = [];

    internal void Begin()
    {
        building.Clear();
        clips.Clear();
    }

    internal void PushClip(CellRect rect) => clips.Push(rect);

    internal void PopClip()
    {
        if (clips.Count > 0) clips.Pop();
    }

    internal void Add(Renderable node, CellRect bounds, bool captured = false)
    {
        CellRect visible = bounds;
        foreach (CellRect clip in clips)
        {
            visible = Intersect(visible, clip);
            if (visible.Width <= 0 || visible.Height <= 0) return;
        }
        // Retain capture metadata in this same paint-order grid. Ordinary routing still omits
        // captured regions, like native, but text selection can identify an obscuring drag owner.
        building.Add(new(node, visible, captured));
    }

    /// <summary>Makes the grid built by the current frame the one input reads. Later regions win.</summary>
    internal void Publish() => committed = building.ToArray();

    internal Renderable? Hit(CellPoint point, bool includeCaptured = false)
    {
        for (int index = committed.Length - 1; index >= 0; index--)
            if ((includeCaptured || !committed[index].Captured) && committed[index].Bounds.Contains(point)) return committed[index].Node;
        return null;
    }

    private static CellRect Intersect(CellRect region, CellRect clip)
    {
        int left = Math.Max(region.X, clip.X);
        int top = Math.Max(region.Y, clip.Y);
        int right = Math.Min(region.X + region.Width, clip.X + clip.Width);
        int bottom = Math.Min(region.Y + region.Height, clip.Y + clip.Height);
        return new(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    private readonly record struct Region(Renderable Node, CellRect Bounds, bool Captured);
}
