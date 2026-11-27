using System.Diagnostics.CodeAnalysis;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Layout;

namespace Bbt.OpenTui.Renderables;

/// <summary>Appearance of the native viewport. Padding is expressed in whole cells.</summary>
public sealed record ScrollBoxViewportOptions
{
    public Color? BackgroundColor { get; init; }
    public int PaddingLeft { get; init; }
    public int PaddingTop { get; init; }
    public int PaddingRight { get; init; }
    public int PaddingBottom { get; init; }
}

/// <summary>Appearance of one native-owned scrollbar. Overlay bars do not take a layout gutter.</summary>
public sealed record ScrollBoxBarOptions
{
    public ScrollBarVisibility Visibility { get; init; }
    public bool Overlay { get; init; }
    public int Thickness { get; init; } = 1;
    public int Gap { get; init; }
    public bool ShowArrows { get; init; }
    public Color TrackColor { get; init; } = Color.Rgb(40, 40, 40);
    public Color ThumbColor { get; init; } = Color.Rgb(130, 130, 130);
}

/// <summary>The native box's inner region minus the vertical inset bar's gutter.</summary>
public sealed class ScrollBoxWrapper
{
    private readonly ScrollBoxRenderable box;
    internal ScrollBoxWrapper(ScrollBoxRenderable box) => this.box = box;
    public CellRect Bounds => box.GetWrapperBounds();
    public Color? BackgroundColor { get => box.WrapperBackground; set => box.WrapperBackground = value; }
}

/// <summary>The scroll box's native clipping region.</summary>
public sealed class ScrollBoxViewport
{
    private readonly ScrollBoxRenderable box;
    internal ScrollBoxViewport(ScrollBoxRenderable box) => this.box = box;
    public CellRect Bounds => box.Observe(ScrollBoxRenderable.ViewportBounds);
    public ScrollBoxViewportOptions Options { get => box.ViewportConfiguration; set => box.ViewportConfiguration = value; }
    public Color? BackgroundColor
    {
        get => Options.BackgroundColor;
        set => box.MutateBarPolicy(() => Options = Options with { BackgroundColor = value });
    }
}

/// <summary>Styling of the moving native content region. Tree operations are forwarded to the scroll box.</summary>
public sealed class ScrollBoxContent
{
    private readonly ScrollBoxRenderable box;
    internal ScrollBoxContent(ScrollBoxRenderable box) => this.box = box;
    public CellRect Bounds => box.GetContentBounds();
    public LayoutOptions Layout { get => box.ContentLayout; set => box.ContentLayout = value; }
    public Color? BackgroundColor { get => box.ContentBackground; set => box.ContentBackground = value; }
    public IReadOnlyList<Renderable> Children => box.Children;
    public int Add(Renderable child, int? index = null) => box.Add(child, index);
    public int InsertBefore(Renderable child, Renderable? anchor = null) => box.InsertBefore(child, anchor);
    public bool Remove(Renderable child) => box.Remove(child);
    public Renderable? GetRenderable(string id) => box.GetRenderable(id);
    public Renderable? FindDescendantById(string id) => box.FindDescendantById(id);
}

/// <summary>A scroll box's native-owned bar. Focus and pointer capture belong to the scroll box.</summary>
public sealed class ScrollBoxBar
{
    private static readonly ScrollBarArrowOptions DefaultArrow = new();
    private readonly ScrollBoxRenderable box;
    private readonly int axis;
    private int step = 1;
    private bool repeats = true;
    private ScrollBarArrowOptions start = DefaultArrow, end = DefaultArrow;
    private EventHandler<ScrollPositionChangedEventArgs>? positionChanged;

    internal ScrollBoxBar(ScrollBoxRenderable box, ScrollOrientation orientation)
    {
        this.box = box;
        Orientation = orientation;
        axis = orientation == ScrollOrientation.Vertical ? 1 : 0;
    }

    public ScrollOrientation Orientation { get; }
    public ScrollBoxBarOptions Options { get => box.GetBarOptions(axis); set => box.UpdateBarOptions(axis, _ => value); }
    public ScrollBarVisibility Visibility
    {
        get => Options.Visibility;
        set => box.UpdateBarOptions(axis, options => options with { Visibility = value });
    }
    public bool Visible
    {
        get => box.Observe(state => state.bars[axis].visible != 0);
        set => Visibility = value ? ScrollBarVisibility.Always : ScrollBarVisibility.Hidden;
    }
    public void ResetVisibilityControl() => Visibility = ScrollBarVisibility.Auto;
    public bool ShowArrows
    {
        get => Options.ShowArrows;
        set => box.UpdateBarOptions(axis, options => options with { ShowArrows = value });
    }
    public Color TrackColor
    {
        get => Options.TrackColor;
        set => box.UpdateBarOptions(axis, options => options with { TrackColor = value });
    }
    public Color ThumbColor
    {
        get => Options.ThumbColor;
        set => box.UpdateBarOptions(axis, options => options with { ThumbColor = value });
    }

