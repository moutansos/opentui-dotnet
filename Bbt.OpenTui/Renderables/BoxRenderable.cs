using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Renderables;

/// <summary>A layout container with an optional background, borders, and border titles.</summary>
public class BoxRenderable : Renderable
{
    private Color backgroundColor = Color.Transparent;
    private Color borderColor = Color.White;
    private BorderSides border;
    private BorderStyle borderStyle = BorderStyle.Single;
    private bool shouldFill = true;
    private string? title;
    private Color? titleColor;
    private TitleAlignment titleAlignment;
    private string? bottomTitle;
    private TitleAlignment bottomTitleAlignment;

    public BoxRenderable(RenderContext context, string? id = null) : base(context, id) { }

    public Color BackgroundColor
    {
        get { Check(); return backgroundColor; }
        set => Set(ref backgroundColor, value);
    }

    public bool ShouldFill
    {
        get { Check(); return shouldFill; }
        set => Set(ref shouldFill, value);
    }

    public string? Title
    {
        get { Check(); return title; }
        set => Set(ref title, value);
    }

    public Color? TitleColor
    {
        get { Check(); return titleColor; }
        set => Set(ref titleColor, value);
    }

    public string? BottomTitle
    {
        get { Check(); return bottomTitle; }
        set => Set(ref bottomTitle, value);
    }

    /// <summary>Visible sides. Each enabled side reserves one cell in the layout.</summary>
    public BorderSides Border
    {
        get { Check(); return border; }
        set
        {
            CheckMutable();
            if ((value & ~BorderSides.All) != 0) throw new ArgumentOutOfRangeException(nameof(value));
            if (border == value) return;
            LayoutNode.SetBorder(LayoutEdge.Left, (value & BorderSides.Left) != 0 ? 1 : 0);
            LayoutNode.SetBorder(LayoutEdge.Right, (value & BorderSides.Right) != 0 ? 1 : 0);
            LayoutNode.SetBorder(LayoutEdge.Top, (value & BorderSides.Top) != 0 ? 1 : 0);
            LayoutNode.SetBorder(LayoutEdge.Bottom, (value & BorderSides.Bottom) != 0 ? 1 : 0);
            Set(ref border, value);
        }
    }

    public BorderStyle BorderStyle
    {
        get { Check(); return borderStyle; }
        set
        {
            CheckMutable();
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            Set(ref borderStyle, value);
            if (border == BorderSides.None) Border = BorderSides.All;
        }
    }

    public Color BorderColor
    {
        get { Check(); return borderColor; }
        set
        {
            Set(ref borderColor, value);
            if (border == BorderSides.None) Border = BorderSides.All;
        }
    }

    public TitleAlignment TitleAlignment
    {
        get { Check(); return titleAlignment; }
        set
        {
            CheckMutable();
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            Set(ref titleAlignment, value);
        }
    }

    public TitleAlignment BottomTitleAlignment
    {
        get { Check(); return bottomTitleAlignment; }
        set
        {
            CheckMutable();
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            Set(ref bottomTitleAlignment, value);
        }
    }

    protected override void RenderSelf(OptimizedBuffer buffer)
    {
        CellRect bounds = Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        if (border == BorderSides.None && (!shouldFill || backgroundColor.Alpha == 0)) return;

        buffer.DrawBox(bounds.X, bounds.Y, bounds.Width, bounds.Height, new BoxDrawingOptions
        {
            BackgroundColor = backgroundColor,
            Border = border,
            BorderStyle = borderStyle,
            BorderColor = borderColor,
            ShouldFill = shouldFill,
            Title = title,
            TitleColor = titleColor,
            TitleAlignment = titleAlignment,
            BottomTitle = bottomTitle,
            BottomTitleAlignment = bottomTitleAlignment
        });
    }
}
