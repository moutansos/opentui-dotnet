using System.Runtime.InteropServices;
using System.Text;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Renderables;

/// <summary>A native box body with background, borders and optional border titles.</summary>
public class BoxRenderable : Renderable
{
    public BoxRenderable(RenderContext context, string? id = null) : base(context, id, OT_SCENE_BOX) { }

    private protected BoxRenderable(RenderContext context, string? id, LayoutOptions layout,
        Action<Renderable, NativeRegistration> initialize, Action<Renderable> abortInitialization)
        : base(context, id, OT_SCENE_BOX, initialize: initialize, abortInitialization: abortInitialization,
            initialLayout: layout, initiallyFocusable: true, nativeScroll: true) { }

    /// <summary>Filter direct children against a same-scene box or root. Null clears the binding.
    /// Clear or replace the binding before disposing its viewport. Scroll boxes already own a viewport.</summary>
    public unsafe void SetCullingViewport(Renderable? viewport) => Mutate(() =>
    {
        if (viewport is not null && !ReferenceEquals(viewport.Context, Context))
            throw new ArgumentException("The viewport must belong to the same scene.", nameof(viewport));
        var owner = Context.ResourceContext.Native.State;
        ot_handle node = NodeHandle(owner), target = viewport?.NodeHandle(owner) ?? default;
        Context.Session.SceneProperties.Flush();
        owner.Check(Native.ot_scene_set_viewport(owner.Pointer, &node, viewport is null ? null : &target), "ot_scene_set_viewport", node);
        Context.Invalidate();
    });
    private const uint TitleColorPresent = 1, BorderCharactersPresent = 2;
    private Color backgroundColor = Color.Transparent, borderColor = Color.White;
    private Color focusedBorderColor = Color.Rgb(0, 170, 255);
    private BorderSides border;
    private BorderStyle borderStyle;
    private bool shouldFill = true;
    private sealed record Details(string? Title = null, string? BottomTitle = null, Color? Color = null,
        TitleAlignment Top = TitleAlignment.Left, TitleAlignment Bottom = TitleAlignment.Left,
        BorderCharacters? Characters = null);
    private Details details = new();

    // Payloads follow the ABI's increasing field-bit order, not the managed property order.
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct BorderStylePatch(BorderSides Sides, BorderStyle Style);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct BorderColorPatch(BorderSides Sides, Color Color);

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

