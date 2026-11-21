using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Renderables;

/// <summary>A native box body with background, borders and optional border titles.</summary>
public class BoxRenderable(RenderContext context, string? id = null) : Renderable(context, id)
{
    private Color backgroundColor = Color.Transparent, borderColor = Color.White;
    private BorderSides border;
    private BorderStyle borderStyle;
    private bool shouldFill = true;
    private sealed record Details(string? Title = null, string? BottomTitle = null, Color? Color = null,
        TitleAlignment Top = TitleAlignment.Left, TitleAlignment Bottom = TitleAlignment.Left);
    private Details details = new();

    public Color BackgroundColor
    {
        get => Read(() => backgroundColor);
        set => Mutate(() => SetPaint(ref backgroundColor, value, nameof(BackgroundColor), OT_SCENE_PROPERTY_BACKGROUND));
    }

    public bool ShouldFill
    {
        get => Read(() => shouldFill);
        set => Mutate(() =>
        {
            if (shouldFill == value) return;
            StagePaint(nameof(ShouldFill), OT_SCENE_PROPERTY_SHOULD_FILL, value ? 1u : 0u);
            shouldFill = value;
            Context.Invalidate();
        });
    }

    /// <summary>Each enabled border side reserves one cell in native layout.</summary>
    public BorderSides Border
    {
        get => Read(() => border);
        set => Mutate(() =>
        {
            if ((value & ~BorderSides.All) != 0) throw new ArgumentOutOfRangeException(nameof(value));
            SetPaint(ref border, value, nameof(Border), OT_SCENE_PROPERTY_BORDER);
        });
    }

    public BorderStyle BorderStyle
    {
        get => Read(() => borderStyle);
        set => Mutate(() =>
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            SetPaint(ref borderStyle, value, nameof(BorderStyle), OT_SCENE_PROPERTY_BORDER_STYLE);
            if (border == BorderSides.None) Border = BorderSides.All;
        });
    }

    public Color BorderColor
    {
        get => Read(() => borderColor);
        set => Mutate(() =>
        {
            SetPaint(ref borderColor, value, nameof(BorderColor), OT_SCENE_PROPERTY_BORDER_COLOR);
            if (border == BorderSides.None) Border = BorderSides.All;
        });
    }

    public string? Title { get => Read(() => details.Title); set => Mutate(() => SetDetails(details with { Title = value })); }
    public string? BottomTitle { get => Read(() => details.BottomTitle); set => Mutate(() => SetDetails(details with { BottomTitle = value })); }
    public Color? TitleColor { get => Read(() => details.Color); set => Mutate(() => SetDetails(details with { Color = value })); }
    public TitleAlignment TitleAlignment { get => Read(() => details.Top); set => Mutate(() => SetDetails(details with { Top = value })); }
    public TitleAlignment BottomTitleAlignment { get => Read(() => details.Bottom); set => Mutate(() => SetDetails(details with { Bottom = value })); }

    private unsafe void SetDetails(Details value)
    {
        if (value == details) return;
        if (!Enum.IsDefined(value.Top) || !Enum.IsDefined(value.Bottom)) throw new ArgumentOutOfRangeException(nameof(value));
        byte[] top = value.Title is null ? [] : OptimizedBuffer.Encode(value.Title, nameof(Title));
        byte[] bottom = value.BottomTitle is null ? [] : OptimizedBuffer.Encode(value.BottomTitle, nameof(BottomTitle));
        ot_scene_box_details native = ot_scene_box_details.Init();
        native.title_alignment = (uint)value.Top;
        native.bottom_title_alignment = (uint)value.Bottom;
        if (value.Color is { } color) { native.flags = 1; OptimizedBuffer.Pack(native.title_color, color); }
        var owner = Context.ResourceContext.Native.State;
        ot_handle node = NodeHandle(owner);
        Context.Session.SceneProperties.Flush();
        fixed (byte* a = top, b = bottom)
            owner.Check(Native.ot_scene_set_box_details(owner.Pointer, &node, &native, a, (uint)top.Length, b, (uint)bottom.Length),
                "ot_scene_set_box_details", node);
        details = value;
        Context.Invalidate();
    }
}