    [AllowNull]
    public ScrollBarArrowOptions StartArrowOptions
    {
        get => box.ReadBarPolicy(() => start);
        set => box.MutateBarPolicy(() => SetArrow(ref start, value ?? DefaultArrow, 0));
    }

    [AllowNull]
    public ScrollBarArrowOptions EndArrowOptions
    {
        get => box.ReadBarPolicy(() => end);
        set => box.MutateBarPolicy(() => SetArrow(ref end, value ?? DefaultArrow, 1));
    }

    private void SetArrow(ref ScrollBarArrowOptions field, ScrollBarArrowOptions options, uint endIndex)
    {
        if (field == options) return;
        box.UploadArrow(axis, endIndex, options);
        field = options;
        box.Context.Invalidate();
    }

    public int ScrollStep
    {
        get => box.ReadBarPolicy(() => step);
        set => box.MutateBarPolicy(() => { ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value); step = value; });
    }

    public bool ArrowRepeatEnabled
    {
        get => box.ReadBarPolicy(() => repeats);
        set => box.MutateBarPolicy(() =>
        {
            repeats = value;
            if (!repeats) box.CancelRepeat(axis);
        });
    }

    public int ScrollSize => box.Observe(state => ScrollBoxRenderable.Extent(state, axis));
    public int ViewportSize => box.Observe(state => box.ViewportSize(state, axis));
    public int Maximum => box.Observe(state => ScrollBoxRenderable.Maximum(state, axis));
    public int ScrollPosition
    {
        get => box.Observe(state => axis == 1 ? ScrollBoxRenderable.Position(state).Y : ScrollBoxRenderable.Position(state).X);
        set => box.ScrollAxis(axis, value, relative: false);
    }

    public void ScrollBy(double delta, ScrollUnit unit = ScrollUnit.Absolute) => box.MutateBarPolicy(() =>
    {
        if (!double.IsFinite(delta)) throw new ArgumentOutOfRangeException(nameof(delta));
        double multiplier = unit switch
        {
            ScrollUnit.Absolute => 1, ScrollUnit.Viewport => ViewportSize,
            ScrollUnit.Content => ScrollSize, ScrollUnit.Step => step,
            _ => throw new ArgumentOutOfRangeException(nameof(unit))
        };
        box.ScrollAxis(axis, delta * multiplier, relative: true);
    });

    public CellRect TrackBounds => box.Observe(state => Thumb(state.bars[axis], axis).Track.Cells);
    public CellRect ThumbBounds => box.Observe(state => Thumb(state.bars[axis], axis).Bounds);
    public CellRect StartArrowBounds => box.Observe(state => Arrow(state.bars[axis], 0));
    public CellRect EndArrowBounds => box.Observe(state => Arrow(state.bars[axis], 1));
    public CellRect Bounds => box.Observe(state => BoundsOf(state.bars[axis], axis));

    internal static unsafe SceneSlider.Thumb Thumb(ot_scene_scroll_bar_state bar, int axis) => bar.visible == 0 ? default :
        new(ScrollBoxRenderable.Box(bar.track), axis == 0, bar.thumb_start, bar.thumb_size);

    internal static CellRect Arrow(ot_scene_scroll_bar_state bar, int end) => bar.visible == 0 ? default : ArrowRect(bar, end);

    private static unsafe CellRect ArrowRect(ot_scene_scroll_bar_state bar, int end) =>
        ScrollBoxRenderable.Box(end == 0 ? bar.start_arrow : bar.end_arrow).Cells;

    internal static CellRect BoundsOf(ot_scene_scroll_bar_state bar, int axis) => bar.visible == 0 ? default : Envelope(bar, axis);

    internal static unsafe CellRect Envelope(ot_scene_scroll_bar_state bar, int axis)
    {
        var track = ScrollBoxRenderable.Box(bar.track).Cells;
        var first = ArrowRect(bar, 0);
        var last = ArrowRect(bar, 1);
        if (first.Width == 0 || first.Height == 0) return track;
        return axis == 1 ? new(track.X, first.Y, track.Width, checked(last.Y + last.Height - first.Y)) :
            new(first.X, track.Y, checked(last.X + last.Width - first.X), track.Height);
    }

    public event EventHandler<ScrollPositionChangedEventArgs> PositionChanged
    {
        add => box.MutateBarPolicy(() => ChangeListeners(positionChanged + value));
        remove => box.MutateBarPolicy(() => ChangeListeners(positionChanged - value));
    }

    private void ChangeListeners(EventHandler<ScrollPositionChangedEventArgs>? handlers)
    {
        box.ChangeBarListeners(axis, handlers is not null);
        positionChanged = handlers;
    }

    internal bool HasListeners => positionChanged is not null;

    internal void Notify(int previous, int current, ScrollChangeReason reason, Func<bool> stillCurrent)
    {
        if (positionChanged is not { } handlers) return;
        ScrollPositionChangedEventArgs change = new(previous, current, reason);
        foreach (EventHandler<ScrollPositionChangedEventArgs> handler in handlers.GetInvocationList())
        {
            if (!stillCurrent()) return;
            handler(this, change);
        }
    }

    internal void ClearHandlers() => positionChanged = null;
}