    /// <summary>A built-in style. Changing it clears custom glyphs and enables all sides if none are enabled.</summary>
    public BorderStyle BorderStyle
    {
        get => Read(() => borderStyle);
        set => Mutate(() =>
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (borderStyle == value && border != BorderSides.None) return;
            BorderSides sides = BorderOrAll;
            // Prepare the managed replacement before the native reset, which is part of the same
            // checked record as style and Yoga border widths; titles and their color are unaffected.
            var replacement = details with { Characters = null };
            ApplyPaint(nameof(BorderStyle), OT_SCENE_PROPERTY_BORDER | OT_SCENE_PROPERTY_BORDER_STYLE |
                OT_SCENE_PROPERTY_RESET_BORDER_CHARACTERS, new BorderStylePatch(sides, value));
            borderStyle = value;
            border = sides;
            details = replacement;
            Context.Invalidate();
        });
    }

    public Color BorderColor
    {
        get => Read(() => borderColor);
        set => Mutate(() => SetBorderColor(ref borderColor, value, nameof(BorderColor), OT_SCENE_PROPERTY_BORDER_COLOR));
    }

    /// <summary>The border color while this focusable box or one of its descendants has focus. Defaults to #00AAFF.</summary>
    public Color FocusedBorderColor
    {
        get => Read(() => focusedBorderColor);
        set => Mutate(() => SetBorderColor(ref focusedBorderColor, value, nameof(FocusedBorderColor), OT_SCENE_PROPERTY_FOCUSED_BORDER_COLOR));
    }

    /// <summary>Overrides the built-in border glyphs without enabling any sides. Null restores the current built-in style.</summary>
    public BorderCharacters? CustomBorderChars
    {
        get => Read(() => details.Characters);
        set => Mutate(() => SetDetails(details with { Characters = value }));
    }

    public string? Title { get => Read(() => details.Title); set => Mutate(() => SetDetails(details with { Title = value })); }
    public string? BottomTitle { get => Read(() => details.BottomTitle); set => Mutate(() => SetDetails(details with { BottomTitle = value })); }
    public Color? TitleColor { get => Read(() => details.Color); set => Mutate(() => SetDetails(details with { Color = value })); }
    public TitleAlignment TitleAlignment { get => Read(() => details.Top); set => Mutate(() => SetDetails(details with { Top = value })); }
    public TitleAlignment BottomTitleAlignment { get => Read(() => details.Bottom); set => Mutate(() => SetDetails(details with { Bottom = value })); }

    private BorderSides BorderOrAll => border == BorderSides.None ? BorderSides.All : border;

    private void SetBorderColor(ref Color field, Color value, string property, uint mask)
    {
        if (field == value && border != BorderSides.None) return;
        BorderSides sides = BorderOrAll;
        ApplyPaint(property, OT_SCENE_PROPERTY_BORDER | mask, new BorderColorPatch(sides, value));
        field = value;
        border = sides;
        Context.Invalidate();
    }

    private unsafe void ApplyPaint<T>(string property, uint fields, T payload) where T : unmanaged
    {
        var owner = Context.ResourceContext.Native.State;
        ot_handle node = NodeHandle(owner);
        var record = ScenePropertyStream.Record.Paint(node, NativeNumber, property, fields, payload);
        Span<byte> bytes = stackalloc byte[record.Size];
        record.Write(bytes);
        Context.Session.SceneProperties.Flush();
        // Keep the candidate out of the FIFO: failure of an earlier record must not leave
        // an unreported style/reset (or implicit border enable) queued for a later boundary.
        uint applied = 0;
        int status;
        fixed (byte* data = bytes)
            status = Native.ot_scene_flush(owner.Pointer, data, (uint)bytes.Length, &applied);
        if (status != OT_OK) throw owner.Error(status, $"ot_scene_flush: {property}", node);
        if (applied != 1) throw new InvalidDataException("Native box paint update returned an invalid applied count.");
    }

    private unsafe void SetDetails(Details value)
    {
        if (value == details) return;
        if (!Enum.IsDefined(value.Top) || !Enum.IsDefined(value.Bottom)) throw new ArgumentOutOfRangeException(nameof(value));
        byte[] top = value.Title is null ? [] : OptimizedBuffer.Encode(value.Title, nameof(Title));
        byte[] bottom = value.BottomTitle is null ? [] : OptimizedBuffer.Encode(value.BottomTitle, nameof(BottomTitle));
        ot_scene_box_details native = ot_scene_box_details.Init();
        native.title_alignment = (uint)value.Top;
        native.bottom_title_alignment = (uint)value.Bottom;
        if (value.Color is { } color) { native.flags = TitleColorPresent; OptimizedBuffer.Pack(native.title_color, color); }
        if (value.Characters is { } chars)
        {
            native.flags |= BorderCharactersPresent;
            // Rune rules out malformed scalars. Reject controls before flushing any pending
            // writes; native validates the width of every glyph using its own Unicode tables.
            ReadOnlySpan<Rune> glyphs = [chars.TopLeft, chars.TopRight, chars.BottomLeft, chars.BottomRight,
                chars.Horizontal, chars.Vertical, chars.TopT, chars.BottomT, chars.LeftT, chars.RightT, chars.Cross];
            for (int i = 0; i < glyphs.Length; i++)
            {
                if (Rune.IsControl(glyphs[i]))
                    throw new ArgumentException("Border glyphs must not be control characters; use a space for a blank cell.", nameof(CustomBorderChars));
                native.border_characters[i] = (uint)glyphs[i].Value;
            }
        }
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
